<#
.SYNOPSIS
    Baut Anima-ControlNets (LLLite) und -LoRAs für die vertieften Anima-Modelle mit 40 Blöcken ("2.9B") bzw. 52 Blöcken ("3.8B") um.

.DESCRIPTION
    Normale Anima-Modelle haben 28 Transformer-Blöcke. ControlNets (lllite_dit_blocks_<n>_…) und LoRAs (lora_unet_blocks_<n>_…,
    …blocks.<n>.…) werden von ComfyUI rein über die Blocknummer im Namen zugeordnet. Auf einem 40- oder 52-Block-Modell sitzen sie
    deshalb an verschobenen Blöcken und wirken kaum – ohne Fehlermeldung.

    Das Skript schreibt nur den Kopfteil der safetensors-Datei neu (Blocknummern umbenannt), die Gewichte werden unverändert kopiert.
    Die Kopie liegt neben dem Original als "<name>-2.9B.safetensors" bzw. "<name>-3.8B.safetensors"; ein Vorschaubild
    und die Infodatei (<name>.cm-info.json) werden mitkopiert, der Titel bekommt den Zusatz "(2.9B)" bzw. "(3.8B)".
    Originale werden nie verändert.

    Manche LoRAs enthalten nur einen Teil der Blöcke (z. B. 16-23). Ob sie für 28 Blöcke gemacht sind, steht nicht in der Datei; sie
    werden deshalb nur umgebaut, wenn die Datei einzeln angegeben ist. Bei Ordnern nennt das Skript sie als Hinweis.

    Zuordnung der 28 Original-Blöcke (aus ComfyUI-Anima52-LoRAPatch, anima52_maps.py):
      40 Blöcke: 0,1,3,4,6,7,9,10,12,13,15,16,18,19,20,22,23,25,26,28,29,31,32,34,35,37,38,39
      52 Blöcke: 0,1,4,5,8,9,12,13,16,17,20,21,24,25,26,29,30,33,34,37,38,41,42,45,46,49,50,51

    Läuft mit Windows PowerShell 5.1 und PowerShell 7.

.PARAMETER Path
    Dateien und/oder Ordner (z. B. ...\Models\Lora\Anima-Styles oder eine einzelne .safetensors-Datei).

.PARAMETER Target
    2.9B, 3.8B oder Beide (Standard).

.PARAMETER Recurse
    Unterordner mit durchsuchen.

.PARAMETER Force
    Vorhandene Kopien immer neu schreiben. Ohne -Force werden aktuelle Kopien übersprungen und Kopien einer älteren
    Skriptversion (ohne Größenzusatz im Titel) erneuert.

.PARAMETER Info
    Nichts schreiben, nur Blockzahl und Status je Datei anzeigen (auch für Checkpoints im Stable-Diffusion-Ordner).

.EXAMPLE
    .\Convert-AnimaBlocks.ps1 -Path 'W:\AI\SwarmUI\Models\Lora\Anima-Styles\FauxRetro Anima V1.safetensors'

.EXAMPLE
    .\Convert-AnimaBlocks.ps1 -Path W:\AI\SwarmUI\Models\ControlNet -Target 2.9B

.EXAMPLE
    .\Convert-AnimaBlocks.ps1 -Path W:\AI\SwarmUI\Models\Lora -Recurse -WhatIf      # zeigt nur, was entstehen würde

.EXAMPLE
    .\Convert-AnimaBlocks.ps1 -Path W:\AI\SwarmUI\Models\StableDiffusion -Recurse -Info   # Blockzahl der Modelle

.NOTES
    Danach in SwarmUI die Modellliste aktualisieren (Knopf "Refresh" bzw. Pose Studio "Neu einlesen").
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [Parameter(Mandatory = $true, Position = 0)][string[]]$Path,
    [ValidateSet('2.9B', '3.8B', 'Beide')][string]$Target = 'Beide',
    [switch]$Recurse,
    [switch]$Force,
    [switch]$Info
)

Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'

$Maps = @{
    '2.9B' = @(0, 1, 3, 4, 6, 7, 9, 10, 12, 13, 15, 16, 18, 19, 20, 22, 23, 25, 26, 28, 29, 31, 32, 34, 35, 37, 38, 39)
    '3.8B' = @(0, 1, 4, 5, 8, 9, 12, 13, 16, 17, 20, 21, 24, 25, 26, 29, 30, 33, 34, 37, 38, 41, 42, 45, 46, 49, 50, 51)
}
$BlockCount = @{ '2.9B' = 40; '3.8B' = 52 }
$Utf8 = New-Object System.Text.UTF8Encoding $false

# Tensor-Schlüssel im Kopf: "name":{"dtype"…}, "name":{"shape"…} oder "name":{"data_offsets"…}
$KeyRegex = [regex]'"((?:[^"\\]|\\.)+)"(?=:\{"(?:dtype|shape|data_offsets)")'
# Blocknummer im Schlüssel: am Anfang oder nach _ bzw. . steht "blocks", dann _ oder ., die Zahl und wieder _ oder .
$BlockRegex = [regex]'(?<=(?:^|[._])blocks[._])(\d+)(?=[._])'

function Read-Header([string]$File) {
    $fs = [System.IO.File]::OpenRead($File)
    try {
        $br = New-Object System.IO.BinaryReader $fs
        $len = $br.ReadUInt64()
        if ($len -le 0 -or $len -gt 100MB) { throw "Kein gültiger safetensors-Kopf" }
        $bytes = $br.ReadBytes([int]$len)
        return [pscustomobject]@{ Json = $Utf8.GetString($bytes); DataStart = 8 + [long]$len }
    } finally { $fs.Dispose() }
}

function Get-MaxBlock([string]$Json) {
    $max = -1
    # SDXL/SD1.5 (input_blocks, down_blocks …) und Flux (double_blocks) sind keine Anima-Dateien
    if ($Json -match '(?:input|output|down|up|double|single)_blocks') { return -1 }
    foreach ($m in $KeyRegex.Matches($Json)) {
        $key = $m.Groups[1].Value
        if ($key -match 'llm_adapter') { continue }
        $b = $BlockRegex.Match($key)
        if ($b.Success) { $n = [int]$b.Groups[1].Value; if ($n -gt $max) { $max = $n } }
    }
    return $max
}

function Get-Kind([string]$Json) {
    # nur die Namen der Gewichte prüfen, nicht die Metadaten (Beschreibungen erwähnen oft „lora“)
    $lora = $false
    foreach ($m in $KeyRegex.Matches($Json)) {
        $key = $m.Groups[1].Value
        if ($key.StartsWith('lllite_dit_blocks_')) { return 'ControlNet (LLLite)' }
        if (-not $lora -and $key -match '^(?:lora_unet_|lycoris_)|\.(?:lora_(?:down|up|A|B)|hada_w\d|lokr_w\d|oft_\w+)(?:\.|$)') { $lora = $true }
    }
    if ($lora) { return 'LoRA' }
    return 'Modell'
}

# Ist die vorhandene Kopie mit der aktuellen Skriptversion entstanden (Titel mit Größenzusatz)?
function Test-Current([string]$Dst, [string]$Fam) {
    try { $j = (Read-Header $Dst).Json } catch { return $false }
    return $j.Contains('"posestudio.remap"') -and $j -match ('"modelspec\.title":"(?:[^"\\]|\\.)*\(' + [regex]::Escape($Fam) + '\)"')
}

function Convert-Header([string]$Json, [int[]]$Map, [string]$Fam, [string]$Title) {
    $script:moved = 0
    $out = $KeyRegex.Replace($Json, {
        param($m)
        $key = $m.Groups[1].Value
        if ($key -match 'llm_adapter') { return $m.Value }
        $b = $BlockRegex.Match($key)
        if (-not $b.Success) { return $m.Value }
        $n = [int]$b.Groups[1].Value
        if ($n -ge $Map.Length) { throw "Blocknummer $n in '$key' passt nicht zu 28 Blöcken" }
        $script:moved++
        return '"' + $key.Substring(0, $b.Index) + $Map[$n] + $key.Substring($b.Index + $b.Length) + '"'
    })
    # Prüfsumme der alten Datei stimmt nicht mehr; Herkunft vermerken (Metadaten sind optional)
    $out = [regex]::Replace($out, ',?"(?:modelspec\.hash_sha256|sshs_model_hash)":"[^"]*"', '')
    $out = $out -replace '\{,', '{'
    $note = '"posestudio.remap":"28->' + $BlockCount[$Fam] + ' Bloecke (' + $Fam + ')"'
    # Titel mit Größe kennzeichnen, damit die Kopie in SwarmUI vom Original unterscheidbar ist
    $suffix = ' (' + $Fam + ')'
    $titleRegex = [regex]'"modelspec\.title":"((?:[^"\\]|\\.)*)"'
    $tm = $titleRegex.Match($out)
    if ($tm.Success) {
        if (-not $tm.Groups[1].Value.EndsWith($suffix)) {
            $out = $out.Substring(0, $tm.Groups[1].Index + $tm.Groups[1].Length) + $suffix + $out.Substring($tm.Groups[1].Index + $tm.Groups[1].Length)
        }
    } else {
        $note += ',"modelspec.title":"' + ($Title.Replace('\', '\\').Replace('"', '\"')) + $suffix + '"'
    }
    if ($out -match '"__metadata__":\{') { $out = ([regex]'"__metadata__":\{').Replace($out, ('"__metadata__":{' + $note + ','), 1) -replace ',\}', '}' }
    else { $out = '{"__metadata__":{' + $note + '},' + $out.Substring(1) }
    return $out
}

function Write-Converted([string]$Src, [string]$Dst, [string]$Json, [long]$DataStart) {
    $hb = $Utf8.GetBytes($Json)
    $pad = (8 - ($hb.Length % 8)) % 8
    if ($pad -gt 0) {
        $padded = New-Object byte[] ($hb.Length + $pad)
        [Array]::Copy($hb, $padded, $hb.Length)
        for ($i = $hb.Length; $i -lt $padded.Length; $i++) { $padded[$i] = 32 }
        $hb = $padded
    }
    $tmp = $Dst + '.tmp'
    $in = [System.IO.File]::OpenRead($Src)
    try {
        $out = [System.IO.File]::Create($tmp)
        try {
            $bw = New-Object System.IO.BinaryWriter $out
            $bw.Write([uint64]$hb.Length); $bw.Write($hb); $bw.Flush()
            [void]$in.Seek($DataStart, 'Begin'); $in.CopyTo($out, 4MB)
        } finally { $out.Dispose() }
    } finally { $in.Dispose() }
    try {
        if (Test-Path -LiteralPath $Dst) { Remove-Item -LiteralPath $Dst -Force }
        Move-Item -LiteralPath $tmp -Destination $Dst
    } catch {
        Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
        throw "gesperrt (von SwarmUI/ComfyUI geladen?) – später erneut ausführen: $($_.Exception.Message)"
    }
}

# Dateien einsammeln; einzeln genannte merken (nur dort sind Teil-LoRAs erlaubt)
$single = @{}
$files = foreach ($p in $Path) {
    if (Test-Path -LiteralPath $p -PathType Container) {
        Get-ChildItem -LiteralPath $p -Filter *.safetensors -File -Recurse:$Recurse
    } elseif (Test-Path -LiteralPath $p -PathType Leaf) {
        if ($p -notmatch '\.safetensors$') { Write-Warning "Keine safetensors-Datei: $(Split-Path $p -Leaf) - bitte die .safetensors-Datei oder den Ordner angeben"; continue }
        $item = Get-Item -LiteralPath $p; $single[$item.FullName] = $true; $item
    }
    else { Write-Warning "Nicht gefunden: $p" }
}
$files = @($files | Where-Object { $_.Name -notmatch '-(2\.9B|3\.8B)\.safetensors$' } | Sort-Object FullName -Unique)
$fams = if ($Target -eq 'Beide') { @('2.9B', '3.8B') } else { @($Target) }

$made = 0; $skipped = 0; $failed = 0; $bytes = 0L
foreach ($f in $files) {
    # Schnellweg: alle Kopien schon da und aktuell → Original gar nicht erst lesen
    if (-not $Info -and -not $Force) {
        $todo = @($fams | Where-Object {
            $d = Join-Path $f.DirectoryName ($f.BaseName + '-' + $_ + '.safetensors')
            -not ((Test-Path -LiteralPath $d) -and (Test-Current $d $_))
        })
        if ($todo.Count -eq 0) {
            foreach ($fam in $fams) { Write-Host "vorhanden: $($f.BaseName)-$fam.safetensors" -ForegroundColor DarkGray }
            continue
        }
    }
    try { $h = Read-Header $f.FullName } catch { Write-Warning "$($f.Name): $($_.Exception.Message)"; continue }
    $max = Get-MaxBlock $h.Json
    $kind = Get-Kind $h.Json
    $blocks = if ($max -lt 0) { 'keine Anima-Blöcke' } else { "$($max + 1) Blöcke" }
    if ($Info) {
        [pscustomobject]@{ Datei = $f.Name; Art = $kind; Bloecke = $blocks; GiB = [math]::Round($f.Length / 1GB, 2) }
        continue
    }
    $partial = $kind -eq 'LoRA' -and $max -ge 0 -and $max -lt 27
    if ($partial -and -not $single.ContainsKey($f.FullName)) {
        Write-Warning "$($f.Name): enthält nur Blöcke bis $max. Falls sie für normale Anima-Modelle gemacht ist, die Datei einzeln angeben."; $skipped++; continue
    }
    if ($partial) { Write-Host "$($f.Name): Teil-LoRA (Blöcke bis $max), wird wie eine LoRA für 28 Blöcke behandelt." -ForegroundColor Yellow }
    if (($max -ne 27 -and -not $partial) -or $kind -eq 'Modell') {
        Write-Verbose "Übersprungen ($kind, $blocks): $($f.Name)"; $skipped++; continue
    }
    foreach ($fam in $fams) {
        $dst = Join-Path $f.DirectoryName ($f.BaseName + '-' + $fam + '.safetensors')
        $exists = Test-Path -LiteralPath $dst
        if ($exists -and -not $Force -and (Test-Current $dst $fam)) { Write-Host "vorhanden: $([IO.Path]::GetFileName($dst))" -ForegroundColor DarkGray; continue }
        $action = if ($exists) { 'erneuern' } else { 'anlegen' }
        if (-not $PSCmdlet.ShouldProcess($dst, "$kind für $($BlockCount[$fam]) Blöcke $action")) { $made++; $bytes += $f.Length; continue }
        $json = Convert-Header $h.Json $Maps[$fam] $fam $f.BaseName
        try { Write-Converted $f.FullName $dst $json $h.DataStart }
        catch { Write-Warning "$([IO.Path]::GetFileName($dst)): $($_.Exception.Message)"; $failed++; continue }
        # Kontrolle: neue Datei lesen, höchste Blocknummer muss passen
        $chk = Get-MaxBlock (Read-Header $dst).Json
        if ($chk -ne $Maps[$fam][$max]) { Remove-Item -LiteralPath $dst -Force; throw "Kontrolle fehlgeschlagen für $dst (höchster Block $chk)" }
        # Nebendateien (<name>.preview.jpeg, <name>.cm-info.json, …) mitkopieren
        foreach ($side in Get-ChildItem -LiteralPath $f.DirectoryName -Filter ($f.BaseName + '.*') -File) {
            if ($side.Extension -in '.safetensors', '.tmp' -or -not $side.Name.StartsWith($f.BaseName + '.')) { continue }
            Copy-Item -LiteralPath $side.FullName -Destination (Join-Path $f.DirectoryName ($f.BaseName + '-' + $fam + $side.Name.Substring($f.BaseName.Length))) -Force
        }
        Write-Host ("{0}: {1}  ({2}, {3} Schlüssel umbenannt)" -f $(if ($exists) { 'erneuert' } else { 'angelegt' }), [IO.Path]::GetFileName($dst), $kind, $script:moved) -ForegroundColor Green
        $made++; $bytes += $f.Length
    }
}
if (-not $Info) {
    $verb = if ($WhatIfPreference) { 'würden entstehen' } else { 'angelegt' }
    Write-Host ("{0} Kopien {1} ({2:N1} GiB), {3} Dateien übersprungen (kein 28-Block-ControlNet/LoRA)." -f $made, $verb, ($bytes / 1GB), $skipped)
    if ($failed -gt 0) { Write-Warning "$failed Kopien nicht geschrieben (siehe oben) – Skript später erneut starten, fertige Kopien werden übersprungen." }
    if ($made -gt 0 -and -not $WhatIfPreference) { Write-Host 'In SwarmUI die Modellliste aktualisieren (Refresh).' }
}

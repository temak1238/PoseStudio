<#
.SYNOPSIS
    Baut Pose Studio als einzelne, eigenständige EXE (kein .NET auf dem Zielrechner nötig)
    und packt sie als ZIP nach publish\.
#>
param([switch]$Public)   # ohne Wirkung, nur noch wegen alter Aufrufe
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$proj = Join-Path $root 'src\PoseStudio.Desktop\PoseStudio.Desktop.csproj'
[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = $props.Project.PropertyGroup.Version
$commit = (git -C $root rev-parse --short HEAD 2>$null)
$info = if ($commit) { "$version+$commit" } else { $version }

$out = Join-Path $root "publish\PoseStudio-$version"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

# Vorkompiliert (ReadyToRun) und unkomprimiert: Das Fenster steht in gut 1 statt knapp 4 Sekunden. Die EXE ist dafür größer, das ZIP nur etwas
dotnet publish $proj -c Release -r win-x64 --self-contained true -p:PoseStudioFinal=true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=false -p:PublishReadyToRun=true -p:InformationalVersion=$info `
    -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish fehlgeschlagen" }

Get-ChildItem $out -Filter *.pdb | Remove-Item -Force
Get-ChildItem $out -Filter *.lib | Remove-Item -Force   # Import-Bibliotheken aus ONNX Runtime, zur Laufzeit nicht nötig
Copy-Item (Join-Path $root 'README.md') $out
Copy-Item (Join-Path $root 'LICENSE') $out
Copy-Item (Join-Path $root 'src\PoseStudio.App\Models\README-Modelle.txt') $out
$zip = Join-Path $root "publish\PoseStudio-$version-win-x64.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip
Write-Host "Fertig: $zip"

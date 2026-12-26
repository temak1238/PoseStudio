<#
.SYNOPSIS
    Baut die Tablet-App als installierbare APK nach publish\. Der Dateiname bleibt „PoseStudioSwarm-…“: Obtainium und der
    Update-Hinweis der früheren Swarm-App suchen danach.
    Voraussetzung: .NET-Workload android, Android SDK (C:\Android\Sdk), JDK 17.
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$proj = Join-Path $root 'src\PoseStudio.Android\PoseStudio.Android.csproj'
[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = $props.Project.PropertyGroup.Version   # gleiche Version wie das Windows-Programm
$out = Join-Path $root "publish\tablet-$version"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

dotnet publish $proj -c Release -f net10.0-android -p:PoseStudioFinal=true -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish fehlgeschlagen" }

$apk = Get-Item (Join-Path $out 'de.posestudio.swarm-Signed.apk')
$target = Join-Path $root "publish\PoseStudioSwarm-$version.apk"
Copy-Item $apk.FullName $target -Force
Remove-Item $out -Recurse -Force
Write-Host "Fertig: $target"

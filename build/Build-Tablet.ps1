<#
.SYNOPSIS
    Baut die Tablet-Apps (Android: Pose Studio Swarm und Pose Studio Posieren) als installierbare APKs nach publish\.
    Voraussetzung: .NET-Workload maui-android, Android SDK (C:\Android\Sdk), JDK 17.
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$proj = Join-Path $root 'src\PoseStudio.Tablet\PoseStudio.Tablet.csproj'
[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = $props.Project.PropertyGroup.Version   # gleiche Version wie das Windows-Programm
$out = Join-Path $root "publish\tablet-$version"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

dotnet publish $proj -c Release -f net10.0-android -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish fehlgeschlagen" }

$apk = Get-ChildItem $out -Filter '*-Signed.apk' | Select-Object -First 1
if (-not $apk) { throw "Keine signierte APK in $out" }
$target = Join-Path $root "publish\PoseStudioSwarm-$version.apk"
Copy-Item $apk.FullName $target -Force
Remove-Item $out -Recurse -Force
Write-Host "Fertig: $target"

# Pose Studio Posieren (Figur posieren, OpenGL, CoreCLR)
$proj2 = Join-Path $root 'src\PoseStudio.Mobile\PoseStudio.Mobile.csproj'
$out2 = Join-Path $root "publish\posieren-$version"
if (Test-Path $out2) { Remove-Item $out2 -Recurse -Force }
dotnet publish $proj2 -c Release -f net10.0-android -o $out2
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (Posieren) fehlgeschlagen" }
$apk2 = Get-ChildItem $out2 -Filter '*-Signed.apk' | Select-Object -First 1
if (-not $apk2) { throw "Keine signierte Posieren-APK in $out2" }
$target2 = Join-Path $root "publish\PoseStudioPosieren-$version.apk"
Copy-Item $apk2.FullName $target2 -Force
Remove-Item $out2 -Recurse -Force
Write-Host "Fertig: $target2"

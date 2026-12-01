# Downloads scrcpy (which bundles a matching adb.exe) into <OutDir>/tools/scrcpy
param(
  [string]$OutDir = "windows",
  [string]$Version = "3.1"
)
$ErrorActionPreference = "Stop"
$dest = Join-Path $OutDir "tools"
$tmp  = Join-Path ([IO.Path]::GetTempPath()) "scrcpy-$Version"
$zip  = "$tmp.zip"
$url  = "https://github.com/Genymobile/scrcpy/releases/download/v$Version/scrcpy-win64-v$Version.zip"

Write-Host "Downloading $url"
Invoke-WebRequest -Uri $url -OutFile $zip
if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
Expand-Archive -Path $zip -DestinationPath $tmp -Force

$inner = Get-ChildItem $tmp -Directory | Select-Object -First 1
$target = Join-Path $dest "scrcpy"
if (Test-Path $target) { Remove-Item $target -Recurse -Force }
New-Item -ItemType Directory -Path $dest -Force | Out-Null
Move-Item $inner.FullName $target

if (-not (Test-Path (Join-Path $target "adb.exe")))    { throw "adb.exe missing" }
if (-not (Test-Path (Join-Path $target "scrcpy.exe"))) { throw "scrcpy.exe missing" }
Write-Host "Tools ready in $target"

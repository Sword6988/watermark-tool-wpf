# Build the Release configuration and produce a distributable zip.
# Usage: powershell -ExecutionPolicy Bypass -File tools/Package.ps1
# The version below must stay in sync with Directory.Build.props and the Release tag.

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$version = '1.0.0'
$solution = Join-Path $root 'WatermarkTool.sln'
$outDir = Join-Path $root 'src/WatermarkTool.App/bin/Release/net48'
$artifacts = Join-Path $root 'artifacts'
$zip = Join-Path $artifacts ("WatermarkTool-v" + $version + "-win-x64.zip")

& dotnet build $solution -c Release --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

New-Item -ItemType Directory -Force -Path $artifacts | Out-Null
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $outDir '*') -DestinationPath $zip -CompressionLevel Optimal
Write-Host ("Package: " + $zip)

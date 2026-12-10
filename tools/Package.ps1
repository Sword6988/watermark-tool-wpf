# Build Release and produce the single-file exe (the primary deliverable since v1.0.1).
# Usage: powershell -ExecutionPolicy Bypass -File tools/Package.ps1
# The version below must stay in sync with Directory.Build.props and the Release tag.

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$version = '1.0.1'
$solution = Join-Path $root 'WatermarkTool.sln'
$builtExe = Join-Path $root 'src/WatermarkTool.App/bin/Release/net48/WatermarkTool.exe'
$artifacts = Join-Path $root 'artifacts'
$target = Join-Path $artifacts ("WatermarkTool-v" + $version + "-win-x64.exe")

& dotnet build $solution -c Release --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

New-Item -ItemType Directory -Force -Path $artifacts | Out-Null
Copy-Item $builtExe $target -Force

# The directory zip is no longer the primary deliverable since v1.0.1.
# The single-file exe embeds every dependency; the v1.0.0 zip stays as a reference.
try {
    & (Join-Path $PSScriptRoot 'VerifyOneFile.ps1') -ExePath $target
}
catch {
    Write-Host $_
    exit 1
}

Write-Host ("Package: " + $target)
Write-Host ("Size: " + (Get-Item $target).Length + " bytes")

# Build Release and produce the single-file exe (the primary deliverable since v1.0.1).
# Usage: powershell -ExecutionPolicy Bypass -File tools/Package.ps1
# Version is read from Directory.Build.props, the single source of truth.

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$props = Join-Path $root 'Directory.Build.props'
if (-not (Test-Path $props)) { throw "Directory.Build.props not found: $props" }
$match = [regex]::Match((Get-Content $props -Raw -Encoding UTF8), '<Version>\s*([^<]+?)\s*</Version>')
if (-not $match.Success) { throw 'Cannot read <Version> from Directory.Build.props' }
$version = $match.Groups[1].Value.Trim()
if ([string]::IsNullOrWhiteSpace($version)) { throw 'Empty <Version> in Directory.Build.props' }

$solution = Join-Path $root 'WatermarkTool.sln'
$binDir = Join-Path $root 'src/WatermarkTool.App/bin/Release/net48'
$builtExe = Join-Path $binDir 'WatermarkTool.exe'
$artifacts = Join-Path $root 'artifacts'
$target = Join-Path $artifacts ("WatermarkTool-v" + $version + "-win-x64.exe")

& dotnet build $solution -c Release --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# MSBuild can still emit a minimal *.exe.config into the build output. It is NOT part
# of the single-file deliverable. Remove it so the directory-version regression run
# uses the same environment as the shipped exe, and keep the release dir clean.
$staleConfigs = @(Get-ChildItem -LiteralPath $binDir -Filter '*.config' -File -ErrorAction SilentlyContinue)
foreach ($item in $staleConfigs) { Remove-Item -LiteralPath $item.FullName -Force -ErrorAction SilentlyContinue }

New-Item -ItemType Directory -Force -Path $artifacts | Out-Null
$releaseConfigs = @(Get-ChildItem -LiteralPath $artifacts -Filter '*.config' -File -ErrorAction SilentlyContinue)
foreach ($item in $releaseConfigs) { Remove-Item -LiteralPath $item.FullName -Force -ErrorAction SilentlyContinue }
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
Write-Host ("Version: " + $version)
Write-Host ("Size: " + (Get-Item $target).Length + " bytes")

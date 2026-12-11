# Single-file deliverable verification. Mirrors the original verify_onefile.py:
# copy the exe alone into an empty directory, run the full self-test, and assert
# that no companion files are written next to it.
# Usage: powershell -ExecutionPolicy Bypass -File tools/VerifyOneFile.ps1 [-ExePath <path>]
# NOTE: keep this file pure ASCII. Windows PowerShell 5.1 reads BOM-less UTF-8 scripts
# as ANSI, which mangles non-ASCII bytes (and even the quotes around them).

param(
    [string]$ExePath
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $ExePath) {
    $ExePath = Join-Path $root 'src/WatermarkTool.App/bin/Release/net48/WatermarkTool.exe'
}
if (-not (Test-Path $ExePath)) { throw "Single-file exe not found: $ExePath" }

$testDir = Join-Path $env:TEMP ('wm-onefile-verify-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $testDir | Out-Null
$oneFile = Join-Path $testDir 'WatermarkTool.exe'
Copy-Item $ExePath $oneFile -Force

$reportDir = Join-Path (Join-Path $env:TEMP 'WatermarkTool') 'selftest'
$report = Join-Path $reportDir 'selftest_report.txt'
if (Test-Path $report) { Remove-Item $report -Force }

$exit = -1
try {
    $p = Start-Process -FilePath $oneFile -ArgumentList '--selftest' -Wait -PassThru
    $exit = $p.ExitCode
}
catch {
    Remove-Item $testDir -Recurse -Force
    throw "Failed to launch single-file exe: $($_.Exception.Message)"
}

$text = ''
if (Test-Path $report) { $text = Get-Content $report -Raw -Encoding UTF8 }

# Count [OK] / [FAIL] lines so a deleted self-test case cannot still report PASS.
# Adding new cases is fine (the floor only grows when we deliberately raise it).
$okCount = ([regex]::Matches($text, '\[OK\]')).Count
$failCount = ([regex]::Matches($text, '\[FAIL\]')).Count
$expectedItems = 13
$ok = ($exit -eq 0) -and $text.Contains('[SELFTEST] PASS') -and ($failCount -eq 0) -and ($okCount -ge $expectedItems)
foreach ($key in @('[OK] pdf ', '[OK] pdf-rotate90', '[OK] pdf-rotate270',
                   '[OK] pdf-open-error', '[OK] pdf-password', '[OK] bigtiff-reject',
                   '[OK] dlp-orphan')) {
    if (-not $text.Contains($key)) { $ok = $false }
}

$extras = @(Get-ChildItem -LiteralPath $testDir -Force |
    Where-Object { $_.Name -ne 'WatermarkTool.exe' })
$clean = $extras.Count -eq 0

# The published directory must never ship an exe.config / dll.config beside the exe.
$releaseDir = Join-Path $root 'artifacts'
$releaseConfigs = @()
if (Test-Path $releaseDir) {
    $releaseConfigs = @(Get-ChildItem -LiteralPath $releaseDir -Filter '*.config' -File -ErrorAction SilentlyContinue)
}
$releaseClean = $releaseConfigs.Count -eq 0
$size = (Get-Item $oneFile).Length

Write-Host ("Size: " + $size + " bytes")
Write-Host ("Exit code: " + $exit)
Write-Host ("Self-test [OK] items: " + $okCount + " (expected >= " + $expectedItems + ")")
Write-Host ("Self-test [FAIL] items: " + $failCount)
Write-Host ("Companion files: " + $extras.Count)
foreach ($e in $extras) { Write-Host ("  " + $e.Name) }
Write-Host ("Release dir config files: " + $releaseConfigs.Count)
Write-Host $text

Remove-Item $testDir -Recurse -Force

if (-not $ok -or -not $clean -or -not $releaseClean) {
    throw 'Single-file verification failed: self-test not green, companion files appeared, or release dir has config'
}
Write-Host '[ONEFILE] PASS'

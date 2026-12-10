# Single-file deliverable verification. Mirrors the original verify_onefile.py:
# copy the exe alone into an empty directory, run the full self-test, and assert
# that no companion files are written next to it.
# Usage: powershell -ExecutionPolicy Bypass -File tools/VerifyOneFile.ps1 [-ExePath <path>]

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

$ok = ($exit -eq 0) -and $text.Contains('[SELFTEST] PASS') -and (-not $text.Contains('[FAIL]'))
foreach ($key in @('[OK] pdf ', '[OK] pdf-rotate90', '[OK] pdf-rotate270', '[OK] pdf-open-error')) {
    if (-not $text.Contains($key)) { $ok = $false }
}

$extras = @(Get-ChildItem -LiteralPath $testDir -Force |
    Where-Object { $_.Name -ne 'WatermarkTool.exe' })
$clean = $extras.Count -eq 0
$size = (Get-Item $oneFile).Length

Write-Host ("Size: " + $size + " bytes")
Write-Host ("Exit code: " + $exit)
Write-Host ("Companion files: " + $extras.Count)
foreach ($e in $extras) { Write-Host ("  " + $e.Name) }
Write-Host $text

Remove-Item $testDir -Recurse -Force

if (-not $ok -or -not $clean) {
    throw 'Single-file verification failed: self-test not green, or companion files appeared'
}
Write-Host '[ONEFILE] PASS'

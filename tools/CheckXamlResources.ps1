# Verify every {StaticResource KEY} used in App XAML has a matching x:Key.
# WPF resolves these at runtime; a typo only shows up as XamlParseException,
# so CI must catch it before packaging.
# Usage: pwsh ./tools/CheckXamlResources.ps1

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$app = Join-Path $root 'src/WatermarkTool.App'
$files = Get-ChildItem -Path $app -Filter '*.xaml' -Recurse |
    Where-Object { $_.FullName -notmatch '\\obj\\' -and $_.FullName -notmatch '\\bin\\' }

$defined = @{}
$used = @{}
foreach ($f in $files) {
    $text = Get-Content -Raw -LiteralPath $f.FullName
    foreach ($m in [regex]::Matches($text, 'x:Key="([^"]+)"')) {
        $defined[$m.Groups[1].Value] = $true
    }
    foreach ($m in [regex]::Matches($text, '\{StaticResource\s+([^}\s]+)\}')) {
        $used[$m.Groups[1].Value] = $true
    }
}

$missing = @($used.Keys | Where-Object { -not $defined.ContainsKey($_) } | Sort-Object)
if ($missing.Count -gt 0) {
    Write-Error ("Missing StaticResource keys: " + ($missing -join ', '))
    exit 1
}
Write-Host ("XAML resource keys OK: " + $used.Count + " used / " + $defined.Count + " defined")

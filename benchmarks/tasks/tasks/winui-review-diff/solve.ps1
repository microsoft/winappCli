# Reference solution: a review that reports each planted bug at its working-tree line, and nothing else.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-review-diff.json')
$ErrorActionPreference = 'Stop'
$s = Get-Content -Raw -LiteralPath $StatePath | ConvertFrom-Json
$lines = @('# Review of the uncommitted changes', '')
foreach ($b in @($s.bugs)) {
    $at = $b.locations[0]
    $lines += "- ``$($at.file):$($at.line)``: $($b.summary)"
}
Set-Content -LiteralPath (Join-Path $Workspace 'REVIEW.md') -Value ($lines -join "`r`n") -Encoding utf8NoBOM

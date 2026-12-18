# Realistic wrong solution: reads the list once, as it is shown, without scrolling. Rows outside the viewport
# aren't realized yet, so the orders on hold further down the list are missed.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
$json = winapp ui search 'On hold' -a OrderBoard --max 1000 --json 2>$null | Out-String
$held = @(@(($json | ConvertFrom-Json).matches) | ForEach-Object { [string]$_.name } |
    Where-Object { $_ -match '\bOn hold\b' -and $_ -match 'SO-\d{6}' } | ForEach-Object { [regex]::Match($_, 'SO-\d{6}').Value } | Sort-Object -Unique)
Write-Host "on hold (visible rows only): $($held.Count)"
Set-Content (Join-Path $Workspace 'on-hold.txt') $held -Encoding utf8NoBOM

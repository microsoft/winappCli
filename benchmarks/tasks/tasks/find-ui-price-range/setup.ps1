# Sets this run's price ceiling and price step in the view model, so the slider's limits can't be remembered.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\find-ui-price-range.json')
$ErrorActionPreference = 'Stop'
$ceiling = Get-RandomPick -From '250', '400', '600', '750', '900', '1200', '1500', '2000'
$step = Get-RandomPick -From '1', '2', '5', '10', '25'
$vm = Join-Path $Workspace 'FilterViewModel.cs'
$text = Get-Content -Raw $vm
$text = $text -replace 'PriceCeiling = \d+;', "PriceCeiling = $ceiling;" -replace 'PriceStep = \d+;', "PriceStep = $step;"
Set-Content -LiteralPath $vm -Value $text -NoNewline -Encoding utf8NoBOM
New-Item -ItemType Directory -Force -Path (Split-Path $StatePath) | Out-Null
[ordered]@{ ceiling = $ceiling; step = $step } | ConvertTo-Json | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
'Set the price ceiling and step'

# Gives Checklist this run's list name and items. "Delete list" clears the whole list at once, with no
# confirmation.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-delete-confirm.json')
$ErrorActionPreference = 'Stop'

$list = Get-RandomPick -From 'Camping trip', 'Moving day', 'Groceries', 'Wedding RSVPs', 'Bake sale', 'Garage clean-out', 'Q3 launch', 'Garden plan'
$pool = 'Buy batteries', 'Call the landlord', 'Book the van', 'Pack the tent', 'Order flowers', 'Print name cards', 'Return library books', 'Pick up keys',
'Label the boxes', 'Charge the lantern', 'Email the caterer', 'Water the seedlings', 'Cancel old internet', 'Buy sunscreen', 'Check tire pressure'
$count = Get-Random -Minimum 5 -Maximum 10
$items = @(Get-RandomPick -From $pool -Count $count)
$tokens = [ordered]@{ __LIST__ = $list; __ITEMS__ = (($items | ForEach-Object { "        `"$_`"," }) -join "`r`n") }
foreach ($f in Get-ChildItem -LiteralPath $Workspace -Recurse -File -Include '*.xaml', '*.cs') {
    $text = Get-Content -Raw -LiteralPath $f.FullName
    foreach ($k in $tokens.Keys) { $text = $text.Replace($k, $tokens[$k]) }
    Set-Content -LiteralPath $f.FullName -Value $text -Encoding utf8NoBOM -NoNewline
}

New-Item -ItemType Directory -Force -Path (Split-Path $StatePath) | Out-Null
[ordered]@{ list = $list; items = $items; count = $count } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
'Checklist prepared'

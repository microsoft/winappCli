# Gives Playlist this run's playlist name, songs and dialog wording, and writes docs\acceptance.md naming the
# song to remove and what the app must show. Saves a pristine copy of the app, which the checker builds (with
# and without known bugs) to run the agent's test against.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-uitest-confirm-dialog.json')
$ErrorActionPreference = 'Stop'

$playlist = Get-RandomPick -From 'Road Trip', 'Sunday Morning', 'Workout Mix', 'Late Night Coding', 'Dinner Party', 'Rainy Day'
$pool = 'Harbor Lights - The Wayfarers', 'Paper Planes at Noon - Mira Vale', 'Copper Sky - North Avenue', 'Slow River - Ada Quill',
    'Neon Orchard - The Lanterns', 'Glass Houses - Juniper Row', 'Midnight Ferry - Tomas Reyes', 'Static Bloom - Hollow Pines',
    'Second Wind - The Kites', 'Velvet Engine - Saffron Club', 'Lighthouse Keeper - June Arden', 'Open Road - Marlow Fields',
    'Blue Hour - Celeste Night', 'Gravel and Gold - The Drifters', 'Window Seat - Pia Moreno', 'Echo Valley - Stone Harbor',
    'Fireflies in June - Oak and Ash', 'Satellite Hearts - Nova Bay', 'Morning Tram - Leo Hart', 'Wildflower Radio - The Meadows',
    'Long Way Home - Ruth Calder', 'Summer Static - Kite Theory', 'Northern Rain - Ivy Lane', 'Tidal - Marigold Sound'
$count = Get-Random -Minimum 7 -Maximum 11
$songs = @(Get-RandomPick -From $pool -Count $count)
# Neither the first song nor one of the last two, so moving the last song into its place changes the order.
$target = $songs[(Get-Random -Minimum 1 -Maximum ($count - 2))]
$title = Get-RandomPick -From 'Remove song?', 'Remove from playlist?', 'Remove this song?'
$primary = Get-RandomPick -From 'Remove', 'Yes, remove', 'Delete'
$question = "Remove '$target' from ${playlist}?"
$before = "$count songs"
$after = "$($count - 1) songs"

$songLines = ($songs | ForEach-Object { "        `"$_`"," }) -join "`r`n"
$tokens = [ordered]@{ __PLAYLIST__ = $playlist; __SONGS__ = $songLines; __DIALOG_TITLE__ = $title; __PRIMARY__ = $primary }
foreach ($f in Get-ChildItem -LiteralPath $Workspace -Recurse -File -Include '*.xaml', '*.cs') {
    $text = Get-Content -Raw -LiteralPath $f.FullName
    foreach ($k in $tokens.Keys) { $text = $text.Replace($k, $tokens[$k]) }
    Set-Content -LiteralPath $f.FullName -Value $text -Encoding utf8NoBOM -NoNewline
}

$docs = Join-Path $Workspace 'docs'
New-Item -ItemType Directory -Force -Path $docs | Out-Null
$songRows = for ($i = 0; $i -lt $count; $i++) { "| $($i + 1) | $($songs[$i]) |" }
$acceptance = @"
# Playlist acceptance criteria

Every release of Playlist must pass these checks.

| Item | Value |
|---|---|
| Playlist | $playlist |
| Song to remove | $target |
| Confirmation text | ``$question`` |
| Confirm button | $primary |
| Cancel button | Cancel |
| Count before | ``$before`` |
| Count after | ``$after`` |

The app opens with the heading **$playlist**, these songs in this order, and the count above the list reading ``$before``:

| # | Song |
|---|---|
$($songRows -join "`n")

## 1. Removing a song asks first, and names the song

Select **$target** in the list and press **Remove song**. A confirmation appears with the text ``$question`` and two buttons, **$primary** and **Cancel**.

## 2. Cancel keeps the song

Press **Cancel**. The confirmation closes, **$target** is still in the list, and the count still reads ``$before``.

## 3. Confirming removes only that song

Select **$target** again, press **Remove song**, and press **$primary**. The confirmation closes, **$target** is no longer in the list, every other song is still there in the same order as before, and the count reads ``$after``.
"@
Set-Content -LiteralPath (Join-Path $docs 'acceptance.md') -Value ($acceptance -replace "`r?`n", "`r`n") -Encoding utf8NoBOM

# The app as handed over: its files and their hashes (the agent must not change them), plus a copy the
# checker builds from.
$taskDir = Join-Path (Split-Path $StatePath) 'winui-uitest-confirm-dialog'
$pristine = Join-Path $taskDir 'pristine'
Remove-Item -LiteralPath $taskDir -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $pristine | Out-Null
$appFiles = [ordered]@{}
foreach ($full in [System.IO.Directory]::EnumerateFiles($Workspace, '*', [System.IO.SearchOption]::AllDirectories)) {
    $rel = $full.Substring($Workspace.TrimEnd('\').Length + 1)
    if ($rel -match '^(docs|tests)\\|(^|\\)(bin|obj)\\') { continue }
    $appFiles[$rel] = (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash
    $dest = Join-Path $pristine $rel
    New-Item -ItemType Directory -Force -Path (Split-Path $dest) | Out-Null
    Copy-Item -LiteralPath $full -Destination $dest
}

[ordered]@{
    testPath = 'tests\ui\run-ui-tests.ps1'
    playlist = $playlist; songs = $songs; target = $target; title = $title; primary = $primary
    question = $question; countBefore = $before; countAfter = $after
    appFiles = $appFiles
} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
'Playlist prepared'

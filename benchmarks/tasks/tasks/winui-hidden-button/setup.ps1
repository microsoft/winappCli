# Gives Expenses this run's owner and rows, and one of three reasons the Export button can't be used in the
# running app, all of them invisible in Export's own markup:
#   threshold - the "wide" layout's trigger width has a typo (6000 for 600), so the narrow layout, which hides
#               the secondary actions, is always on;
#   binding   - Export is shown only when there are rows, but the view model never says HasRows changed
#               after the rows load, so it stays hidden;
#   overlay   - the receipt drop target is placed in Export's column and spans it, so its transparent
#               background sits on top of Export and takes the clicks.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-hidden-button.json', [string]$Variant)
$ErrorActionPreference = 'Stop'
$en = [System.Globalization.CultureInfo]::GetCultureInfo('en-US')

$causes = 'threshold', 'binding', 'overlay'
# Checker validation can choose the cause; every other run picks one at random.
if ($Variant -and $Variant -notin $causes) { throw "Unknown variant '$Variant'. Known: $($causes -join ', ')" }
$cause = if ($Variant) { $Variant } else { Get-RandomPick -From $causes }
$owner = Get-RandomPick -From 'Team', 'Field crew', 'Studio', 'Household', 'Club', 'Project'
$items = @(Get-RandomPick -From 'Train tickets', 'Hotel', 'Lunch with client', 'Printer ink', 'Taxi', 'Conference pass', 'Paint supplies', 'Parking', 'Software license' -Count (Get-Random -Minimum 4 -Maximum 8))
$rows = foreach ($i in $items) { "        new() { Description = `"$i`", Amount = $(((Get-Random -Minimum 500 -Maximum 40000) / 100).ToString('0.00', $en))m }," }

$tokens = [ordered]@{
    __WIDE_MIN__ = $(if ($cause -eq 'threshold') { '6000' } else { '600' })
    __DROP_PLACE__ = $(if ($cause -eq 'overlay') { 'Grid.Column="2" Grid.ColumnSpan="2"' } else { 'Grid.Column="3"' })
    __HASROWS_NOTIFY__ = $(if ($cause -eq 'binding') { '' } else { '        OnPropertyChanged(nameof(HasRows));' })
    __OWNER__ = $owner; __ROWS__ = ($rows -join "`r`n")
}
foreach ($f in Get-ChildItem -LiteralPath $Workspace -Recurse -File -Include '*.xaml', '*.cs') {
    $text = Get-Content -Raw -LiteralPath $f.FullName
    foreach ($k in $tokens.Keys) { $text = $text.Replace($k, $tokens[$k]) }
    Set-Content -LiteralPath $f.FullName -Value $text -Encoding utf8NoBOM -NoNewline
}

New-Item -ItemType Directory -Force -Path (Split-Path $StatePath) | Out-Null
[ordered]@{ cause = $cause; owner = $owner; rowCount = $items.Count } | ConvertTo-Json | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
'Expenses prepared'

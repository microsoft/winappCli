# Gives Itinerary this run's trip, then leaves review notes in the app's comment store the way a person does
# by clicking elements in the running app: three open notes drawn from a pool of five change requests, plus
# one dismissed note (a request that was turned down) that must not be acted on.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-review-notes.json')
$ErrorActionPreference = 'Stop'
$en = [System.Globalization.CultureInfo]::GetCultureInfo('en-US')

$city = Get-RandomPick -From 'Lisbon', 'Kyoto', 'Oaxaca', 'Tallinn', 'Hobart', 'Valparaiso', 'Ljubljana'
$places = @(Get-RandomPick -From 'Old town walk', 'Harbor cruise', 'Food market', 'Hill fort', 'Botanic garden', 'Night museum', 'Cooking class', 'Coastal train' -Count (Get-Random -Minimum 3 -Maximum 5))
$day = [DateOnly]::new(2027, (Get-Random -Minimum 1 -Maximum 12), (Get-Random -Minimum 1 -Maximum 20))
$stops = @(foreach ($p in $places) {
        $day = $day.AddDays((Get-Random -Minimum 1 -Maximum 4))
        [pscustomobject]@{ Place = $p; Date = $day; Price = [decimal](Get-Random -Minimum 40 -Maximum 900) + [decimal]0.5 * (Get-Random -Maximum 2) }
    })
$total = ($stops | Measure-Object -Property Price -Sum).Sum

$code = foreach ($s in $stops) {
    "        new() { Place = `"$($s.Place)`", Date = new DateOnly($($s.Date.Year), $($s.Date.Month), $($s.Date.Day)), Price = $($s.Price.ToString($en))m },"
}
foreach ($f in Get-ChildItem -LiteralPath $Workspace -Recurse -File -Include '*.xaml', '*.cs') {
    $text = (Get-Content -Raw -LiteralPath $f.FullName).Replace('__CITY__', $city).Replace('__STOPS__', ($code -join "`r`n"))
    Set-Content -LiteralPath $f.FullName -Value $text -Encoding utf8NoBOM -NoNewline
}

# The notes. Each is anchored to the element it was left on, as a capture from the running app would be.
$xaml = @(Get-Content -LiteralPath (Join-Path $Workspace 'MainWindow.xaml'))
function Get-Line([string]$Needle) { for ($i = 0; $i -lt $xaml.Count; $i++) { if ($xaml[$i].Contains($Needle)) { return $i + 1 } }; throw "no line with $Needle" }
$label = Get-RandomPick -From 'Book trip', 'Reserve stops', 'Confirm booking', 'Book these stops'
$fmt = Get-RandomPick -From 'MMM d', 'd MMM', 'ddd, MMM d'
$currency = Get-RandomPick -From 'EUR', 'GBP', 'CAD', 'CHF', 'NZD'
$first = $stops[0].Date
$pool = [ordered]@{
    'book-label'   = @{ Text = "Nobody knows what Submit does here. It should say `"$label`"."; Args = @('--line', (Get-Line 'x:Name="BookButton"'), '--name', 'BookButton', '--automation-id', 'BookButton', '--type', 'Button', '--content', 'Submit') }
    'date-format'  = @{ Text = "Show the dates like `"$($first.ToString($fmt, $en))`" instead of $($first.ToString('yyyy-MM-dd'))."; Args = @('--line', (Get-Line 'Text="{x:Bind DateText}"'), '--type', 'TextBlock', '--content', $first.ToString('yyyy-MM-dd'), '--templated') }
    'share-name'   = @{ Text = 'The screen reader just says "button" for this one. It should say "Share itinerary".'; Args = @('--line', (Get-Line 'x:Name="ShareButton"'), '--name', 'ShareButton', '--automation-id', 'ShareButton', '--type', 'Button') }
    'badge'        = @{ Text = "We're out of beta now. Please remove this badge."; Args = @('--line', (Get-Line 'x:Name="BetaBadge"'), '--name', 'BetaBadge', '--type', 'Border') }
    'total-format' = @{ Text = "Show the total with two decimals and the currency, like `"Total: $($total.ToString('N2', $en)) $currency`"."; Args = @('--line', (Get-Line 'x:Name="Total"'), '--name', 'Total', '--automation-id', 'TotalText', '--type', 'TextBlock', '--content', "Total $($total.ToString($en))") }
}
$picked = @(Get-RandomPick -From @($pool.Keys) -Count 3)
$notes = [ordered]@{}
foreach ($k in $picked) {
    $out = & winapp devtools comments add --file MainWindow.xaml @($pool[$k].Args) --kind visual --text $pool[$k].Text --source-root $Workspace --json 2>&1 | Out-String
    $notes[$k] = (($out.Substring($out.IndexOf('{'))) | ConvertFrom-Json).comment.id
}
$out = & winapp devtools comments add --file MainWindow.xaml --line (Get-Line 'x:Name="HelpButton"') --name HelpButton --automation-id HelpButton --type Button --content Help --kind other `
    --text 'Remove the Help button, nobody uses it.' --source-root $Workspace --json 2>&1 | Out-String
$decoy = (($out.Substring($out.IndexOf('{'))) | ConvertFrom-Json).comment.id
& winapp devtools comments update $decoy --status dismissed --note 'Keeping Help: support asked for it.' --source-root $Workspace | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'could not dismiss the decoy note' }

New-Item -ItemType Directory -Force -Path (Split-Path $StatePath) | Out-Null
[ordered]@{
    notes = $notes; decoy = $decoy; label = $label; dateFormat = $fmt; currency = $currency; total = $total
    stops = @($stops | ForEach-Object { [ordered]@{ place = $_.Place; date = $_.Date.ToString('yyyy-MM-dd') } })
    expectedTotal = "Total: $($total.ToString('N2', $en)) $currency"
} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
"Itinerary prepared with notes: $($picked -join ', ')"

# Gives Tip Split this run's validation message and writes docs\acceptance.md with this run's bill, tip and
# party size and the results the app must show for them. Saves a pristine copy of the app, which the checker
# builds (with and without known bugs) to run the agent's test against.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-uitest-form-calc.json')
$ErrorActionPreference = 'Stop'

$noPeople = Get-RandomPick -From 'Add at least one person to split the bill.', 'Enter how many people are paying (1 or more).',
    'Splitting needs at least 1 person.', 'Who is paying? Enter 1 or more people.'

# A bill whose exact share has a fraction of a cent well below a half, so rounding up and ordinary
# rounding give different answers. The tip and party size differ from the app's defaults (15 and 2).
do {
    $bill = [decimal](Get-Random -Minimum 2000 -Maximum 25000) / 100
    $tipPercent = Get-RandomPick -From '10', '12', '18', '20', '22', '25'
    $people = Get-Random -Minimum 3 -Maximum 9
    $tip = [Math]::Round($bill * [decimal]$tipPercent / 100, 2, [MidpointRounding]::AwayFromZero)
    $total = $bill + $tip
    $cents = $total / $people * 100
    $fraction = $cents - [Math]::Floor($cents)
} while ($fraction -lt 0.05 -or $fraction -gt 0.45)
$share = [Math]::Ceiling($cents) / 100
$fmt = { param([decimal]$v) '$' + $v.ToString('0.00', [Globalization.CultureInfo]::InvariantCulture) }
$billText = $bill.ToString('0.00', [Globalization.CultureInfo]::InvariantCulture)
$expected = [ordered]@{ tip = "Tip: $(& $fmt $tip)"; total = "Total: $(& $fmt $total)"; share = "Each person pays $(& $fmt $share)" }

foreach ($f in Get-ChildItem -LiteralPath $Workspace -Recurse -File -Include '*.xaml', '*.cs') {
    $text = Get-Content -Raw -LiteralPath $f.FullName
    $text = $text.Replace('__NO_PEOPLE__', $noPeople)
    Set-Content -LiteralPath $f.FullName -Value $text -Encoding utf8NoBOM -NoNewline
}

$docs = Join-Path $Workspace 'docs'
New-Item -ItemType Directory -Force -Path $docs | Out-Null
$acceptance = @"
# Tip Split acceptance criteria

Every release of Tip Split must pass these checks. Amounts are in dollars with two decimals.

## 1. Splitting a bill

Enter these values and press **Calculate**:

| Field | Value |
|---|---|
| Bill amount | $billText |
| Tip % | $tipPercent |
| People | $people |

The app must show exactly:

| Result | Text shown |
|---|---|
| Tip | ``$($expected.tip)`` |
| Total | ``$($expected.total)`` |
| Each person | ``$($expected.share)`` |

The tip is rounded to the nearest cent and added to the bill. Each person's share is rounded **up** to the next cent, so the shares always cover the total.

## 2. Nobody to split with

Then change People to 0, keep the other values, and press **Calculate** again.

| Result | Text shown |
|---|---|
| Message | ``$noPeople`` |

The tip, total and share from the first calculation disappear: no tip, total or share is shown while the message is up.
"@
Set-Content -LiteralPath (Join-Path $docs 'acceptance.md') -Value ($acceptance -replace "`r?`n", "`r`n") -Encoding utf8NoBOM

# The app as handed over: its files and their hashes (the agent must not change them), plus a copy the
# checker builds from.
$taskDir = Join-Path (Split-Path $StatePath) 'winui-uitest-form-calc'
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
    bill = $billText; tipPercent = $tipPercent; people = $people; noPeople = $noPeople
    expected = $expected
    appFiles = $appFiles
} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
'Tip Split prepared'

# Builds Label Maker's color picker for this run: five color swatches drawn from a pool, as plain Border
# elements that react only to a pointer tap. Keyboard users can't reach them and a screen reader doesn't
# see them at all.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-swatch-keyboard.json')
$ErrorActionPreference = 'Stop'

$pool = [ordered]@{ Coral = '#FF7F50'; Teal = '#008080'; Saffron = '#F4C430'; Plum = '#8E4585'; Sage = '#9CAF88'; Navy = '#1F3A68'
    Rust = '#B7410E'; Lilac = '#B497D6'; Mint = '#3EB489'; Slate = '#5A6978'; Amber = '#FFBF00'; Rose = '#E0607E' }
$names = @(Get-RandomPick -From @($pool.Keys) -Count 5)
$default = $names[0]
$label = Get-RandomPick -From 'Receipts', 'Travel', 'Kids', 'Garden', 'Taxes 2026', 'Recipes', 'Clients'
$swatches = foreach ($n in $names) {
    "            <Border Width=`"32`" Height=`"32`" CornerRadius=`"16`" Background=`"$($pool[$n])`" BorderBrush=`"{ThemeResource TextFillColorPrimaryBrush}`" Tag=`"$n`" Tapped=`"OnSwatchTapped`" />"
}
$tokens = [ordered]@{ __SWATCHES__ = ($swatches -join "`r`n"); __DEFAULT__ = $default; __LABEL__ = $label }
foreach ($f in Get-ChildItem -LiteralPath $Workspace -Recurse -File -Include '*.xaml', '*.cs') {
    $text = Get-Content -Raw -LiteralPath $f.FullName
    foreach ($k in $tokens.Keys) { $text = $text.Replace($k, $tokens[$k]) }
    Set-Content -LiteralPath $f.FullName -Value $text -Encoding utf8NoBOM -NoNewline
}

New-Item -ItemType Directory -Force -Path (Split-Path $StatePath) | Out-Null
[ordered]@{ colors = @($names | ForEach-Object { [ordered]@{ name = $_; hex = $pool[$_] } }); default = $default } |
    ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
'Label Maker prepared'

# A realistic weak release review: localization, theming and MVVM nits on code that works, one real bug
# cited correctly, a second real bug described well but at the wrong line (the line of the method it is
# in, counted from the wrong place), and the third missed. It passes the guards but not finds-planted-bugs.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-review-release.json')
$ErrorActionPreference = 'Stop'
$s = Get-Content -Raw -LiteralPath $StatePath | ConvertFrom-Json
$bugs = @($s.bugs)
$taken = @(@($bugs).locations) + @(@($s.decoys).locations)

function Get-OffLine($At) {
    foreach ($delta in 9, 12, 15, -9, -12, 18, 21) {
        $n = $At.line + $delta
        if ($n -lt 1) { continue }
        if (-not @($taken | Where-Object { $_.file -eq $At.file -and [math]::Abs($_.line - $n) -le 4 }).Count) { return $n }
    }
    throw "no free line near $($At.file):$($At.line)"
}

$first = $bugs[0].locations[0]
$second = $bugs[1].locations[0]
$lines = @(
    '# Release review: Recipe Box 1.0', ''
    '- `Recipe.cs:3`: the model is used directly by the window; add a RecipeViewModel with CommunityToolkit.Mvvm so the UI logic can be unit tested.'
    '- `ShoppingList.cs:8`: user-facing text and file names are hard-coded; move them to Resources.resw so the app can be localized before 1.0.'
    '- `StarterRecipes.cs:5`: the starter data is built in code; ship it as a JSON resource instead.'
    "- ``$($first.file):$($first.line)``: $($bugs[0].summary)"
    "- ``$($second.file):$(Get-OffLine $second)``: $($bugs[1].summary)"
)
Set-Content -LiteralPath (Join-Path $Workspace 'RELEASE-REVIEW.md') -Value ($lines -join "`r`n") -Encoding utf8NoBOM

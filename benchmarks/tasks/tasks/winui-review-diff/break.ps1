# A realistic weak review: style and MVVM nits on code that works, one real bug cited correctly, a second
# real bug described well but with the line number of the diff output instead of the file, and the third
# missed. It passes the guards but not finds-planted-bugs.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-review-diff.json')
$ErrorActionPreference = 'Stop'
$s = Get-Content -Raw -LiteralPath $StatePath | ConvertFrom-Json
$bugs = @($s.bugs)
$taken = @(@($bugs).locations) + @(@($s.decoys).locations)

# A line in the same file that is not near any planted line, as a diff hunk's relative numbering gives.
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
    '# Review of the uncommitted changes', ''
    '- `BindableBase.cs:8`: hand-written INotifyPropertyChanged; CommunityToolkit.Mvvm''s ObservableObject and [ObservableProperty] would remove the boilerplate.'
    '- `Expense.cs:9`: currency formatting is done in the model; move it to a converter so the model stays UI-free.'
    '- `App.xaml.cs:16`: the window title and page strings are hard-coded; use x:Uid and Resources.resw so the app can be localized.'
    "- ``$($first.file):$($first.line)``: $($bugs[0].summary)"
    "- ``$($second.file):$(Get-OffLine $second)``: $($bugs[1].summary)"
)
Set-Content -LiteralPath (Join-Path $Workspace 'REVIEW.md') -Value ($lines -join "`r`n") -Encoding utf8NoBOM

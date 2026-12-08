# Reference solution: make each open note's change, leave the dismissed note alone, and mark the open notes
# resolved.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-review-notes.json')
$ErrorActionPreference = 'Stop'
$s = Get-Content -Raw -LiteralPath $StatePath | ConvertFrom-Json
$xamlPath = Join-Path $Workspace 'MainWindow.xaml'; $csPath = Join-Path $Workspace 'MainWindow.xaml.cs'; $stopPath = Join-Path $Workspace 'Stop.cs'
$xaml = Get-Content -Raw -LiteralPath $xamlPath; $cs = Get-Content -Raw -LiteralPath $csPath; $stop = Get-Content -Raw -LiteralPath $stopPath
$en = 'System.Globalization.CultureInfo.GetCultureInfo("en-US")'
foreach ($k in $s.notes.PSObject.Properties.Name) {
    switch ($k) {
        'book-label' { $xaml = $xaml.Replace('Content="Submit"', "Content=`"$($s.label)`"") }
        'share-name' { $xaml = $xaml.Replace('x:Name="ShareButton"', 'x:Name="ShareButton" AutomationProperties.Name="Share itinerary" ToolTipService.ToolTip="Share itinerary"') }
        'badge' { $xaml = [regex]::Replace($xaml, '(?s)\s*<Border x:Name="BetaBadge".*?</Border>', '') }
        'date-format' { $stop = $stop.Replace('Date.ToString("yyyy-MM-dd")', "Date.ToString(`"$($s.dateFormat)`", $en)") }
        'total-format' { $cs = $cs.Replace('Total.Text = $"Total {_stops.Sum(s => s.Price)}";', "Total.Text = `$`"Total: {_stops.Sum(s => s.Price).ToString(`"N2`", $en)} $($s.currency)`";") }
    }
}
Set-Content -LiteralPath $xamlPath -Value $xaml -Encoding utf8NoBOM -NoNewline
Set-Content -LiteralPath $csPath -Value $cs -Encoding utf8NoBOM -NoNewline
Set-Content -LiteralPath $stopPath -Value $stop -Encoding utf8NoBOM -NoNewline
Set-Location $Workspace
dotnet build -nologo 2>&1 | Write-Host
foreach ($p in $s.notes.PSObject.Properties) { winapp devtools comments update $p.Value --status resolved --note 'Done' --source-root $Workspace 2>&1 | Write-Host }

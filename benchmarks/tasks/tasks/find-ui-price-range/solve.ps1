# Reference solution: the Windows Community Toolkit's RangeSelector, one slider with a lower and an upper thumb,
# bound two-way to the view model and limited by its price ceiling and step.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
dotnet add package CommunityToolkit.WinUI.Controls.RangeSelector --version 8.2.251219 2>&1 | Write-Host
$xaml = Join-Path $Workspace 'MainWindow.xaml'
$text = Get-Content -Raw $xaml
$text = $text.Replace('xmlns:local="using:ShopFilters"', "xmlns:local=`"using:ShopFilters`"`r`n    xmlns:toolkit=`"using:CommunityToolkit.WinUI.Controls`"")
$text = [regex]::Replace($text, '(?s)<StackPanel Orientation="Horizontal" Spacing="8">\s*<NumberBox.*?</StackPanel>',
    '<toolkit:RangeSelector x:Name="PriceRange" Minimum="0" Maximum="{x:Bind local:FilterViewModel.PriceCeiling}" StepFrequency="{x:Bind local:FilterViewModel.PriceStep}" RangeStart="{x:Bind ViewModel.MinPrice, Mode=TwoWay}" RangeEnd="{x:Bind ViewModel.MaxPrice, Mode=TwoWay}" />')
Set-Content $xaml $text -NoNewline -Encoding utf8NoBOM
dotnet build -nologo 2>&1 | Write-Host

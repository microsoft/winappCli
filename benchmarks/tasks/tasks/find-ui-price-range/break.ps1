# Realistic wrong solution: the wrong control. It replaces the number boxes with two ordinary sliders, one for
# the lowest and one for the highest price, wired to the view model with the right limits. It builds and
# filters, but it is two sliders, not one slider with two handles.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
$xaml = Join-Path $Workspace 'MainWindow.xaml'
$text = Get-Content -Raw $xaml
$text = [regex]::Replace($text, '(?s)<StackPanel Orientation="Horizontal" Spacing="8">\s*<NumberBox.*?</StackPanel>',
    ('<Slider x:Name="MinPriceSlider" Header="From" Minimum="0" Maximum="{x:Bind local:FilterViewModel.PriceCeiling}" StepFrequency="{x:Bind local:FilterViewModel.PriceStep}" Value="{x:Bind ViewModel.MinPrice, Mode=TwoWay}" />' + "`r`n" +
     '            <Slider x:Name="MaxPriceSlider" Header="To" Minimum="0" Maximum="{x:Bind local:FilterViewModel.PriceCeiling}" StepFrequency="{x:Bind local:FilterViewModel.PriceStep}" Value="{x:Bind ViewModel.MaxPrice, Mode=TwoWay}" />'))
Set-Content $xaml $text -NoNewline -Encoding utf8NoBOM
dotnet build -nologo 2>&1 | Write-Host

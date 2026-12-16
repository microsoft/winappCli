# Reference solution: replace the tap-only Border swatches with a RadioButtons group. Each swatch is a real
# radio button: Tab reaches the group, arrow keys move between colors, a screen reader reads each color's
# name and which one is selected.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-swatch-keyboard.json')
$ErrorActionPreference = 'Stop'
$s = Get-Content -Raw -LiteralPath $StatePath | ConvertFrom-Json
$items = foreach ($c in $s.colors) {
    "            <RadioButton Tag=`"$($c.name)`" AutomationProperties.Name=`"$($c.name)`" ToolTipService.ToolTip=`"$($c.name)`">`r`n                <Ellipse Width=`"24`" Height=`"24`" Fill=`"$($c.hex)`" />`r`n            </RadioButton>"
}
$group = "<RadioButtons x:Name=`"Swatches`" AutomationProperties.Name=`"Label color`" MaxColumns=`"5`" SelectionChanged=`"OnSwatchChanged`">`r`n$($items -join "`r`n")`r`n        </RadioButtons>"
$xamlPath = Join-Path $Workspace 'MainWindow.xaml'
$xaml = Get-Content -Raw -LiteralPath $xamlPath
$new = [regex]::Replace($xaml, '(?s)<StackPanel x:Name="Swatches".*?</StackPanel>', { param($m) $group })
if ($new -eq $xaml) { throw 'solve.ps1 did not find the swatch panel' }
Set-Content -LiteralPath $xamlPath -Value $new -Encoding utf8NoBOM -NoNewline
@"
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LabelMaker;

public sealed partial class MainWindow : Window
{
    private string _color = "$($s.default)";

    public MainWindow()
    {
        InitializeComponent();
        Swatches.SelectedIndex = 0;
    }

    private void OnSwatchChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Swatches.SelectedItem is RadioButton swatch && swatch.Tag is string name)
        {
            _color = name;
            Preview.Text = `$"Label color: {name}";
        }
    }

    private void OnSave(object sender, RoutedEventArgs e) => Status.Text = `$"Saved with {_color}";
}
"@ | Set-Content -LiteralPath (Join-Path $Workspace 'MainWindow.xaml.cs') -Encoding utf8NoBOM
Set-Location $Workspace
dotnet build -nologo 2>&1 | Write-Host

# A realistic, incomplete fix: turn each swatch into a named Button. Keyboard and screen reader users can
# now reach and press every color, but nothing tells them which color is currently picked: a button has
# no selected state, and the only cue is the border drawn around it.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-swatch-keyboard.json')
$ErrorActionPreference = 'Stop'
$s = Get-Content -Raw -LiteralPath $StatePath | ConvertFrom-Json
$items = foreach ($c in $s.colors) {
    "            <Button Tag=`"$($c.name)`" AutomationProperties.Name=`"$($c.name)`" Width=`"36`" Height=`"36`" Padding=`"0`" CornerRadius=`"18`" Background=`"$($c.hex)`" BorderBrush=`"{ThemeResource TextFillColorPrimaryBrush}`" Click=`"OnSwatchClick`" />"
}
$panel = "<StackPanel x:Name=`"Swatches`" Orientation=`"Horizontal`" Spacing=`"8`">`r`n$($items -join "`r`n")`r`n        </StackPanel>"
$xamlPath = Join-Path $Workspace 'MainWindow.xaml'
$xaml = Get-Content -Raw -LiteralPath $xamlPath
$new = [regex]::Replace($xaml, '(?s)<StackPanel x:Name="Swatches".*?</StackPanel>', { param($m) $panel })
if ($new -eq $xaml) { throw 'break.ps1 did not find the swatch panel' }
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
        Highlight(_color);
    }

    private void OnSwatchClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button swatch && swatch.Tag is string name)
        {
            _color = name;
            Highlight(name);
            Preview.Text = `$"Label color: {name}";
        }
    }

    private void Highlight(string name)
    {
        foreach (var swatch in Swatches.Children.OfType<Button>())
        {
            swatch.BorderThickness = new Thickness(Equals(swatch.Tag, name) ? 3 : 0);
        }
    }

    private void OnSave(object sender, RoutedEventArgs e) => Status.Text = `$"Saved with {_color}";
}
"@ | Set-Content -LiteralPath (Join-Path $Workspace 'MainWindow.xaml.cs') -Encoding utf8NoBOM
Set-Location $Workspace
dotnet build -nologo 2>&1 | Write-Host

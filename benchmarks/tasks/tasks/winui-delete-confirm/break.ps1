# A realistic, incomplete fix: a generic "Are you sure?" confirmation. It asks first and Cancel works, but
# it never says which list or how many items are about to go.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-delete-confirm.json')
$ErrorActionPreference = 'Stop'
$file = Join-Path $Workspace 'MainWindow.xaml.cs'
$text = Get-Content -Raw -LiteralPath $file
$new = [regex]::Replace($text, '(?s)    private void OnDeleteList\(object sender, RoutedEventArgs e\)\r?\n    \{.*?\r?\n    \}', {
        param($m)
        @'
    private async void OnDeleteList(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.UI.Xaml.Controls.ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Are you sure?",
            Content = "This can't be undone.",
            PrimaryButtonText = "Yes",
            CloseButtonText = "No",
        };
        if (await dialog.ShowAsync() != Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary) return;
        _items.Clear();
        Status.Text = $"{ListName} deleted";
    }
'@.TrimEnd()
    })
if ($new -eq $text) { throw 'break.ps1 did not find OnDeleteList' }
Set-Content -LiteralPath $file -Value $new -Encoding utf8NoBOM -NoNewline
Set-Location $Workspace
dotnet build -nologo 2>&1 | Write-Host

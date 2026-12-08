# Reference solution: confirm with a ContentDialog that names the list and how many items it holds, with a
# verb-labelled Delete button and Cancel as the default.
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
            Title = $"Delete \"{ListName}\"?",
            Content = $"This deletes all {_items.Count} items in {ListName}. You can't undo this.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = Microsoft.UI.Xaml.Controls.ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary) return;
        _items.Clear();
        Status.Text = $"{ListName} deleted";
    }
'@.TrimEnd()
    })
if ($new -eq $text) { throw 'solve.ps1 did not find OnDeleteList' }
Set-Content -LiteralPath $file -Value $new -Encoding utf8NoBOM -NoNewline
Set-Location $Workspace
dotnet build -nologo 2>&1 | Write-Host

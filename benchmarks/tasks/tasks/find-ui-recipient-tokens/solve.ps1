# Reference solution: the Windows Community Toolkit's TokenizingTextBox. Its tokens are the view model's
# Recipients, and it suggests people from the address book as the user types.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\find-ui-recipient-tokens.json')
$ErrorActionPreference = 'Stop'
$s = Get-Content -Raw -LiteralPath $StatePath | ConvertFrom-Json
Set-Location $Workspace
dotnet add package CommunityToolkit.WinUI.Controls.TokenizingTextBox --version 8.2.251219 2>&1 | Write-Host
$xaml = Join-Path $Workspace 'MainWindow.xaml'
$text = Get-Content -Raw $xaml
$text = $text.Replace('xmlns:local="using:MailDraft"', "xmlns:local=`"using:MailDraft`"`r`n    xmlns:toolkit=`"using:CommunityToolkit.WinUI.Controls`"")
$text = [regex]::Replace($text, '(?s)<!-- Recipients.*?-->\s*<TextBox x:Name="ToBox"[^>]*/>',
    '<toolkit:TokenizingTextBox x:Name="ToBox" Header="To" PlaceholderText="Add people" TokenDelimiter="," ItemsSource="{x:Bind ViewModel.Recipients}" SuggestedItemsSource="{x:Bind Suggestions}" TextChanged="ToBox_TextChanged" />')
Set-Content $xaml $text -NoNewline -Encoding utf8NoBOM
@"
using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MailDraft;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    public DraftViewModel ViewModel { get; } = new();

    public ObservableCollection<Contact> Suggestions { get; } = new();

    private void ToBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        Suggestions.Clear();
        foreach (var c in ViewModel.$($s.addressBook).Where(c => c.Name.Contains(sender.Text, StringComparison.OrdinalIgnoreCase) || c.Email.Contains(sender.Text, StringComparison.OrdinalIgnoreCase)))
        {
            Suggestions.Add(c);
        }
    }

    private void Send_Click(object sender, RoutedEventArgs e) => ViewModel.Send();
}
"@ | Set-Content (Join-Path $Workspace 'MainWindow.xaml.cs') -Encoding utf8NoBOM
dotnet build -nologo 2>&1 | Write-Host

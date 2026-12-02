# Realistic wrong solution: the wrong control. It turns the To field into an AutoSuggestBox that suggests people
# from the address book and adds the picked person to Recipients. It builds and suggests, but the field holds
# one name at a time: no chips, nothing to remove.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\find-ui-recipient-tokens.json')
$ErrorActionPreference = 'Stop'
$s = Get-Content -Raw -LiteralPath $StatePath | ConvertFrom-Json
Set-Location $Workspace
$xaml = Join-Path $Workspace 'MainWindow.xaml'
$text = Get-Content -Raw $xaml
$text = [regex]::Replace($text, '(?s)<!-- Recipients.*?-->\s*<TextBox x:Name="ToBox"[^>]*/>',
    '<AutoSuggestBox x:Name="ToBox" Header="To" PlaceholderText="Add people" ItemsSource="{x:Bind Suggestions}" TextChanged="ToBox_TextChanged" SuggestionChosen="ToBox_SuggestionChosen" />')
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
        foreach (var c in ViewModel.$($s.addressBook).Where(c => c.Name.Contains(sender.Text, StringComparison.OrdinalIgnoreCase)))
        {
            Suggestions.Add(c);
        }
    }

    private void ToBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args) => ViewModel.Recipients.Add(args.SelectedItem);

    private void Send_Click(object sender, RoutedEventArgs e) => ViewModel.Send();
}
"@ | Set-Content (Join-Path $Workspace 'MainWindow.xaml.cs') -Encoding utf8NoBOM
dotnet build -nologo 2>&1 | Write-Host

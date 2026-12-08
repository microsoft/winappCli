using Microsoft.UI.Xaml;

namespace MailDraft;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    public DraftViewModel ViewModel { get; } = new();

    private void ToBox_LostFocus(object sender, RoutedEventArgs e)
    {
        ViewModel.Recipients.Clear();
        foreach (var part in ToBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            ViewModel.Recipients.Add(part);
        }
    }

    private void Send_Click(object sender, RoutedEventArgs e) => ViewModel.Send();
}

using Microsoft.UI.Xaml;

namespace LedgerBook;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        RootFrame.Navigate(typeof(LedgerPage));
    }
}

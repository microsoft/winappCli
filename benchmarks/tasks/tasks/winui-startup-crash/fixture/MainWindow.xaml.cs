using Microsoft.UI.Xaml;

namespace FieldNotes;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        RootFrame.Navigate(typeof(MainPage));
    }
}

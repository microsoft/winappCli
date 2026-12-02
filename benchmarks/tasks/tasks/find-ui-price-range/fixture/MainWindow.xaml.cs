using Microsoft.UI.Xaml;

namespace ShopFilters;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    public FilterViewModel ViewModel { get; } = new();
}

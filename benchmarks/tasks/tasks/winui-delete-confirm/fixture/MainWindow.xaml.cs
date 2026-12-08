using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;

namespace Checklist;

public sealed partial class MainWindow : Window
{
    private const string ListName = "__LIST__";
    private readonly ObservableCollection<string> _items = new()
    {
__ITEMS__
    };

    public MainWindow()
    {
        InitializeComponent();
        Items.ItemsSource = _items;
    }

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(NewItem.Text)) return;
        _items.Add(NewItem.Text.Trim());
        NewItem.Text = "";
    }

    private void OnDeleteList(object sender, RoutedEventArgs e)
    {
        _items.Clear();
        Status.Text = $"{ListName} deleted";
    }
}

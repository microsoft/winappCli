using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace PartsCatalog;

public sealed partial class MainWindow : Window
{
    private readonly List<string> _parts = PartStore.Load();

    public MainWindow()
    {
        InitializeComponent();
        ApplySearch(string.Empty);
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => ApplySearch(SearchBox.Text);

    private void ApplySearch(string query)
    {
        var matches = PartSearch.Find(_parts, query);
        PartList.ItemsSource = matches;
        ResultCountText.Text = matches.Count == 1 ? "1 result" : $"{matches.Count} results";
    }
}

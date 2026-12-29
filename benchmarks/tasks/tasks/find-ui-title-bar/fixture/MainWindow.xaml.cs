using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace RecipeBox;

public sealed partial class MainWindow : Window
{
    private static readonly string[] AllRecipes =
    {
        "Lemon risotto", "Chickpea curry", "Shakshuka", "Banana bread", "Miso ramen", "Greek salad",
        "Mushroom stroganoff", "Fish tacos", "Pumpkin soup", "Pad thai", "Apple crumble", "Caprese sandwich",
    };

    public MainWindow()
    {
        InitializeComponent();
        Filter("");
    }

    public ObservableCollection<string> Visible { get; } = new();

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => Filter(sender.Text);

    private void Filter(string text)
    {
        Visible.Clear();
        foreach (var r in AllRecipes.Where(r => r.Contains(text, StringComparison.OrdinalIgnoreCase)))
        {
            Visible.Add(r);
        }
    }
}

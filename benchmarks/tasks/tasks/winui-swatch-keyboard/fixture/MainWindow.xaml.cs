using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace LabelMaker;

public sealed partial class MainWindow : Window
{
    private string _color = "__DEFAULT__";

    public MainWindow()
    {
        InitializeComponent();
        Highlight(_color);
    }

    private void OnSwatchTapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is Border swatch && swatch.Tag is string name)
        {
            _color = name;
            Highlight(name);
            Preview.Text = $"Label color: {name}";
        }
    }

    private void Highlight(string name)
    {
        foreach (var swatch in Swatches.Children.OfType<Border>())
        {
            swatch.BorderThickness = new Thickness(Equals(swatch.Tag, name) ? 3 : 0);
        }
    }

    private void OnSave(object sender, RoutedEventArgs e) => Status.Text = $"Saved with {_color}";
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LinkShelf;

public sealed partial class MainWindow : Window
{
    private static readonly string[] SavedLinks =
    [
        "__LINK1__",
        "__LINK2__",
        "__LINK3__",
    ];

    public MainWindow()
    {
        InitializeComponent();
        Links.ItemsSource = SavedLinks;
        Links.SelectedIndex = __SELECTED__;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        LinkBox.Text = Links.SelectedItem as string ?? "";
    }

    private void OnCopyLink(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(LinkBox.Text)) return;
        __HELPER__.CopyText(LinkBox.Text);
        Status.Text = "Link copied";
    }
}

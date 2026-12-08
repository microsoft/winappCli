using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FieldNotes;

public sealed partial class MainPage : Page
{
    private int _count = 2;

    public MainPage()
    {
        InitializeComponent();
    }

    private void OnNewNote(object sender, RoutedEventArgs e)
    {
        _count++;
        Status.Text = $"{_count} notes";
    }
}

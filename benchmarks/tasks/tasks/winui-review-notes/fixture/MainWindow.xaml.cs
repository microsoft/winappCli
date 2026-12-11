using Microsoft.UI.Xaml;

namespace Itinerary;

public sealed partial class MainWindow : Window
{
    private readonly List<Stop> _stops =
    [
__STOPS__
    ];

    public MainWindow()
    {
        InitializeComponent();
        Stops.ItemsSource = _stops;
        Total.Text = $"Total {_stops.Sum(s => s.Price)}";
    }

    private void OnBook(object sender, RoutedEventArgs e) => Status.Text = "Booked";

    private void OnShare(object sender, RoutedEventArgs e) => Status.Text = "Share link copied";

    private void OnHelp(object sender, RoutedEventArgs e) => Status.Text = "Help opened";
}

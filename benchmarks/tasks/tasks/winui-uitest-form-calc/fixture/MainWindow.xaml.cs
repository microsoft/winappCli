using System.Globalization;
using Microsoft.UI.Xaml;

namespace TipSplit;

public sealed partial class MainWindow : Window
{
    private static readonly CultureInfo Money = CultureInfo.InvariantCulture;

    public MainWindow()
    {
        InitializeComponent();
    }

    public string Bill { get; set; } = string.Empty;

    public string TipPercent { get; set; } = "15";

    public string People { get; set; } = "2";

    private void OnCalculate(object sender, RoutedEventArgs e)
    {
        if (!decimal.TryParse(Bill, NumberStyles.Number, Money, out var bill) || bill <= 0)
        {
            ShowError("Enter the bill amount.");
            return;
        }
        if (!decimal.TryParse(TipPercent, NumberStyles.Number, Money, out var tipPercent) || tipPercent < 0)
        {
            ShowError("Enter a tip percentage, or 0 for no tip.");
            return;
        }
        if (!int.TryParse(People, NumberStyles.Integer, Money, out var people) || people < 1)
        {
            ShowError("__NO_PEOPLE__");
            return;
        }

        var share = BillSplitter.Split(bill, tipPercent, people);
        ValidationText.Visibility = Visibility.Collapsed;
        TipText.Text = $"Tip: {Format(share.Tip)}";
        TotalText.Text = $"Total: {Format(share.Total)}";
        ShareText.Text = $"Each person pays {Format(share.PerPerson)}";
    }

    private void ShowError(string message)
    {
        ValidationText.Text = message;
        ValidationText.Visibility = Visibility.Visible;
        TipText.Text = string.Empty;
        TotalText.Text = string.Empty;
        ShareText.Text = string.Empty;
    }

    private static string Format(decimal amount) => "$" + amount.ToString("0.00", Money);
}

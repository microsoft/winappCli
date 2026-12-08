using System.Text.Json;
using Microsoft.UI.Xaml;

namespace Customers;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        // The record comes from the CRM export; its format is owned by the server team.
        var path = Path.Combine(AppContext.BaseDirectory, "data", "customer.json");
        await using var stream = File.OpenRead(path);
        var customer = await JsonSerializer.DeserializeAsync<Customer>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Details.DataContext = customer;
        Status.Text = "Loaded";
    }
}

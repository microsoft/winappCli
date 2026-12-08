using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ShopFilters;

public sealed record Product(string Name, double Price);

// Filters for the product list. The list updates whenever a filter changes.
public sealed class FilterViewModel : INotifyPropertyChanged
{
    // The most expensive item in the catalog, and the price step the store uses.
    public const double PriceCeiling = 500;
    public const double PriceStep = 5;

    private static readonly Product[] Catalog =
    {
        new("Trail backpack", 89), new("Rain shell", 149), new("Camp stove", 64), new("Headlamp", 29),
        new("Two-person tent", 329), new("Sleeping pad", 119), new("Trekking poles", 74), new("Water filter", 45),
        new("Down jacket", 279), new("Hiking boots", 189), new("Camp chair", 39), new("Cookware set", 59),
    };

    private string _query = "";
    private double _minPrice;
    private double _maxPrice = PriceCeiling;

    public FilterViewModel() => Refresh();

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<Product> Results { get; } = new();

    public string Query
    {
        get => _query;
        set => Set(ref _query, value ?? "");
    }

    public double MinPrice
    {
        get => _minPrice;
        set => Set(ref _minPrice, value);
    }

    public double MaxPrice
    {
        get => _maxPrice;
        set => Set(ref _maxPrice, value);
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        Refresh();
    }

    private void Refresh()
    {
        Results.Clear();
        foreach (var p in Catalog.Where(p => p.Price >= MinPrice && p.Price <= MaxPrice && p.Name.Contains(Query, StringComparison.OrdinalIgnoreCase)))
        {
            Results.Add(p);
        }
    }
}

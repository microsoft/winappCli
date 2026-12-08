namespace Itinerary;

/// <summary>One stop on the trip.</summary>
public sealed class Stop
{
    public required string Place { get; init; }
    public required DateOnly Date { get; init; }
    public required decimal Price { get; init; }

    public string DateText => Date.ToString("yyyy-MM-dd");
}

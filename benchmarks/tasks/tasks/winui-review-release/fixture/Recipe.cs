namespace RecipeBox;

public sealed class Recipe
{
    public required string Id { get; init; }

    public required string Title { get; init; }

    public string Author { get; init; } = "";

    public string Meal { get; init; } = "Dinner";

    public List<string> Ingredients { get; init; } = new();

    /// <summary>Where the recipe came from: a web link for recipes saved from a website.</summary>
    public string? SourceUrl { get; init; }

    /// <summary>The photo's file name in the library's Photos folder.</summary>
    public string? PhotoFile { get; init; }

    public bool IsFavorite { get; set; }
}

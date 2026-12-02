using System.Text.Json;

namespace RecipeBox;

/// <summary>The user's recipes: the starter collection plus recipe files they import, kept in Documents\Recipe Box.</summary>
public sealed class RecipeLibrary
{
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Recipe Box");
    private static readonly string PhotosFolder = Path.Combine(Folder, "Photos");
    private static readonly string LibraryFile = Path.Combine(Folder, "library.json");
    private readonly List<Recipe> _recipes;

    public RecipeLibrary()
    {
        _recipes = StarterRecipes.Create().ToList();
        if (!File.Exists(LibraryFile)) return;
        try
        {
            _recipes.AddRange(JsonSerializer.Deserialize<List<Recipe>>(File.ReadAllText(LibraryFile)) ?? new List<Recipe>());
        }
        catch (JsonException)
        {
            // A damaged library file: start from the starter collection rather than not starting.
        }
    }

    public IReadOnlyList<Recipe> All => _recipes;

    public IEnumerable<Recipe> Search(string text, string meal) =>
        _recipes.Where(r => (meal == "All" || r.Meal == meal) && r.Title.Contains(text, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>The recipe's photo, if it has one in the Photos folder.</summary>
    public string? PhotoPath(Recipe recipe)
    {
        if (string.IsNullOrEmpty(recipe.PhotoFile)) return null;
        var path = Path.Combine(PhotosFolder, Path.GetFileName(recipe.PhotoFile));
        return File.Exists(path) ? path : null;
    }
@@{methods

    /// <summary>Adds a recipe file (.recipe, JSON) that someone shared.</summary>
    public async Task<Recipe> ImportAsync(string path)
    {
        await using var stream = File.OpenRead(path);
        var recipe = await JsonSerializer.DeserializeAsync<Recipe>(stream) ?? throw new InvalidDataException("This isn't a recipe file.");
        _recipes.Add(recipe);
        await SaveAsync();
        return recipe;
    }
@@}
@@{methods

    public async Task DeleteAsync(Recipe recipe)
    {
        _recipes.Remove(recipe);
{{deletePhoto}}
        await SaveAsync();
    }
@@}
@@{methods

{{save}}
@@}
}

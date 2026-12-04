namespace RecipeBox;

/// <summary>Ingredients the user wants to buy, kept as a text file in the library folder.</summary>
public sealed class ShoppingList
{
    private static readonly string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Recipe Box", "shopping-list.txt");

    public async Task<int> AddAsync(IEnumerable<string> ingredients)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var items = ingredients.ToList();
        await File.AppendAllLinesAsync(FilePath, items);
        return items.Count;
    }
}

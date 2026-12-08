namespace PartsCatalog;

public static class PartStore
{
    /// <summary>The catalog shipped next to the app: one "number,name" line per part, after a header line.</summary>
    public static List<string> Load()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "Data", "parts.csv");
        return File.ReadLines(file)
            .Skip(1)
            .Where(line => line.Contains(','))
            .Select(line => line.Split(',', 2))
            .Select(cells => $"{cells[0].Trim()} {cells[1].Trim()}")
            .ToList();
    }
}

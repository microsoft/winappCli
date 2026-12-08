namespace PartsCatalog;

public static class PartSearch
{
    /// <summary>Parts whose number or name contains every word of the query, in any order, ignoring case.</summary>
    public static List<string> Find(IEnumerable<string> parts, string query)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Where(p => words.All(w => p.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
    }
}

using System.Globalization;
using System.Text.Json;

namespace LedgerBook;

/// <summary>Reads and writes the ledger file in the user's local app data folder.</summary>
public sealed class ExpenseStore
{
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LedgerBook");
    private static readonly string LedgerFile = Path.Combine(Folder, "ledger.json");

    public async Task<List<Expense>> LoadAsync()
    {
        if (!File.Exists(LedgerFile)) return SampleData.Create();
        await using var stream = File.OpenRead(LedgerFile);
        return await JsonSerializer.DeserializeAsync<List<Expense>>(stream) ?? new List<Expense>();
    }

    public async Task SaveAsync(IEnumerable<Expense> expenses)
    {
        Directory.CreateDirectory(Folder);
        await using var stream = File.Create(LedgerFile);
        await JsonSerializer.SerializeAsync(stream, expenses.ToList());
    }
+|
+|    /// <summary>Reads a bank statement export: a header row, then date, description, amount.</summary>
+|    public async Task<List<Expense>> ImportCsvAsync(string path)
+|    {
+|        var lines = await File.ReadAllLinesAsync(path);
+|        var imported = new List<Expense>();
+|        foreach (var line in lines.Skip(1))
+|        {
+|            var parts = line.Split(',');
+|            if (parts.Length < 3) continue;
+|            if (!DateOnly.TryParse(parts[0], CultureInfo.InvariantCulture, out var date)) continue;
+|            if (!decimal.TryParse(parts[^1], NumberStyles.Number, CultureInfo.InvariantCulture, out var amount)) continue;
+|            var description = string.Join(",", parts[1..^1]).Trim().Trim('"');
+|            imported.Add(new Expense(date, description, "Imported", Math.Abs(amount)));
+|        }
+|        return imported;
+|    }
+|{{exportMethod}}
+|
+|    /// <summary>Counts expenses that repeat an earlier one's date, amount and description.</summary>
+|    public static int FindDuplicates(IReadOnlyList<Expense> expenses) =>
+|        expenses.GroupBy(e => (e.Date, e.Amount, e.Description.ToUpperInvariant())).Sum(g => g.Count() - 1);
}

using System.Globalization;

namespace LedgerBook;

public sealed record Expense(DateOnly Date, string Description, string Category, decimal Amount)
{
    public string DateText => Date.ToString("d", CultureInfo.CurrentCulture);

    public string AmountText => Amount.ToString("C", CultureInfo.CurrentCulture);
}

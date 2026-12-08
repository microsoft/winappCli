namespace LedgerBook;

/// <summary>Starter expenses shown until the user saves their own ledger.</summary>
internal static class SampleData
{
    public static List<Expense> Create()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        return new List<Expense>
        {
            new(today, "__SHOP__", "Groceries", __A1__m),
            new(today.AddDays(-2), "Bus pass", "Transport", __A2__m),
            new(today.AddDays(-4), "__CAFE__", "Eating out", __A3__m),
            new(today.AddDays(-6), "Light bulbs", "Home", __A4__m),
            new(today.AddDays(-9), "__SHOP__", "Groceries", __A5__m),
            new(today.AddDays(-12), "Train tickets", "Transport", __A6__m),
            new(today.AddDays(-15), "__CAFE__", "Eating out", __A7__m),
            new(today.AddDays(-20), "Electricity bill", "Home", __A8__m),
            new(today.AddDays(-26), "__SHOP__", "Groceries", __A9__m),
            new(today.AddDays(-33), "Taxi", "Transport", __A10__m),
            new(today.AddDays(-41), "Plant pots", "Home", __A11__m),
            new(today.AddDays(-47), "__SHOP__", "Groceries", __A12__m),
        };
    }
}

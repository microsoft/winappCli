namespace TipSplit;

public readonly record struct BillShare(decimal Tip, decimal Total, decimal PerPerson);

public static class BillSplitter
{
    /// <summary>
    /// The tip is rounded to the nearest cent and added to the bill. Each person's share is rounded up to
    /// the next cent, so the shares together always cover the total.
    /// </summary>
    public static BillShare Split(decimal bill, decimal tipPercent, int people)
    {
        var tip = Math.Round(bill * tipPercent / 100m, 2, MidpointRounding.AwayFromZero);
        var total = bill + tip;
        var perPerson = Math.Ceiling(total / people * 100m) / 100m;
        return new BillShare(tip, total, perPerson);
    }
}

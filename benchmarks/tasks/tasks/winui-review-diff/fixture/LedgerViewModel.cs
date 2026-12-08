using System.Collections.ObjectModel;
using System.Globalization;

namespace LedgerBook;

public sealed class LedgerViewModel : BindableBase
{
+|    public const string AllCategories = "All categories";
+|
+|    private readonly List<Expense> _all = new();
    private decimal _monthlyBudget = __BUDGET__m;
+|    private string _selectedCategory = AllCategories;
+|    private string _budgetInput = "__BUDGET__";

-|    public ObservableCollection<Expense> Expenses { get; } = new();
+|{{visibleProperty}}
+|
+|    public IReadOnlyList<Expense> AllExpenses => _all;
+|
+|    public string[] Categories { get; } = { AllCategories, "Groceries", "Transport", "Home", "Eating out", "Imported" };

    public decimal MonthlyBudget
    {
        get => _monthlyBudget;
        private set { if (SetProperty(ref _monthlyBudget, value)) OnTotalsChanged(); }
    }

-|    public decimal SpentThisMonth => Expenses.Where(IsThisMonth).Sum(e => e.Amount);
+|    public decimal SpentThisMonth => _all.Where(IsThisMonth).Sum(e => e.Amount);

    public string TotalText => $"Spent this month: {SpentThisMonth.ToString("C", CultureInfo.CurrentCulture)}";

    public string LimitText => $"Monthly budget: {MonthlyBudget.ToString("C", CultureInfo.CurrentCulture)}";
+|@@{props
+|
+|    public string RemainingText => $"Left this month: {(MonthlyBudget - SpentThisMonth).ToString("C", CultureInfo.CurrentCulture)}";
+|@@}
+|@@{props
+|
+|    public bool IsOverBudget => SpentThisMonth > MonthlyBudget;
+|@@}
+|@@{props
+|
+|    public double SpentFraction => MonthlyBudget <= 0 ? 1 : (double)Math.Min(1m, SpentThisMonth / MonthlyBudget);
+|@@}
+|@@{props
+|
+|    public string FilterSummary => $"Showing {VisibleExpenses.Count} of {_all.Count} expenses";
+|@@}
+|@@{props
+|
+|    public string SelectedCategory
+|    {
+|        get => _selectedCategory;
+|        set { if (SetProperty(ref _selectedCategory, value)) ApplyFilter(); }
+|    }
+|@@}
+|@@{props
+|
+|    public string BudgetInput
+|    {
+|        get => _budgetInput;
+|        set { if (SetProperty(ref _budgetInput, value)) OnPropertyChanged(nameof(CanSaveBudget)); }
+|    }
+|
+|    public bool CanSaveBudget => TryParseBudget(out var value) && value != MonthlyBudget;
+|@@}

    public void Load(IEnumerable<Expense> expenses)
    {
-|        Expenses.Clear();
-|        foreach (var e in expenses.OrderByDescending(e => e.Date)) Expenses.Add(e);
+|        _all.Clear();
+|        _all.AddRange(expenses.OrderByDescending(e => e.Date));
+|        ApplyFilter();
        OnTotalsChanged();
    }

    public void Add(Expense expense)
    {
-|        Expenses.Insert(0, expense);
+|        _all.Insert(0, expense);
+|        ApplyFilter();
        OnTotalsChanged();
    }
+|@@{methods
+|
+|    public void AddRange(IEnumerable<Expense> expenses)
+|    {
+|        _all.InsertRange(0, expenses);
+|        _all.Sort((a, b) => b.Date.CompareTo(a.Date));
+|        ApplyFilter();
+|        OnTotalsChanged();
+|    }
+|@@}
+|@@{methods
+|
+|    public void ApplyFilter()
+|    {
+|        var matches = _all.Where(e => SelectedCategory == AllCategories || e.Category == SelectedCategory).ToList();
+|{{applyFilter}}
+|        OnPropertyChanged(nameof(FilterSummary));
+|    }
+|@@}
+|@@{methods
+|
+|    public bool SaveBudget()
+|    {
+|        if (!TryParseBudget(out var value)) return false;
+|        MonthlyBudget = value;
+|        OnPropertyChanged(nameof(CanSaveBudget));
+|        return true;
+|    }
+|@@}
+|@@{methods
+|
+|    /// <summary>Totals for the three most recent months, newest first.</summary>
+|    public static string SummarizeByMonth(IEnumerable<Expense> expenses)
+|    {
+|        var months = expenses.GroupBy(e => new DateOnly(e.Date.Year, e.Date.Month, 1))
+|            .OrderByDescending(g => g.Key)
+|            .Take(3)
+|            .Select(g => $"{g.Key.ToString("MMM yyyy", CultureInfo.CurrentCulture)}: {g.Sum(e => e.Amount).ToString("C", CultureInfo.CurrentCulture)}");
+|        return string.Join("    ", months);
+|    }
+|@@}
+|
+|    private bool TryParseBudget(out decimal value) =>
+|        decimal.TryParse(BudgetInput, NumberStyles.Currency, CultureInfo.CurrentCulture, out value) && value > 0;

    private static bool IsThisMonth(Expense e) => e.Date.Year == DateTime.Today.Year && e.Date.Month == DateTime.Today.Month;

    private void OnTotalsChanged()
    {
        OnPropertyChanged(nameof(TotalText));
        OnPropertyChanged(nameof(LimitText));
+|        OnPropertyChanged(nameof(RemainingText));
+|        OnPropertyChanged(nameof(IsOverBudget));
+|        OnPropertyChanged(nameof(SpentFraction));
+|        OnPropertyChanged(nameof(CanSaveBudget));
    }
}

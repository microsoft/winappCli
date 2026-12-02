using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LedgerBook;

public sealed partial class LedgerPage : Page
{
    private readonly ExpenseStore _store = new();

    public LedgerPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    public LedgerViewModel ViewModel { get; } = new();

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            ViewModel.Load(await _store.LoadAsync());
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException)
        {
            StatusText.Text = $"Couldn't open your ledger: {ex.Message}";
        }
+|        UpdateDuplicateWarning();
    }

    private async void OnAddClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(DescriptionBox.Text) || double.IsNaN(AmountBox.Value)) return;
        var category = CategoryBox.SelectedItem as string ?? "Groceries";
        ViewModel.Add(new Expense(DateOnly.FromDateTime(DateTime.Today), DescriptionBox.Text.Trim(), category, (decimal)AmountBox.Value));
        DescriptionBox.Text = "";
        AmountBox.Value = double.NaN;
+|        UpdateDuplicateWarning();
        await SaveAsync();
    }

    private async Task SaveAsync()
    {
        try
        {
-|            await _store.SaveAsync(ViewModel.Expenses);
+|            await _store.SaveAsync(ViewModel.AllExpenses);
            StatusText.Text = "Saved";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = $"Couldn't save: {ex.Message}";
        }
    }
+|@@{handlers
+|
+|    private async void OnCategoryChanged(object sender, SelectionChangedEventArgs e)
+|    {
+|        if (CategoryFilter.SelectedItem is not string category) return;
+|        ViewModel.SelectedCategory = category;
+|        var shown = ViewModel.VisibleExpenses.ToList();
+|{{summary}}
+|    }
+|@@}
+|@@{handlers
+|
+|{{import}}
+|@@}
+|@@{handlers
+|
+|    private void OnSaveBudgetClick(object sender, RoutedEventArgs e)
+|    {
+|        if (ViewModel.SaveBudget()) StatusText.Text = "Budget saved";
+|    }
+|@@}
+|@@{handlers
+|
+|{{duplicates}}
+|@@}
+|@@{handlers
+|{{export}}
+|@@}
+|
+|    private static string DescribeDuplicates(int count) =>
+|        count == 0 ? "" : $"{count} possible duplicate {(count == 1 ? "expense" : "expenses")}: check them before you save";
}

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Expenses;

public sealed class Expense
{
    public required string Description { get; init; }
    public required decimal Amount { get; init; }
    public string AmountText => Amount.ToString("C", System.Globalization.CultureInfo.GetCultureInfo("en-US"));
}

public sealed class ExpensesViewModel : INotifyPropertyChanged
{
    public ObservableCollection<Expense> Rows { get; } = new();

    // Export is only offered once there is something to export.
    public bool HasRows => Rows.Count > 0;

    public event PropertyChangedEventHandler? PropertyChanged;

    public async Task LoadAsync()
    {
        // Stands in for reading the expense file.
        await Task.Delay(300);
        foreach (var expense in Sample)
        {
            Rows.Add(expense);
        }
__HASROWS_NOTIFY__
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private static readonly Expense[] Sample =
    [
__ROWS__
    ];
}

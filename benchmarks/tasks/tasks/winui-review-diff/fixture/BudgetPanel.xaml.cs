using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LedgerBook;

/// <summary>Shows the month's budget and spending for the ledger it is given.</summary>
public sealed partial class BudgetPanel : UserControl
{
    public static readonly DependencyProperty ViewModelProperty =
        DependencyProperty.Register(nameof(ViewModel), typeof(LedgerViewModel), typeof(BudgetPanel), new PropertyMetadata(null));

    public BudgetPanel()
    {
        InitializeComponent();
    }

    public LedgerViewModel? ViewModel
    {
        get => (LedgerViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }
}

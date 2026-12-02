using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;

namespace Expenses;

public sealed partial class MainWindow : Window
{
    public ExpensesViewModel ViewModel { get; } = new();

    public MainWindow()
    {
        InitializeComponent();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(900, 640));
        _ = ViewModel.LoadAsync();
    }

    private void OnAdd(object sender, RoutedEventArgs e) => Status.Text = "New expense form opened";

    private void OnPrint(object sender, RoutedEventArgs e) => Status.Text = "Sent to printer";

    private void OnExport(object sender, RoutedEventArgs e) => Status.Text = $"Exported {ViewModel.Rows.Count} expenses";

    private void OnDragOver(object sender, Microsoft.UI.Xaml.DragEventArgs e)
    {
        e.AcceptedOperation = DataPackageOperation.Copy;
        DropHint.Opacity = 1;
    }

    private void OnDragLeave(object sender, Microsoft.UI.Xaml.DragEventArgs e) => DropHint.Opacity = 0;

    private async void OnDrop(object sender, Microsoft.UI.Xaml.DragEventArgs e)
    {
        DropHint.Opacity = 0;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var files = await e.DataView.GetStorageItemsAsync();
        Status.Text = $"{files.Count} receipt(s) attached";
    }
}

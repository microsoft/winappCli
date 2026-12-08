using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;

namespace Expenses;

public sealed partial class MainWindow : Window
{
    public ExpensesViewModel ViewModel { get; } = new();

    public MainWindow()
    {
        InitializeComponent();
        // 900 x 640 effective pixels at any display scale, so the window is wide enough for the wide layout.
        var scale = GetDpiForWindow(Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id)) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(900 * scale), (int)(640 * scale)));
        _ = ViewModel.LoadAsync();
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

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

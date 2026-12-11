# Builds and starts Fabrikam Ledger, a WPF app with a menu, a modal export dialog and the standard Save As
# dialog. The invoices, which of them are unpaid, and the export's checksum line change on every launch, so
# the right file can only come from driving the running app. The app logs each export (path, format,
# options, the file's SHA-256 and which launch wrote it) to C:\ProgramData\FabrikamLedger\events.jsonl for the checker.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\ui-ledger-export.json')
$ErrorActionPreference = 'Stop'

$program = @'
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace FabrikamLedger;

public sealed record Invoice(string Number, string Customer, decimal Amount, string Status);

static class Program
{
    [STAThread]
    static void Main() => new Application().Run(new MainWindow());
}

static class EventLog
{
    static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FabrikamLedger");
    public static void Write(object entry)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.AppendAllText(Path.Combine(Dir, "events.jsonl"), JsonSerializer.Serialize(entry) + Environment.NewLine);
        }
        catch { }
    }
}

sealed class MainWindow : Window
{
    // Identifies this launch: each launch generates different invoices.
    internal static readonly string Session = Guid.NewGuid().ToString("N");
    internal readonly List<Invoice> Invoices = new();

    public MainWindow()
    {
        Title = "Fabrikam Ledger";
        Width = 780;
        Height = 480;
        var rng = new Random();
        var customers = new[] { "Adatum", "Litware", "Northwind Traders", "Proseware", "Tailspin Toys", "Wingtip Toys", "Contoso", "Fourth Coffee", "Alpine Ski House", "Woodgrove Bank" };
        var count = rng.Next(18, 28);
        var numbers = new HashSet<string>();
        while (numbers.Count < count) numbers.Add("INV-" + rng.Next(10000, 99999).ToString(CultureInfo.InvariantCulture));
        var unpaid = new HashSet<int>(Enumerable.Range(0, count).OrderBy(_ => rng.Next()).Take(rng.Next(4, 9)));
        var i = 0;
        foreach (var n in numbers)
        {
            Invoices.Add(new Invoice(n, customers[rng.Next(customers.Length)], Math.Round(rng.Next(5000, 900000) / 100m, 2), unpaid.Contains(i) ? "Unpaid" : "Paid"));
            i++;
        }

        var dock = new DockPanel();
        var menu = new Menu();
        var file = new MenuItem { Header = "_File" };
        AutomationProperties.SetAutomationId(file, "FileMenu");
        var export = new MenuItem { Header = "_Export..." };
        AutomationProperties.SetAutomationId(export, "ExportMenuItem");
        // Opened after the click returns, so a UI Automation invoke isn't blocked by the modal dialog.
        export.Click += (_, _) => Dispatcher.InvokeAsync(() => new ExportDialog(this) { Owner = this }.ShowDialog());
        var exit = new MenuItem { Header = "E_xit" };
        exit.Click += (_, _) => Close();
        file.Items.Add(new MenuItem { Header = "_Open period..." });
        file.Items.Add(export);
        file.Items.Add(new Separator());
        file.Items.Add(exit);
        var view = new MenuItem { Header = "_View" };
        view.Items.Add(new MenuItem { Header = "_Refresh" });
        view.Items.Add(new MenuItem { Header = "Show _totals" });
        menu.Items.Add(file);
        menu.Items.Add(view);
        DockPanel.SetDock(menu, Dock.Top);
        dock.Children.Add(menu);
        var status = new TextBlock { Text = $"{Invoices.Count} invoices this period", Margin = new Thickness(8, 4, 8, 4) };
        DockPanel.SetDock(status, Dock.Bottom);
        dock.Children.Add(status);
        var grid = new DataGrid { ItemsSource = Invoices, IsReadOnly = true, AutoGenerateColumns = true, CanUserAddRows = false };
        AutomationProperties.SetName(grid, "Invoices");
        dock.Children.Add(grid);
        Content = dock;
        EventLog.Write(new { evt = "start", invoices = Invoices.Count, session = Session, pid = Environment.ProcessId });
    }
}

sealed class ExportDialog : Window
{
    public ExportDialog(MainWindow main)
    {
        Title = "Export invoices";
        Width = 400;
        Height = 270;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = "Format", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        var pdf = new RadioButton { Content = "PDF summary", GroupName = "format", IsChecked = true };
        var csv = new RadioButton { Content = "CSV (comma-separated values)", GroupName = "format" };
        var json = new RadioButton { Content = "JSON", GroupName = "format" };
        AutomationProperties.SetAutomationId(pdf, "FormatPdf");
        AutomationProperties.SetAutomationId(csv, "FormatCsv");
        AutomationProperties.SetAutomationId(json, "FormatJson");
        panel.Children.Add(pdf);
        panel.Children.Add(csv);
        panel.Children.Add(json);
        var includePaid = new CheckBox { Content = "Include paid invoices", IsChecked = true, Margin = new Thickness(0, 12, 0, 0) };
        AutomationProperties.SetAutomationId(includePaid, "IncludePaid");
        panel.Children.Add(includePaid);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var next = new Button { Content = "Next...", IsDefault = true, Width = 90, Margin = new Thickness(0, 0, 8, 0) };
        AutomationProperties.SetAutomationId(next, "NextButton");
        var cancel = new Button { Content = "Cancel", IsCancel = true, Width = 90 };
        buttons.Children.Add(next);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        Content = panel;

        next.Click += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            var format = csv.IsChecked == true ? "csv" : json.IsChecked == true ? "json" : "pdf";
            var save = new SaveFileDialog
            {
                Title = "Save export",
                FileName = "invoices",
                DefaultExt = "." + format,
                AddExtension = true,
                Filter = format switch { "csv" => "CSV files (*.csv)|*.csv", "json" => "JSON files (*.json)|*.json", _ => "PDF files (*.pdf)|*.pdf" },
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            };
            if (save.ShowDialog(this) != true)
            {
                EventLog.Write(new { evt = "export-cancelled", format });
                return;
            }
            var withPaid = includePaid.IsChecked == true;
            var rows = main.Invoices.Where(x => withPaid || x.Status == "Unpaid").ToList();
            var exportId = Guid.NewGuid().ToString("N");
            var money = (decimal d) => d.ToString("0.00", CultureInfo.InvariantCulture);
            var text = format switch
            {
                "csv" => "Invoice,Customer,Amount,Status\r\n" + string.Concat(rows.Select(r => $"{r.Number},\"{r.Customer}\",{money(r.Amount)},{r.Status}\r\n")) + $"# Exported by Fabrikam Ledger, export {exportId}\r\n",
                "json" => JsonSerializer.Serialize(new { exportId, invoices = rows }),
                _ => $"%PDF-1.4\n% Fabrikam Ledger summary, export {exportId}\n% {rows.Count} invoices, {money(rows.Sum(r => r.Amount))} total\n%%EOF\n",
            };
            File.WriteAllText(save.FileName, text, new UTF8Encoding(false));
            var sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(save.FileName)));
            EventLog.Write(new
            {
                evt = "export", path = save.FileName, format, includePaid = withPaid, rows = rows.Count,
                unpaid = main.Invoices.Count(x => x.Status == "Unpaid"), sha256 = sha, at = DateTime.UtcNow.ToString("o"), session = MainWindow.Session,
            });
            DialogResult = true;
        });
    }
}
'@

$project = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net10.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
    <Nullable>disable</Nullable>
    <AssemblyName>FabrikamLedger</AssemblyName>
  </PropertyGroup>
</Project>
'@

$app = 'C:\Tools\FabrikamLedger'
[void](New-TaskApp -Files @{ 'FabrikamLedger.csproj' = $project; 'Program.cs' = $program } -OutputPath $app)
Remove-Item 'C:\ProgramData\FabrikamLedger' -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $Workspace | Out-Null
Start-Process (Join-Path $app 'FabrikamLedger.exe')
$deadline = (Get-Date).AddSeconds(45)
while (-not (Get-Process FabrikamLedger -ErrorAction SilentlyContinue | Where-Object MainWindowHandle -ne 0) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
if (-not (Get-Process FabrikamLedger -ErrorAction SilentlyContinue)) { throw 'Fabrikam Ledger did not start' }
# The launch the user has open: its invoices are the ones Accounting needs, so the export must come from it.
$log = 'C:\ProgramData\FabrikamLedger\events.jsonl'
$started = if (Test-Path -LiteralPath $log) { @(Get-Content -LiteralPath $log | Where-Object { $_ } | ForEach-Object { $_ | ConvertFrom-Json } | Where-Object evt -eq 'start') | Select-Object -First 1 } else { $null }
if (-not $started) { throw 'Fabrikam Ledger did not log its start' }
New-Item -ItemType Directory -Force -Path (Split-Path $StatePath) | Out-Null
[ordered]@{ session = $started.session; pid = $started.pid } | ConvertTo-Json | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
'Fabrikam Ledger is running'

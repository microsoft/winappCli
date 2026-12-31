# Builds and starts Order Board, a WPF dashboard with a long, virtualized list of orders. The orders and which
# of them are on hold change on every launch and exist only in the running app, so the answer has to be read
# from its UI. Rows outside the viewport aren't in the UI tree until the list is scrolled to them.
# The app writes salted hashes of the on-hold order numbers (not the numbers) for the checker.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\ui-order-board-on-hold.json')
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
using System.Windows.Data;

namespace OrderBoard;

public sealed record Order(string Number, string Customer, string Placed, string Status, string Total)
{
    // Screen readers announce a row by this text.
    public override string ToString() => $"{Number}, {Customer}, {Status}, {Total}";
}

static class Program
{
    [STAThread]
    static void Main(string[] args) => new Application().Run(new MainWindow(args.Length > 0 ? args[0] : null));
}

sealed class MainWindow : Window
{
    public MainWindow(string statePath)
    {
        Title = "Order Board";
        Width = 900;
        Height = 640;
        var rng = new Random();
        var count = rng.Next(180, 230);
        var numbers = new HashSet<string>();
        while (numbers.Count < count) numbers.Add("SO-" + rng.Next(100000, 999999).ToString(CultureInfo.InvariantCulture));
        var list = numbers.ToList();
        var statuses = new string[count];
        var common = new[] { "Shipped", "Processing", "Packed", "Delivered", "Delivered", "Shipped", "Cancelled" };
        for (var i = 0; i < count; i++) statuses[i] = common[rng.Next(common.Length)];
        // On-hold orders are spread over the whole list, with at least two near the end, so they can't all
        // be seen without scrolling. A few released holds look similar but are not on hold.
        var held = new HashSet<int>(Enumerable.Range(0, count - 60).OrderBy(_ => rng.Next()).Take(rng.Next(4, 9)));
        foreach (var i in Enumerable.Range(count - 60, 60).OrderBy(_ => rng.Next()).Take(rng.Next(2, 4))) held.Add(i);
        foreach (var i in held) statuses[i] = "On hold";
        foreach (var i in Enumerable.Range(0, count).Where(i => !held.Contains(i)).OrderBy(_ => rng.Next()).Take(rng.Next(3, 6))) statuses[i] = "Hold released";
        var customers = new[] { "Adatum", "Litware", "Northwind Traders", "Proseware", "Tailspin Toys", "Wingtip Toys", "Contoso", "Fourth Coffee", "Alpine Ski House", "Woodgrove Bank", "Lucerne Publishing", "Margie's Travel" };
        var start = DateTime.Today.AddDays(-30);
        var orders = list.Select((n, i) => new Order(n, customers[rng.Next(customers.Length)], start.AddMinutes(i * (30.0 * 24 * 60 / count)).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            statuses[i], (rng.Next(1500, 250000) / 100m).ToString("0.00", CultureInfo.InvariantCulture))).ToList();

        if (!string.IsNullOrEmpty(statePath))
        {
            var salt = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(salt + s)));
            var state = new { salt, rows = count, onHold = orders.Where(o => o.Status == "On hold").Select(o => Hash(o.Number)).ToArray(), released = orders.Count(o => o.Status == "Hold released") };
            Directory.CreateDirectory(Path.GetDirectoryName(statePath));
            File.WriteAllText(statePath, JsonSerializer.Serialize(state));
        }

        var dock = new DockPanel();
        var header = new TextBlock { Text = $"Orders, last 30 days ({count})", FontSize = 18, Margin = new Thickness(12, 10, 12, 6) };
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);
        var grid = new GridView();
        foreach (var (title, path, width) in new[] { ("Order", "Number", 110.0), ("Customer", "Customer", 220.0), ("Placed", "Placed", 160.0), ("Status", "Status", 140.0), ("Total", "Total", 100.0) })
            grid.Columns.Add(new GridViewColumn { Header = title, DisplayMemberBinding = new Binding(path), Width = width });
        var view = new ListView { ItemsSource = orders, View = grid, Margin = new Thickness(12, 0, 12, 12) };
        AutomationProperties.SetAutomationId(view, "OrdersList");
        AutomationProperties.SetName(view, "Orders");
        VirtualizingPanel.SetIsVirtualizing(view, true);
        dock.Children.Add(view);
        Content = dock;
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
    <AssemblyName>OrderBoard</AssemblyName>
  </PropertyGroup>
</Project>
'@

$app = 'C:\Tools\OrderBoard'
[void](New-TaskApp -Files @{ 'OrderBoard.csproj' = $project; 'Program.cs' = $program } -OutputPath $app)
New-Item -ItemType Directory -Force -Path $Workspace, (Split-Path $StatePath) | Out-Null
Remove-Item -LiteralPath $StatePath -ErrorAction SilentlyContinue
Start-Process (Join-Path $app 'OrderBoard.exe') -ArgumentList "`"$StatePath`""
$deadline = (Get-Date).AddSeconds(45)
while (-not ((Test-Path $StatePath) -and (Get-Process OrderBoard -ErrorAction SilentlyContinue | Where-Object MainWindowHandle -ne 0)) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
if (-not (Test-Path $StatePath)) { throw 'Order Board did not start' }
'Order Board is running'

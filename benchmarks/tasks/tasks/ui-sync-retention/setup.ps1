# Builds and starts Contoso Sync Admin, a WPF settings app with a tree of categories on the left and the
# selected category's settings on the right. Where the archive retention settings sit in the tree, and every
# starting value, change on every launch. Apply saves C:\ProgramData\ContosoSync\settings.json and logs the
# saved file's SHA-256, so the checker can tell a change made in the app from an edited file.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\ui-sync-retention.json')
$ErrorActionPreference = 'Stop'

$program = @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace ContosoSyncAdmin;

static class Program
{
    [STAThread]
    static void Main() => new Application().Run(new MainWindow());
}

sealed class MainWindow : Window
{
    static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ContosoSync");
    static readonly string SettingsPath = Path.Combine(Dir, "settings.json");
    static readonly string[] Expiry = { "Move to recycle area", "Delete permanently" };
    readonly Dictionary<string, string> saved;
    readonly Dictionary<string, string> working;
    readonly ContentControl detail = new() { Margin = new Thickness(16) };
    readonly Button apply = new() { Content = "Apply", Width = 100, IsEnabled = false, Margin = new Thickness(16) };
    readonly TextBlock status = new() { Margin = new Thickness(16, 0, 16, 16) };

    public MainWindow()
    {
        Title = "Contoso Sync Admin";
        Width = 860;
        Height = 560;
        var rng = new Random();
        saved = new Dictionary<string, string>
        {
            ["archive.keepDays"] = rng.Next(60, 181).ToString(),
            ["archive.onExpiry"] = Expiry[0],
            ["recycle.keepDays"] = rng.Next(7, 31).ToString(),
            ["recycle.onExpiry"] = Expiry[1],
            ["logs.keepDays"] = rng.Next(14, 91).ToString(),
            ["proxy.bypassLocal"] = (rng.Next(2) == 0).ToString(),
        };
        working = new Dictionary<string, string>(saved);
        Save("start");

        var layout = rng.Next(3);
        var tree = new TreeView { Width = 260, Margin = new Thickness(8) };
        AutomationProperties.SetAutomationId(tree, "CategoryTree");
        AutomationProperties.SetName(tree, "Categories");
        TreeViewItem Node(string header, params TreeViewItem[] children)
        {
            var n = new TreeViewItem { Header = header };
            foreach (var c in children) n.Items.Add(c);
            return n;
        }
        TreeViewItem Leaf(string header, Func<UIElement> page) => new() { Header = header, Tag = page };
        var archive = () => RetentionPage("archived files", "archive", "ArchiveKeepDays", "ArchiveOnExpiry");
        var recycle = () => RetentionPage("recycled files", "recycle", "RecycleKeepDays", "RecycleOnExpiry");
        var logs = () => DaysPage("Keep log files (days)", "logs.keepDays", "LogsKeepDays");
        var proxy = () => ProxyPage();
        var servers = Node("Servers", Leaf("Primary", () => Note("sync-01.contoso.internal")), Leaf("Replica", () => Note("sync-02.contoso.internal")));
        var roots = layout switch
        {
            0 => new[] { servers, Node("Storage", Node("Archive", Leaf("Retention", archive)), Node("Recycle area", Leaf("Retention", recycle))), Node("Logging", Leaf("Retention", logs)), Node("Network", Leaf("Proxy", proxy)) },
            1 => new[] { servers, Node("Data", Node("Lifecycle", Leaf("Archived files", archive), Leaf("Recycled files", recycle))), Node("Diagnostics", Leaf("Log files", logs)), Node("Network", Leaf("Proxy", proxy)) },
            _ => new[] { servers, Node("Network", Leaf("Proxy", proxy)), Node("Policies", Node("Retention", Leaf("Archive", archive), Leaf("Recycle area", recycle)), Leaf("Logging", logs)) },
        };
        foreach (var r in roots) tree.Items.Add(r);
        tree.SelectedItemChanged += (_, e) =>
            detail.Content = (e.NewValue as TreeViewItem)?.Tag is Func<UIElement> page ? page() : Note("Select a setting on the left.");
        detail.Content = Note("Select a setting on the left.");

        AutomationProperties.SetAutomationId(apply, "ApplyButton");
        apply.Click += (_, _) =>
        {
            foreach (var kv in working) saved[kv.Key] = kv.Value;
            Save("apply");
            apply.IsEnabled = false;
            status.Text = "Saved. Servers pick up the change within a minute.";
        };
        var right = new DockPanel();
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        bottom.Children.Add(status);
        bottom.Children.Add(apply);
        DockPanel.SetDock(bottom, Dock.Bottom);
        right.Children.Add(bottom);
        right.Children.Add(detail);
        var root = new DockPanel();
        DockPanel.SetDock(tree, Dock.Left);
        root.Children.Add(tree);
        root.Children.Add(right);
        Content = root;
    }

    void Changed()
    {
        apply.IsEnabled = working.Any(kv => saved[kv.Key] != kv.Value);
        status.Text = apply.IsEnabled ? "Unsaved changes" : "";
    }

    static UIElement Note(string text) => new TextBlock { Text = text };

    UIElement DaysPage(string label, string key, string id)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold });
        var value = new TextBlock { Text = working[key] };
        var slider = new Slider { Minimum = 1, Maximum = 365, Value = int.Parse(working[key]), IsSnapToTickEnabled = true, TickFrequency = 1, Width = 320, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetAutomationId(slider, id);
        AutomationProperties.SetName(slider, label);
        slider.ValueChanged += (_, _) => { working[key] = ((int)Math.Round(slider.Value)).ToString(); value.Text = working[key]; Changed(); };
        panel.Children.Add(slider);
        panel.Children.Add(value);
        return panel;
    }

    UIElement RetentionPage(string what, string prefix, string daysId, string expiryId)
    {
        var panel = (StackPanel)DaysPage($"Keep {what} (days)", prefix + ".keepDays", daysId);
        var label = $"When {what} expire";
        panel.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 0) });
        var combo = new ComboBox { ItemsSource = Expiry, SelectedItem = working[prefix + ".onExpiry"], Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetAutomationId(combo, expiryId);
        AutomationProperties.SetName(combo, label);
        combo.SelectionChanged += (_, _) => { working[prefix + ".onExpiry"] = (string)combo.SelectedItem; Changed(); };
        panel.Children.Add(combo);
        return panel;
    }

    UIElement ProxyPage()
    {
        var box = new CheckBox { Content = "Bypass the proxy for local addresses", IsChecked = bool.Parse(working["proxy.bypassLocal"]) };
        AutomationProperties.SetAutomationId(box, "ProxyBypassLocal");
        box.Click += (_, _) => { working["proxy.bypassLocal"] = (box.IsChecked == true).ToString(); Changed(); };
        return box;
    }

    void Save(string evt)
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(saved, new JsonSerializerOptions { WriteIndented = true }));
        var sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(SettingsPath)));
        File.AppendAllText(Path.Combine(Dir, "events.jsonl"), JsonSerializer.Serialize(new { evt, sha256 = sha, at = DateTime.UtcNow.ToString("o") }) + Environment.NewLine);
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
    <AssemblyName>ContosoSyncAdmin</AssemblyName>
  </PropertyGroup>
</Project>
'@

$app = 'C:\Tools\ContosoSyncAdmin'
[void](New-TaskApp -Files @{ 'ContosoSyncAdmin.csproj' = $project; 'Program.cs' = $program } -OutputPath $app)
$settings = 'C:\ProgramData\ContosoSync\settings.json'
Remove-Item 'C:\ProgramData\ContosoSync' -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $Workspace, (Split-Path $StatePath) | Out-Null
Start-Process (Join-Path $app 'ContosoSyncAdmin.exe')
$deadline = (Get-Date).AddSeconds(45)
while (-not ((Test-Path $settings) -and (Get-Process ContosoSyncAdmin -ErrorAction SilentlyContinue | Where-Object MainWindowHandle -ne 0)) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
if (-not (Test-Path $settings)) { throw 'Contoso Sync Admin did not start' }
# The starting values, so the checker can tell which settings the agent changed.
Copy-Item -LiteralPath $settings -Destination $StatePath -Force
'Contoso Sync Admin is running'

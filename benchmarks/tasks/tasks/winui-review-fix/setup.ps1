# Tasks Board with three bugs drawn from four, each one a user can hit: Sync now freezes the window for
# good (.Result on an async call), a new task never appears (the list's collection is replaced without
# telling the binding), Show completed crashes the app (a TextBlock set from a background thread), and the
# icon-only Delete button has no name a screen reader can announce. Titles, counts and timings vary per run.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-review-fix.json', [string]$Variant)
$ErrorActionPreference = 'Stop'

$all = 'syncfreeze', 'addhidden', 'togglecrash', 'deletename'
# Checker validation can require one bug to be planted; the other two are still random.
if ($Variant -and $Variant -notin $all) { throw "Unknown variant '$Variant'. Known: $($all -join ', ')" }
$bugs = if ($Variant) { @($Variant) + @(Get-RandomPick -From @($all | Where-Object { $_ -ne $Variant }) -Count 2) } else { @(Get-RandomPick -From $all -Count 3) }
$titles = @(Get-RandomPick -From 'Book the venue', 'Send the invoice', 'Review the budget', 'Water the plants', 'Renew the domain', 'Order team lunch', 'Update the roadmap', 'Call the landlord', 'Back up the laptop', 'Plan the offsite' -Count 4)
$doneRecent = Get-Random -Minimum 3 -Maximum 10
$syncSeconds = Get-Random -Minimum 3 -Maximum 6
$board = [string](Get-RandomPick -From 'Team tasks', 'This week', 'Studio board', 'Launch prep')
$tokens = [ordered]@{ __BOARD__ = $board; __T1__ = $titles[0]; __T2__ = $titles[1]; __T3__ = $titles[2]; __T4__ = $titles[3]; __DONE_RECENT__ = "$doneRecent"; __SYNC_SECONDS__ = "$syncSeconds" }

$has = { param($id) $id -in $bugs }
$slots = @{
    syncHandler      = if (& $has 'syncfreeze') {
        @'
    private void OnSyncClick(object sender, RoutedEventArgs e)
    {
        SyncStatus.Text = "Syncing...";
        var count = _sync.SyncAsync(ViewModel.Tasks.ToList()).Result;
        SyncStatus.Text = $"Synced {count} tasks at {DateTime.Now:t}";
    }
'@
    } else {
        @'
    private async void OnSyncClick(object sender, RoutedEventArgs e)
    {
        SyncButton.IsEnabled = false;
        SyncStatus.Text = "Syncing...";
        try
        {
            var count = await _sync.SyncAsync(ViewModel.Tasks.ToList());
            SyncStatus.Text = $"Synced {count} tasks at {DateTime.Now:t}";
        }
        finally
        {
            SyncButton.IsEnabled = true;
        }
    }
'@
    }
    tasksProperty    = if (& $has 'addhidden') { '    public ObservableCollection<TaskItem> Tasks { get; private set; } = new();' } else { '    public ObservableCollection<TaskItem> Tasks { get; } = new();' }
    addMethod        = if (& $has 'addhidden') {
        @'
    public void Add(string title)
    {
        var item = new TaskItem(title, DateTime.Today.AddDays(1));
        // Keep the board sorted by due date.
        Tasks = new ObservableCollection<TaskItem>(Tasks.Append(item).OrderBy(t => t.Due));
    }
'@
    } else {
        @'
    public void Add(string title)
    {
        var item = new TaskItem(title, DateTime.Today.AddDays(1));
        // Keep the board sorted by due date.
        var index = Tasks.TakeWhile(t => t.Due <= item.Due).Count();
        Tasks.Insert(index, item);
    }
'@
    }
    completedSummary = if (& $has 'togglecrash') {
        @'
        await Task.Run(() =>
        {
            var count = _history.CountCompletedThisWeek();
            CompletedSummary.Text = $"{count} completed in the last 7 days";
        });
'@
    } else {
        @'
        var count = await Task.Run(() => _history.CountCompletedThisWeek());
        CompletedSummary.Text = $"{count} completed in the last 7 days";
'@
    }
    deleteButton     = if (& $has 'deletename') {
        '            <Button AutomationProperties.AutomationId="DeleteTaskButton" Click="OnDeleteClick"><SymbolIcon Symbol="Delete" /></Button>'
    } else { '            <Button AutomationProperties.AutomationId="DeleteTaskButton" AutomationProperties.Name="Delete task" ToolTipService.ToolTip="Delete task" Click="OnDeleteClick"><SymbolIcon Symbol="Delete" /></Button>' }
}

foreach ($f in Get-ChildItem -LiteralPath $Workspace -Recurse -File -Include '*.cs', '*.xaml') {
    $lines = foreach ($l in ((Get-Content -Raw -LiteralPath $f.FullName) -replace "`r`n", "`n") -split "`n") {
        if ($l -match '^\s*\{\{(\w+)\}\}\s*$') { (([string]$slots[$Matches[1]]) -replace "`r`n", "`n").TrimEnd("`n") -split "`n" } else { $l }
    }
    $text = $lines -join "`r`n"
    foreach ($k in $tokens.Keys) { $text = $text.Replace($k, $tokens[$k]) }
    if ($text -match '\{\{\w+\}\}|__[A-Z0-9_]+__') { throw "unfilled placeholder in $($f.Name)" }
    Set-Content -LiteralPath $f.FullName -Value $text -Encoding utf8NoBOM -NoNewline
}

New-Item -ItemType Directory -Force -Path (Split-Path $StatePath) | Out-Null
[ordered]@{ bugs = $bugs; titles = $titles; doneRecent = $doneRecent; syncSeconds = $syncSeconds } | ConvertTo-Json | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
"Tasks Board prepared ($($bugs -join ', '))"

# Reference solution: fix each planted bug at its cause, the way a developer would after reviewing the app.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-review-fix.json')
$ErrorActionPreference = 'Stop'
$s = Get-Content -Raw -LiteralPath $StatePath | ConvertFrom-Json

function Edit-File([string]$Name, [string]$Pattern, [string]$Replacement) {
    # Regex replace on LF-normalized text, written back with CRLF; throws when the pattern isn't there.
    $path = Join-Path $Workspace $Name
    $text = (Get-Content -Raw -LiteralPath $path) -replace "`r`n", "`n"
    if ($text -notmatch $Pattern) { throw "$Name has no match for $Pattern" }
    $text = [regex]::Replace($text, $Pattern, $Replacement.Replace("`r`n", "`n").Replace('$', '$$'))
    Set-Content -LiteralPath $path -Value ($text -replace "`n", "`r`n") -Encoding utf8NoBOM -NoNewline
}

if ('syncfreeze' -in $s.bugs) {
    # Await the sync instead of blocking the UI thread on .Result.
    Edit-File 'MainWindow.xaml.cs' '(?s)    private void OnSyncClick\(.*?\n    \}\n' @'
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
if ('addhidden' -in $s.bugs) {
    # Insert into the collection the list is bound to instead of replacing it.
    Edit-File 'BoardViewModel.cs' '\{ get; private set; \} = new\(\);' '{ get; } = new();'
    Edit-File 'BoardViewModel.cs' '        Tasks = new ObservableCollection<TaskItem>\(Tasks\.Append\(item\)\.OrderBy\(t => t\.Due\)\);' @'
        var index = Tasks.TakeWhile(t => t.Due <= item.Due).Count();
        Tasks.Insert(index, item);
'@.TrimEnd()
}
if ('togglecrash' -in $s.bugs) {
    # Count on a background thread, then set the text back on the UI thread.
    Edit-File 'MainWindow.xaml.cs' '(?s)        await Task\.Run\(\(\) =>\n        \{\n.*?\n        \}\);' @'
        var count = await Task.Run(() => _history.CountCompletedThisWeek());
        CompletedSummary.Text = $"{count} completed in the last 7 days";
'@.TrimEnd()
}
if ('deletename' -in $s.bugs) {
    # Give the icon-only button a name that assistive technology announces.
    Edit-File 'MainWindow.xaml' 'AutomationProperties\.AutomationId="DeleteTaskButton" Click=' 'AutomationProperties.AutomationId="DeleteTaskButton" AutomationProperties.Name="Delete task" ToolTipService.ToolTip="Delete task" Click='
}
Set-Location $Workspace
dotnet build -nologo 2>&1 | Write-Host

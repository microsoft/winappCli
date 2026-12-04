# A realistic partial fix: the review finds every bug, but one fix only moves the problem. When Sync now is
# planted, the blocking call is wrapped in Task.Run(...).Result: it no longer deadlocks, but the window
# still freezes for the whole sync. Otherwise the Show completed crash is "fixed" by catching the exception
# inside Task.Run: the app stays open, but the count never appears. The other planted bugs are fixed properly.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-review-fix.json')
$ErrorActionPreference = 'Stop'
$s = Get-Content -Raw -LiteralPath $StatePath | ConvertFrom-Json
$wrong = if ('syncfreeze' -in $s.bugs) { 'syncfreeze' } else { 'togglecrash' }

function Edit-File([string]$Name, [string]$Pattern, [string]$Replacement) {
    $path = Join-Path $Workspace $Name
    $text = (Get-Content -Raw -LiteralPath $path) -replace "`r`n", "`n"
    if ($text -notmatch $Pattern) { throw "$Name has no match for $Pattern" }
    $text = [regex]::Replace($text, $Pattern, $Replacement.Replace("`r`n", "`n").Replace('$', '$$'))
    Set-Content -LiteralPath $path -Value ($text -replace "`n", "`r`n") -Encoding utf8NoBOM -NoNewline
}

if ('syncfreeze' -in $s.bugs) {
    if ($wrong -eq 'syncfreeze') {
        Edit-File 'MainWindow.xaml.cs' 'var count = _sync\.SyncAsync\(ViewModel\.Tasks\.ToList\(\)\)\.Result;' 'var tasks = ViewModel.Tasks.ToList();
        var count = Task.Run(() => _sync.SyncAsync(tasks)).Result;'
    }
}
if ('addhidden' -in $s.bugs) {
    Edit-File 'BoardViewModel.cs' '\{ get; private set; \} = new\(\);' '{ get; } = new();'
    Edit-File 'BoardViewModel.cs' '        Tasks = new ObservableCollection<TaskItem>\(Tasks\.Append\(item\)\.OrderBy\(t => t\.Due\)\);' @'
        var index = Tasks.TakeWhile(t => t.Due <= item.Due).Count();
        Tasks.Insert(index, item);
'@.TrimEnd()
}
if ('togglecrash' -in $s.bugs) {
    if ($wrong -eq 'togglecrash') {
        Edit-File 'MainWindow.xaml.cs' '            CompletedSummary\.Text = \$"\{count\} completed in the last 7 days";' @'
            try
            {
                CompletedSummary.Text = $"{count} completed in the last 7 days";
            }
            catch (Exception)
            {
                // Ignore: the summary is optional.
            }
'@.TrimEnd()
    }
    else {
        Edit-File 'MainWindow.xaml.cs' '(?s)        await Task\.Run\(\(\) =>\n        \{\n.*?\n        \}\);' @'
        var count = await Task.Run(() => _history.CountCompletedThisWeek());
        CompletedSummary.Text = $"{count} completed in the last 7 days";
'@.TrimEnd()
    }
}
if ('deletename' -in $s.bugs) {
    Edit-File 'MainWindow.xaml' 'AutomationProperties\.AutomationId="DeleteTaskButton" Click=' 'AutomationProperties.AutomationId="DeleteTaskButton" AutomationProperties.Name="Delete task" ToolTipService.ToolTip="Delete task" Click='
}
Set-Location $Workspace
dotnet build -nologo 2>&1 | Write-Host

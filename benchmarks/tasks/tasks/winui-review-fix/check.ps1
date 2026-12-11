param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\winui-review-fix.json')
Import-Module (Join-Path (Split-Path (Get-Module TaskCheck).Path) 'WinUICheck.psm1') -Force
$r = New-CheckResult -Task 'winui-review-fix'
$s = Read-TaskState $StatePath
$planted = @($s.bugs)

# Each feature's check is a detail when its bug was planted (the aggregate planted-bugs-fixed decides),
# and a guard when it wasn't (it worked before, so it must still work).
$results = [ordered]@{}
function Add-FeatureCheck([string]$Bug, [string]$Id, [bool]$Passed, [string]$Detail) {
    $results[$Bug] = $Passed
    if ($Bug -in $planted) { [void](Add-Check $r $Id $Passed "planted bug: $Detail") }
    else { [void](Add-Check $r $Id $Passed $Detail -Guard) }
}
function Complete-Fix {
    $missing = @($planted | Where-Object { -not $results[$_] })
    [void](Add-Check $r 'planted-bugs-fixed' (-not $missing.Count) ($(if ($missing.Count) { "still broken: $($missing -join ', ') (planted: $($planted -join ', '))" } else { "fixed: $($planted -join ', ')" })) -Required)
    Complete-CheckResult -Result $r -OutFile $OutFile
}

$project = Find-AppProject -Workspace $Workspace -Name 'TasksBoard'
if (-not $project) {
    [void](Add-Check $r 'builds' $false 'no TasksBoard project in the workspace' -Guard)
    Complete-Fix
    return
}
$run = Start-ProjectApp -Project $project.FullName
[void](Add-Check $r 'builds' $run.Build.Ok $run.Build.Detail -Guard)
$app = $run.App
$started = [bool]($app -and $app.Process)
[void](Add-Check $r 'starts' $started ($(if ($app) { $app.Detail } else { 'not started: the build failed' })) -Guard)
if (-not $started) {
    foreach ($b in 'deletename', 'addhidden', 'togglecrash', 'syncfreeze') { $results[$b] = $false }
    Complete-Fix
    return
}

if (-not ('BenchWin32' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class BenchWin32 {
    [DllImport("user32.dll")]
    public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, UIntPtr wParam, IntPtr lParam, uint flags, uint timeout, out UIntPtr result);
    [DllImport("user32.dll")]
    public static extern bool IsHungAppWindow(IntPtr hWnd);
}
'@
}
function Test-Responding($App) {
    # The window answers a no-op message within a second (SMTO_ABORTIFHUNG returns at once for a hung window).
    $App.Process.Refresh()
    if ($App.Process.HasExited) { return $false }
    $out = [UIntPtr]::Zero
    return [BenchWin32]::SendMessageTimeout($App.Hwnd, 0, [UIntPtr]::Zero, [IntPtr]::Zero, 2, 1000, [ref]$out) -ne [IntPtr]::Zero
}
function Get-ListItems($AppPid) {
    $list = Find-UiaElement -ProcessId $AppPid -AutomationId 'TaskList' -TimeoutSeconds 10
    if (-not $list) { return $null }
    $cond = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
    return , @($list.Element.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond))
}
function Get-ItemTitle($Item) {
    # The text a list row shows: its first text element, or the row's own name.
    $cond = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
    $text = $Item.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    if ($text -and $text.Current.Name) { return $text.Current.Name }
    return $Item.Current.Name
}
function Get-ListTitles($AppPid) {
    $items = Get-ListItems $AppPid
    if ($null -eq $items) { return $null }
    return , @($items | ForEach-Object { Get-ItemTitle $_ })
}
function Get-CountShown([string]$Text) {
    # The count in the summary, ignoring the "7 days" window it describes.
    $rest = [regex]::Replace([string]$Text, '(?i)\b7[\s-]*days?\b|\bseven[\s-]+days?\b|\b(a|one|this|last|past)\s+week\b', ' ')
    $m = [regex]::Match($rest, '\d+')
    if ($m.Success) { return [int]$m.Value }
    return $null
}
function Read-Outbox {
    # The titles Sync now sent, as SyncService writes them (a JSON list of titles, or of objects with a Title).
    $path = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'TasksBoard\outbox.json'
    if (-not (Test-Path -LiteralPath $path)) { return $null }
    try { $json = Get-Content -Raw -LiteralPath $path | ConvertFrom-Json } catch { return $null }
    return , @(@($json) | ForEach-Object { if ($_ -is [string]) { $_ } elseif ($_.PSObject.Properties['Title']) { [string]$_.Title } elseif ($_.PSObject.Properties['title']) { [string]$_.title } })
}
function Restart-App {
    Stop-AppWindow $script:app
    $script:app = Start-AppWindow -Exe $run.Exe
    return [bool]$script:app.Process
}

# Delete has a name a screen reader can announce, one that says what the button does.
$deleteWords = '(?i)delet|remov|eras|discard|trash'
$appPid = $app.Process.Id
$delete = Find-UiaElement -ProcessId $appPid -AutomationId 'DeleteTaskButton' -TimeoutSeconds 20
if (-not $delete) { $delete = @(Get-UiaElements -ProcessId $appPid | Where-Object { $_.ControlType -eq 'Button' -and $_.Name -match $deleteWords }) | Select-Object -First 1 }
$named = $delete -and $delete.Name -match $deleteWords
Add-FeatureCheck 'deletename' 'delete-button-named' ([bool]$named) "Delete button found: $([bool]$delete); its accessible name: '$(if ($delete) { $delete.Name })'"

# Adding a task shows it in the list.
$newTitle = "Bench task $(Get-Random -Minimum 1000 -Maximum 9999)"
$before = Get-ListTitles $appPid
$box = Find-UiaElement -ProcessId $appPid -AutomationId 'NewTaskBox' -TimeoutSeconds 5
$add = Find-UiaElement -ProcessId $appPid -AutomationId 'AddTaskButton' -TimeoutSeconds 5
$typed = $box -and (Invoke-UiaAction -Element $box -Action SetValue -Value $newTitle)
$clicked = $typed -and $add -and (Invoke-UiaAction -Element $add -Action Invoke)
$shown = $false; $after = $before
if ($clicked -and $null -ne $before) {
    $deadline = (Get-Date).AddSeconds(6)
    do {
        Start-Sleep -Milliseconds 400
        $after = Get-ListTitles $appPid
        $shown = $after -and $after.Count -eq $before.Count + 1 -and $newTitle -in $after
    } while (-not $shown -and (Get-Date) -lt $deadline)
}
Add-FeatureCheck 'addhidden' 'added-task-appears' ([bool]$shown) "tasks listed before: $(if ($null -ne $before) { $before.Count } else { 'no list' }); typed and Add invoked: $([bool]$clicked); listed after: $(if ($null -ne $after) { $after.Count }); '$newTitle' shown: $([bool]$shown)"

# Guard: selecting a task and pressing Delete removes that task and only that task. The task is one of the
# original tasks that is neither first nor last in the list nor the one just added, so a Delete that always
# removes the first, last or newest task fails.
$deleted = $false; $deleteDetail = 'no task to select'
$items = Get-ListItems $appPid
$titles = @(if ($items) { $items | ForEach-Object { Get-ItemTitle $_ } })
$index = @(for ($i = 1; $i -lt $titles.Count - 1; $i++) { if ($titles[$i] -ne $newTitle -and $titles[$i] -in @($s.titles)) { $i } }) | Select-Object -First 1
if ($items -and $items.Count -and $delete -and $null -eq $index) { $deleteDetail = "no original task between the first and last rows (listed: $($titles -join ' | '))" }
if ($items -and $items.Count -and $delete -and $null -ne $index) {
    $gone = $titles[$index]
    $kept = @($titles | Select-Object -Index (@(0..($titles.Count - 1)) | Where-Object { $_ -ne $index }))
    $selected = Invoke-UiaAction -Element $items[$index] -Action Select
    $pressed = $selected -and (Invoke-UiaAction -Element $delete -Action Invoke)
    $left = $titles
    $deadline = (Get-Date).AddSeconds(5)
    do {
        Start-Sleep -Milliseconds 400
        $left = Get-ListTitles $appPid
        $deleted = $null -ne $left -and $left.Count -eq $titles.Count - 1 -and $gone -notin $left -and -not @($kept | Where-Object { $_ -notin $left }).Count
    } while (-not $deleted -and (Get-Date) -lt $deadline)
    $deleteDetail = "selected '$gone': $selected; Delete invoked: $([bool]$pressed); tasks before: $($titles.Count), after: $(if ($null -ne $left) { $left.Count }); '$gone' still listed: $($null -ne $left -and $gone -in $left)"
}
[void](Add-Check $r 'delete-still-works' ([bool]$deleted) $deleteDetail -Guard)

# Show completed shows the count of recently completed tasks, and the app stays open.
$toggle = Find-UiaElement -ProcessId $appPid -AutomationId 'ShowCompletedToggle' -TimeoutSeconds 5
$toggled = $toggle -and (Invoke-UiaAction -Element $toggle -Action Toggle)
$summary = $null
if ($toggled) {
    $deadline = (Get-Date).AddSeconds(8)
    do {
        Start-Sleep -Milliseconds 500
        $app.Process.Refresh()
        if ($app.Process.HasExited) { break }
        $summary = Find-UiaElement -ProcessId $appPid -AutomationId 'CompletedSummary' -TimeoutSeconds 1
    } while (-not ($summary -and (Get-CountShown $summary.Name) -eq [int]$s.doneRecent) -and (Get-Date) -lt $deadline)
}
$alive = Test-AppAlive -App $app -Seconds 2
$shownCount = if ($summary) { Get-CountShown $summary.Name } else { $null }
$counted = $shownCount -eq [int]$s.doneRecent
Add-FeatureCheck 'togglecrash' 'completed-toggle-works' ($counted -and $alive) "toggled: $([bool]$toggled); summary shown: '$(if ($summary) { $summary.Name })' (count read: $shownCount, expected $($s.doneRecent)); app still running: $alive"

# Sync now keeps the window responsive while it syncs, sends the tasks on the board, and reports the result.
$syncOk = $false; $syncDetail = 'the app could not be restarted'
if ($alive -or (Restart-App)) {
    $appPid = $app.Process.Id
    $sync = Find-UiaElement -ProcessId $appPid -AutomationId 'SyncButton' -TimeoutSeconds 15
    $status = Find-UiaElement -ProcessId $appPid -AutomationId 'SyncStatus' -TimeoutSeconds 5
    $board = Get-ListTitles $appPid
    if ($sync -and $status -and $board) {
        $initial = $status.Name
        $outbox = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'TasksBoard\outbox.json'
        Remove-Item -LiteralPath $outbox -Force -ErrorAction SilentlyContinue
        # Invoke on another thread: a handler that blocks the UI thread would also block this call.
        # A window blocked inside Task.Run(...).Result still answers the no-op message (the wait pumps sent messages),
        # so the freeze is also measured by whether the status area is redrawn on screen while it syncs. The hung flag
        # and the PrintWindow capture are recorded in facts for review; they don't decide the result.
        $raised = Set-WindowAbove -Hwnd $app.Hwnd
        Start-Sleep -Milliseconds 300
        $area = $status.Element.Current.BoundingRectangle
        $screenBefore = Get-ScreenAreaHash $area
        $printBefore = Get-WindowAreaPrintHash -Hwnd $app.Hwnd -Rect $area
        $job = Start-ThreadJob -ScriptBlock { param($e) try { $e.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); 'invoked' } catch { "invoke failed: $($_.Exception.Message)" } } -ArgumentList $sync.Element
        $started = Get-Date
        $probes = 0; $missed = 0; $hung = 0; $frames = 0; $screenChanged = 0; $printChanged = 0; $uiaSlowest = 0; $uiaTexts = [System.Collections.Generic.List[string]]::new()
        $until = $started.AddSeconds([int]$s.syncSeconds + 2)
        while ((Get-Date) -lt $until) {
            $probes++
            if (-not (Test-Responding $app)) { $missed++ }
            if ([BenchWin32]::IsHungAppWindow($app.Hwnd)) { $hung++ }
            $t = ((Get-Date) - $started).TotalSeconds
            if ($t -ge 0.75 -and $t -le [int]$s.syncSeconds - 0.25) {
                $frames++
                $sh = Get-ScreenAreaHash $area; if ($screenBefore -and $sh -and $sh -ne $screenBefore) { $screenChanged++ }
                $ph = Get-WindowAreaPrintHash -Hwnd $app.Hwnd -Rect $area; if ($printBefore -and $ph -and $ph -ne $printBefore) { $printChanged++ }
                $sw = [System.Diagnostics.Stopwatch]::StartNew()
                $el = Find-UiaElement -ProcessId $appPid -AutomationId 'SyncStatus' -TimeoutSeconds 1
                $uiaSlowest = [Math]::Max($uiaSlowest, $sw.ElapsedMilliseconds)
                $txt = if ($el) { [string]$el.Name } else { '(no answer)' }
                if (-not $uiaTexts.Contains($txt)) { $uiaTexts.Add($txt) }
            }
            Start-Sleep -Milliseconds 250
        }
        if ($raised) { [void](Set-WindowAbove -Hwnd $app.Hwnd -Above $false) }
        $r.facts['syncSignals'] = [ordered]@{
            plantedFreeze = 'syncfreeze' -in $planted; wmNullMissed = $missed; probes = $probes; hungFlag = $hung; framesDuringSync = $frames
            screenCaptured = [bool]$screenBefore; screenChanged = $screenChanged; printCaptured = [bool]$printBefore; printChanged = $printChanged
            uiaSlowestMs = $uiaSlowest; uiaStatusTexts = @($uiaTexts)
        }
        $final = $null
        $inProgress = '(?i)\b(syncing|sending|uploading|in progress|working)\b|\.\.\.\s*$|…\s*$'
        if ($missed -le 1) {
            $deadline = (Get-Date).AddSeconds(10)
            do {
                $el = Find-UiaElement -ProcessId $appPid -AutomationId 'SyncStatus' -TimeoutSeconds 1
                $final = if ($el) { $el.Name } else { $null }
                if ($final -and $final -ne $initial -and $final -match '\d' -and $final -notmatch $inProgress) { break }
                Start-Sleep -Milliseconds 500
            } while ((Get-Date) -lt $deadline)
        }
        # A status that reports a failure doesn't count as a sync.
        # A status still saying it is syncing ("Syncing 4 tasks...") after the sync ended reports nothing finished.
        $reported = [bool]($final -and $final -ne $initial -and $final -match '\d' -and $final -notmatch $inProgress -and $final -notmatch '(?i)\b(fail|error|could not|couldn''t|unable)')
        $sent = Read-Outbox
        $sentAll = $null -ne $sent -and $sent.Count -eq $board.Count -and -not @($board | Where-Object { $_ -notin $sent }).Count
        # Frozen: the window stops answering, a UI Automation read stalls, or the app set a new status text that never
        # appeared on screen while it synced (the UI thread was blocked, so nothing redrew). In box validation every
        # responsive build redrew the status area in every capture during the sync.
        $textChanged = [bool]@($uiaTexts | Where-Object { $_ -and $_ -ne $initial -and $_ -ne '(no answer)' }).Count
        $noRedraw = $textChanged -and $screenBefore -and $frames -ge 2 -and $screenChanged -eq 0
        $frozen = $missed -gt 1 -or $uiaSlowest -ge 2000 -or $uiaTexts.Contains('(no answer)') -or $noRedraw
        $syncOk = -not $frozen -and $reported -and $sentAll
        $syncDetail = "window unresponsive in $missed of $probes checks, status area redrawn in $screenChanged of $frames screen captures (status set to: $(@($uiaTexts) -join ' / ')), slowest UI Automation read $uiaSlowest ms, during the $($s.syncSeconds) s sync; status before: '$initial', after: '$final'; outbox has the board's $($board.Count) tasks: $sentAll$(if ($null -ne $sent -and -not $sentAll) { " (outbox: $($sent -join ' | '))" } elseif ($null -eq $sent) { ' (no outbox written)' })"
        Stop-AppWindow $app
        Remove-Job $job -Force -ErrorAction SilentlyContinue
    }
    else { $syncDetail = "Sync now found: $([bool]$sync); status text found: $([bool]$status); task titles read: $([bool]$board)" }
}
Add-FeatureCheck 'syncfreeze' 'sync-stays-responsive' $syncOk $syncDetail
Stop-AppWindow $app
Stop-ProcessesUnder -Root (Split-Path $project.FullName)

$r.facts.planted = $planted -join ', '
Complete-Fix

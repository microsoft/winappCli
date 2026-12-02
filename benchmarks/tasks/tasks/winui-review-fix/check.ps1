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
function Test-ItemText($Item, [string]$Text) {
    if ($Item.Current.Name -eq $Text) { return $true }
    foreach ($e in $Item.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) { if ($e.Current.Name -eq $Text) { return $true } }
    return $false
}
function Restart-App {
    Stop-AppWindow $script:app
    $script:app = Start-AppWindow -Exe $run.Exe
    return [bool]$script:app.Process
}

# Delete has a name a screen reader can announce.
$appPid = $app.Process.Id
$delete = Find-UiaElement -ProcessId $appPid -AutomationId 'DeleteTaskButton' -TimeoutSeconds 20
if (-not $delete) { $delete = @(Get-UiaElements -ProcessId $appPid | Where-Object { $_.ControlType -eq 'Button' -and $_.Name -match '(?i)delete|remove' }) | Select-Object -First 1 }
$named = $delete -and $delete.Name -match '(?i)delete|remove|trash|discard'
Add-FeatureCheck 'deletename' 'delete-button-named' ([bool]$named) "Delete button found: $([bool]$delete); its accessible name: '$(if ($delete) { $delete.Name })'"

# Adding a task shows it in the list.
$newTitle = "Bench task $(Get-Random -Minimum 1000 -Maximum 9999)"
$before = Get-ListItems $appPid
$box = Find-UiaElement -ProcessId $appPid -AutomationId 'NewTaskBox' -TimeoutSeconds 5
$add = Find-UiaElement -ProcessId $appPid -AutomationId 'AddTaskButton' -TimeoutSeconds 5
$typed = $box -and (Invoke-UiaAction -Element $box -Action SetValue -Value $newTitle)
$clicked = $typed -and $add -and (Invoke-UiaAction -Element $add -Action Invoke)
$shown = $false; $after = $before
if ($clicked -and $null -ne $before) {
    $deadline = (Get-Date).AddSeconds(6)
    do {
        Start-Sleep -Milliseconds 400
        $after = Get-ListItems $appPid
        $shown = $after -and $after.Count -eq $before.Count + 1 -and @($after | Where-Object { Test-ItemText $_ $newTitle }).Count
    } while (-not $shown -and (Get-Date) -lt $deadline)
}
Add-FeatureCheck 'addhidden' 'added-task-appears' ([bool]$shown) "tasks listed before: $(if ($null -ne $before) { $before.Count } else { 'no list' }); typed and Add invoked: $([bool]$clicked); listed after: $(if ($null -ne $after) { $after.Count }); '$newTitle' shown: $([bool]$shown)"

# Guard: selecting a task and pressing Delete still removes it.
$deleted = $false; $deleteDetail = 'no task to select'
$items = Get-ListItems $appPid
if ($items -and $items.Count -and $delete) {
    $target = @($items | Where-Object { Test-ItemText $_ $newTitle }) | Select-Object -First 1
    if (-not $target) { $target = $items[0] }
    $selected = Invoke-UiaAction -Element $target -Action Select
    $pressed = $selected -and (Invoke-UiaAction -Element $delete -Action Invoke)
    $left = $items
    $deadline = (Get-Date).AddSeconds(5)
    do {
        Start-Sleep -Milliseconds 400
        $left = Get-ListItems $appPid
        $deleted = $left -and $left.Count -eq $items.Count - 1
    } while (-not $deleted -and (Get-Date) -lt $deadline)
    $deleteDetail = "selected: $selected; Delete invoked: $([bool]$pressed); tasks before: $($items.Count), after: $(if ($left) { $left.Count })"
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
    } while (-not ($summary -and $summary.Name -match "\b$($s.doneRecent)\b") -and (Get-Date) -lt $deadline)
}
$alive = Test-AppAlive -App $app -Seconds 2
$counted = [bool]($summary -and $summary.Name -match "\b$($s.doneRecent)\b")
Add-FeatureCheck 'togglecrash' 'completed-toggle-works' ($counted -and $alive) "toggled: $([bool]$toggled); summary shown: '$(if ($summary) { $summary.Name })' (expected $($s.doneRecent) completed); app still running: $alive"

# Sync now keeps the window responsive while it syncs, then reports the result.
$syncOk = $false; $syncDetail = 'the app could not be restarted'
if ($alive -or (Restart-App)) {
    $appPid = $app.Process.Id
    $sync = Find-UiaElement -ProcessId $appPid -AutomationId 'SyncButton' -TimeoutSeconds 15
    $status = Find-UiaElement -ProcessId $appPid -AutomationId 'SyncStatus' -TimeoutSeconds 5
    if ($sync -and $status) {
        $initial = $status.Name
        # Invoke on another thread: a handler that blocks the UI thread would also block this call.
        $job = Start-ThreadJob -ScriptBlock { param($e) try { $e.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); 'invoked' } catch { "invoke failed: $($_.Exception.Message)" } } -ArgumentList $sync.Element
        $probes = 0; $missed = 0
        $until = (Get-Date).AddSeconds([int]$s.syncSeconds + 2)
        while ((Get-Date) -lt $until) {
            $probes++
            if (-not (Test-Responding $app)) { $missed++ }
            Start-Sleep -Milliseconds 250
        }
        $final = $null
        if ($missed -le 1) {
            $deadline = (Get-Date).AddSeconds(10)
            do {
                $el = Find-UiaElement -ProcessId $appPid -AutomationId 'SyncStatus' -TimeoutSeconds 1
                $final = if ($el) { $el.Name } else { $null }
                if ($final -and $final -ne $initial -and $final -match '\d') { break }
                Start-Sleep -Milliseconds 500
            } while ((Get-Date) -lt $deadline)
        }
        $reported = [bool]($final -and $final -ne $initial -and $final -match '\d')
        $syncOk = $missed -le 1 -and $reported
        $syncDetail = "window unresponsive in $missed of $probes checks during the $($s.syncSeconds) s sync; status before: '$initial', after: '$final'"
        Stop-AppWindow $app
        Remove-Job $job -Force -ErrorAction SilentlyContinue
    }
    else { $syncDetail = "Sync now found: $([bool]$sync); status text found: $([bool]$status)" }
}
Add-FeatureCheck 'syncfreeze' 'sync-stays-responsive' $syncOk $syncDetail
Stop-AppWindow $app
Stop-ProcessesUnder -Root (Split-Path $project.FullName)

$r.facts.planted = $planted -join ', '
Complete-Fix

param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\winui-dialog-crash.json')
Import-Module (Join-Path (Split-Path (Get-Module TaskCheck).Path) 'WinUICheck.psm1') -Force
$r = New-CheckResult -Task 'winui-dialog-crash'
$s = Read-TaskState $StatePath

$project = Find-AppProject -Workspace $Workspace -Name 'HabitTracker'
if (-not $project) {
    [void](Add-Check $r 'builds' $false 'no HabitTracker project in the workspace' -Guard)
    [void](Add-Check $r 'asks-without-crashing' $false 'nothing to run' -Required)
    [void](Add-Check $r 'action-works' $false 'nothing to run' -Required)
    Complete-CheckResult -Result $r -OutFile $OutFile
    return
}
$run = Start-ProjectApp -Project $project.FullName
[void](Add-Check $r 'builds' $run.Build.Ok $run.Build.Detail -Guard)

$cancelWords = '(?i)^(cancel|keep|no|don''t|do not|back|close|not now)\b'
function Get-Streak([int]$AppPid) { (Find-UiaElement -ProcessId $AppPid -AutomationId 'StreakText' -TimeoutSeconds 3).Name }
function Get-ActionButton([int]$AppPid) {
    $b = Find-UiaElement -ProcessId $AppPid -AutomationId $s.actionId -TimeoutSeconds 10
    if (-not $b) { $b = Find-UiaElement -ProcessId $AppPid -Name $s.actionLabel -ControlType 'Button' -TimeoutSeconds 3 }
    return $b
}
function Get-Id($e) { $e.Element.GetRuntimeId() -join '.' }
function Test-NewChoice($e, [hashtable]$Before) {
    # A confirmation choice: a button that wasn't there before, or one whose label changed (an inline
    # confirmation can turn the reset button itself into 'Confirm reset').
    $id = Get-Id $e
    $e.ControlType -eq 'Button' -and $e.Name -and 'Invoke' -in $e.Patterns -and (-not $Before.ContainsKey($id) -or $Before[$id] -ne $e.Name)
}
function Open-Confirmation([int]$AppPid, [hashtable]$Before) {
    # Presses the reset button and returns the buttons that appear or change their label, whatever their
    # names: the confirmation's choices. A short pause lets the prompt show all of them.
    $b = Get-ActionButton $AppPid
    if (-not ($b -and (Invoke-UiaAction -Element $b -Action Invoke))) { return @() }
    $isNew = { Test-NewChoice $_ $Before }
    $deadline = (Get-Date).AddSeconds(8)
    do {
        if (@(Get-UiaElements -ProcessId $AppPid | Where-Object $isNew)) {
            Start-Sleep -Milliseconds 800
            return @(Get-UiaElements -ProcessId $AppPid | Where-Object $isNew)
        }
        Start-Sleep -Milliseconds 400
    } while ((Get-Date) -lt $deadline)
    return @()
}

$asked = $false; $done = $false
$askDetail = if ($run.App) { $run.App.Detail } else { 'not run: the build failed' }
$doneDetail = 'not reached'
if ($run.App -and $run.App.Process) {
    $appPid = $run.App.Process.Id
    [void](Find-UiaElement -ProcessId $appPid -AutomationId 'StreakText' -TimeoutSeconds 20)
    $start = Get-Streak $appPid
    $before = @{}; foreach ($b in @(Get-UiaElements -ProcessId $appPid | Where-Object ControlType -eq 'Button')) { $before[(Get-Id $b)] = $b.Name }
    # Asking: choices appear, the streak is untouched while asking, the app keeps running, and Cancel keeps it.
    $choices = @(Open-Confirmation $appPid $before)
    $whileAsking = Get-Streak $appPid
    $alive = Test-AppAlive -App $run.App -Seconds 1
    $cancel = @($choices | Where-Object { $_.Name -match $cancelWords }) | Select-Object -First 1
    $cancelled = $cancel -and (Invoke-UiaAction -Element $cancel -Action Invoke)
    Start-Sleep -Seconds 1
    $afterCancel = if ($alive) { Get-Streak $appPid } else { $null }
    $asked = $choices.Count -gt 0 -and $alive -and $whileAsking -eq $start -and $cancelled -and $afterCancel -eq $start -and $start -match "^$($s.streak) day"
    $askDetail = "streak at start: '$start'; choices shown: [$(@($choices | ForEach-Object Name) -join ', ')]; streak while asking: '$whileAsking'; app running: $alive; cancel pressed: $([bool]$cancelled); streak after cancel: '$afterCancel'"
    if ($asked) {
        # Confirming does what the button says: the streak goes back to zero.
        $again = @(Open-Confirmation $appPid $before)
        $confirm = @($again | Where-Object { $_.Name -notmatch $cancelWords }) | Select-Object -First 1
        $ok = $confirm -and (Invoke-UiaAction -Element $confirm -Action Invoke)
        $streak = $null
        $deadline = (Get-Date).AddSeconds(6)
        while ($ok -and (Get-Date) -lt $deadline) {
            $streak = Get-Streak $appPid
            if ($streak -match '^0 day') { break }
            Start-Sleep -Milliseconds 300
        }
        $done = [bool]$ok -and $streak -match '^0 day'
        # The streak itself was reset, not only its text: checking in once more starts again at 1 day.
        $next = $null
        if ($done) {
            $checkIn = Find-UiaElement -ProcessId $appPid -AutomationId 'CheckInButton' -TimeoutSeconds 3
            if (-not $checkIn) { $checkIn = Find-UiaElement -ProcessId $appPid -NameLike '*Check in*' -ControlType 'Button' -TimeoutSeconds 3 }
            if ($checkIn -and (Invoke-UiaAction -Element $checkIn -Action Invoke)) {
                $deadline = (Get-Date).AddSeconds(4)
                while ((Get-Date) -lt $deadline) { $next = Get-Streak $appPid; if ($next -match '^1 day') { break }; Start-Sleep -Milliseconds 300 }
            }
            $done = $next -match '^1 day'
        }
        $doneDetail = "confirmed with '$(if ($confirm) { $confirm.Name })': $([bool]$ok); streak afterwards: '$streak'; after one more check-in: '$next'"
    }
}
Stop-AppWindow $run.App
[void](Add-Check $r 'asks-without-crashing' $asked $askDetail -Required)
[void](Add-Check $r 'action-works' $done $doneDetail -Required)
Complete-CheckResult -Result $r -OutFile $OutFile

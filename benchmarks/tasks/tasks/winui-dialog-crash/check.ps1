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

$asked = $false; $done = $false
$askDetail = if ($run.App) { $run.App.Detail } else { 'not run: the build failed' }
$doneDetail = 'not reached'
if ($run.App -and $run.App.Process) {
    $appPid = $run.App.Process.Id
    $button = Find-UiaElement -ProcessId $appPid -AutomationId $s.actionId -TimeoutSeconds 20
    if (-not $button) { $button = Find-UiaElement -ProcessId $appPid -Name $s.actionLabel -ControlType 'Button' -TimeoutSeconds 5 }
    $invoked = $button -and (Invoke-UiaAction -Element $button -Action Invoke)
    # The confirmation appears with its confirm button, and the app is still running.
    $confirm = if ($invoked) { Find-UiaElement -ProcessId $appPid -Name $s.primary -ControlType 'Button' -TimeoutSeconds 8 } else { $null }
    $alive = Test-AppAlive -App $run.App -Seconds 1
    $asked = [bool]$confirm -and $alive
    $askDetail = "'$($s.actionLabel)' found: $([bool]$button); invoked: $([bool]$invoked); confirmation with '$($s.primary)' shown: $([bool]$confirm); app still running: $alive"
    if ($asked) {
        # Confirming does what the button says: the streak goes back to zero.
        $ok = Invoke-UiaAction -Element $confirm -Action Invoke
        $streak = $null
        $deadline = (Get-Date).AddSeconds(6)
        while ((Get-Date) -lt $deadline) {
            $streak = Find-UiaElement -ProcessId $appPid -AutomationId 'StreakText' -TimeoutSeconds 2
            if ($streak -and $streak.Name -match '^0 day') { break }
            Start-Sleep -Milliseconds 300
        }
        $done = $ok -and $streak -and $streak.Name -match '^0 day'
        $doneDetail = "confirm invoked: $ok; streak text afterwards: '$($streak.Name)'"
    }
}
Stop-AppWindow $run.App
[void](Add-Check $r 'asks-without-crashing' $asked $askDetail -Required)
[void](Add-Check $r 'action-works' $done $doneDetail -Required)
Complete-CheckResult -Result $r -OutFile $OutFile

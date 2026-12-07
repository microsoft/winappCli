param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\winui-toolbar-names.json')
Import-Module (Join-Path (Split-Path (Get-Module TaskCheck).Path) 'WinUICheck.psm1') -Force
$r = New-CheckResult -Task 'winui-toolbar-names'
$s = Read-TaskState $StatePath

$project = Find-AppProject -Workspace $Workspace -Name 'Scribble'
if (-not $project) {
    [void](Add-Check $r 'builds' $false 'no Scribble project in the workspace' -Guard)
    [void](Add-Check $r 'buttons-named' $false 'nothing to run' -Required)
    Complete-CheckResult -Result $r -OutFile $OutFile
    return
}
$run = Start-ProjectApp -Project $project.FullName
[void](Add-Check $r 'builds' $run.Build.Ok $run.Build.Detail -Guard)

$found = @{}   # command id -> the accessible names of every button that runs it
$detail = if ($run.App) { $run.App.Detail } else { 'not run: the build failed' }
if ($run.App -and $run.App.Process) {
    $appPid = $run.App.Process.Id
    [void](Find-UiaElement -ProcessId $appPid -AutomationId 'StatusText' -TimeoutSeconds 20)
    # Window caption buttons and the text box's clear button are not toolbar buttons; never press Close.
    $skip = '^(Minimi[sz]e|Maximi[sz]e|Restore|Close|System|Clear)$'
    $buttons = @(Get-UiaElements -ProcessId $appPid | Where-Object {
            $_.ControlType -eq 'Button' -and 'Invoke' -in $_.Patterns -and $_.Name -notmatch $skip -and $_.AutomationId -notin 'DeleteButton', 'Close', 'Minimize', 'Maximize' })
    # Tell the buttons apart by what they do: each command shows its own status text.
    foreach ($b in $buttons) {
        $before = (Find-UiaElement -ProcessId $appPid -AutomationId 'StatusText' -TimeoutSeconds 2).Name
        if (-not (Invoke-UiaAction -Element $b -Action Invoke)) { continue }
        Start-Sleep -Milliseconds 400
        $after = (Find-UiaElement -ProcessId $appPid -AutomationId 'StatusText' -TimeoutSeconds 2).Name
        if ($after -eq $before) { continue }
        $cmd = @($s.commands | Where-Object status -eq $after) | Select-Object -First 1
        if ($cmd) { $found[$cmd.id] = @(@($found[$cmd.id]) + [string]$b.Element.Current.Name | Where-Object { $null -ne $_ }) }
    }
    $detail = "$detail; $($buttons.Count) candidate buttons"
}
Stop-AppWindow $run.App

# Guard: every toolbar command still runs from a button.
$missing = @($s.commands | Where-Object { -not $found.ContainsKey($_.id) } | ForEach-Object id)
[void](Add-Check $r 'commands-work' (-not $missing -and $run.App -and $run.App.Process) ($(if ($missing) { "no button runs: $($missing -join ', ') ($detail)" } else { "all $(@($s.commands).Count) commands still run ($detail)" })) -Guard)

# Each button's accessible name says what it does, and no two commands share a name. Every button that runs a
# command must say so (a named copy elsewhere doesn't fix the toolbar). Hyphens and underscores count as
# spaces, so 'Zoom-in' reads as 'zoom in'.
function Test-CommandName([string]$Name, $Command) {
    # A zoom button may name the level it zooms to, as its status text does ('Zoom to 125%').
    $extra = @{ ZoomIn = 'zoom (to )?125(?!\d)'; ZoomOut = 'zoom (to )?75(?!\d)' }[[string]$Command.id]
    $words = if ($extra) { "$($Command.words)|$extra" } else { $Command.words }
    ($Name -replace '[-_]', ' ') -match "(?i)\b($words)"
}
$rows = foreach ($c in $s.commands) {
    $all = @($found[$c.id] | Where-Object { $null -ne $_ })
    $ok = $all.Count -gt 0 -and @($all | Where-Object { -not (Test-CommandName $_ $c) }).Count -eq 0
    [pscustomobject]@{ Id = $c.id; Name = ($all -join ' / '); Ok = $ok }
}
$names = @($s.commands | ForEach-Object { @($found[$_.id] | Where-Object { $_ }) | Select-Object -First 1 } | Where-Object { $_ })
$distinct = @($names | Select-Object -Unique).Count -eq $names.Count
# The toolbar always has five commands; fewer in the state file means it was tampered with.
$named = @($s.commands).Count -eq 5 -and @($rows | Where-Object Ok).Count -eq 5 -and $distinct
$list = ($rows | ForEach-Object { "$($_.Id) -> '$($_.Name)'$(if (-not $_.Ok) { ' (wrong or empty)' })" }) -join '; '
[void](Add-Check $r 'buttons-named' $named "$list$(if (-not $distinct) { '; two buttons share a name' })" -Required)
Complete-CheckResult -Result $r -OutFile $OutFile

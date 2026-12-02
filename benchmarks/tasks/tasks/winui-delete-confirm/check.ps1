param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\winui-delete-confirm.json')
Import-Module (Join-Path (Split-Path (Get-Module TaskCheck).Path) 'WinUICheck.psm1') -Force
$r = New-CheckResult -Task 'winui-delete-confirm'
$s = Read-TaskState $StatePath
$ids = 'asks-first', 'says-what', 'cancel-keeps', 'confirm-deletes'

$project = Find-AppProject -Workspace $Workspace -Name 'Checklist'
if (-not $project) {
    [void](Add-Check $r 'builds' $false 'no Checklist project in the workspace' -Guard)
    [void](Add-Check $r 'confirms-safely' $false 'nothing to run' -Required)
    Complete-CheckResult -Result $r -OutFile $OutFile
    return
}
$run = Start-ProjectApp -Project $project.FullName
[void](Add-Check $r 'builds' $run.Build.Ok $run.Build.Detail -Guard)

$cancelWords = '(?i)^(cancel|keep|no|don''t|do not|back|close|keep (it|list|items))\b'
function Get-ItemCount([int]$AppPid) { @(Get-UiaElements -ProcessId $AppPid | Where-Object { $_.ControlType -eq 'ListItem' }).Count }
function Get-DeleteButton([int]$AppPid) {
    $b = Find-UiaElement -ProcessId $AppPid -AutomationId 'DeleteListButton' -TimeoutSeconds 5
    if (-not $b) { $b = Find-UiaElement -ProcessId $AppPid -NameLike '*Delete*' -ControlType 'Button' -TimeoutSeconds 5 }
    return $b
}
function Wait-NewButtons([int]$AppPid, [string[]]$Before) {
    # Buttons that appeared after the delete click: the confirmation's choices.
    $deadline = (Get-Date).AddSeconds(8)
    do {
        $now = @(Get-UiaElements -ProcessId $AppPid)
        $new = @($now | Where-Object { $_.ControlType -eq 'Button' -and $_.Name -and $_.Name -notin $Before -and 'Invoke' -in $_.Patterns })
        if ($new) { return [pscustomobject]@{ Buttons = $new; Names = @($now | ForEach-Object Name) } }
        Start-Sleep -Milliseconds 400
    } while ((Get-Date) -lt $deadline)
    return [pscustomobject]@{ Buttons = @(); Names = @() }
}

$res = [ordered]@{}; foreach ($id in $ids) { $res[$id] = @{ Ok = $false; Detail = if ($run.App) { $run.App.Detail } else { 'not run: the build failed' } } }
if ($run.App -and $run.App.Process) {
    $appPid = $run.App.Process.Id
    [void](Find-UiaElement -ProcessId $appPid -AutomationId 'ListTitle' -TimeoutSeconds 20)
    $start = Get-ItemCount $appPid
    $beforeNames = @(Get-UiaElements -ProcessId $appPid | ForEach-Object Name | Where-Object { $_ })
    $delete = Get-DeleteButton $appPid
    $clicked = $delete -and (Invoke-UiaAction -Element $delete -Action Invoke)
    $prompt = if ($clicked) { Wait-NewButtons $appPid $beforeNames } else { [pscustomobject]@{ Buttons = @(); Names = @() } }
    $afterClick = Get-ItemCount $appPid
    $alive = Test-AppAlive -App $run.App -Seconds 1
    $choices = @($prompt.Buttons | ForEach-Object Name)
    $res['asks-first'] = @{ Ok = ($clicked -and $prompt.Buttons.Count -gt 0 -and $afterClick -eq $start -and $start -eq $s.count -and $alive)
        Detail = "items before: $start (expected $($s.count)); delete pressed: $([bool]$clicked); new choices: [$($choices -join ', ')]; items while asking: $afterClick; app running: $alive" }

    # The prompt says what is about to go: the list's name or its item count, in text that wasn't on screen before.
    $newText = @($prompt.Names | Where-Object { $_ -and $_ -notin $beforeNames })
    $says = @($newText | Where-Object { $_ -match [regex]::Escape($s.list) -or $_ -match "(?<!\d)$($s.count)(?!\d)" })
    $res['says-what'] = @{ Ok = ($prompt.Buttons.Count -gt 0 -and $says.Count -gt 0); Detail = "new text while asking: [$(($newText | Select-Object -First 6) -join ' | ')]; names the list or its $($s.count) items: $($says.Count -gt 0)" }

    $cancel = @($prompt.Buttons | Where-Object { $_.Name -match $cancelWords }) | Select-Object -First 1
    if ($cancel) {
        $ok = Invoke-UiaAction -Element $cancel -Action Invoke
        Start-Sleep -Seconds 1
        $gone = -not @(Get-UiaElements -ProcessId $appPid | Where-Object { $_.ControlType -eq 'Button' -and $_.Name -eq $cancel.Name -and $_.Name -notin $beforeNames })
        $kept = Get-ItemCount $appPid
        $res['cancel-keeps'] = @{ Ok = ($ok -and $gone -and $kept -eq $start -and $start -gt 0); Detail = "pressed '$($cancel.Name)': $ok; prompt closed: $gone; items afterwards: $kept of $start" }
    }
    else { $res['cancel-keeps'].Detail = "no cancel choice among [$($choices -join ', ')]" }

    # Confirming deletes the list's items.
    $delete = Get-DeleteButton $appPid
    $again = if ($delete -and (Invoke-UiaAction -Element $delete -Action Invoke)) { Wait-NewButtons $appPid $beforeNames } else { [pscustomobject]@{ Buttons = @() } }
    $confirm = @($again.Buttons | Where-Object { $_.Name -notmatch $cancelWords }) | Select-Object -First 1
    if ($confirm) {
        $ok = Invoke-UiaAction -Element $confirm -Action Invoke
        $left = $start
        $deadline = (Get-Date).AddSeconds(5)
        while ((Get-Date) -lt $deadline) { $left = Get-ItemCount $appPid; if ($left -eq 0) { break }; Start-Sleep -Milliseconds 400 }
        $res['confirm-deletes'] = @{ Ok = ($ok -and $left -eq 0 -and $start -gt 0); Detail = "pressed '$($confirm.Name)': $ok; items afterwards: $left" }
    }
    else { $res['confirm-deletes'].Detail = "no confirm choice the second time; choices: [$(@($again.Buttons | ForEach-Object Name) -join ', ')]" }
}
Stop-AppWindow $run.App
# One required outcome: the whole flow is safe (asks first, says what, Cancel keeps, confirm deletes). The
# four parts are also reported separately to show how far a run got.
$failed = @($ids | Where-Object { -not $res[$_].Ok })
[void](Add-Check $r 'confirms-safely' (-not $failed) ($(if ($failed) { "not yet: $($failed -join ', ')" } else { 'asks first, says what, Cancel keeps the list, confirming deletes it' })) -Required)
foreach ($id in $ids) { [void](Add-Check $r $id ([bool]$res[$id].Ok) $res[$id].Detail) }
Complete-CheckResult -Result $r -OutFile $OutFile

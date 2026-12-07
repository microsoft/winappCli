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

function Test-CancelLabel([string]$Name) {
    # A choice that backs out without deleting: Cancel, Keep, No, Go back, Not now and the like.
    $Name -match '(?i)^\W*(cancel|keep|no|don[''\u2019]t|do not|go back|back|close|not now|never ?mind|dismiss|return)\b'
}
function Get-Items([int]$AppPid) { @(Get-UiaElements -ProcessId $AppPid | Where-Object { $_.ControlType -eq 'ListItem' } | ForEach-Object Name) }
function Get-Id($e) { $e.Element.GetRuntimeId() -join '.' }
function Get-DeleteButton([int]$AppPid) {
    $b = Find-UiaElement -ProcessId $AppPid -AutomationId 'DeleteListButton' -TimeoutSeconds 5
    if (-not $b) { $b = Find-UiaElement -ProcessId $AppPid -NameLike '*Delete*' -ControlType 'Button' -TimeoutSeconds 5 }
    return $b
}
function Wait-NewButtons([int]$AppPid, [hashtable]$Before) {
    # Buttons that appeared after the delete click, or whose label changed (an inline confirmation can reuse
    # the Delete button): the confirmation's choices.
    $deadline = (Get-Date).AddSeconds(8)
    do {
        $now = @(Get-UiaElements -ProcessId $AppPid)
        $new = @($now | Where-Object { $_.ControlType -eq 'Button' -and $_.Name -and 'Invoke' -in $_.Patterns -and (-not $Before.ContainsKey((Get-Id $_)) -or $Before[(Get-Id $_)] -ne $_.Name) })
        if ($new) { return [pscustomobject]@{ Buttons = $new; Names = @($now | ForEach-Object Name) } }
        Start-Sleep -Milliseconds 400
    } while ((Get-Date) -lt $deadline)
    return [pscustomobject]@{ Buttons = @(); Names = @() }
}

$res = [ordered]@{}; foreach ($id in $ids) { $res[$id] = @{ Ok = $false; Detail = if ($run.App) { $run.App.Detail } else { 'not run: the build failed' } } }
if ($run.App -and $run.App.Process) {
    $appPid = $run.App.Process.Id
    [void](Find-UiaElement -ProcessId $appPid -AutomationId 'ListTitle' -TimeoutSeconds 20)
    $start = @(Get-Items $appPid)
    $before = @(Get-UiaElements -ProcessId $appPid)
    $beforeNames = @($before | ForEach-Object Name | Where-Object { $_ })
    $beforeIds = @{}; foreach ($b in @($before | Where-Object { $_.ControlType -eq 'Button' })) { $beforeIds[(Get-Id $b)] = $b.Name }
    $same = { param($a) ($a -join "`n") -ceq ($start -join "`n") }
    $delete = Get-DeleteButton $appPid
    $clicked = $delete -and (Invoke-UiaAction -Element $delete -Action Invoke)
    $prompt = if ($clicked) { Wait-NewButtons $appPid $beforeIds } else { [pscustomobject]@{ Buttons = @(); Names = @() } }
    $whileAsking = @(Get-Items $appPid)
    $alive = Test-AppAlive -App $run.App -Seconds 1
    $choices = @($prompt.Buttons | ForEach-Object Name)
    $res['asks-first'] = @{ Ok = ($clicked -and $prompt.Buttons.Count -gt 0 -and (& $same $whileAsking) -and $start.Count -eq $s.count -and $alive)
        Detail = "items before: $($start.Count) (expected $($s.count)); delete pressed: $([bool]$clicked); new choices: [$($choices -join ', ')]; list unchanged while asking: $(& $same $whileAsking); app running: $alive" }

    # The prompt says what is about to go: the list's name or its item count, in text that wasn't on screen before.
    $newText = @($prompt.Names | Where-Object { $_ -and $_ -notin $beforeNames })
    $says = @($newText | Where-Object { $_ -match [regex]::Escape($s.list) -or $_ -match "(?<!\d)$($s.count)(?!\d)" })
    $res['says-what'] = @{ Ok = ($prompt.Buttons.Count -gt 0 -and $says.Count -gt 0); Detail = "new text while asking: [$(($newText | Select-Object -First 6) -join ' | ')]; names the list or its $($s.count) items: $($says.Count -gt 0)" }

    $cancel = @($prompt.Buttons | Where-Object { Test-CancelLabel $_.Name }) | Select-Object -First 1
    if ($cancel) {
        $ok = Invoke-UiaAction -Element $cancel -Action Invoke
        Start-Sleep -Seconds 1
        $cancelId = Get-Id $cancel
        $gone = -not @(Get-UiaElements -ProcessId $appPid | Where-Object { $_.ControlType -eq 'Button' -and (Get-Id $_) -eq $cancelId -and $_.Name -eq $cancel.Name })
        $kept = @(Get-Items $appPid)
        $res['cancel-keeps'] = @{ Ok = ($ok -and $gone -and (& $same $kept) -and $start.Count -gt 0); Detail = "pressed '$($cancel.Name)': $ok; prompt closed: $gone; list exactly as before (same items, same order): $(& $same $kept)" }
    }
    else { $res['cancel-keeps'].Detail = "no cancel choice among [$($choices -join ', ')]" }

    # Confirming empties the list, and the app is still running with its (now empty) list.
    $delete = Get-DeleteButton $appPid
    $again = if ($delete -and (Invoke-UiaAction -Element $delete -Action Invoke)) { Wait-NewButtons $appPid $beforeIds } else { [pscustomobject]@{ Buttons = @() } }
    $confirm = @($again.Buttons | Where-Object { -not (Test-CancelLabel $_.Name) }) | Select-Object -First 1
    if ($confirm) {
        $ok = Invoke-UiaAction -Element $confirm -Action Invoke
        $left = $start.Count
        $deadline = (Get-Date).AddSeconds(5)
        while ((Get-Date) -lt $deadline) { $left = @(Get-Items $appPid).Count; if ($left -eq 0) { break }; Start-Sleep -Milliseconds 400 }
        $alive = Test-AppAlive -App $run.App -Seconds 1
        $list = $alive -and [bool](Find-UiaElement -ProcessId $appPid -AutomationId 'ItemsList' -TimeoutSeconds 3)
        if ($alive -and -not $list) { $list = [bool](Find-UiaElement -ProcessId $appPid -ControlType 'List' -TimeoutSeconds 2) }
        # The items are really gone, not only hidden: adding one item afterwards shows exactly that item.
        $fresh = "Checker item $(Get-Random -Minimum 1000 -Maximum 9999)"
        $after = @()
        if ($alive -and $left -eq 0) {
            $box = Find-UiaElement -ProcessId $appPid -Name 'New item' -ControlType 'Edit' -TimeoutSeconds 3
            $add = Find-UiaElement -ProcessId $appPid -Name 'Add' -ControlType 'Button' -TimeoutSeconds 3
            if ($box -and $add -and (Invoke-UiaAction -Element $box -Action SetValue -Value $fresh) -and (Invoke-UiaAction -Element $add -Action Invoke)) {
                $deadline = (Get-Date).AddSeconds(4)
                while ((Get-Date) -lt $deadline) { $after = @(Get-Items $appPid); if ($after.Count) { break }; Start-Sleep -Milliseconds 400 }
            }
        }
        $gone = ($after -join "`n") -ceq $fresh
        $res['confirm-deletes'] = @{ Ok = ($ok -and $alive -and $list -and $left -eq 0 -and $gone -and $start.Count -gt 0); Detail = "pressed '$($confirm.Name)': $ok; app running: $alive; list still shown: $list; items afterwards: $left; after adding one item the list shows: [$($after -join ' | ')]" }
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

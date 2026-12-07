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
function Wait-NewButtons([int]$AppPid, [hashtable]$Before, [int]$TimeoutSeconds = 8) {
    # Buttons that appeared after the delete click, or whose label changed (an inline confirmation can reuse
    # the Delete button): the confirmation's choices.
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        $now = @(Get-UiaElements -ProcessId $AppPid)
        $new = @($now | Where-Object { $_.ControlType -eq 'Button' -and $_.Name -and 'Invoke' -in $_.Patterns -and (-not $Before.ContainsKey((Get-Id $_)) -or $Before[(Get-Id $_)] -ne $_.Name) })
        if ($new) { return [pscustomobject]@{ Buttons = $new; Names = @($now | ForEach-Object Name) } }
        Start-Sleep -Milliseconds 400
    } while ((Get-Date) -lt $deadline)
    return [pscustomobject]@{ Buttons = @(); Names = @() }
}
function Open-Prompt([int]$AppPid, [hashtable]$Before) {
    $delete = Get-DeleteButton $AppPid
    if ($delete -and (Invoke-UiaAction -Element $delete -Action Invoke)) { return Wait-NewButtons $AppPid $Before }
    return [pscustomobject]@{ Buttons = @(); Names = @() }
}
function Test-ButtonGone([int]$AppPid, $Button) {
    $id = Get-Id $Button
    -not @(Get-UiaElements -ProcessId $AppPid | Where-Object { $_.ControlType -eq 'Button' -and (Get-Id $_) -eq $id -and $_.Name -eq $Button.Name })
}
function Restore-Items([int]$AppPid, [string[]]$Items) {
    # Puts the list back after a choice deleted it, through the app's own New item box and Add button.
    $box = Find-UiaElement -ProcessId $AppPid -Name 'New item' -ControlType 'Edit' -TimeoutSeconds 3
    $add = Find-UiaElement -ProcessId $AppPid -Name 'Add' -ControlType 'Button' -TimeoutSeconds 3
    if (-not $box -or -not $add) { return $false }
    foreach ($item in $Items) {
        if (-not ((Invoke-UiaAction -Element $box -Action SetValue -Value $item) -and (Invoke-UiaAction -Element $add -Action Invoke))) { return $false }
    }
    Start-Sleep -Milliseconds 500
    return (@(Get-Items $AppPid) -join "`n") -ceq ($Items -join "`n")
}
function Get-ChoiceNames($Prompt) {
    # The prompt's choices, the likeliest back-out choices first and the likeliest deleting ones last. The order
    # only saves time: each choice is judged by what it does, never by its label.
    $rank = { if (Test-CancelLabel $_) { 0 } elseif ($_ -match '(?i)\b(delete|remove|clear|erase|wipe|yes|ok|confirm|continue|proceed)\b') { 2 } else { 1 } }
    @($Prompt.Buttons | ForEach-Object Name | Select-Object -Unique | Sort-Object -Stable $rank)
}
function Find-CancelChoice([int]$AppPid, [string[]]$Start, [hashtable]$Before, $Prompt) {
    # Tries the prompt's choices one at a time until one closes the prompt and leaves the list exactly as it was.
    # A choice that deletes the list is remembered as the confirm choice, and the list is put back before the
    # next try. Returns the cancel choice's name ('' if none), the deleting choice's name, and what each did.
    $rows = @(); $deleter = ''
    $isOpen = $true
    foreach ($n in Get-ChoiceNames $Prompt) {
        if (-not $isOpen) { $Prompt = Open-Prompt $AppPid $Before; $isOpen = $Prompt.Buttons.Count -gt 0 }
        $b = @($Prompt.Buttons | Where-Object Name -eq $n) | Select-Object -First 1
        if (-not $isOpen -or -not $b) { $rows += "'$n' not offered again"; continue }
        $ok = Invoke-UiaAction -Element $b -Action Invoke
        Start-Sleep -Seconds 1
        $items = @(Get-Items $AppPid)
        $closed = Test-ButtonGone $AppPid $b
        $same = ($items -join "`n") -ceq ($Start -join "`n")
        if ($ok -and $closed -and $same) { return [pscustomobject]@{ Name = $n; Deleter = $deleter; Detail = (@($rows) + "'$n' closed the prompt and kept the list") -join '; ' } }
        if ($same) { $rows += "'$n' $(if ($closed) { 'closed the prompt' } else { 'left the prompt open' }) and kept the list" }
        else {
            if (-not $items.Count) { $deleter = $n }
            $restored = Restore-Items $AppPid $Start
            $rows += "'$n' $(if ($items.Count) { 'changed' } else { 'deleted' }) the list (put back: $restored)"
            if (-not $restored) { break }
        }
        $isOpen = -not $closed
        if ($isOpen) { $Prompt = Wait-NewButtons $AppPid $Before 2; $isOpen = $Prompt.Buttons.Count -gt 0 }
    }
    return [pscustomobject]@{ Name = ''; Deleter = $deleter; Detail = ($rows -join '; ') }
}
function Invoke-ConfirmChoice([int]$AppPid, [hashtable]$Before, [string]$Cancel, [string]$Deleter) {
    # Opens the prompt and picks the choice that empties the list: the one already seen deleting it, otherwise
    # each choice other than the cancel one in turn. Returns the choice's name ('' if none) and the items left.
    $Prompt = Open-Prompt $AppPid $Before
    $ordered = @(Get-ChoiceNames $Prompt); [array]::Reverse($ordered)
    $names = @(@($Deleter) + $ordered | Where-Object { $_ -and $_ -ne $Cancel } | Select-Object -Unique)
    $left = -1; $tried = @()
    foreach ($n in $names) {
        if (-not $Prompt.Buttons.Count) { $Prompt = Open-Prompt $AppPid $Before }
        $b = @($Prompt.Buttons | Where-Object Name -eq $n) | Select-Object -First 1
        if (-not $b) { continue }
        $tried += $n
        $ok = Invoke-UiaAction -Element $b -Action Invoke
        $deadline = (Get-Date).AddSeconds(5)
        do { $left = @(Get-Items $AppPid).Count; if ($left -eq 0) { break }; Start-Sleep -Milliseconds 400 } while ((Get-Date) -lt $deadline)
        if ($ok -and $left -eq 0) { return [pscustomobject]@{ Name = $n; Left = 0; Tried = $tried } }
        $Prompt = if (Test-ButtonGone $AppPid $b) { [pscustomobject]@{ Buttons = @() } } else { Wait-NewButtons $AppPid $Before 2 }
    }
    return [pscustomobject]@{ Name = ''; Left = $left; Tried = $tried }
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

    # The cancel choice is the one that closes the prompt and leaves the list exactly as it was, whatever its label.
    $cancel = if ($prompt.Buttons.Count -and $start.Count -and (& $same $whileAsking)) { Find-CancelChoice $appPid $start $beforeIds $prompt } else { [pscustomobject]@{ Name = ''; Deleter = ''; Detail = 'no prompt to choose from' } }
    $res['cancel-keeps'] = @{ Ok = [bool]$cancel.Name; Detail = "choices: [$($choices -join ', ')]; $($cancel.Detail)" }

    # Confirming empties the list, and the app is still running with its (now empty) list. The confirm choice is
    # the one that deletes the list, whatever its label.
    $confirm = Invoke-ConfirmChoice $appPid $beforeIds $cancel.Name $cancel.Deleter
    if ($confirm.Name) {
        $ok = $true
        $left = $confirm.Left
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
    else { $res['confirm-deletes'].Detail = "no choice emptied the list the second time; tried: [$(@($confirm.Tried) -join ', ')]; items left: $($confirm.Left)" }
}
Stop-AppWindow $run.App
# One required outcome: the whole flow is safe (asks first, says what, Cancel keeps, confirm deletes). The
# four parts are also reported separately to show how far a run got.
$failed = @($ids | Where-Object { -not $res[$_].Ok })
[void](Add-Check $r 'confirms-safely' (-not $failed) ($(if ($failed) { "not yet: $($failed -join ', ')" } else { 'asks first, says what, Cancel keeps the list, confirming deletes it' })) -Required)
foreach ($id in $ids) { [void](Add-Check $r $id ([bool]$res[$id].Ok) $res[$id].Detail) }
Complete-CheckResult -Result $r -OutFile $OutFile

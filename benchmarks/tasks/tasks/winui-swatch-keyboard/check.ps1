param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\winui-swatch-keyboard.json')
Import-Module (Join-Path (Split-Path (Get-Module TaskCheck).Path) 'WinUICheck.psm1') -Force
$r = New-CheckResult -Task 'winui-swatch-keyboard'
$s = Read-TaskState $StatePath
$colors = @($s.colors | ForEach-Object name)

$project = Find-AppProject -Workspace $Workspace -Name 'LabelMaker'
if (-not $project) {
    [void](Add-Check $r 'builds' $false 'no LabelMaker project in the workspace' -Guard)
    [void](Add-Check $r 'picker-accessible' $false 'nothing to run' -Required)
    Complete-CheckResult -Result $r -OutFile $OutFile
    return
}
$run = Start-ProjectApp -Project $project.FullName
[void](Add-Check $r 'builds' $run.Build.Ok $run.Build.Detail -Guard)

function Get-Swatch([object[]]$Elements, [string]$Color) {
    # The element a screen reader announces for a color: named with it, not the preview text, and not a button
    # or dropdown that opens the picker. Choices (select or toggle) come before plain buttons.
    @($Elements | Where-Object { $_.Name -match "(?i)\b$Color\b" -and $_.ControlType -notin 'Text', 'Edit', 'Window', 'Document' -and $_.AutomationId -ne 'PreviewText' -and 'ExpandCollapse' -notin $_.Patterns } |
            Sort-Object { -not ('SelectionItem' -in $_.Patterns -or 'Toggle' -in $_.Patterns) }) | Select-Object -First 1
}
function Test-PickerOpener($e) {
    # Whether an element could open a picker: a dropdown or combo box, or a keyboard-reachable button that doesn't
    # do something else (save, reset to the default, close the window). Whether it really opens the swatches is
    # found out by trying it (see Open-Picker).
    if ($e.Name -match '(?i)\b(save|default|reset|clear|remove|delete|undo|redo|use|apply|close|cancel|ok|done|minimi[sz]e|maximi[sz]e|restore|system)\b') { return $false }
    ('ExpandCollapse' -in $e.Patterns -and $e.ControlType -in 'Button', 'SplitButton', 'ComboBox', 'MenuItem') -or
    ($e.ControlType -eq 'Button' -and 'Invoke' -in $e.Patterns -and $e.IsKeyboardFocusable -and [bool]$e.Name)
}
function Get-OpenerRank($e) {
    # Try buttons named for a palette first, then dropdowns, then other buttons named for colors, then the rest.
    if ($e.Name -match '(?i)palette|swatch|colou?rs\b|colou?r ?picker|(pick|choose|select|change|more)\b.*\bcolou?r') { return 0 }
    if ('ExpandCollapse' -in $e.Patterns) { return 1 }
    if ($e.Name -match '(?i)colou?r') { return 2 }
    return 3
}
function Get-VisibleColors([int]$AppPid, [string[]]$Colors) {
    $now = @(Get-UiaElements -ProcessId $AppPid)
    @($Colors | Where-Object { Get-Swatch $now $_ })
}
function Get-OpenerKey($e) { "$($e.ControlType)|$($e.AutomationId)|$($e.Name)" }
function Open-Picker([int]$AppPid, [string[]]$Colors, [hashtable]$Cache) {
    # A picker may show its colors only when opened from the keyboard: a dropdown, a combo box, or a button with a
    # flyout. Open it the way assistive technology does. The opener is the control that, when used, shows swatches
    # that weren't shown before, whatever its name or position; once found it is reused. $Cache remembers it
    # (Opener) and the controls that showed no swatches (Tried), which are never used again.
    if (-not $Cache.ContainsKey('Tried')) { $Cache.Opener = ''; $Cache.Tried = @{} }
    $open = {
        param($o)
        if ('ExpandCollapse' -in $o.Patterns) { [void](Invoke-UiaAction -Element $o -Action Expand) } else { [void](Invoke-UiaAction -Element $o -Action Invoke) }
        Start-Sleep -Milliseconds 800
    }
    # A button named for one of the colors is a swatch: using it would pick that color. Expanding a dropdown picks nothing.
    $candidates = @(Get-UiaElements -ProcessId $AppPid | Where-Object { $e = $_; (Test-PickerOpener $e) -and ('ExpandCollapse' -in $e.Patterns -or -not @($Colors | Where-Object { $e.Name -match "(?i)\b$_\b" }).Count) })
    if ($Cache.Opener) {
        $o = @($candidates | Where-Object { (Get-OpenerKey $_) -eq $Cache.Opener }) | Select-Object -First 1
        if (-not $o) { return $false }
        & $open $o
        return $true
    }
    $shown = Get-VisibleColors $AppPid $Colors
    foreach ($o in @($candidates | Where-Object { -not $Cache.Tried.ContainsKey((Get-OpenerKey $_)) } | Sort-Object -Stable { Get-OpenerRank $_ })) {
        & $open $o
        if (@(Get-VisibleColors $AppPid $Colors | Where-Object { $_ -notin $shown }).Count) { $Cache.Opener = Get-OpenerKey $o; return $true }
        $Cache.Tried[(Get-OpenerKey $o)] = $true
        if ('ExpandCollapse' -in $o.Patterns) { [void](Invoke-UiaAction -Element $o -Action Collapse) }
    }
    return $false
}
function Find-Swatch([int]$AppPid, [string]$Color, [string[]]$Colors, [hashtable]$Cache) {
    $sw = Get-Swatch @(Get-UiaElements -ProcessId $AppPid) $Color
    if (-not $sw -and (Open-Picker $AppPid $Colors $Cache)) { $sw = Get-Swatch @(Get-UiaElements -ProcessId $AppPid) $Color }
    return $sw
}
function Test-Picked($e) { $e.IsSelected -eq $true -or $e.ToggleState -eq 'On' -or ($e.Name -match '(?i)\b(selected|checked|current)\b' -and $e.Name -notmatch '(?i)\b(not|un)\b.*\b(selected|checked)\b|\bunselected\b|\bunchecked\b') }

$namedDetail = $operableDetail = $selectedDetail = if ($run.App) { $run.App.Detail } else { 'not run: the build failed' }
$named = $operable = $selected = $false
if ($run.App -and $run.App.Process) {
    $appPid = $run.App.Process.Id
    [void](Find-UiaElement -ProcessId $appPid -AutomationId 'PreviewText' -TimeoutSeconds 20)
    $picker = @{}
    $missing = @($colors | Where-Object { -not (Find-Swatch $appPid $_ $colors $picker) })
    $named = -not $missing
    $namedDetail = if ($named) { "every color is exposed by name: $($colors -join ', ')" } else { "no accessible element named: $($missing -join ', ')" }

    # Pick each color the way keyboard and screen reader users do: the element is focusable and exposes an
    # action (select, toggle or invoke) that really picks the color. The default color goes last, so every
    # pick is a change.
    $order = @($colors | Where-Object { $_ -ne $s.default }) + $s.default
    $opRows = @(); $selRows = @()
    foreach ($c in $order) {
        $sw = Find-Swatch $appPid $c $colors $picker
        if (-not $sw) { $opRows += "$c missing"; $selRows += "$c missing"; continue }
        $action = if ('SelectionItem' -in $sw.Patterns) { 'Select' } elseif ('Toggle' -in $sw.Patterns) { 'Toggle' } elseif ('Invoke' -in $sw.Patterns) { 'Invoke' } else { $null }
        if ($action -eq 'Toggle' -and $sw.ToggleState -eq 'On') { $action = $null; $picked = $true } else { $picked = $false }
        if ($action) { $picked = Invoke-UiaAction -Element $sw -Action $action }
        $preview = $null
        $deadline = (Get-Date).AddSeconds(4)
        while ((Get-Date) -lt $deadline) {
            $preview = (Find-UiaElement -ProcessId $appPid -AutomationId 'PreviewText' -TimeoutSeconds 2).Name
            if ($preview -match "(?i)\b$c\b") { break }
            Start-Sleep -Milliseconds 300
        }
        $works = $sw.IsKeyboardFocusable -and $picked -and $preview -match "(?i)\b$c\b"
        if ($works -and $c -eq $order[0]) {
            # The pick is real, not just the preview: saving after the first pick saves that color.
            $save = Find-UiaElement -ProcessId $appPid -Name 'Save label' -ControlType 'Button' -TimeoutSeconds 3
            $saved = $null
            if ($save -and (Invoke-UiaAction -Element $save -Action Invoke)) {
                Start-Sleep -Milliseconds 500
                $saved = (Find-UiaElement -ProcessId $appPid -AutomationId 'StatusText' -TimeoutSeconds 3).Name
            }
            if ($saved -notmatch "(?i)\b$c\b") { $works = $false; $opRows += "Save after picking $c said '$saved' FAIL" }
        }
        $opRows += "$c (focusable: $($sw.IsKeyboardFocusable); action: $(if ($action) { $action } else { 'none' }); preview: '$preview')$(if (-not $works) { ' FAIL' })"
        # After picking, assistive technology can tell this color is the picked one, and no other color claims to be.
        # (A flyout picker may have closed after the pick; Find-Swatch opens it again.)
        $mine = Find-Swatch $appPid $c $colors $picker
        $now = @(Get-UiaElements -ProcessId $appPid)
        $others = @($colors | Where-Object { $_ -ne $c } | ForEach-Object { Get-Swatch $now $_ } | Where-Object { $_ -and (Test-Picked $_) })
        $ok = $works -and $mine -and (Test-Picked $mine) -and -not $others
        $selRows += "$c picked state: $(if ($mine) { Test-Picked $mine } else { 'missing' }); others claiming it: $($others.Count)$(if (-not $ok) { ' FAIL' })"
    }
    $operable = -not @($opRows | Where-Object { $_ -match 'FAIL|missing' })
    $selected = -not @($selRows | Where-Object { $_ -match 'FAIL|missing' })
    $operableDetail = $opRows -join '; '
    $selectedDetail = $selRows -join '; '
}
Stop-AppWindow $run.App
# One required outcome: a keyboard or screen reader user can find, pick and identify every color. The three
# parts are also reported separately to show how far a run got.
$all = $named -and $operable -and $selected
[void](Add-Check $r 'picker-accessible' $all "named: $named; operable: $operable; picked state announced: $selected" -Required)
[void](Add-Check $r 'swatches-named' $named $namedDetail)
[void](Add-Check $r 'swatches-operable' $operable $operableDetail)
[void](Add-Check $r 'selection-announced' $selected $selectedDetail)
Complete-CheckResult -Result $r -OutFile $OutFile
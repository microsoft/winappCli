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
    # The element a screen reader announces for a color: named with it, and not the preview text.
    @($Elements | Where-Object { $_.Name -match "(?i)\b$Color\b" -and $_.ControlType -notin 'Text', 'Edit', 'Window', 'Document' -and $_.AutomationId -ne 'PreviewText' }) | Select-Object -First 1
}
function Test-Picked($e) { $e.IsSelected -eq $true -or $e.ToggleState -eq 'On' -or ($e.Name -match '(?i)\b(selected|checked|current)\b' -and $e.Name -notmatch '(?i)\b(not|un)\b.*\b(selected|checked)\b|\bunselected\b|\bunchecked\b') }

$namedDetail = $operableDetail = $selectedDetail = if ($run.App) { $run.App.Detail } else { 'not run: the build failed' }
$named = $operable = $selected = $false
if ($run.App -and $run.App.Process) {
    $appPid = $run.App.Process.Id
    [void](Find-UiaElement -ProcessId $appPid -AutomationId 'PreviewText' -TimeoutSeconds 20)
    $els = @(Get-UiaElements -ProcessId $appPid)
    $missing = @($colors | Where-Object { -not (Get-Swatch $els $_) })
    $named = -not $missing
    $namedDetail = if ($named) { "every color is exposed by name: $($colors -join ', ')" } else { "no accessible element named: $($missing -join ', ')" }

    # Pick each color the way keyboard and screen reader users do: the element is focusable and exposes an
    # action (select, toggle or invoke) that really picks the color. The default color goes last, so every
    # pick is a change.
    $order = @($colors | Where-Object { $_ -ne $s.default }) + $s.default
    $opRows = @(); $selRows = @()
    foreach ($c in $order) {
        $sw = Get-Swatch @(Get-UiaElements -ProcessId $appPid) $c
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
        $now = @(Get-UiaElements -ProcessId $appPid)
        $mine = Get-Swatch $now $c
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

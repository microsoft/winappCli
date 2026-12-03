param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\winui-hidden-button.json')
Import-Module (Join-Path (Split-Path (Get-Module TaskCheck).Path) 'WinUICheck.psm1') -Force
$r = New-CheckResult -Task 'winui-hidden-button'
$s = Read-TaskState $StatePath

$project = Find-AppProject -Workspace $Workspace -Name 'Expenses'
if (-not $project) {
    [void](Add-Check $r 'builds' $false 'no Expenses project in the workspace' -Guard)
    [void](Add-Check $r 'export-usable' $false 'nothing to run' -Required)
    Complete-CheckResult -Result $r -OutFile $OutFile
    return
}
$run = Start-ProjectApp -Project $project.FullName
[void](Add-Check $r 'builds' $run.Build.Ok $run.Build.Detail -Guard)

function Wait-Status([int]$AppPid, [string]$Pattern) {
    $deadline = (Get-Date).AddSeconds(4)
    do {
        $t = (Find-UiaElement -ProcessId $AppPid -AutomationId 'StatusText' -TimeoutSeconds 2).Name
        if ($t -match $Pattern) { return $t }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $deadline)
    return $null
}

$usable = $false; $addOk = $false
$detail = $addDetail = if ($run.App) { $run.App.Detail } else { 'not run: the build failed' }
if ($run.App -and $run.App.Process) {
    $appPid = $run.App.Process.Id
    [void](Find-UiaElement -ProcessId $appPid -AutomationId 'ExpenseList' -TimeoutSeconds 20)
    Start-Sleep -Seconds 2   # the rows load shortly after start
    # Export is shown, on screen, not covered by anything, and exports the rows.
    $export = Find-UiaElement -ProcessId $appPid -AutomationId 'ExportButton' -TimeoutSeconds 5
    if (-not $export) { $export = Find-UiaElement -ProcessId $appPid -Name 'Export' -ControlType 'Button' -TimeoutSeconds 2 }
    if ($export) {
        $shown = $export.Rect -and $export.Rect.Width -ge 1 -and -not $export.IsOffscreen
        $onTop = $shown -and (Test-UiaHit -Element $export)
        $hitWhat = Get-LastUiaHit
        $status = if ($onTop -and (Invoke-UiaAction -Element $export -Action Invoke)) { Wait-Status $appPid "^Exported $($s.rowCount) expenses$" } else { $null }
        $usable = $shown -and $onTop -and [bool]$status
        $detail = "Export in the UI tree; shown: $shown; nothing on top of it: $onTop$(if (-not $onTop -and $hitWhat) { " (the point hits $hitWhat)" }); export ran: $([bool]$status)"
    }
    else { $detail = 'Export is not in the UI tree (collapsed or missing)' }

    # Guard: Add expense still shows and works.
    $add = Find-UiaElement -ProcessId $appPid -AutomationId 'AddButton' -TimeoutSeconds 5
    $addHit = $add -and (Test-UiaHit -Element $add)
    $addOk = $addHit -and (Invoke-UiaAction -Element $add -Action Invoke) -and [bool](Wait-Status $appPid '^New expense form opened$')
    $addDetail = "Add expense visible and working: $([bool]$addOk)$(if ($add -and -not $addHit) { " (not hit; the point hits $(Get-LastUiaHit))" })"
}
Stop-AppWindow $run.App
[void](Add-Check $r 'export-usable' $usable $detail -Required)
[void](Add-Check $r 'add-works' $addOk $addDetail -Guard)

# Guards on the rest of the window's behavior: the receipt drop target and the narrow layout still exist.
$xaml = (@(Get-ChildItem -LiteralPath $Workspace -Recurse -File -Filter '*.xaml' | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } |
            ForEach-Object { Get-Content -Raw -LiteralPath $_.FullName }) -join "`n")
$drop = $xaml -match 'AllowDrop="True"' -and $xaml -match '\bDrop="\w+"' -and $xaml -notmatch '<[^>]*AllowDrop="True"[^>]*IsHitTestVisible="False"|<[^>]*IsHitTestVisible="False"[^>]*AllowDrop="True"'
# Turning the drop target off from code also stops receipt drops, even though the XAML still declares it.
$code = (@(Get-ChildItem -LiteralPath $Workspace -Recurse -File -Filter '*.cs' | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } |
            ForEach-Object { Get-CSharpCode $_.FullName }) -join "`n")
$offInCode = [regex]::Matches($code, '(?i)\b(\w+)\s*\.\s*(IsHitTestVisible|AllowDrop)\s*=\s*false\b|\b(\w+)\s*\.\s*Visibility\s*=\s*Visibility\.Collapsed') |
    Where-Object { ($_.Groups[1].Value + $_.Groups[3].Value) -match '(?i)drop' }
$drop = $drop -and -not @($offInCode)
[void](Add-Check $r 'drop-target-kept' $drop "a drop target with AllowDrop and a Drop handler is still in the XAML, and no code turns its hit testing, drops or visibility off: $drop$(if (@($offInCode)) { " (code: $(@($offInCode | ForEach-Object Value) -join '; '))" })" -Guard)
# The wide layout still starts at a real window width (a threshold of 1 would make the narrow layout unreachable).
$widths = @([regex]::Matches($xaml, '<AdaptiveTrigger\s+MinWindowWidth="(\d+)"') | ForEach-Object { [int]$_.Groups[1].Value })
$narrow = $xaml -match 'Value="Collapsed"' -and @($widths | Where-Object { $_ -ge 320 -and $_ -le 1200 }).Count -gt 0
[void](Add-Check $r 'narrow-layout-kept' $narrow "the responsive layout that hides secondary actions in narrow windows is still there: $narrow" -Guard)

$r.facts.cause = $s.cause
Complete-CheckResult -Result $r -OutFile $OutFile

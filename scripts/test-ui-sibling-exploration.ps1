<#
.SYNOPSIS
Explicitly authorized, owned-window acceptance for sibling scroll discovery.
.DESCRIPTION
Prepared for a separate desktop authorization. Never run as part of offline tests.
#>
param(
    [Parameter(Mandatory)][string]$FixturePath,
    [Parameter(Mandatory)][string]$WinAppPath,
    [Parameter(Mandatory)][string]$ProbePath,
    [Parameter(Mandatory)][string]$OutputPath,
    [Parameter(Mandatory)][switch]$DesktopAuthorized,
    [ValidateSet('full', 'state-limit')][string]$Batch = 'full'
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $DesktopAuthorized) { throw 'Separate desktop authorization required.' }
function Confirm-SiblingCollection($Report, [string]$Batch) {
    if ($Report.initialObservation.tabs.Count -ne 0 -or $Report.initialObservation.scrollContainers.Count -ne 2 -or
        $Report.pages.Count -ne 1 -or @($Report.tabActions).Count -ne 0) { throw 'unexpected_initial_routes' }
    $scrolls = $Report.pages[0].scrolls
    if ($Batch -eq 'full') {
        if ($Report.stopReason -ne 'permitted_routes_exhausted' -or $Report.pages[0].status -ne 'collected' -or
            $scrolls.Count -ne 3 -or $Report.pages[0].lastObservation.scrollContainers.Count -ne 3 -or
            $Report.states -ne 13 -or $Report.actions -ne 10) { throw 'sibling_discovery_not_demonstrated' }
        if ([Math]::Abs($scrolls[1].result.originalScroll.percent - 50) -ge 0.01) { throw 'nonzero_original_position_not_demonstrated' }
    } elseif ($Report.stopReason -ne 'state_limit' -or $Report.states -ne 2 -or $Report.actions -ne 1 -or
        $scrolls.Count -ne 1 -or $Report.pages[0].unexploredScrollContainers.Count -ne 2) {
        throw 'global_state_budget_not_demonstrated'
    }
    foreach ($scroll in $scrolls) {
        if ($scroll.result.restoration.status -ne 'restored_scroll_position' -or
            [Math]::Abs($scroll.result.restoration.after.percent - $scroll.result.originalScroll.percent) -ge 0.01 -or
            @($scroll.result.actions | Where-Object status -NE 'applied').Count -ne 0) { throw 'unverified_scroll_restoration' }
        foreach ($state in $scroll.result.states) {
            if (-not $state.positionStable -or $state.captures.Count -ne 1 -or
                $state.captures[0].status -ne 'completed') { throw 'unverified_capture' }
        }
    }
}
. "$PSScriptRoot\UiExploration.ps1"
Initialize-UiExplorationGuard
foreach ($name in @('FixturePath', 'WinAppPath', 'ProbePath')) {
    Set-Variable $name (Resolve-Path -LiteralPath (Get-Variable $name -ValueOnly)).Path
}
if ([IO.Path]::GetFileName($FixturePath) -ne 'WinUiFixture.exe') { throw 'Owned fixture executable required.' }
if (Test-Path -LiteralPath $OutputPath) { throw 'Use a new OutputPath.' }
$foreground = [UiExplorationNative]::GetForegroundRoot().ToInt64()
if ($foreground -eq 0) { throw 'foreground_unavailable' }
$null = New-Item -ItemType Directory -Path $OutputPath
$OutputPath = (Resolve-Path -LiteralPath $OutputPath).Path
$app = $null
$startedTicks = 0L
$status = 'failed'
$failure = $null
$collection = $null
$previousWorkflow = $env:WINAPP_UI_WORKFLOW_ID
$env:WINAPP_UI_WORKFLOW_ID = [guid]::NewGuid().ToString('N')
try {
    $readyFile = Join-Path $OutputPath 'ready.json'
    $start = [Diagnostics.ProcessStartInfo]::new($FixturePath)
    $start.UseShellExecute = $false
    $start.WorkingDirectory = Split-Path $FixturePath -Parent
    foreach ($argument in @('--mode', 'sibling-scroll', '--ready-file', $readyFile)) { $start.ArgumentList.Add($argument) }
    $app = [Diagnostics.Process]::Start($start)
    $startedTicks = $app.StartTime.ToUniversalTime().Ticks
    $deadline = [datetime]::UtcNow.AddSeconds(25)
    while (-not (Test-Path -LiteralPath $readyFile)) {
        $app.Refresh()
        if ($app.HasExited -or $app.StartTime.ToUniversalTime().Ticks -ne $startedTicks -or $app.Path -ne $FixturePath) {
            throw 'target_changed'
        }
        if ([UiExplorationNative]::GetForegroundRoot().ToInt64() -ne $foreground) { throw 'foreground_changed' }
        if ([datetime]::UtcNow -ge $deadline) { throw 'fixture_startup_failed' }
        Start-Sleep -Milliseconds 100
    }
    $ready = Get-Content -LiteralPath $readyFile -Raw | ConvertFrom-Json
    if ($ready.ProcessId -ne $app.Id -or $ready.WindowHandle -le 0 -or $ready.OtherWindowHandle -ne 0) {
        throw 'unexpected_fixture_identity'
    }
    if ([UiExplorationNative]::GetForegroundRoot().ToInt64() -ne $foreground) { throw 'foreground_changed' }
    $states = if ($Batch -eq 'state-limit') { 2 } else { 24 }
    $collection = & "$PSScriptRoot\collect-ui-exploration.ps1" -ProbePath $ProbePath `
        -OutputPath (Join-Path $OutputPath 'automatic') -WindowHandle $ready.WindowHandle `
        -ProcessId $app.Id -ProcessStartedUtc $app.StartTime.ToUniversalTime() `
        -Consumers @(New-UiTreeStateConsumer -WinAppPath $WinAppPath) -MaxActions 12 -MaxStates $states -TimeoutSeconds 120
    $report = Get-Content -LiteralPath $collection.Report -Raw | ConvertFrom-Json
    Confirm-SiblingCollection $report $Batch
    $status = 'passed'
} catch {
    $failure = $_.Exception.Message
} finally {
    if ($null -ne $app) {
        $app.Refresh()
        if (-not $app.HasExited -and $app.StartTime.ToUniversalTime().Ticks -eq $startedTicks -and $app.Path -eq $FixturePath) {
            Stop-Process -Id $app.Id -Force
        }
        $app.Dispose()
    }
    try { $null = Invoke-UiExplorationProcess -File $WinAppPath -Arguments @('ui', 'yield', '--json') -Seconds 12 } catch {
        $status = 'failed'; $failure = "yield_failed; $failure"
    }
    $env:WINAPP_UI_WORKFLOW_ID = $previousWorkflow
    @{ status = $status; failure = $failure; batch = $Batch; collection = $collection
        limitations = @('Owned sibling-scroll fixture only; no tabs, nested scrolling or application-wide coverage.',
            'No screenshots or business input. The fixture adds content itself in response to direct scrolling.') } |
        ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $OutputPath 'result.json') -Encoding utf8
}
if ($status -ne 'passed') { throw $failure }
Write-Output "Passed $Batch; evidence: $OutputPath"

<#
.SYNOPSIS
Collects separate accessibility reports before and after bounded scrolling in an owned WinUI fixture.
.DESCRIPTION
Does not accept running app targets. Uses overlapping UIA ScrollPattern positions, never mouse/keyboard input or activation APIs.
The user-authorized fixture may become foreground through scrolling; other foreground changes stop collection.
Build time is excluded; fixture startup is limited to 30 seconds; TimeoutSeconds bounds collection afterward.
#>
param(
    [string]$WorkerPath,
    [string]$OutputPath,
    [ValidateSet('scroll', 'scroll-long', 'scroll-started', 'scroll-changing', 'scroll-stalled', 'scroll-hang')][string]$FixtureMode = 'scroll',
    [ValidateRange(0, 128)][int]$MaxScrollActions = 6,
    [ValidateRange(1, 120)][int]$TimeoutSeconds = 60
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot -Parent
if (-not $OutputPath) { $OutputPath = Join-Path $repoRoot "artifacts\a11y-scroll-$([guid]::NewGuid().ToString('N'))" }
if (Test-Path -LiteralPath $OutputPath) { throw 'OutputPath must not already exist.' }
$null = New-Item -ItemType Directory -Path $OutputPath
$OutputPath = (Resolve-Path -LiteralPath $OutputPath).Path
$architecture = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'ARM64' } else { 'x64' }
$fixtureBuild = Join-Path $OutputPath 'fixture'
dotnet build (Join-Path $repoRoot 'tests\accessibility\WinUiFixture\WinUiFixture.csproj') -c Debug "-p:Platform=$architecture" --artifacts-path $fixtureBuild --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw 'Fixture build failed.' }
if (-not $WorkerPath) {
    dotnet build (Join-Path $repoRoot 'src\winapp-CLI\WinApp.Accessibility.Worker\WinApp.Accessibility.Worker.csproj') -c Release --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'Worker build failed.' }
    $WorkerPath = Join-Path $repoRoot 'src\winapp-CLI\WinApp.Accessibility.Worker\bin\Release\net10.0-windows\WinApp.Accessibility.Worker.exe'
}
$WorkerPath = (Resolve-Path -LiteralPath $WorkerPath).Path
if (-not ('AccessibilityScrollNative' -as [type])) {
    Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class AccessibilityScrollNative {
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    public static IntPtr GetForegroundRoot() => GetAncestor(GetForegroundWindow(), 2);
}
'@
}

function Stop-Collection([string]$Reason) {
    $exception = [InvalidOperationException]::new($Reason)
    $exception.Data['A11yStopReason'] = $Reason
    throw $exception
}

function Confirm-Foreground([long]$Observed, [bool]$MayActivateOwnedFixture = $false) {
    if ($Observed -eq $foreground.ToInt64()) { return }
    if ($MayActivateOwnedFixture -and $Observed -eq $identity.WindowHandle) {
        $session.foregroundTransitions.Add(@{ actionIndex = $session.actions[-1].index; beforeRootHandle = $foreground.ToInt64(); afterRootHandle = $Observed; reason = 'authorized_owned_fixture_activation' })
        $script:foreground = [IntPtr]$Observed
        return
    }
    $session.foregroundChange = @{ expectedRootHandle = $foreground.ToInt64(); observedRootHandle = $Observed }
    Stop-Collection 'foreground_changed'
}

function Write-Session {
    $session.elapsedMilliseconds = $clock.ElapsedMilliseconds
    $jsonPath = Join-Path $OutputPath 'session.json'
    [IO.File]::WriteAllText("$jsonPath.tmp", ($session | ConvertTo-Json -Depth 20))
    Move-Item -LiteralPath "$jsonPath.tmp" -Destination $jsonPath -Force
    $rows = foreach ($state in $session.states) {
        $position = [Net.WebUtility]::HtmlEncode([string]$state.positionBeforeCapture)
        $status = [Net.WebUtility]::HtmlEncode([string]$state.scanStatus)
        "<tr><td>$($state.id)</td><td>$position%</td><td>$($state.positionAfterCapture)%</td><td>$($state.scrollBeforeCapture.viewSizePercent)%</td><td>$($state.positionStable)</td><td>$status</td><td><a href='$($state.id)/report.html'>HTML</a> | <a href='$($state.id)/report.json'>JSON</a> | <a href='$($state.id)/agent-guide.md'>Agent guide</a></td></tr>"
    }
    $actions = foreach ($action in $session.actions) {
        $after = if ($null -eq $action.afterPercent) { 'unknown' } else { "$($action.afterPercent)%" }
        "<li>Action $($action.index): $($action.direction); status $([Net.WebUtility]::HtmlEncode($action.status)); $($action.beforePercent)% to $after.</li>"
    }
    $reason = [Net.WebUtility]::HtmlEncode([string]$session.stopReason)
    $html = @"
<!doctype html><html lang="en"><meta charset="utf-8"><title>Overlapping scroll evidence</title>
<style>body{font:16px system-ui;max-width:1000px;margin:2em auto}table{border-collapse:collapse}th,td{border:1px solid #888;padding:.5em}</style>
<h1>Overlapping scroll evidence</h1><p>Owned WinUI fixture only. Stop reason: <strong>$reason</strong>. Exploration actions requested: $($session.actions.Count)/$MaxScrollActions. Collection budget: $TimeoutSeconds seconds; phase wait budget: at most 10 seconds. Position restoration has a separate 6-second wait budget, followed by owned subprocess cleanup. Compilation and startup are outside the collection budget.</p>
<p>Scrolling may activate this owned fixture, as authorized for this experiment. Other foreground changes stop collection. No keyboard or mouse input is sent.</p>
<p>Each row is a separate current-state scan. The initial viewport is retained before moving to the top. Down actions aim for 25% viewport overlap; position, view-size ratio, window dimensions and DPI must remain stable around capture. UIA element bounds are not assumed to be exact viewport dimensions. No top/bottom anchor IDs are required. Bottom observed after sampling from top: $($session.sampledFromTop -and $session.stopReason -eq 'reached_bottom'). This is not proof of complete content, nested-scroll, virtualized-data, tab, collapsed-region, whole-window or app coverage. Engine scope remains unverified.</p>
<p>Original position restoration: <strong>$([Net.WebUtility]::HtmlEncode($session.restoration.status))</strong>; $([Net.WebUtility]::HtmlEncode([string]$session.restoration.reason)). Only scroll percentage is checked, not pixel-exact content, focus or application-state restoration.</p>
<p>Read <a href="session.json">session.json</a>, then each state's JSON and agent guide. Cite both state directory and element ID. IDs, counts and label associations must not be merged across states. Reports can include business text and explicitly enabled window screenshots; no upload or further interaction is authorized.</p>
<table><thead><tr><th>State</th><th>Before</th><th>After</th><th>View size</th><th>Stable</th><th>Core status</th><th>Evidence</th></tr></thead><tbody>$($rows -join "`n")</tbody></table>
<h2>Action order</h2><ol>$($actions -join "`n")</ol></html>
"@
    [IO.File]::WriteAllText((Join-Path $OutputPath 'index.html'), $html)
}

function Invoke-Phase([string[]]$Arguments, [switch]$Cleanup) {
    if ($app.HasExited -or $app.StartTime.ToUniversalTime().Ticks -ne $startedTicks) { Stop-Collection 'target_changed' }
    Confirm-Foreground ([AccessibilityScrollNative]::GetForegroundRoot().ToInt64())
    $remaining = if ($Cleanup) { ($cleanupDeadline - [datetime]::UtcNow).TotalMilliseconds } else { $TimeoutSeconds * 1000 - $clock.ElapsedMilliseconds }
    if ($remaining -le 0) { Stop-Collection $(if ($Cleanup) { 'restoration_deadline' } else { 'session_deadline' }) }
    $start = [Diagnostics.ProcessStartInfo]::new($WorkerPath)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $child = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $child.StandardOutput.ReadToEndAsync()
        $stderr = $child.StandardError.ReadToEndAsync()
        if (-not $child.WaitForExit([int][Math]::Min(10000, $remaining))) {
            $child.Kill($true)
            $null = $child.WaitForExit(2000)
            if ($Cleanup) { Stop-Collection 'restoration_deadline' }
            if ($clock.ElapsedMilliseconds -ge $TimeoutSeconds * 1000) { Stop-Collection 'session_deadline' }
            Stop-Collection 'phase_timeout'
        }
        $result = [pscustomobject]@{ exitCode = $child.ExitCode; stdout = $stdout.GetAwaiter().GetResult() }
        $null = $stderr.GetAwaiter().GetResult()
        if ($Arguments[0] -eq '--fixture-scroll') { $session.lastProbe = $result.stdout | ConvertFrom-Json }
        $mayActivate = $Arguments.Count -ge 5 -and $Arguments[0] -eq '--fixture-scroll' -and $Arguments[4] -in @('down', 'top', 'restore')
        Confirm-Foreground ([AccessibilityScrollNative]::GetForegroundRoot().ToInt64()) $mayActivate
        if ($app.HasExited) { Stop-Collection 'target_changed' }
        return $result
    } finally {
        if (-not $child.HasExited) { $child.Kill($true); $null = $child.WaitForExit(2000) }
        $child.Dispose()
    }
}

function Confirm-ScrollState($Expected, $Actual, [switch]$IgnorePosition) {
    if ($null -eq $Actual -or $null -eq $Expected) { Stop-Collection 'scroll_probe_invalid' }
    if ([Math]::Abs($Expected.viewSizePercent - $Actual.viewSizePercent) -gt 0.0001 -or
        [Math]::Abs($Expected.windowWidth - $Actual.windowWidth) -gt 0.01 -or
        [Math]::Abs($Expected.windowHeight - $Actual.windowHeight) -gt 0.01 -or $Expected.dpi -ne $Actual.dpi) {
        Stop-Collection 'scroll_extent_changed'
    }
    if (-not $IgnorePosition -and [Math]::Abs($Expected.percent - $Actual.percent) -ge 0.01) {
        Stop-Collection 'scroll_position_changed'
    }
}

function Read-OrScroll([string]$Operation, $Expected = $null, [double]$Destination = 0, [switch]$Cleanup) {
    $arguments = @('--fixture-scroll', [string]$identity.WindowHandle, [string]$app.Id, [string]$startedTicks, $Operation)
    if ($session.containerRuntimeId) { $arguments += $session.containerRuntimeId }
    if ($Operation -ne 'read') {
        foreach ($value in @($Expected.percent, $Expected.viewSizePercent, $Expected.windowWidth, $Expected.windowHeight, $Expected.dpi)) {
            $arguments += [Convert]::ToString($value, [Globalization.CultureInfo]::InvariantCulture)
        }
        if ($Operation -eq 'restore') { $arguments += $Destination.ToString('R', [Globalization.CultureInfo]::InvariantCulture) }
    }
    $result = Invoke-Phase $arguments -Cleanup:$Cleanup
    $observation = $result.stdout | ConvertFrom-Json
    $session.lastProbe = $observation
    if ($result.exitCode -ne 0 -or $observation.status -ne 'available') {
        if ($observation.error -in @('foreground_changed', 'target_changed', 'fixture_container_changed', 'fixture_container_unavailable', 'direct_scroll_pattern_unavailable', 'scroll_position_unavailable', 'not_a_test_fixture', 'scroll_extent_changed', 'scroll_position_changed', 'scroll_extent_unavailable', 'scroll_not_settled', 'scroll_gap_observed', 'scroll_step_unobservable', 'no_progress')) {
            Stop-Collection $observation.error
        }
        Stop-Collection 'scroll_probe_unavailable'
    }
    if ($null -eq $observation.before -or $null -eq $observation.after -or
        $null -eq $observation.beforePercent -or $null -eq $observation.afterPercent -or
        $observation.target.processId -ne $app.Id -or $observation.target.windowHandle -ne $identity.WindowHandle -or
        ([datetime]$observation.target.processStartedUtc).ToUniversalTime().Ticks -ne $startedTicks) {
        Stop-Collection 'scroll_probe_invalid'
    }
    return $observation
}

function Restore-Scroll {
    if ($null -eq $session.originalScroll) { $session.restoration.reason = 'original_scroll_unavailable'; return }
    if ($null -ne $session.foregroundChange -or
        $session.stopReason -notin @('reached_bottom', 'action_limit', 'no_progress', 'session_deadline') -or
        @($session.actions | Where-Object status -EQ 'unknown').Count -gt 0) {
        $session.restoration.reason = 'boundary_or_uncertain_state'
        return
    }
    $script:cleanupDeadline = [datetime]::UtcNow.AddSeconds(6)
    try {
        $expected = $session.lastProbe.after
        $current = Read-OrScroll 'read' -Cleanup
        Confirm-ScrollState $expected $current.after
        Confirm-ScrollState $session.originalScroll $current.after -IgnorePosition
        $session.restoration.before = $current.after
        if ([Math]::Abs($current.after.percent - $session.originalScroll.percent) -lt 0.01) {
            $session.restoration.status = 'unchanged'
            $session.restoration.after = $current.after
        } else {
            $moved = Read-OrScroll 'restore' -Expected $current.after -Destination $session.originalScroll.percent -Cleanup
            Confirm-ScrollState $session.originalScroll $moved.after
            $session.restoration.status = 'restored_scroll_position'
            $session.restoration.after = $moved.after
        }
        $session.restoration.reason = $null
    } catch {
        $session.restoration.status = 'incomplete'
        $reason = $_.Exception.Data['A11yStopReason']
        $session.restoration.reason = if ($reason) { [string]$reason } else { 'restoration_failed' }
    }
}

$fixture = Join-Path $fixtureBuild 'bin\WinUiFixture\debug\WinUiFixture.exe'
$ready = Join-Path $OutputPath 'fixture-ready.json'
$start = [Diagnostics.ProcessStartInfo]::new($fixture)
$start.UseShellExecute = $false
$start.WorkingDirectory = Split-Path $fixture -Parent
foreach ($argument in @('--mode', $FixtureMode, '--ready-file', $ready)) { $start.ArgumentList.Add($argument) }
$app = [Diagnostics.Process]::Start($start)
$session = $null
$clock = [Diagnostics.Stopwatch]::new()
try {
    $readyDeadline = [datetime]::UtcNow.AddSeconds(30)
    while (-not (Test-Path -LiteralPath $ready)) {
        if ($app.HasExited -or [datetime]::UtcNow -gt $readyDeadline) { throw 'Fixture did not become ready.' }
        Start-Sleep -Milliseconds 100
    }
    $identity = Get-Content -LiteralPath $ready -Raw | ConvertFrom-Json
    if ($identity.ProcessId -ne $app.Id) { throw 'Unexpected fixture process identity.' }
    $startedTicks = $app.StartTime.ToUniversalTime().Ticks
    Start-Sleep -Seconds 2
    $foreground = [AccessibilityScrollNative]::GetForegroundRoot()
    $session = [ordered]@{
        schemaVersion = 1; status = 'running'; stopReason = $null
        scope = 'Owned fixture; one explicit vertical container; sampled current states only.'
        fixtureMode = $FixtureMode
        target = @{ processId = $app.Id; windowHandle = $identity.WindowHandle; processStartedUtc = $app.StartTime.ToUniversalTime() }
        containerRuntimeId = $null; lastProbe = $null; foregroundChange = $null; startedUtc = [datetime]::UtcNow; elapsedMilliseconds = 0
        limits = @{ maxScrollActions = $MaxScrollActions; collectionSeconds = $TimeoutSeconds; phaseSeconds = 10; startupSeconds = 30; restorationSeconds = 6 }
        originalScroll = $null; sampledFromTop = $false
        restoration = [ordered]@{ status = 'not_attempted'; reason = $null; before = $null; after = $null }
        states = [Collections.Generic.List[object]]::new()
        actions = [Collections.Generic.List[object]]::new()
        foregroundTransitions = [Collections.Generic.List[object]]::new()
        limitations = @(
            'Internal fixture-only experiment, not a public report contract or accessibility verdict.',
            'States are separate scans; no cross-state identity, unique-issue total or coverage union is inferred.',
            'Down uses a direct ScrollPattern action aiming for 25% viewport overlap; no mouse/wheel or ancestor fallback.',
            'Bottom reached is an observed ScrollPattern endpoint after top-down sampling, not proof of complete content, nested containers, virtualized data, tabs, expansion or complete app coverage.',
            'Changes to view-size ratio, viewport dimensions or DPI stop sampling; stable geometry does not prove asynchronous content finished loading.',
            'Original scroll percentage restoration has a separate bounded attempt; it cannot undo application effects or restore exact pixels/focus.',
            'A requested action may have taken effect when its subprocess times out; its outcome is unknown.',
            'Only scroll-time activation of this owned fixture is authorized. Foreground is sampled between phases, not continuously.',
            'Text and opt-in target-window screenshots can contain sensitive content. No automatic redaction or upload.'
        )
    }
    $clock.Start()
    Write-Session
    $position = Read-OrScroll 'read'
    $session.containerRuntimeId = $position.containerRuntimeId
    $session.originalScroll = $position.after
    while ($true) {
        Confirm-ScrollState $session.originalScroll $position.after -IgnorePosition
        $id = 'state-{0:D3}' -f $session.states.Count
        $directory = Join-Path $OutputPath $id
        $scan = Invoke-Phase @('--window', [string]$identity.WindowHandle, '--timeout-seconds', '8', '--output', $directory, '--include-screenshot')
        $reportPath = Join-Path $directory 'report.json'
        if ($scan.exitCode -ne 2 -or -not (Test-Path -LiteralPath $reportPath)) { Stop-Collection 'capture_failed' }
        $report = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
        $state = [ordered]@{
            id = $id; report = "$id\report.json"; capturedUtc = [datetime]::UtcNow
            positionBeforeCapture = $position.afterPercent; positionAfterCapture = $null; positionStable = $null
            scrollBeforeCapture = $position.after; scrollAfterCapture = $null
            scanStatus = $report.status; scopeStatus = $report.scopeStatus; engineCompleted = $report.engineCompleted
        }
        $session.states.Add($state)
        if ($session.actions.Count -gt 0) { $session.actions[-1].toState = $id }
        Write-Session
        if (-not $report.engineCompleted) { Stop-Collection 'capture_incomplete' }
        if ($report.target.processId -ne $app.Id -or $report.target.windowHandle -ne $identity.WindowHandle -or
            ([datetime]$report.target.processStartedUtc).ToUniversalTime().Ticks -ne $startedTicks) { Stop-Collection 'target_changed' }
        $position = Read-OrScroll 'read'
        $state.positionAfterCapture = $position.afterPercent
        $state.scrollAfterCapture = $position.after
        $state.positionStable = $false
        try {
            Confirm-ScrollState $state.scrollBeforeCapture $position.after
            $state.positionStable = $true
        } finally { Write-Session }
        if ($position.afterPercent -lt 0.01) { $session.sampledFromTop = $true }
        if ($session.sampledFromTop -and $position.afterPercent -ge 100) { Stop-Collection 'reached_bottom' }
        if ($session.actions.Count -ge $MaxScrollActions) { Stop-Collection 'action_limit' }
        $direction = if ($session.sampledFromTop) { 'down' } else { 'top' }
        $action = [ordered]@{
            index = $session.actions.Count; direction = $direction; fromState = $id; toState = $null
            requestedUtc = [datetime]::UtcNow; finishedUtc = $null; status = 'requested'
            beforePercent = $position.afterPercent; afterPercent = $null; before = $position.after; after = $null
        }
        $session.actions.Add($action)
        Write-Session
        $moved = Read-OrScroll $direction -Expected $position.after
        $action.finishedUtc = [datetime]::UtcNow
        $action.afterPercent = $moved.afterPercent
        $action.after = $moved.after
        if ([Math]::Abs($moved.beforePercent - $action.beforePercent) -ge 0.01 -or ($direction -eq 'down' -and $moved.afterPercent -lt $moved.beforePercent)) {
            Stop-Collection 'position_changed_before_action'
        }
        if ($direction -eq 'down' -and $moved.afterPercent -le $moved.beforePercent + 0.01) {
            $action.status = 'no_progress'
            Stop-Collection 'no_progress'
        }
        $action.status = 'applied'
        $position = $moved
        Write-Session
    }
} catch {
    if ($null -eq $session) { throw }
    $reason = $_.Exception.Data['A11yStopReason']
    $session.stopReason = if ($reason) { [string]$reason } else { 'harness_failed' }
    if ($session.stopReason -eq 'no_progress' -and $session.actions.Count -gt 0) {
        $session.actions[-1].status = 'no_progress'
        $session.actions[-1].after = $session.lastProbe.after
        $session.actions[-1].afterPercent = $session.lastProbe.afterPercent
        $session.actions[-1].finishedUtc = [datetime]::UtcNow
    }
    if (-not $reason) { Write-Warning $_.Exception.Message }
} finally {
    try {
        if ($null -ne $session) {
            foreach ($action in $session.actions) {
                if ($action.status -eq 'requested') { $action.status = 'unknown'; $action.finishedUtc = [datetime]::UtcNow }
            }
            Restore-Scroll
            $session.status = 'stopped'
            $clock.Stop()
            Write-Session
        }
    } finally {
        if (-not $app.HasExited) {
            $null = $app.CloseMainWindow()
            if (-not $app.WaitForExit(500)) { $app.Kill($true); $null = $app.WaitForExit(2000) }
        }
        $app.Dispose()
    }
}

if ($session.actions.Count -gt $MaxScrollActions) { throw 'Action limit exceeded.' }
foreach ($state in $session.states) {
    foreach ($file in @('report.json', 'report.html', 'agent-guide.md')) {
        if (-not (Test-Path -LiteralPath (Join-Path $OutputPath "$($state.id)\$file"))) { throw 'Saved state report is incomplete.' }
    }
}
if ($session.stopReason -eq 'reached_bottom') {
    $texts = foreach ($state in $session.states) {
        $saved = Get-Content -LiteralPath (Join-Path $OutputPath $state.report) -Raw | ConvertFrom-Json
        $saved.evidence.elements | Where-Object { $null -ne $_.textContent -and $_.textContent.status -eq 'available' } | ForEach-Object { $_.textContent.text }
    }
    $rows = if ($FixtureMode -eq 'scroll-long') { 24 } else { 6 }
    for ($index = 1; $index -le $rows; $index++) {
        if (('Scroll caption {0:D2}' -f $index) -notin $texts) { throw "Continuous sampling missed fixture row $index." }
    }
    if (-not $session.sampledFromTop -or $session.restoration.status -ne 'restored_scroll_position') {
        throw 'Top-down sampling or verified original-position restoration was not completed.'
    }
    if ($FixtureMode -eq 'scroll-started' -and ($session.originalScroll.percent -le 0 -or $session.actions[0].direction -ne 'top')) {
        throw 'The non-top initial state was not preserved before sampling from top.'
    }
} elseif ($session.stopReason -eq 'action_limit') {
    if ($session.actions.Count -ne $MaxScrollActions -or $session.states.Count -ne $MaxScrollActions + 1) { throw 'Action-limit checkpoint was not preserved.' }
} elseif ($session.stopReason -eq 'no_progress' -and $FixtureMode -eq 'scroll-stalled') {
    if ($session.actions.Count -ne 1 -or $session.states.Count -ne 1) { throw 'No-progress fixture did not stop after one attempt.' }
} elseif ($session.stopReason -eq 'scroll_extent_changed' -and $FixtureMode -eq 'scroll-changing') {
    if ($session.states.Count -ne 1 -or $session.actions.Count -ne 1 -or $session.restoration.status -ne 'not_attempted') { throw 'Changing extent was not stopped with its prior state retained.' }
} elseif ($session.stopReason -in @('phase_timeout', 'session_deadline') -and $FixtureMode -eq 'scroll-hang') {
    if ($session.states.Count -lt 1 -or $session.actions[-1].status -ne 'unknown') { throw 'Timeout did not preserve the earlier state and uncertain action.' }
} elseif ($session.stopReason -ne 'session_deadline') {
    throw "Collection stopped unexpectedly: $($session.stopReason). See session.json."
}
[pscustomobject]@{ Report = (Join-Path $OutputPath 'index.html'); StopReason = $session.stopReason; States = $session.states.Count; Actions = $session.actions.Count; Seconds = [Math]::Round($clock.Elapsed.TotalSeconds, 2) }

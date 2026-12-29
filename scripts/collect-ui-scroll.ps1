<#
.SYNOPSIS
Internal consumer-independent collection of bounded states in one authorized scroll container.
.DESCRIPTION
Consumers provide process specifications and validate their own output. This driver knows no scan engine or report schema. It never discovers targets, launches apps, or closes the supplied app.
#>
[CmdletBinding(DefaultParameterSetName = 'RuntimeId')]
param(
    [Parameter(Mandatory)][string]$ProbePath,
    [Parameter(Mandatory)][string]$OutputPath,
    [Parameter(Mandatory)][long]$WindowHandle,
    [Parameter(Mandatory)][int]$ProcessId,
    [Parameter(Mandatory)][datetime]$ProcessStartedUtc,
    [Parameter(Mandatory, ParameterSetName = 'RuntimeId')][string]$ContainerRuntimeId,
    [Parameter(Mandatory, ParameterSetName = 'Selector')][string]$ContainerSelector,
    [Parameter(Mandatory)][object[]]$Consumers,
    [ValidateSet('vertical', 'horizontal')][string]$Axis = 'vertical',
    [scriptblock]$StateGuard,
    [ValidateRange(0, 128)][int]$MaxScrollActions = 6,
    [ValidateRange(1, 120)][int]$TimeoutSeconds = 120,
    [ValidateRange(1, 120)][int]$CaptureTimeoutSeconds = 30,
    [ValidateRange(0, 30)][int]$StateCompletionReserveSeconds = 0
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProbePath = (Resolve-Path -LiteralPath $ProbePath).Path
if (Test-Path -LiteralPath $OutputPath) { throw 'OutputPath must not already exist.' }
if ($Consumers.Count -eq 0 -or @($Consumers.Name | Select-Object -Unique).Count -ne $Consumers.Count) { throw 'Unique consumers required.' }
foreach ($consumer in $Consumers) {
    if ($consumer.Name -notmatch '\A[a-z][a-z0-9-]{0,39}\z' -or
        $consumer.Prepare -isnot [scriptblock] -or $consumer.Validate -isnot [scriptblock]) { throw 'Invalid consumer.' }
}
$null = New-Item -ItemType Directory -Path $OutputPath
$OutputPath = (Resolve-Path -LiteralPath $OutputPath).Path
. "$PSScriptRoot\UiExploration.ps1"
Initialize-UiExplorationGuard
function Stop-Collection([string]$Reason) {
    $exception = [InvalidOperationException]::new($Reason)
    $exception.Data['UiExplorationStopReason'] = $Reason
    throw $exception
}
function Confirm-Foreground([long]$Observed, [bool]$MayActivateOwnedFixture = $false) {
    if ($Observed -eq $foreground.ToInt64()) { return }
    if ($MayActivateOwnedFixture -and $Observed -eq $identity.WindowHandle) {
        $session.foregroundTransitions.Add(@{ actionIndex = $session.actions[-1].index; beforeRootHandle = $foreground.ToInt64(); afterRootHandle = $Observed; reason = 'authorized_target_scroll_activation' })
        $script:foreground = [IntPtr]$Observed
        return
    }
    $session.foregroundChange = @{ expectedRootHandle = $foreground.ToInt64(); observedRootHandle = $Observed }
    Stop-Collection 'foreground_changed'
}
function Write-Session {
    $session.elapsedMilliseconds = $clock.ElapsedMilliseconds
    $jsonPath = Join-Path $OutputPath 'exploration.json'
    [IO.File]::WriteAllText("$jsonPath.tmp", ($session | ConvertTo-Json -Depth 30))
    Move-Item -LiteralPath "$jsonPath.tmp" -Destination $jsonPath -Force
    $rows = foreach ($state in $session.states) {
        $links = foreach ($capture in $state.captures) {
            foreach ($artifact in $capture.artifacts) {
                $relative = "$($state.id)/$($capture.name)/$artifact"
                "<a href='$([Net.WebUtility]::HtmlEncode($relative))'>$([Net.WebUtility]::HtmlEncode("$($capture.name)/$artifact"))</a>"
            }
        }
        "<tr><td>$($state.id)</td><td>$($state.positionBeforeCapture)%</td><td>$($state.positionAfterCapture)%</td><td>$($state.positionStable)</td><td>$($links -join ' | ')</td></tr>"
    }
    $actions = foreach ($action in $session.actions) {
        $after = if ($null -eq $action.afterPercent) { 'unknown' } else { "$($action.afterPercent)%" }
        "<li>$($action.direction): $($action.beforePercent)% to $after; $($action.status)</li>"
    }
    $html = @"
<!doctype html><html lang="en"><meta charset="utf-8"><title>UI state exploration</title>
<style>body{font:16px system-ui;max-width:1000px;margin:2em auto}td,th{border:1px solid #888;padding:.5em}table{border-collapse:collapse}</style>
<h1>UI state exploration</h1><p>Stop: $([Net.WebUtility]::HtmlEncode([string]$session.stopReason)).
One explicitly authorized container, at most $MaxScrollActions scroll actions. Down aims for 25% viewport overlap.
Bottom observed after sampling from top: $($session.sampledFromTop -and $session.stopReason -eq 'reached_bottom').
This is not complete app coverage. Stable geometry does not establish application readiness.</p>
<p>Restoration: $($session.restoration.status). Only scroll percentage, not exact pixels, focus or business state.
A supplied app is never closed. Other foreground changes stop collection; no focus is reclaimed.</p>
<p>Read <a href="exploration.json">exploration.json</a> and each consumer's own output. Consumers finish before the next movement.
Per-state IDs and findings must not be merged across states. Content and separately authorized screenshots can be sensitive; no upload or further interaction is authorized.</p>
<table><tr><th>State</th><th>Before</th><th>After</th><th>Stable</th><th>Consumer artifacts</th></tr>$($rows -join "`n")</table>
<ol>$($actions -join "`n")</ol></html>
"@
    [IO.File]::WriteAllText((Join-Path $OutputPath 'index.html'), $html)
}
function Invoke-Phase([string[]]$Arguments, [string]$Executable = $ProbePath, [switch]$Cleanup) {
    if ($app.HasExited -or $app.StartTime.ToUniversalTime().Ticks -ne $startedTicks) { Stop-Collection 'target_changed' }
    $guardDeadline = if ($Cleanup) { $cleanupDeadline } else { $null }
    if ($StateGuard) { $null = & $StateGuard $false $guardDeadline }
    Confirm-Foreground ([UiExplorationNative]::GetForegroundRoot().ToInt64())
    $remaining = if ($Cleanup) { ($cleanupDeadline - [datetime]::UtcNow).TotalMilliseconds } else { $TimeoutSeconds * 1000 - $clock.ElapsedMilliseconds }
    if ($remaining -le 0) { Stop-Collection $(if ($Cleanup) { 'restoration_deadline' } else { 'session_deadline' }) }
    $start = [Diagnostics.ProcessStartInfo]::new($Executable)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $child = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $child.StandardOutput.ReadToEndAsync()
        $stderr = $child.StandardError.ReadToEndAsync()
        $isProbe = $Executable -eq $ProbePath -and $Arguments.Count -ge 6 -and
            $Arguments[0] -in @('--scroll-window', '--scroll-horizontal-window', '--resolve-scroll-window')
        $mayActivate = $isProbe -and $Arguments[4] -in @('down', 'top', 'restore')
        $phaseLimit = if ($isProbe) { 10000 } else { ($CaptureTimeoutSeconds + 2) * 1000 }
        $phaseClock = [Diagnostics.Stopwatch]::StartNew()
        while (-not $child.WaitForExit(50)) {
            Confirm-Foreground ([UiExplorationNative]::GetForegroundRoot().ToInt64()) $mayActivate
            if ($app.HasExited -or $app.StartTime.ToUniversalTime().Ticks -ne $startedTicks) { Stop-Collection 'target_changed' }
            if ($phaseClock.ElapsedMilliseconds -ge [Math]::Min($phaseLimit, $remaining)) {
                if ($Cleanup) { Stop-Collection 'restoration_deadline' }
                if ($clock.ElapsedMilliseconds -ge $TimeoutSeconds * 1000) { Stop-Collection 'session_deadline' }
                Stop-Collection 'phase_timeout'
            }
        }
        $result = [pscustomobject]@{ exitCode = $child.ExitCode; stdout = $stdout.GetAwaiter().GetResult() }
        $null = $stderr.GetAwaiter().GetResult()
        if ($isProbe) { $session.lastProbe = $result.stdout | ConvertFrom-Json }
        Confirm-Foreground ([UiExplorationNative]::GetForegroundRoot().ToInt64()) $mayActivate
        if ($app.HasExited) { Stop-Collection 'target_changed' }
        if ($StateGuard) { $null = & $StateGuard $mayActivate $guardDeadline }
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
        [Math]::Abs($Expected.windowHeight - $Actual.windowHeight) -gt 0.01 -or $Expected.dpi -ne $Actual.dpi) { Stop-Collection 'scroll_extent_changed' }
    if (-not $IgnorePosition -and [Math]::Abs($Expected.percent - $Actual.percent) -ge 0.01) { Stop-Collection 'scroll_position_changed' }
}
function Read-OrScroll([string]$Operation, $Expected = $null, [double]$Destination = 0, [switch]$Cleanup) {
    $resolve = -not $session.containerRuntimeId
    if ($resolve -and $Operation -ne 'read') { Stop-Collection 'scroll_container_unavailable' }
    if ($resolve -and $Axis -eq 'horizontal') { Stop-Collection 'horizontal_requires_discovered_identity' }
    $prefix = if ($resolve) { '--resolve-scroll-window' } elseif ($Axis -eq 'horizontal') { '--scroll-horizontal-window' } else { '--scroll-window' }
    $container = if ($resolve) { $ContainerSelector } else { $session.containerRuntimeId }
    $arguments = @($prefix, [string]$identity.WindowHandle, [string]$app.Id, [string]$startedTicks, $Operation, $container)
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
        if ($observation.error -in @('foreground_changed', 'target_changed', 'scroll_container_changed', 'scroll_container_missing', 'scroll_identity_ambiguous',
            'scroll_container_unavailable', 'direct_scroll_pattern_unavailable', 'scroll_position_unavailable', 'scroll_extent_changed',
            'scroll_position_changed', 'scroll_extent_unavailable', 'scroll_not_settled', 'scroll_gap_observed', 'scroll_step_unobservable', 'no_progress')) {
            Stop-Collection $observation.error
        }
        Stop-Collection 'scroll_probe_unavailable'
    }
    if ($null -eq $observation.before -or $null -eq $observation.after -or
        $null -eq $observation.beforePercent -or $null -eq $observation.afterPercent -or
        -not $observation.containerRuntimeId -or
        (-not $resolve -and $observation.containerRuntimeId -ne $session.containerRuntimeId) -or
        $observation.target.processId -ne $app.Id -or $observation.target.windowHandle -ne $identity.WindowHandle -or
        ([datetime]$observation.target.processStartedUtc).ToUniversalTime().Ticks -ne $startedTicks) { Stop-Collection 'scroll_probe_invalid' }
    return $observation
}
function Restore-Scroll {
    if ($null -eq $session.originalScroll) { $session.restoration.reason = 'original_scroll_unavailable'; return }
    if ($null -ne $session.foregroundChange -or
        $session.stopReason -notin @('reached_bottom', 'action_limit', 'no_progress', 'session_deadline', 'evidence_unavailable') -or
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
        $reason = $_.Exception.Data['UiExplorationStopReason']
        $session.restoration.reason = if ($reason) { [string]$reason } else { 'restoration_failed' }
    }
}
function Invoke-StateConsumers($State, $Position) {
    foreach ($consumer in $Consumers) {
        $context = @{ id = $State.id; directory = (Join-Path $OutputPath "$($State.id)\$($consumer.Name)"); target = $session.target; timeoutSeconds = $CaptureTimeoutSeconds }
        $capture = [ordered]@{ name = $consumer.Name; status = 'unknown'; artifacts = @(); data = $null }
        $State.captures.Add($capture)
        Write-Session
        $validated = Invoke-UiStateConsumer $consumer $context {
            param($executable, $arguments)
            Invoke-Phase -Executable $executable -Arguments $arguments
        }
        $capture.data = $validated.Data
        $capture.artifacts = @($validated.Artifacts)
        $capture.status = 'completed'
        Write-Session
        $Position = Read-OrScroll 'read'
        $State.positionAfterCapture = $Position.afterPercent
        $State.scrollAfterCapture = $Position.after
        Confirm-ScrollState $State.scrollBeforeCapture $Position.after
    }
    return $Position
}

$app = Get-Process -Id $ProcessId
$startedTicks = $ProcessStartedUtc.ToUniversalTime().Ticks
$identity = @{ WindowHandle = $WindowHandle }
$foreground = [UiExplorationNative]::GetForegroundRoot()
$clock = [Diagnostics.Stopwatch]::StartNew()
$session = [ordered]@{
    schemaVersion = 1; status = 'running'; stopReason = $null
    target = @{ processId = $app.Id; windowHandle = $WindowHandle; processStartedUtc = $ProcessStartedUtc.ToUniversalTime() }
    containerRuntimeId = $ContainerRuntimeId; lastProbe = $null; foregroundChange = $null
    startedUtc = [datetime]::UtcNow; elapsedMilliseconds = 0
    limits = @{ maxScrollActions = $MaxScrollActions; collectionSeconds = $TimeoutSeconds; captureSeconds = $CaptureTimeoutSeconds; probeSeconds = 10; restorationSeconds = 6 }
    originalScroll = $null; sampledFromTop = $false
    restoration = [ordered]@{ status = 'not_attempted'; reason = $null; before = $null; after = $null }
    states = [Collections.Generic.List[object]]::new()
    actions = [Collections.Generic.List[object]]::new()
    foregroundTransitions = [Collections.Generic.List[object]]::new()
}
try {
    if ($foreground -eq [IntPtr]::Zero) { Stop-Collection 'foreground_unavailable' }
    if ($app.HasExited -or $app.StartTime.ToUniversalTime().Ticks -ne $startedTicks) { Stop-Collection 'target_changed' }
    Write-Session
    $position = Read-OrScroll 'read'
    $session.containerRuntimeId = $position.containerRuntimeId
    $session.originalScroll = $position.after
    while ($true) {
        if ($TimeoutSeconds - $clock.Elapsed.TotalSeconds -le $StateCompletionReserveSeconds) { Stop-Collection 'session_deadline' }
        Confirm-ScrollState $session.originalScroll $position.after -IgnorePosition
        $id = 'state-{0:D3}' -f $session.states.Count
        $state = [ordered]@{
            id = $id; capturedUtc = [datetime]::UtcNow
            positionBeforeCapture = $position.afterPercent; positionAfterCapture = $null; positionStable = $false
            scrollBeforeCapture = $position.after; scrollAfterCapture = $null
            captures = [Collections.Generic.List[object]]::new()
        }
        $session.states.Add($state)
        if ($session.actions.Count -gt 0) { $session.actions[-1].toState = $id }
        Write-Session
        $position = Invoke-StateConsumers $state $position
        $state.positionStable = $true
        Write-Session
        if ($position.afterPercent -lt 0.01) { $session.sampledFromTop = $true }
        if ($session.sampledFromTop -and $position.afterPercent -ge 100) { Stop-Collection 'reached_bottom' }
        if ($session.actions.Count -ge $MaxScrollActions) { Stop-Collection 'action_limit' }
        if ($StateCompletionReserveSeconds -gt 0 -and
            $TimeoutSeconds - $clock.Elapsed.TotalSeconds -le $StateCompletionReserveSeconds + 3) { Stop-Collection 'session_deadline' }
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
        if ([Math]::Abs($moved.beforePercent - $action.beforePercent) -ge 0.01 -or
            ($direction -eq 'down' -and $moved.afterPercent -lt $moved.beforePercent)) { Stop-Collection 'position_changed_before_action' }
        if ($direction -eq 'down' -and $moved.afterPercent -le $moved.beforePercent + 0.01) {
            $action.status = 'no_progress'
            Stop-Collection 'no_progress'
        }
        $action.status = 'applied'
        $position = $moved
        Write-Session
    }
} catch {
    $reason = $_.Exception.Data['UiExplorationStopReason']
    $session.stopReason = if ($reason) { [string]$reason } else { 'consumer_or_driver_failed' }
    if (-not $reason) {
        $session.driverError = @{ id = $_.FullyQualifiedErrorId; line = $_.InvocationInfo.ScriptLineNumber; source = $_.InvocationInfo.ScriptName }
    }
    if ($session.stopReason -eq 'no_progress' -and $session.actions.Count -gt 0) {
        $session.actions[-1].status = 'no_progress'
        $session.actions[-1].after = $session.lastProbe.after
        $session.actions[-1].afterPercent = $session.lastProbe.afterPercent
        $session.actions[-1].finishedUtc = [datetime]::UtcNow
    }
} finally {
    try {
        foreach ($action in $session.actions) {
            if ($action.status -eq 'requested') { $action.status = 'unknown'; $action.finishedUtc = [datetime]::UtcNow }
        }
        Restore-Scroll
        $session.status = 'stopped'
        $clock.Stop()
        Write-Session
    } finally { $app.Dispose() }
}
[pscustomobject]@{ Report = (Join-Path $OutputPath 'index.html'); StopReason = $session.stopReason; States = $session.states.Count; Actions = $session.actions.Count; Seconds = [Math]::Round($clock.Elapsed.TotalSeconds, 2) }

<#
.SYNOPSIS
Internal bounded discovery of standard tabs and vertical and horizontal scroll containers in one authorized window.
.DESCRIPTION
No page, ready-marker or container selectors. Only standard tab selection and direct scrolling are permitted.
Observations after structural settling do not establish business readiness or complete application coverage.
#>
param(
    [Parameter(Mandatory)][string]$ProbePath,
    [Parameter(Mandatory)][string]$OutputPath,
    [Parameter(Mandatory)][long]$WindowHandle,
    [Parameter(Mandatory)][int]$ProcessId,
    [Parameter(Mandatory)][datetime]$ProcessStartedUtc,
    [Parameter(Mandatory)][object[]]$Consumers,
    [ValidateRange(0, 128)][int]$MaxActions = 12,
    [ValidateRange(1, 128)][int]$MaxStates = 24,
    [ValidateRange(1, 120)][int]$TimeoutSeconds = 120
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\UiExploration.ps1"
Initialize-UiExplorationGuard
if (Test-Path -LiteralPath $OutputPath) { throw 'OutputPath must not already exist.' }
if ($Consumers.Count -eq 0 -or @($Consumers.Name | Select-Object -Unique).Count -ne $Consumers.Count) { throw 'Unique consumers required.' }
foreach ($consumer in $Consumers) {
    if ($consumer.Name -notmatch '\A[a-z][a-z0-9-]{0,39}\z' -or
        $consumer.Prepare -isnot [scriptblock] -or $consumer.Validate -isnot [scriptblock]) { throw 'Invalid consumer.' }
}
$null = New-Item -ItemType Directory -Path $OutputPath
$auto = @{
    output = (Resolve-Path -LiteralPath $OutputPath).Path
    probe = (Resolve-Path -LiteralPath $ProbePath).Path
    app = (Get-Process -Id $ProcessId)
    target = @{ processId = $ProcessId; windowHandle = $WindowHandle; processStartedUtc = $ProcessStartedUtc.ToUniversalTime() }
    ticks = $ProcessStartedUtc.ToUniversalTime().Ticks
    foreground = [UiExplorationNative]::GetForegroundRoot().ToInt64()
    clock = [Diagnostics.Stopwatch]::StartNew()
    group = $null; currentTab = $null; initialTab = $null; original = $null
    actions = 0; states = 0; sequence = 0; cleanup = $false; cleanupDeadline = $null; restorationDeadline = $null; safeToRestore = $true
    consumers = $Consumers; maxActions = $MaxActions; maxStates = $MaxStates; seconds = $TimeoutSeconds
    visitedTabs = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    session = [ordered]@{
        status = 'running'; coverage = 'partial'; stopReason = $null; target = $null
        initialObservation = $null; lastObservation = $null; unexploredTabs = @()
        pages = [Collections.Generic.List[object]]::new()
        tabActions = [Collections.Generic.List[object]]::new()
        restoration = @{ status = 'not_attempted'; reason = $null }
        limits = @{ actions = $MaxActions; states = $MaxStates; seconds = $TimeoutSeconds; restorationSeconds = 6 }
        elapsedMilliseconds = 0; actions = 0; states = 0
        limitations = @('One window; at most one standard tab selection group; no nested scrolling.',
            'Only discovered standard tabs and direct vertical and horizontal scrolling. No arbitrary buttons, forms or unknown-window navigation.',
            'Runtime identities are valid only while rediscovery matches. Recreated or ambiguous routes stop rather than guess.',
            'Structural settling is not business readiness; only observed states are collected.',
            'Restoration covers verified tab selection and scroll percentages, not business state or focus.')
    }
}
$auto.session.target = $auto.target
function Stop-Auto([string]$Reason) {
    $exception = [InvalidOperationException]::new($Reason)
    $exception.Data['UiExplorationStopReason'] = $Reason
    throw $exception
}
function Save-Auto {
    $auto.session.elapsedMilliseconds = $auto.clock.ElapsedMilliseconds
    $auto.session.actions = $auto.actions
    $auto.session.states = $auto.states
    if ($auto.session.lastObservation) {
        $auto.session.unexploredTabs = @($auto.session.lastObservation.tabs |
            Where-Object { -not $auto.visitedTabs.Contains($_.runtimeId) } |
            ForEach-Object { @{ runtimeId = $_.runtimeId; groupId = $_.groupId
                reason = if ($_.available) { 'not_visited' } else { 'unavailable' } } })
    }
    $path = Join-Path $auto.output 'exploration.json'
    [IO.File]::WriteAllText("$path.tmp", ($auto.session | ConvertTo-Json -Depth 40))
    Move-Item -LiteralPath "$path.tmp" -Destination $path -Force
}
function Assert-AutoTarget([bool]$MayActivate = $false) {
    if ($auto.cleanup) {
        if ([datetime]::UtcNow -ge $auto.cleanupDeadline) { Stop-Auto 'restoration_deadline' }
    } elseif ($auto.clock.Elapsed.TotalSeconds -ge $auto.seconds) { Stop-Auto 'session_deadline' }
    $auto.app.Refresh()
    if ($auto.app.HasExited -or $auto.app.StartTime.ToUniversalTime().Ticks -ne $auto.ticks) { Stop-Auto 'target_changed' }
    [uint32]$owner = 0
    $null = [UiExplorationNative]::GetWindowThreadProcessId([IntPtr]$auto.target.windowHandle, [ref]$owner)
    if ($owner -ne $auto.target.processId) { Stop-Auto 'target_changed' }
    $current = [UiExplorationNative]::GetForegroundRoot().ToInt64()
    if ($current -eq 0) { Stop-Auto 'foreground_unavailable' }
    if ($MayActivate -and $current -eq $auto.target.windowHandle) { $auto.foreground = $current }
    if ($current -ne $auto.foreground) { Stop-Auto 'foreground_changed' }
}
function Invoke-AutoProcess([string]$Executable, [string[]]$Arguments, [bool]$MayActivate = $false, [int[]]$Expected = @(0)) {
    Assert-AutoTarget
    $remaining = if ($auto.cleanup) { ($auto.cleanupDeadline - [datetime]::UtcNow).TotalSeconds }
        else { $auto.seconds - $auto.clock.Elapsed.TotalSeconds }
    $limit = [Math]::Max(1, [Math]::Min(10, [Math]::Ceiling($remaining)))
    $auto.sequence++
    $prefix = Join-Path $auto.output ('phase-{0:D4}' -f $auto.sequence)
    $event = @{ exitCode = $null; outcome = 'unknown' }
    $text = Invoke-UiExplorationProcess -File $Executable -Arguments $Arguments -Prefix $prefix -Seconds $limit `
        -Guard { param($allowed) Assert-AutoTarget $allowed } -MayActivateTarget:$MayActivate -Expected $Expected -Event $event
    @{ exitCode = $event.exitCode; stdout = $text }
}
function Invoke-AutoProbe([string[]]$Operation = @('--discover-window'), [bool]$MayActivate = $false) {
    $arguments = @($Operation[0], [string]$auto.target.windowHandle, [string]$auto.target.processId, [string]$auto.ticks)
    if ($Operation.Count -gt 1) { $arguments += $Operation[1..($Operation.Count - 1)] }
    $reply = (Invoke-AutoProcess $auto.probe $arguments $MayActivate @(0, 2)).stdout | ConvertFrom-Json
    if ($reply.status -ne 'available') { Stop-Auto $reply.error }
    if ($reply.target.processId -ne $auto.target.processId -or $reply.target.windowHandle -ne $auto.target.windowHandle -or
        ([datetime]$reply.target.processStartedUtc).ToUniversalTime().Ticks -ne $auto.ticks -or $null -eq $reply.snapshot) {
        Stop-Auto 'exploration_probe_invalid'
    }
    $auto.session.lastObservation = $reply.snapshot
    $reply
}
function Confirm-AutoRoute($Snapshot, [switch]$AllowPendingSelection) {
    if ($auto.original -and ($Snapshot.rootRuntimeId -ne $auto.original.rootRuntimeId -or
        $Snapshot.width -ne $auto.original.width -or $Snapshot.height -ne $auto.original.height -or
        $Snapshot.dpi -ne $auto.original.dpi)) { Stop-Auto 'window_identity_or_geometry_changed' }
    $groups = @($Snapshot.tabs | ForEach-Object groupId | Select-Object -Unique)
    if ($groups.Count -gt 1) { Stop-Auto 'multiple_tab_groups_unsupported' }
    if ($auto.group) {
        if ($groups.Count -ne 1 -or $groups[0] -ne $auto.group) { Stop-Auto 'tab_group_changed' }
        $selected = @($Snapshot.tabs | Where-Object selected)
        if ($selected.Count -ne 1) { Stop-Auto 'tab_selection_ambiguous' }
        if (-not $AllowPendingSelection -and $selected[0].runtimeId -ne $auto.currentTab) { Stop-Auto 'tab_selection_changed' }
    } elseif ($auto.original -and $groups.Count) { Stop-Auto 'tab_group_changed' }
}
function Get-AutoSettled {
    $previous = $null
    for ($poll = 0; $poll -lt 12; $poll++) {
        $snapshot = (Invoke-AutoProbe).snapshot
        Confirm-AutoRoute $snapshot -AllowPendingSelection
        $selected = @($snapshot.tabs | Where-Object selected)
        if ((-not $auto.group -or ($selected.Count -eq 1 -and $selected[0].runtimeId -eq $auto.currentTab)) -and
            $previous -and $snapshot.structure -ceq $previous.structure) { return $snapshot }
        $previous = $snapshot
        Start-Sleep -Milliseconds 150
    }
    Stop-Auto 'structure_not_settled'
}
function Select-AutoTab([string]$Destination) {
    $before = Get-AutoSettled
    Confirm-AutoRoute $before
    $action = [ordered]@{ from = $auto.currentTab; to = $Destination; status = 'unknown'; restoration = $auto.cleanup }
    $auto.session.tabActions.Add($action)
    Save-Auto
    if (-not $auto.cleanup) { $auto.actions++ }
    $reply = Invoke-AutoProbe @('--select-tab-window', $auto.group, $auto.currentTab, $Destination) $true
    if (-not $reply.actionApplied) { Stop-Auto 'tab_action_unverified' }
    $auto.currentTab = $Destination
    $null = Get-AutoSettled
    $action.status = 'applied'
    Save-Auto
}
function Confirm-AutoScrollRoute([bool]$AllowedActivation, $RestorationDeadline = $null) {
    $wasCleanup = $auto.cleanup
    $previousDeadline = $auto.cleanupDeadline
    try {
        if ($RestorationDeadline) {
            $auto.cleanup = $true
            $auto.cleanupDeadline = [datetime]$RestorationDeadline
            if ($auto.cleanupDeadline -gt [datetime]::UtcNow.AddSeconds(6)) { Stop-Auto 'restoration_deadline' }
            if ($auto.clock.Elapsed.TotalSeconds -ge $auto.seconds) {
                if (-not $auto.restorationDeadline) { $auto.restorationDeadline = $auto.cleanupDeadline }
                if ($auto.cleanupDeadline -gt $auto.restorationDeadline) { $auto.cleanupDeadline = $auto.restorationDeadline }
            }
        }
        Assert-AutoTarget $AllowedActivation
        Confirm-AutoRoute (Invoke-AutoProbe).snapshot
    } finally {
        $auto.cleanup = $wasCleanup
        $auto.cleanupDeadline = $previousDeadline
    }
}
function Get-AutoScrollAxis($Container) {
    $axis = if ($Container -is [Collections.IDictionary]) { $Container['axis'] }
        elseif ($Container.PSObject.Properties['axis']) { $Container.axis }
    if (-not $axis) { return 'vertical' }
    if ($axis -notin @('vertical', 'horizontal')) { Stop-Auto 'unsupported_scroll_axis' }
    return $axis
}
function Invoke-AutoScroll([string]$Container, [string]$Directory, [int]$Actions, [int]$Seconds,
    [ValidateSet('vertical', 'horizontal')][string]$Axis = 'vertical') {
    $null = & "$PSScriptRoot\collect-ui-scroll.ps1" -ProbePath $auto.probe -OutputPath $Directory `
        -WindowHandle $auto.target.windowHandle -ProcessId $auto.target.processId -ProcessStartedUtc $auto.target.processStartedUtc `
        -ContainerRuntimeId $Container -Axis $Axis -Consumers $auto.consumers -MaxScrollActions $Actions -TimeoutSeconds $Seconds `
        -StateGuard {
            param($allowedActivation, $restorationDeadline)
            Confirm-AutoScrollRoute $allowedActivation $restorationDeadline
        }
    Get-Content -LiteralPath (Join-Path $Directory 'exploration.json') -Raw | ConvertFrom-Json
}
function Collect-AutoPage {
    $snapshot = Get-AutoSettled
    Confirm-AutoRoute $snapshot
    $page = [ordered]@{
        id = 'page-{0:D3}' -f $auto.session.pages.Count
        tab = $auto.currentTab; status = 'collecting'; observation = $snapshot; lastObservation = $snapshot
        unexploredScrollContainers = @()
        captures = [Collections.Generic.List[object]]::new()
        scrolls = [Collections.Generic.List[object]]::new()
    }
    $auto.session.pages.Add($page)
    Save-Auto
    $handled = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    while ($true) {
        $snapshot = Get-AutoSettled
        Confirm-AutoRoute $snapshot
        $page.lastObservation = $snapshot
        $pending = @($snapshot.scrollContainers | Where-Object { -not $handled.Contains("$($_.runtimeId):$(Get-AutoScrollAxis $_)") })
        $page.unexploredScrollContainers = @($pending)
        if ($pending.Count -eq 0) {
            if ($handled.Count -eq 0) {
                if ($auto.states -ge $auto.maxStates) { Stop-Auto 'state_limit' }
                $auto.states++
                foreach ($consumer in $auto.consumers) {
                    $context = @{ id = $page.id; target = $auto.target; timeoutSeconds = 10
                        directory = (Join-Path $auto.output "$($page.id)\$($consumer.Name)") }
                    $capture = [ordered]@{ name = $consumer.Name; status = 'unknown'; artifacts = @(); data = $null }
                    $page.captures.Add($capture)
                    Save-Auto
                    $auto.safeToRestore = $false
                    $validated = Invoke-UiStateConsumer $consumer $context {
                        param($executable, $arguments, $expected)
                        Invoke-AutoProcess $executable $arguments -Expected $expected
                    }
                    $after = (Invoke-AutoProbe).snapshot
                    Confirm-AutoRoute $after
                    if ($after.structure -cne $snapshot.structure) { Stop-Auto 'state_changed_during_capture' }
                    $auto.safeToRestore = $true
                    $capture.status = 'completed'; $capture.artifacts = @($validated.Artifacts); $capture.data = $validated.Data
                    Save-Auto
                }
            }
            $page.status = 'collected'
            return
        }
        if (@($pending | Where-Object { $_.parentScrollId }).Count) { Stop-Auto 'nested_scroll_unsupported' }
        $container = $pending[0]
        $axis = Get-AutoScrollAxis $container
        $remainingActions = $auto.maxActions - $auto.actions
        $allowed = [Math]::Min($remainingActions, $auto.maxStates - $auto.states - 1)
        if ($allowed -lt 0) { Stop-Auto 'state_limit' }
        $seconds = [int][Math]::Floor($auto.seconds - $auto.clock.Elapsed.TotalSeconds)
        if ($seconds -le 0) { Stop-Auto 'session_deadline' }
        $directory = Join-Path $auto.output "$($page.id)\scroll-$($page.scrolls.Count)"
        $entry = [ordered]@{ containerRuntimeId = $container.runtimeId; axis = $axis; directory = $directory; status = 'unknown'; result = $null }
        $page.scrolls.Add($entry)
        Save-Auto
        $auto.safeToRestore = $false
        $scroll = Invoke-AutoScroll $container.runtimeId $directory $allowed $seconds -Axis $axis
        $entry.result = $scroll; $entry.status = $scroll.stopReason
        $auto.actions += $scroll.actions.Count; $auto.states += $scroll.states.Count
        $auto.safeToRestore = $scroll.restoration.status -in @('unchanged', 'restored_scroll_position') -and
            @($scroll.actions | Where-Object status -EQ 'unknown').Count -eq 0
        Save-Auto
        if ($scroll.stopReason -eq 'action_limit' -and $allowed -lt $remainingActions) { Stop-Auto 'state_limit' }
        if ($scroll.stopReason -ne 'reached_bottom') { Stop-Auto $scroll.stopReason }
        if ($scroll.restoration.status -notin @('unchanged', 'restored_scroll_position')) { Stop-Auto 'scroll_restoration_incomplete' }
        $null = $handled.Add("$($container.runtimeId):$axis")
    }
}
try {
    Assert-AutoTarget
    $initial = (Invoke-AutoProbe).snapshot
    $auto.session.initialObservation = $initial
    $groups = @($initial.tabs | ForEach-Object groupId | Select-Object -Unique)
    if ($groups.Count -gt 1) { Stop-Auto 'multiple_tab_groups_unsupported' }
    $auto.original = $initial
    if ($groups.Count -eq 1) {
        $selected = @($initial.tabs | Where-Object selected)
        if ($selected.Count -ne 1) { Stop-Auto 'tab_selection_ambiguous' }
        $auto.group = $groups[0]; $auto.currentTab = $selected[0].runtimeId; $auto.initialTab = $auto.currentTab
    }
    while ($true) {
        Collect-AutoPage
        if ($auto.currentTab) { $null = $auto.visitedTabs.Add($auto.currentTab) }
        $snapshot = Get-AutoSettled
        $pending = @($snapshot.tabs | Where-Object { $_.available -and -not $auto.visitedTabs.Contains($_.runtimeId) })
        if ($pending.Count -eq 0) { Stop-Auto 'permitted_routes_exhausted' }
        if ($auto.states -ge $auto.maxStates) { Stop-Auto 'state_limit' }
        if ($auto.actions -ge $auto.maxActions) { Stop-Auto 'action_limit' }
        Select-AutoTab $pending[0].runtimeId
    }
} catch {
    $reason = $_.Exception.Data['UiExplorationStopReason']
    $auto.session.stopReason = if ($reason) { [string]$reason } else { 'exploration_driver_failed' }
    if (-not $reason) {
        $auto.session.driverError = @{ id = $_.FullyQualifiedErrorId; line = $_.InvocationInfo.ScriptLineNumber; source = $_.InvocationInfo.ScriptName }
    }
} finally {
    try {
        if ($auto.initialTab -and $auto.currentTab -ne $auto.initialTab -and
            $auto.safeToRestore -and
            $auto.session.stopReason -in @('permitted_routes_exhausted', 'action_limit', 'state_limit', 'session_deadline') -and
            @($auto.session.tabActions | Where-Object status -EQ 'unknown').Count -eq 0) {
            $auto.cleanup = $true
            $auto.cleanupDeadline = if ($auto.restorationDeadline) { $auto.restorationDeadline } else { [datetime]::UtcNow.AddSeconds(6) }
            try {
                Select-AutoTab $auto.initialTab
                $auto.session.restoration.status = 'original_tab_verified'
            } catch { $auto.session.restoration.status = 'incomplete'; $auto.session.restoration.reason = 'restoration_failed' }
        } elseif ($auto.initialTab -and $auto.currentTab -eq $auto.initialTab -and
            $auto.session.stopReason -eq 'permitted_routes_exhausted') {
            $auto.session.restoration.status = 'unchanged'
        } else {
            $auto.session.restoration.reason = 'boundary_or_uncertain_state'
        }
        $auto.session.status = 'stopped'
        foreach ($page in $auto.session.pages) {
            if ($page.status -eq 'collecting') { $page.status = 'incomplete'; $page.incompleteReason = $auto.session.stopReason }
        }
        Save-Auto
    } finally { $auto.app.Dispose() }
}
[pscustomobject]@{ Report = (Join-Path $auto.output 'exploration.json'); StopReason = $auto.session.stopReason; States = $auto.states; Actions = $auto.actions }

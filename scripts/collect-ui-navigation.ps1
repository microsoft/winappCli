# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.
param(
    [Parameter(Mandatory)][string]$ProbePath,
    [Parameter(Mandatory)][string]$OutputPath,
    [Parameter(Mandatory)][long]$WindowHandle,
    [Parameter(Mandatory)][int]$ProcessId,
    [Parameter(Mandatory)][datetime]$ProcessStartedUtc,
    [Parameter(Mandatory)][string]$NavigationScopeRuntimeId,
    [Parameter(Mandatory)][object[]]$Consumers,
    [string]$ResumePath,
    [switch]$ResumeFromObservedBoundary,
    [switch]$DeferRestoration,
    [ValidateRange(0, 128)][int]$MaxPages = 0,
    [ValidateRange(0, 128)][int]$MaxActions = 40,
    [ValidateRange(1, 128)][int]$MaxStates = 64,
    [ValidateRange(1, 120)][int]$TimeoutSeconds = 120
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\UiExploration.ps1"
Initialize-UiExplorationGuard
if (Test-Path -LiteralPath $OutputPath) { throw 'OutputPath must not already exist.' }
if ($Consumers.Count -eq 0 -or @($Consumers.Name | Select-Object -Unique).Count -ne $Consumers.Count) { throw 'Unique consumers required.' }
$null = New-Item -ItemType Directory -Path $OutputPath
$driver = @{
    probe = (Resolve-Path -LiteralPath $ProbePath).Path
    scrollCollector = Join-Path $PSScriptRoot 'collect-ui-scroll.ps1'
    output = (Resolve-Path -LiteralPath $OutputPath).Path
    app = (Get-Process -Id $ProcessId)
    target = @{ processId = $ProcessId; windowHandle = $WindowHandle; processStartedUtc = $ProcessStartedUtc.ToUniversalTime() }
    scope = $NavigationScopeRuntimeId
    clock = [Diagnostics.Stopwatch]::StartNew()
    sequence = 0; actions = 0; states = 0; cleanup = $false; cleanupDeadline = $null
    maxActions = $MaxActions; maxStates = $MaxStates; seconds = $TimeoutSeconds
    page = $null; snapshot = $null; original = $null; safeToRestore = $true; rebaseBoundary = $false; observedUncertainRoute = $null
    deferRestoration = [bool]$DeferRestoration
    consumers = $Consumers
    report = @{
        status = 'running'; coverage = 'observed_permitted_routes_only'; stopReason = $null
        target = $null; navigationScopeRuntimeId = $NavigationScopeRuntimeId
        routes = [Collections.Generic.List[object]]::new()
        actions = [Collections.Generic.List[object]]::new()
        pages = [Collections.Generic.List[object]]::new()
        completedScrolls = [Collections.Generic.List[object]]::new()
        restoration = @{ status = 'not_attempted'; reason = $null; actions = @() }
        limits = @{ actions = $MaxActions; states = $MaxStates; seconds = $TimeoutSeconds; restorationSeconds = 15; stateCompletionReserveSeconds = 15
            pages = $MaxPages }
        batchActions = 0; batchStates = 0; elapsedMilliseconds = 0; resume = @{ status = 'not_requested' }
        limitations = @('No business Invoke, input, settings, screenshots or focus reclaim.',
            'Only the supplied navigation boundary is authorized. Names are evidence, not page recipes.',
            'RuntimeId is an in-process identity, never a cross-launch route key.',
            'Observed tab choices are not all combinations of business state.',
            'Two equal structures do not establish business readiness or complete app coverage.')
    }
}
$driver.report.target = $driver.target
function Stop-Navigation([string]$Reason) {
    $exception = [InvalidOperationException]::new($Reason)
    $exception.Data['UiExplorationStopReason'] = $Reason
    throw $exception
}
function Save-Navigation {
    $driver.report.batchActions = $driver.actions
    $driver.report.batchStates = $driver.states
    $driver.report.elapsedMilliseconds = $driver.clock.ElapsedMilliseconds
    $path = Join-Path $driver.output 'exploration.json'
    [IO.File]::WriteAllText("$path.tmp", ($driver.report | ConvertTo-Json -Depth 60))
    Move-Item -LiteralPath "$path.tmp" -Destination $path -Force
}
function Assert-NavigationTarget {
    if ($driver.cleanup) {
        if ([datetime]::UtcNow -ge $driver.cleanupDeadline) { Stop-Navigation 'restoration_deadline' }
    } elseif ($driver.clock.Elapsed.TotalSeconds -ge $driver.seconds) { Stop-Navigation 'session_deadline' }
    $driver.app.Refresh()
    if ($driver.app.HasExited -or $driver.app.StartTime.ToUniversalTime().Ticks -ne $driver.target.processStartedUtc.Ticks) { Stop-Navigation 'target_changed' }
    [uint32]$owner = 0
    $null = [UiExplorationNative]::GetWindowThreadProcessId([IntPtr]$driver.target.windowHandle, [ref]$owner)
    if ($owner -ne $driver.target.processId) { Stop-Navigation 'target_changed' }
    $foreground = [UiExplorationNative]::GetForegroundRoot().ToInt64()
    if ($foreground -ne $driver.target.windowHandle) {
        $driver.report.foregroundChange = @{ expected = $driver.target.windowHandle; observed = $foreground; elapsedMilliseconds = $driver.clock.ElapsedMilliseconds }
        Stop-Navigation 'foreground_changed'
    }
}
function Invoke-NavigationProcess([string]$Executable, [string[]]$Arguments, [int[]]$Expected = @(0)) {
    Assert-NavigationTarget
    $remaining = if ($driver.cleanup) { ($driver.cleanupDeadline - [datetime]::UtcNow).TotalSeconds }
        else { $driver.seconds - $driver.clock.Elapsed.TotalSeconds }
    $driver.sequence++
    $event = @{ exitCode = $null; outcome = 'unknown' }
    $text = Invoke-UiExplorationProcess -File $Executable -Arguments $Arguments `
        -Prefix (Join-Path $driver.output ('phase-{0:D4}' -f $driver.sequence)) `
        -Seconds ([int][Math]::Max(1, [Math]::Min(10, [Math]::Ceiling($remaining)))) `
        -Guard { Assert-NavigationTarget } -Expected $Expected -Event $event
    @{ exitCode = $event.exitCode; stdout = $text }
}
function Test-NavigationDescendant($Nodes, [string]$Identity, [string]$Ancestor) {
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $map = if ($driver.ContainsKey('nodeMapNodes') -and [object]::ReferenceEquals($Nodes, $driver.nodeMapNodes)) { $driver.nodeMap }
        else {
            $lookup = @{}
            foreach ($item in $Nodes) { $lookup[$item.runtimeId] = $item }
            $lookup
        }
    $node = $map[$Identity]
    while ($node -and $node.parentId -and $seen.Add($node.parentId)) {
        if ($node.parentId -eq $Ancestor) { return $true }
        $node = $map[$node.parentId]
    }
    return $false
}
function Read-Navigation {
    $args = @('--discover-window', "$($driver.target.windowHandle)", "$($driver.target.processId)", "$($driver.target.processStartedUtc.Ticks)")
    $reply = (Invoke-NavigationProcess $driver.probe $args @(0, 2)).stdout | ConvertFrom-Json
    if ($reply.status -ne 'available') { Stop-Navigation $reply.error }
    if ($reply.target.processId -ne $driver.target.processId -or $reply.target.windowHandle -ne $driver.target.windowHandle -or
        ([datetime]$reply.target.processStartedUtc).ToUniversalTime().Ticks -ne $driver.target.processStartedUtc.Ticks) { Stop-Navigation 'probe_target_changed' }
    $snapshot = $reply.snapshot
    if ($driver.original -and ($snapshot.rootRuntimeId -ne $driver.original.rootRuntimeId -or
        $snapshot.width -ne $driver.original.width -or $snapshot.height -ne $driver.original.height -or $snapshot.dpi -ne $driver.original.dpi)) {
        Stop-Navigation 'window_identity_or_geometry_changed'
    }
    if (@($snapshot.nodes | Where-Object runtimeId -EQ $driver.scope).Count -ne 1) { Stop-Navigation 'navigation_scope_changed' }
    $driver.snapshot = $snapshot
    Update-NavigationRoutes $snapshot
    return $snapshot
}
function Add-NavigationRoute([string]$Kind, [string]$Key, $Node, [string]$Page, [string]$Group = '') {
    $matches = @($driver.report.routes | Where-Object key -CEQ $Key)
    if ($matches.Count -eq 0) {
        $route = @{ key = $Key; kind = $Kind; runtimeId = $Node.runtimeId; name = $Node.name
            automationId = $Node.automationId; page = $Page; group = $Group
            status = 'pending'; reason = 'not_visited'; available = $Node.available
            discoveredAtState = $driver.states; observation = $Node }
        $route.runtimeIdHistory = @($Node.runtimeId)
        $driver.report.routes.Add($route)
    } else {
        $matches[0].available = $Node.available
        $matches[0].observation = $Node
        if ($Kind -eq 'navigation' -and $matches[0].runtimeId -ne $Node.runtimeId) {
            $matches[0].runtimeIdHistory += $Node.runtimeId
            $matches[0].runtimeId = $Node.runtimeId
        }
    }
}
function Get-NavigationPath($Nodes, $Node) {
    $path = [Collections.Generic.List[string]]::new()
    $parents = [Collections.Generic.List[string]]::new()
    $current = $Node
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    while ($current -and $seen.Add($current.runtimeId)) {
        if ($current.className -eq 'Microsoft.UI.Xaml.Controls.NavigationViewItem') {
            $path.Insert(0, [uri]::EscapeDataString("$($current.automationId)`n$($current.name)"))
        }
        if ($current.parentId -eq $driver.scope) { break }
        $current = $driver.nodeMap[$current.parentId]
    }
    for ($index = 1; $index -lt $path.Count; $index++) {
        $parents.Add("navigation:$($path.GetRange(0, $index) -join '/')")
    }
    @{ key = "navigation:$($path -join '/')"; ancestors = @($parents) }
}
function Update-NavigationRoutes($Snapshot) {
    $driver.nodeMap = @{}
    $driver.nodeMapNodes = $Snapshot.nodes
    foreach ($node in $Snapshot.nodes) { $driver.nodeMap[$node.runtimeId] = $node }
    $paths = @{}
    $siblingCounts = @{}
    foreach ($node in $Snapshot.nodes) {
        if ($node.className -eq 'Microsoft.UI.Xaml.Controls.NavigationViewItem' -and
            (Test-NavigationDescendant $Snapshot.nodes $node.runtimeId $driver.scope)) {
            $path = Get-NavigationPath $Snapshot.nodes $node
            if ($paths.ContainsKey($path.key)) { Stop-Navigation 'navigation_semantic_path_ambiguous' }
            $paths[$path.key] = $node.runtimeId
            Add-NavigationRoute 'navigation' $path.key $node ''
            $route = @($driver.report.routes | Where-Object key -CEQ $path.key)[0]
            $route.ancestors = $path.ancestors
            $parent = if ($path.ancestors.Count) { $path.ancestors[-1] } else { '' }
            if (-not $siblingCounts.ContainsKey($parent)) { $siblingCounts[$parent] = 0 }
            $route.siblingOrder = $siblingCounts[$parent]
            $siblingCounts[$parent]++
        }
    }
    if ($driver.page) {
        foreach ($branch in $Snapshot.omittedBranches) {
            $key = "$($driver.page):omitted:$($branch.parentId):$($branch.runtimeId)"
            if (@($driver.report.routes | Where-Object key -CEQ $key).Count -eq 0) {
                $driver.report.routes.Add(@{ key = $key; kind = 'omitted-branch'; runtimeId = $branch.runtimeId
                    name = $branch.className; automationId = ''; page = $driver.page; group = ''
                    status = 'unvisited'; reason = $branch.reason; available = $false; observation = $branch })
            }
        }
        foreach ($tab in $Snapshot.tabs) {
            $node = @($Snapshot.nodes | Where-Object runtimeId -EQ $tab.runtimeId)[0]
            Add-NavigationRoute 'tab' "$($driver.page):tab:$($tab.groupId):$($tab.runtimeId)" $node $driver.page $tab.groupId
        }
        foreach ($scroll in $Snapshot.scrollContainers) {
            if (Test-PageScroll $Snapshot $scroll.runtimeId) {
                $node = @($Snapshot.nodes | Where-Object runtimeId -EQ $scroll.runtimeId)[0]
                Add-NavigationRoute "scroll-$($scroll.axis)" "$($driver.page):scroll:$($scroll.runtimeId):$($scroll.axis)" $node $driver.page
            }
        }
    }
}
function Test-PageScroll($Snapshot, [string]$Identity) {
    # The main-menu host can be inside a scroll viewer. Neither it nor its ancestors are page routes.
    return $Identity -ne $driver.scope -and
        -not (Test-NavigationDescendant $Snapshot.nodes $Identity $driver.scope) -and
        -not (Test-NavigationDescendant $Snapshot.nodes $driver.scope $Identity)
}
function Get-NavigationSettled {
    $previous = $null
    for ($poll = 0; $poll -lt 12; $poll++) {
        $snapshot = Read-Navigation
        if ($previous -and $previous.structure -ceq $snapshot.structure) { return $snapshot }
        $previous = $snapshot
        Start-Sleep -Milliseconds 150
    }
    Stop-Navigation 'structure_not_settled'
}
function Get-PendingNavigationRoute($Snapshot) {
    $siblings = @{}
    foreach ($route in @($driver.report.routes | Where-Object kind -EQ 'navigation')) {
        $parent = if (@($route.ancestors).Count) { $route.ancestors[-1] } else { '' }
        if (-not $siblings.ContainsKey($parent)) { $siblings[$parent] = [Collections.Generic.List[object]]::new() }
        $siblings[$parent].Add($route)
    }
    function Find-PendingNavigationChild([string]$Parent) {
        foreach ($route in @($siblings[$Parent] | Sort-Object siblingOrder -Stable)) {
            if (-not $route) { continue }
            if ($route.status -eq 'pending') { return $route }
            $child = Find-PendingNavigationChild $route.key
            if ($child) { return $child }
        }
        return $null
    }
    Find-PendingNavigationChild ''
}
function Get-NavigationTabState($Snapshot) {
    (@($Snapshot.tabs | Where-Object selected | Sort-Object groupId,runtimeId |
        ForEach-Object { "$($_.groupId):$($_.runtimeId)" }) -join '|')
}
function Get-NavigationCheckpointSignature($Snapshot) {
    $navigation = @($Snapshot.nodes | Where-Object {
        Test-NavigationDescendant $Snapshot.nodes $_.runtimeId $driver.scope
    } | Where-Object className -EQ 'Microsoft.UI.Xaml.Controls.NavigationViewItem' | Sort-Object runtimeId |
        ForEach-Object {
            [ordered]@{ runtimeId = $_.runtimeId; parentId = $_.parentId; selected = $_.selected; expansion = $_.expansion; enabled = $_.enabled }
        })
    $tabs = @($Snapshot.tabs | Sort-Object groupId,runtimeId | ForEach-Object {
        [ordered]@{ runtimeId = $_.runtimeId; groupId = $_.groupId; selected = $_.selected }
    })
    $scrolls = @($Snapshot.scrollContainers | Sort-Object runtimeId,axis | ForEach-Object {
        [ordered]@{ runtimeId = $_.runtimeId; axis = $_.axis; percent = $_.percent; viewSizePercent = $_.viewSizePercent }
    })
    [ordered]@{ navigation = $navigation; tabs = $tabs; scrolls = $scrolls } | ConvertTo-Json -Compress -Depth 8
}
function Confirm-NavigationDeferredResume($Previous, $Snapshot) {
    $baseline = $Previous.restorationBaseline
    if (@($Previous.actions | Where-Object status -EQ 'unknown').Count -or
        $Previous.checkpoint.signature -cne (Get-NavigationCheckpointSignature $Snapshot) -or
        $baseline.rootRuntimeId -ne $Snapshot.rootRuntimeId -or $baseline.width -ne $Snapshot.width -or
        $baseline.height -ne $Snapshot.height -or $baseline.dpi -ne $Snapshot.dpi) {
        Stop-Navigation 'deferred_checkpoint_changed'
    }
    return $baseline
}
function Save-NavigationDeferredCheckpoint {
    if (-not $driver.deferRestoration -or $driver.rebaseBoundary -or -not $driver.safeToRestore -or -not $driver.original -or
        @($driver.report.actions | Where-Object status -EQ 'unknown').Count -or
        $driver.report.stopReason -notin @('session_deadline', 'state_limit', 'action_limit')) { return $false }
    $driver.cleanup = $true
    $driver.cleanupDeadline = [datetime]::UtcNow.AddSeconds(15)
    try {
        $snapshot = Read-Navigation
        $driver.report.restorationBaseline = $driver.original
        $driver.report.checkpoint = @{ observation = $snapshot; signature = Get-NavigationCheckpointSignature $snapshot }
        $driver.report.restoration.status = 'deferred_to_session_end'
        $driver.report.restoration.reason = 'verified_budget_checkpoint_no_navigation_restoration'
    } catch {
        $driver.report.restoration.status = 'not_attempted'
        $driver.report.restoration.reason = $_.Exception.Message
    }
    return $true
}
function Assert-NavigationBudget {
    if ($driver.states -ge $driver.maxStates) { Stop-Navigation 'state_limit' }
    if ($driver.actions -ge $driver.maxActions) { Stop-Navigation 'action_limit' }
    Assert-NavigationTarget
}
function Move-Navigation($Node, [string]$Operation, [switch]$Restore) {
    if (-not $Restore) { Assert-NavigationBudget }
    $before = if ($Restore) { $driver.snapshot } else { Get-NavigationSettled }
    $current = @($before.nodes | Where-Object runtimeId -EQ $Node.runtimeId)
    if ($current.Count -ne 1) { Stop-Navigation 'navigation_candidate_disappeared' }
    $node = $current[0]
    $action = @{ kind = $Operation; runtimeId = $node.runtimeId; name = $node.name; status = 'unknown'
        restoration = [bool]$Restore; before = $node; after = $null }
    $driver.report.actions.Add($action)
    if (-not $Restore) { $driver.actions++ }
    Save-Navigation
    $expansion = if ($node.expansion) { $node.expansion } else { 'none' }
    $args = @('--navigate-window', "$($driver.target.windowHandle)", "$($driver.target.processId)",
        "$($driver.target.processStartedUtc.Ticks)", $driver.scope, $node.runtimeId, $Operation, $expansion)
    $reply = (Invoke-NavigationProcess $driver.probe $args @(0, 2)).stdout | ConvertFrom-Json
    if ($reply.status -ne 'available' -or -not $reply.actionApplied) { Stop-Navigation 'navigation_action_unverified' }
    $after = if ($Restore) { $reply.snapshot } else { Get-NavigationSettled }
    if ($Restore) { $driver.snapshot = $after }
    $matches = @($after.nodes | Where-Object runtimeId -EQ $node.runtimeId)
    if ($Operation -eq 'select' -and $matches.Count -eq 1 -and -not $matches[0].selected -and
        $after.structure -ceq $before.structure) {
        $action.after = $matches[0]; $action.status = 'verified_no_effect'
        Save-Navigation
        return $false
    }
    if ($matches.Count -ne 1 -or ($Operation -eq 'select' -and -not $matches[0].selected) -or
        ($Operation -eq 'expand' -and $matches[0].expansion -ne 'ExpandCollapseState_Expanded') -or
        ($Operation -eq 'collapse' -and $matches[0].expansion -ne 'ExpandCollapseState_Collapsed') -or
        ($Operation -eq 'reveal' -and -not $matches[0].available)) { Stop-Navigation 'navigation_action_unverified' }
    $action.after = $matches[0]; $action.status = 'applied'
    Save-Navigation
    return $true
}
function Capture-NavigationState($Page, $Snapshot) {
    if ($driver.states -ge $driver.maxStates) { Stop-Navigation 'state_limit' }
    if ($driver.seconds - $driver.clock.Elapsed.TotalSeconds -lt 15) { Stop-Navigation 'session_deadline' }
    $driver.states++
    $state = @{ id = 'state-{0:D3}' -f $driver.states; observation = $Snapshot; captures = [Collections.Generic.List[object]]::new() }
    $Page.states.Add($state)
    Save-Navigation
    foreach ($consumer in $driver.consumers) {
        $driver.safeToRestore = $false
        $capture = @{ name = $consumer.Name; status = 'unknown'; artifacts = @(); data = $null }
        $state.captures.Add($capture)
        Save-Navigation
        $context = @{ id = $state.id; target = $driver.target; timeoutSeconds = 10
            directory = (Join-Path $driver.output "$($Page.id)\$($state.id)\$($consumer.Name)") }
        $validated = Invoke-UiStateConsumer $consumer $context {
            param($executable, $arguments, $expected)
            Invoke-NavigationProcess $executable $arguments $expected
        }
        $after = Read-Navigation
        if ($after.structure -cne $Snapshot.structure) { Stop-Navigation 'state_changed_during_capture' }
        $capture.status = 'completed'; $capture.artifacts = @($validated.Artifacts); $capture.data = $validated.Data
        Save-Navigation
    }
    $driver.safeToRestore = $true
}
function Collect-NavigationPage($Route) {
    $driver.page = $Route.key
    $page = @{ id = 'page-{0:D3}' -f $driver.report.pages.Count; route = $Route.key; name = $Route.name
        states = [Collections.Generic.List[object]]::new(); scrolls = [Collections.Generic.List[object]]::new()
        tabActions = [Collections.Generic.List[object]]::new(); status = 'collecting'; reason = $null
        startedMilliseconds = $driver.clock.ElapsedMilliseconds; elapsedMilliseconds = $null }
    $driver.report.pages.Add($page)
    $handled = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $originalTabs = @((Get-NavigationSettled).tabs | Where-Object selected)
    while ($true) {
        $snapshot = Get-NavigationSettled
        Capture-NavigationState $page $snapshot
        while ($true) {
            $snapshot = Get-NavigationSettled
            $tabState = Get-NavigationTabState $snapshot
            foreach ($completed in $driver.report.completedScrolls) {
                $current = @($snapshot.scrollContainers | Where-Object {
                    $_.runtimeId -eq $completed.runtimeId -and $_.axis -eq $completed.axis
                })
                if ($completed.page -eq $driver.page -and $completed.tabState -ceq $tabState -and $current.Count -eq 1 -and
                    [Math]::Abs($current[0].viewSizePercent - $completed.viewSizePercent) -lt 0.0001) {
                    $null = $handled.Add("$($completed.runtimeId):$($completed.axis)")
                    $key = "$($driver.page):scroll:$($completed.runtimeId):$($completed.axis)"
                    $completedRoute = @($driver.report.routes | Where-Object key -CEQ $key)[0]
                    $completedRoute.status = 'visited'; $completedRoute.reason = $null
                }
            }
            $candidate = @($snapshot.scrollContainers | Where-Object {
                (Test-PageScroll $snapshot $_.runtimeId) -and -not $handled.Contains("$($_.runtimeId):$($_.axis)")
            } | Select-Object -First 1)
            if ($candidate.Count -eq 0) { break }
            $scroll = $candidate[0]; $key = "$($driver.page):scroll:$($scroll.runtimeId):$($scroll.axis)"
            $scrollRoute = @($driver.report.routes | Where-Object key -CEQ $key)[0]
            $providerFailures = @($snapshot.omittedBranches | Where-Object reason -IN @('provider_element_unavailable', 'provider_timeout'))
            if ($providerFailures.Count) {
                $scrollRoute.status = 'unvisited'; $scrollRoute.reason = $providerFailures[0].reason
                $null = $handled.Add("$($scroll.runtimeId):$($scroll.axis)")
                continue
            }
            if ($driver.states -ge $driver.maxStates) { Stop-Navigation 'state_limit' }
            $allowed = [Math]::Min($driver.maxActions - $driver.actions, $driver.maxStates - $driver.states - 1)
            $directory = Join-Path $driver.output "$($page.id)\scroll-$($page.scrolls.Count)"
            $entry = @{ directory = $directory; key = $key; tabState = $tabState; result = $null; status = 'unknown' }
            $page.scrolls.Add($entry)
            Save-Navigation
            $driver.safeToRestore = $false
            $null = & $driver.scrollCollector -ProbePath $driver.probe -OutputPath $directory `
                -WindowHandle $driver.target.windowHandle -ProcessId $driver.target.processId -ProcessStartedUtc $driver.target.processStartedUtc `
                -ContainerRuntimeId $scroll.runtimeId -Axis $scroll.axis -Consumers $driver.consumers -MaxScrollActions $allowed `
                -TimeoutSeconds ([int][Math]::Max(1, [Math]::Floor($driver.seconds - $driver.clock.Elapsed.TotalSeconds - 15))) `
                -StateCompletionReserveSeconds 8 `
                -StateGuard {
                    param($activation, $deadline)
                    $wasCleanup = $driver.cleanup; $oldDeadline = $driver.cleanupDeadline
                    try {
                        if ($deadline) { $driver.cleanup = $true; $driver.cleanupDeadline = $deadline }
                        if ($deadline) { Assert-NavigationTarget }
                        else {
                            $observed = Read-Navigation
                            $selected = @($observed.nodes | Where-Object { $_.runtimeId -eq $Route.runtimeId -and $_.selected })
                            if ($selected.Count -ne 1) { Stop-Navigation 'navigation_selection_changed' }
                        }
                    } finally { $driver.cleanup = $wasCleanup; $driver.cleanupDeadline = $oldDeadline }
                }
            $result = Get-Content (Join-Path $directory 'exploration.json') -Raw | ConvertFrom-Json
            $entry.result = $result; $entry.status = $result.stopReason
            $driver.states += $result.states.Count; $driver.actions += $result.actions.Count
            if ($result.actions.Count -eq 0 -and $null -eq $result.originalScroll -and $result.stopReason -eq 'session_deadline') {
                $driver.safeToRestore = $true
                $scrollRoute.status = 'unvisited'; $scrollRoute.reason = 'session_deadline_before_scroll_observation'
                Stop-Navigation 'session_deadline'
            }
            if (@($result.actions | Where-Object status -EQ 'unknown').Count -or
                $result.restoration.status -notin @('unchanged', 'restored_scroll_position')) { Stop-Navigation 'scroll_boundary_or_uncertain_state' }
            $driver.safeToRestore = $true
            $scrollRoute.status = if ($result.stopReason -eq 'reached_bottom') { 'visited' } else { 'unvisited' }
            $scrollRoute.reason = if ($result.stopReason -eq 'reached_bottom') { $null } else { $result.stopReason }
            if ($result.stopReason -eq 'reached_bottom') {
                $driver.report.completedScrolls.Add(@{ page = $driver.page; runtimeId = $scroll.runtimeId
                    axis = $scroll.axis; tabState = $tabState; viewSizePercent = $scroll.viewSizePercent })
            }
            $null = $handled.Add("$($scroll.runtimeId):$($scroll.axis)")
            Save-Navigation
            if ($result.stopReason -eq 'action_limit') {
                Stop-Navigation $(if ($driver.states -ge $driver.maxStates) { 'state_limit' } else { 'action_limit' })
            }
            if ($result.stopReason -eq 'session_deadline') { Stop-Navigation 'session_deadline' }
        }
        $snapshot = Get-NavigationSettled
        foreach ($tab in @($snapshot.tabs | Where-Object selected)) {
            $key = "$($driver.page):tab:$($tab.groupId):$($tab.runtimeId)"
            $routeTab = @($driver.report.routes | Where-Object key -CEQ $key)[0]
            $routeTab.status = 'visited'; $routeTab.reason = $null
        }
        $pending = @($driver.report.routes | Where-Object {
            $_.kind -eq 'tab' -and $_.page -eq $driver.page -and $_.status -eq 'pending' -and $_.available
        } | Select-Object -First 1)
        if ($pending.Count -eq 0) { break }
        Assert-NavigationBudget
        $tab = $pending[0]
        $selected = @($snapshot.tabs | Where-Object { $_.groupId -eq $tab.group -and $_.selected })
        if ($selected.Count -ne 1) { $tab.status = 'unvisited'; $tab.reason = 'tab_selection_ambiguous'; continue }
        $action = @{ kind = 'select-tab'; group = $tab.group; from = $selected[0].runtimeId; to = $tab.runtimeId; status = 'unknown'; restoration = $false }
        $driver.report.actions.Add($action); $page.tabActions.Add($action); $driver.actions++
        Save-Navigation
        $args = @('--select-tab-window', "$($driver.target.windowHandle)", "$($driver.target.processId)",
            "$($driver.target.processStartedUtc.Ticks)", $tab.group, $selected[0].runtimeId, $tab.runtimeId)
        $reply = (Invoke-NavigationProcess $driver.probe $args @(0, 2)).stdout | ConvertFrom-Json
        if ($reply.status -ne 'available' -or -not $reply.actionApplied) { Stop-Navigation 'tab_action_unverified' }
        $after = Get-NavigationSettled
        if (@($after.tabs | Where-Object { $_.runtimeId -eq $tab.runtimeId -and $_.selected }).Count -ne 1) { Stop-Navigation 'tab_action_unverified' }
        $action.status = 'applied'
        $handled.Clear()
    }
    foreach ($tab in $originalTabs) {
        $snapshot = Get-NavigationSettled
        $current = @($snapshot.tabs | Where-Object { $_.groupId -eq $tab.groupId -and $_.selected })
        if ($current.Count -eq 1 -and $current[0].runtimeId -ne $tab.runtimeId) {
            Assert-NavigationBudget
            $action = @{ kind = 'restore-tab'; group = $tab.groupId; from = $current[0].runtimeId; to = $tab.runtimeId; status = 'unknown'; restoration = $true }
            $driver.report.actions.Add($action); $driver.actions++
            Save-Navigation
            $args = @('--select-tab-window', "$($driver.target.windowHandle)", "$($driver.target.processId)",
                "$($driver.target.processStartedUtc.Ticks)", $tab.groupId, $current[0].runtimeId, $tab.runtimeId)
            $reply = (Invoke-NavigationProcess $driver.probe $args @(0, 2)).stdout | ConvertFrom-Json
            if ($reply.status -ne 'available' -or -not $reply.actionApplied) { Stop-Navigation 'tab_restoration_unverified' }
            $action.status = 'applied'
        }
    }
    $page.status = 'collected'; $Route.status = 'visited'; $Route.reason = $null
    $page.elapsedMilliseconds = $driver.clock.ElapsedMilliseconds - $page.startedMilliseconds
    $driver.page = $null
    Save-Navigation
}
try {
    Assert-NavigationTarget
    $driver.original = Get-NavigationSettled
    $driver.report.initialObservation = $driver.original
    if ($ResumePath) {
        $previous = Get-Content -LiteralPath $ResumePath -Raw | ConvertFrom-Json -AsHashtable
        if ($previous.target.processId -ne $driver.target.processId -or $previous.target.windowHandle -ne $driver.target.windowHandle -or
            ([datetime]$previous.target.processStartedUtc).ToUniversalTime().Ticks -ne $driver.target.processStartedUtc.Ticks -or
            $previous.navigationScopeRuntimeId -ne $driver.scope -or
            $previous.initialObservation.rootRuntimeId -ne $driver.original.rootRuntimeId -or
            $previous.initialObservation.width -ne $driver.original.width -or $previous.initialObservation.height -ne $driver.original.height -or
            $previous.initialObservation.dpi -ne $driver.original.dpi) { Stop-Navigation 'resume_identity_or_boundary_unverified' }
        $unknown = @($previous.actions | Where-Object status -EQ 'unknown')
        if ($ResumeFromObservedBoundary) {
            if ($previous.stopReason -eq 'foreground_changed' -and $unknown.Count -eq 1 -and $unknown[0].kind -eq 'select') {
                $blocked = @($previous.routes | Where-Object { $_.kind -eq 'navigation' -and $_.runtimeId -eq $unknown[0].runtimeId })
                if ($blocked.Count -ne 1) { Stop-Navigation 'observed_boundary_route_ambiguous' }
                $blocked[0].status = 'unvisited'; $blocked[0].reason = 'unexpected_foreground_window_no_retry'
            } elseif ($previous.stopReason -eq 'navigation_action_unverified' -and $unknown.Count -eq 1 -and $unknown[0].kind -eq 'select' -and
                @($driver.original.nodes | Where-Object { $_.runtimeId -eq $unknown[0].runtimeId -and $_.selected }).Count -eq 1) {
                $observed = @($previous.routes | Where-Object { $_.kind -eq 'navigation' -and $_.runtimeId -eq $unknown[0].runtimeId })
                if ($observed.Count -ne 1) { Stop-Navigation 'observed_boundary_route_ambiguous' }
                $observed[0].status = 'visited'; $observed[0].reason = 'current_selected_state_observed_without_retry'
                $driver.observedUncertainRoute = $observed[0]
            } elseif (($unknown.Count -eq 0 -or ($unknown.Count -eq 1 -and $unknown[0].restoration -eq $true -and $unknown[0].kind -eq 'collapse')) -and
                $previous.stopReason -in @('scroll_boundary_or_uncertain_state', 'session_deadline')) {
                $scrolls = @($previous.pages | ForEach-Object scrolls | ForEach-Object result)
                if (@($scrolls | Where-Object {
                    @($_.actions | Where-Object status -EQ 'unknown').Count -gt 0 -or
                    ($_.restoration.status -notin @('unchanged', 'restored_scroll_position') -and
                        -not ($_.actions.Count -eq 0 -and $null -eq $_.originalScroll -and $_.stopReason -eq 'session_deadline'))
                }).Count) { Stop-Navigation 'observed_boundary_resume_unverified' }
            } else { Stop-Navigation 'observed_boundary_resume_unverified' }
            $driver.report.inheritedUnknownActions = @(
                if ($previous.ContainsKey('inheritedUnknownActions')) { $previous.inheritedUnknownActions }
                $unknown
            )
            $driver.report.previousRestoration = $previous.restoration
            $driver.rebaseBoundary = $true
        } elseif ($previous.restoration.status -eq 'deferred_to_session_end') {
            $driver.original = Confirm-NavigationDeferredResume $previous $driver.original
            $driver.report.restorationBaseline = $driver.original
        } elseif ($unknown.Count -or $previous.restoration.status -ne 'restored') {
            Stop-Navigation 'resume_identity_or_boundary_unverified'
        }
        $driver.report.routes.Clear()
        foreach ($route in $previous.routes) {
            if ($route.kind -eq 'navigation' -and $route.status -eq 'visited' -and
                $route.reason -in @('page_states_incomplete:state_limit', 'page_states_incomplete:action_limit',
                    'page_states_incomplete:session_deadline')) { $route.status = 'pending' }
            if ($route.kind -eq 'navigation' -and $route.status -eq 'unvisited' -and
                $route.reason -in @('state_limit', 'action_limit', 'session_deadline', 'foreground_changed',
                    'scroll_boundary_or_uncertain_state', 'navigation_action_unverified')) { $route.status = 'pending' }
            $driver.report.routes.Add($route)
        }
        if ($previous.ContainsKey('completedScrolls')) {
            foreach ($completed in $previous.completedScrolls) { $driver.report.completedScrolls.Add($completed) }
        }
        $driver.report.resume = @{ status = if ($ResumeFromObservedBoundary) { 'observed_boundary_no_prior_action_restoration' } else { 'identity_verified' }
            source = (Resolve-Path $ResumePath).Path }
        Update-NavigationRoutes $driver.snapshot
        if (-not $ResumeFromObservedBoundary -and $previous.ContainsKey('inheritedUnknownActions')) {
            $driver.report.inheritedUnknownActions = @($previous.inheritedUnknownActions)
        }
    }
    if ($driver.observedUncertainRoute) { Collect-NavigationPage $driver.observedUncertainRoute }
    while ($true) {
        if ($MaxPages -gt 0 -and $driver.report.pages.Count -ge $MaxPages) { Stop-Navigation 'page_limit' }
        $snapshot = Get-NavigationSettled
        $route = Get-PendingNavigationRoute $snapshot
        if (-not $route) { Stop-Navigation 'discovered_permitted_routes_accounted' }
        Assert-NavigationBudget
        $nodes = @($snapshot.nodes | Where-Object runtimeId -EQ $route.runtimeId)
        if ($nodes.Count -ne 1) {
            foreach ($ancestorKey in $route.ancestors) {
                $ancestor = @($driver.report.routes | Where-Object key -CEQ $ancestorKey)
                if ($ancestor.Count -eq 1) {
                    $current = @($driver.snapshot.nodes | Where-Object runtimeId -EQ $ancestor[0].runtimeId)
                    if ($current.Count -eq 1 -and $current[0].expansion -eq 'ExpandCollapseState_Collapsed') {
                        if (-not $current[0].available) { $null = Move-Navigation $current[0] 'reveal' }
                        $null = Move-Navigation $current[0] 'expand'
                    }
                }
            }
            $snapshot = Get-NavigationSettled
            $nodes = @($snapshot.nodes | Where-Object runtimeId -EQ $route.runtimeId)
            if ($nodes.Count -ne 1) { $route.status = 'unvisited'; $route.reason = 'candidate_disappeared'; continue }
        }
        $node = $nodes[0]
        if (-not $node.enabled) { $route.status = 'unvisited'; $route.reason = 'disabled'; continue }
        if (-not $node.available) {
            if (-not $node.scrollItem) { $route.status = 'unvisited'; $route.reason = 'offscreen_without_scroll_item'; continue }
            Move-Navigation $node 'reveal'
            $node = @($driver.snapshot.nodes | Where-Object runtimeId -EQ $route.runtimeId)[0]
        }
        if ($node.expansion -eq 'ExpandCollapseState_Collapsed') {
            $null = Move-Navigation $node 'expand'
            $node = @($driver.snapshot.nodes | Where-Object runtimeId -EQ $route.runtimeId)[0]
        }
        if ($node.expansion -eq 'ExpandCollapseState_Expanded') {
            $route.status = 'visited'; $route.reason = 'expanded_navigation_category_only'
            continue
        }
        if (-not $node.selectionItem) {
            $route.status = 'visited'; $route.reason = 'expanded_navigation_category_only'
            continue
        }
        if (-not $node.selected) {
            $applied = Move-Navigation $node 'select'
            if (-not $applied) {
                $route.status = 'visited'; $route.reason = 'expanded_category_selection_verified_no_effect'
                continue
            }
        }
        if ($driver.rebaseBoundary) {
            $driver.original = $driver.snapshot
            $driver.report.restoration.baseline = @{ route = $route.key; name = $route.name; reason = 'first_new_verified_navigation_after_boundary' }
            $driver.rebaseBoundary = $false
        }
        $route.status = 'visited'; $route.reason = 'page_states_pending'
        Collect-NavigationPage $route
    }
} catch {
    $reason = $_.Exception.Data['UiExplorationStopReason']
    $driver.report.stopReason = if ($reason) { [string]$reason } else { 'navigation_driver_failed' }
    if (-not $reason) { $driver.report.driverError = @{ id = $_.FullyQualifiedErrorId; line = $_.InvocationInfo.ScriptLineNumber; message = $_.Exception.Message } }
} finally {
    try {
        $safe = -not $driver.rebaseBoundary -and $driver.safeToRestore -and @($driver.report.actions | Where-Object status -EQ 'unknown').Count -eq 0 -and
            $driver.report.stopReason -in @('discovered_permitted_routes_accounted', 'page_limit', 'action_limit', 'state_limit', 'session_deadline')
        $deferred = Save-NavigationDeferredCheckpoint
        if ($deferred) {
            Save-Navigation
        } elseif ($safe -and $driver.original) {
            $driver.cleanup = $true; $driver.cleanupDeadline = [datetime]::UtcNow.AddSeconds(15)
            try {
                $snapshot = Read-Navigation
                $originalSelected = @($driver.original.nodes | Where-Object { $_.selected -and
                    (Test-NavigationDescendant $driver.original.nodes $_.runtimeId $driver.scope) })
                if ($originalSelected.Count -ne 1) { Stop-Navigation 'original_navigation_selection_ambiguous' }
                $current = @($snapshot.nodes | Where-Object runtimeId -EQ $originalSelected[0].runtimeId)
                if ($current.Count -ne 1) { Stop-Navigation 'original_navigation_missing' }
                if (-not $current[0].available) { Move-Navigation $current[0] 'reveal' -Restore }
                if (-not $current[0].selected) { Move-Navigation $current[0] 'select' -Restore }
                foreach ($node in @($driver.original.nodes | Where-Object expansion -EQ 'ExpandCollapseState_Collapsed')) {
                    if (Test-NavigationDescendant $driver.original.nodes $node.runtimeId $driver.scope) {
                        $current = @($driver.snapshot.nodes | Where-Object runtimeId -EQ $node.runtimeId)
                        if ($current.Count -eq 1 -and $current[0].expansion -eq 'ExpandCollapseState_Expanded') {
                            if (-not $current[0].available) { Move-Navigation $current[0] 'reveal' -Restore }
                            Move-Navigation $current[0] 'collapse' -Restore
                        }
                    }
                }
                $snapshot = $driver.snapshot
                foreach ($originalScroll in $driver.original.scrollContainers) {
                    if (-not (Test-PageScroll $driver.original $originalScroll.runtimeId)) {
                        $current = @($snapshot.scrollContainers | Where-Object { $_.runtimeId -eq $originalScroll.runtimeId -and $_.axis -eq $originalScroll.axis })
                        if ($current.Count -ne 1 -or [Math]::Abs($current[0].viewSizePercent - $originalScroll.viewSizePercent) -gt 0.0001) {
                            Stop-Navigation 'navigation_scroll_extent_changed'
                        }
                        if ([Math]::Abs($current[0].percent - $originalScroll.percent) -ge 0.01) {
                            $prefix = if ($originalScroll.axis -eq 'horizontal') { '--scroll-horizontal-window' } else { '--scroll-window' }
                            $args = @($prefix, "$($driver.target.windowHandle)", "$($driver.target.processId)",
                                "$($driver.target.processStartedUtc.Ticks)", 'restore', $originalScroll.runtimeId)
                            foreach ($number in @($current[0].percent, $current[0].viewSizePercent, $snapshot.width, $snapshot.height, $snapshot.dpi, $originalScroll.percent)) {
                                $args += [Convert]::ToString($number, [Globalization.CultureInfo]::InvariantCulture)
                            }
                            $action = @{ kind = 'restore-navigation-scroll'; runtimeId = $originalScroll.runtimeId; status = 'unknown'; restoration = $true }
                            $driver.report.actions.Add($action); Save-Navigation
                            $reply = (Invoke-NavigationProcess $driver.probe $args @(0, 2)).stdout | ConvertFrom-Json
                            if ($reply.status -ne 'available' -or [Math]::Abs($reply.afterPercent - $originalScroll.percent) -ge 0.01) {
                                Stop-Navigation 'navigation_scroll_restoration_unverified'
                            }
                            $action.status = 'applied'; $action.after = $reply.after
                        }
                    }
                }
                $driver.report.restoration.status = 'restored'
            } catch {
                $driver.report.restoration.status = 'incomplete'; $driver.report.restoration.reason = $_.Exception.Message
            }
        } elseif ($driver.rebaseBoundary -and $driver.safeToRestore -and $driver.report.actions.Count -eq 0 -and
            $driver.report.stopReason -in @('session_deadline', 'state_limit', 'action_limit')) {
            $driver.report.restoration.status = 'unchanged_observed_baseline'
            $driver.report.restoration.reason = 'no_new_navigation_actions_previous_unknown_not_restored'
        } else { $driver.report.restoration.reason = 'boundary_or_uncertain_state' }
        foreach ($route in $driver.report.routes) {
            if ($route.status -eq 'pending') {
                $route.status = 'unvisited'
                $route.reason = if ($driver.report.stopReason -eq 'discovered_permitted_routes_accounted') {
                    if ($route.available) { 'candidate_disappeared_or_group_changed' } else { 'offscreen_at_route_completion' }
                } else { $driver.report.stopReason }
            }
        }
        foreach ($page in $driver.report.pages) {
            if ($page.status -eq 'collecting') {
                $page.status = 'incomplete'; $page.reason = $driver.report.stopReason
                $page.elapsedMilliseconds = $driver.clock.ElapsedMilliseconds - $page.startedMilliseconds
                $route = @($driver.report.routes | Where-Object key -CEQ $page.route)[0]
                if ($route.status -eq 'visited') { $route.reason = "page_states_incomplete:$($driver.report.stopReason)" }
            }
        }
        $driver.report.status = 'stopped'
        Save-Navigation
    } finally { $driver.app.Dispose() }
}
[pscustomobject]@{ Report = (Join-Path $driver.output 'exploration.json'); StopReason = $driver.report.stopReason
    States = $driver.states; Actions = $driver.actions; Restoration = $driver.report.restoration.status }

# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.
BeforeAll {
    . (Join-Path $PSScriptRoot '..\UiExploration.ps1')
    foreach ($file in @('collect-ui-navigation.ps1', 'test-ui-gallery-exploration.ps1')) {
        $tokens = $null; $errors = $null
        $path = Join-Path $PSScriptRoot "..\$file"
        $ast = [Management.Automation.Language.Parser]::ParseFile($path, [ref]$tokens, [ref]$errors)
        if ($errors.Count) { throw ($errors -join "`n") }
        foreach ($definition in $ast.FindAll({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] }, $false)) {
            . ([scriptblock]::Create($definition.Extent.Text))
        }
    }
    function New-NavigationNode([string]$Id, [string]$Parent, [string]$AutomationId = '', [string]$Class = '', [int]$Type = 50026) {
        @{ runtimeId = $Id; parentId = $Parent; automationId = $AutomationId; className = $Class; controlType = $Type
            name = $AutomationId; available = $true; selected = $false; selectionItem = $false; enabled = $true
            expansion = $null; scrollItem = $true }
    }
    function Invoke-TestScrollCollection { param($OutputPath, $StateGuard) throw 'Test scroll collection must be mocked.' }
}
Describe 'Authorized navigation without desktop input' {
    BeforeEach {
        $script:nodes = @(
            (New-NavigationNode '[1]' '' 'NavigationViewControl'),
            (New-NavigationNode '[2]' '[1]' 'PaneRoot' 'SplitViewPane' 50032),
            (New-NavigationNode '[3]' '[2]' 'MenuItemsScrollViewer'),
            (New-NavigationNode '[4]' '[3]' 'MenuItemsHost'),
            (New-NavigationNode '[5]' '[4]' 'DiscoveredPage' 'Microsoft.UI.Xaml.Controls.NavigationViewItem' 50007),
            (New-NavigationNode '[6]' '[1]' 'FooterMenuItemsHost'),
            (New-NavigationNode '[7]' '[6]' 'SettingsItem' 'Microsoft.UI.Xaml.Controls.NavigationViewItem' 50007),
            (New-NavigationNode '[8]' '[1]' 'PageScroll'),
            (New-NavigationNode '[9]' '[8]' 'BusinessButton' 'Button' 50000)
        )
        $script:driver = @{
            scope = '[4]'; page = $null; actions = 0; states = 0; maxActions = 4; maxStates = 4
            consumers = @(); target = @{ windowHandle = 123; processId = 456; processStartedUtc = [datetime]::UnixEpoch }
            report = @{ routes = [Collections.Generic.List[object]]::new(); actions = [Collections.Generic.List[object]]::new()
                completedScrolls = [Collections.Generic.List[object]]::new() }
        }
        Mock Save-Navigation {}
        Mock Assert-NavigationTarget {}
    }
    It 'Resolves only the Gallery main-menu ancestry, not a page recipe or Settings footer' {
        Resolve-GalleryNavigationScope @{ nodes = $script:nodes } | Should -Be '[4]'
        $script:nodes[2].automationId = 'PageScroll'
        { Resolve-GalleryNavigationScope @{ nodes = $script:nodes } } | Should -Throw '*boundary_unverified*'
    }
    It 'Rejects two matching menu hosts rather than selecting the first' {
        $script:nodes += New-NavigationNode '[A]' '[3]' 'MenuItemsHost'
        { Resolve-GalleryNavigationScope @{ nodes = $script:nodes } } | Should -Throw '*ambiguous*'
    }
    It 'Discovers navigation items only inside the authorized scope' {
        Update-NavigationRoutes @{ nodes = $script:nodes; tabs = @(); scrollContainers = @() }
        $script:driver.report.routes.Count | Should -Be 1
        $script:driver.report.routes[0].name | Should -Be 'DiscoveredPage'
    }
    It 'Uses current navigation tree order even when the first item is selected and the ledger has a different order' {
        $script:nodes[4].selected = $true
        $script:nodes += New-NavigationNode '[A]' '[4]' 'LaterCategory' 'Microsoft.UI.Xaml.Controls.NavigationViewItem' 50007
        $snapshot = @{ nodes = $script:nodes; tabs = @(); scrollContainers = @() }
        Update-NavigationRoutes $snapshot
        $later = $script:driver.report.routes[1]
        $script:driver.report.routes.RemoveAt(1)
        $script:driver.report.routes.Insert(0, $later)
        (Get-PendingNavigationRoute $snapshot).runtimeId | Should -Be '[5]'
    }
    It 'Visits newly discovered children in tree order before the next sibling category' {
        $script:nodes += New-NavigationNode '[A]' '[4]' 'NextCategory' 'Microsoft.UI.Xaml.Controls.NavigationViewItem' 50007
        Update-NavigationRoutes @{ nodes = $script:nodes; tabs = @(); scrollContainers = @() }
        $script:driver.report.routes[0].status = 'visited'
        $script:nodes = @($script:nodes[0..4]) + @(
            (New-NavigationNode '[B]' '[5]' 'FirstChild' 'Microsoft.UI.Xaml.Controls.NavigationViewItem' 50007),
            (New-NavigationNode '[C]' '[5]' 'SecondChild' 'Microsoft.UI.Xaml.Controls.NavigationViewItem' 50007)
        ) + @($script:nodes[5..($script:nodes.Count - 1)])
        $snapshot = @{ nodes = $script:nodes; tabs = @(); scrollContainers = @() }
        Update-NavigationRoutes $snapshot
        $first = Get-PendingNavigationRoute $snapshot
        $first.runtimeId | Should -Be '[B]'
        $first.status = 'visited'
        $second = Get-PendingNavigationRoute $snapshot
        $second.runtimeId | Should -Be '[C]'
        $second.status = 'visited'
        (Get-PendingNavigationRoute $snapshot).runtimeId | Should -Be '[A]'
    }
    It 'Retains missing routes for ancestor recovery instead of silently dropping them' {
        Update-NavigationRoutes @{ nodes = $script:nodes; tabs = @(); scrollContainers = @() }
        (Get-PendingNavigationRoute @{ nodes = @($script:nodes[0..3]) }).runtimeId | Should -Be '[5]'
        $script:driver.report.routes[0].status = 'unvisited'
        Get-PendingNavigationRoute @{ nodes = $script:nodes } | Should -BeNullOrEmpty
    }
    It 'Keeps hidden pending children ahead of the next visible category after restoration collapses their parent' {
        $script:nodes += New-NavigationNode '[A]' '[4]' 'NextCategory' 'Microsoft.UI.Xaml.Controls.NavigationViewItem' 50007
        $script:nodes = @($script:nodes[0..4]) + @(
            (New-NavigationNode '[B]' '[5]' 'FirstChild' 'Microsoft.UI.Xaml.Controls.NavigationViewItem' 50007),
            (New-NavigationNode '[C]' '[5]' 'SecondChild' 'Microsoft.UI.Xaml.Controls.NavigationViewItem' 50007)
        ) + @($script:nodes[5..($script:nodes.Count - 1)])
        Update-NavigationRoutes @{ nodes = $script:nodes; tabs = @(); scrollContainers = @() }
        @($script:driver.report.routes | Where-Object runtimeId -EQ '[5]')[0].status = 'visited'
        @($script:driver.report.routes | Where-Object runtimeId -EQ '[B]')[0].status = 'visited'
        $collapsed = @{ nodes = @($script:nodes | Where-Object runtimeId -NOTIN @('[B]', '[C]')); tabs = @(); scrollContainers = @() }
        Update-NavigationRoutes $collapsed
        (Get-PendingNavigationRoute $collapsed).runtimeId | Should -Be '[C]'
    }
    It 'Excludes menu scrolling but keeps page and nested page scroll routes' {
        Test-PageScroll @{ nodes = $script:nodes } '[3]' | Should -BeFalse
        Test-PageScroll @{ nodes = $script:nodes } '[4]' | Should -BeFalse
        Test-PageScroll @{ nodes = $script:nodes } '[5]' | Should -BeFalse
        Test-PageScroll @{ nodes = $script:nodes } '[8]' | Should -BeTrue
    }
    It 'Collects newly discovered groups and both scroll axes without a page list' {
        $script:driver.page = 'observed-page'
        $snapshot = @{ nodes = $script:nodes
            tabs = @(@{ runtimeId = '[5]'; groupId = '[A]' }, @{ runtimeId = '[9]'; groupId = '[B]' })
            scrollContainers = @(@{ runtimeId = '[8]'; axis = 'vertical' }, @{ runtimeId = '[8]'; axis = 'horizontal' }) }
        Update-NavigationRoutes $snapshot
        @($script:driver.report.routes | Where-Object kind -EQ 'tab').Count | Should -Be 2
        @($script:driver.report.routes | Where-Object kind -LIKE 'scroll-*').Count | Should -Be 2
    }
    It 'Stops at either budget before issuing another action' -TestCases @(@{ Kind = 'states'; Reason = 'state_limit' }, @{ Kind = 'actions'; Reason = 'action_limit' }) {
        param($Kind, $Reason)
        $script:driver[$Kind] = 4
        { Assert-NavigationBudget } | Should -Throw "*$Reason*"
    }
    It 'Keeps an interrupted action unknown and does not retry it' {
        $node = $script:nodes[4]; $node.selectionItem = $true
        Mock Get-NavigationSettled { @{ nodes = $script:nodes; structure = 'same' } }
        Mock Invoke-NavigationProcess { throw 'phase_deadline' }
        { Move-Navigation $node 'select' } | Should -Throw '*phase_deadline*'
        $script:driver.report.actions[0].status | Should -Be 'unknown'
        Should -Invoke Invoke-NavigationProcess -Times 1 -Exactly
    }
    It 'Distinguishes a verified selection no-op from an unknown action' {
        $node = $script:nodes[4]; $node.selectionItem = $true
        Mock Get-NavigationSettled { @{ nodes = $script:nodes; structure = 'same' } }
        Mock Invoke-NavigationProcess { @{ stdout = '{"status":"available","actionApplied":true}' } }
        Move-Navigation $node 'select' | Should -BeFalse
        $script:driver.report.actions[0].status | Should -Be 'verified_no_effect'
        Should -Invoke Invoke-NavigationProcess -Times 1 -Exactly
    }
    It 'Rejects a Gallery launch before looking up executables without authorization' {
        { & (Join-Path $PSScriptRoot '..\test-ui-gallery-exploration.ps1') -ProbePath missing -WinAppPath missing `
            -OutputPath (Join-Path $TestDrive 'no-launch') } | Should -Throw '*authorization required*'
        Join-Path $TestDrive 'no-launch' | Should -Not -Exist
    }
    It 'Records same-process rematerialization while retaining the observed route path' {
        $snapshot = @{ nodes = $script:nodes; tabs = @(); scrollContainers = @() }
        Update-NavigationRoutes $snapshot
        $key = $script:driver.report.routes[0].key
        $script:nodes[4].runtimeId = '[A]'
        Update-NavigationRoutes $snapshot
        $script:driver.report.routes.Count | Should -Be 1
        $script:driver.report.routes[0].key | Should -Be $key
        $script:driver.report.routes[0].runtimeIdHistory | Should -Be @('[5]', '[A]')
    }
    It 'Rejects two current navigation items with the same observed path' {
        $script:nodes += New-NavigationNode '[A]' '[4]' 'DiscoveredPage' 'Microsoft.UI.Xaml.Controls.NavigationViewItem' 50007
        { Update-NavigationRoutes @{ nodes = $script:nodes; tabs = @(); scrollContainers = @() } } |
            Should -Throw '*navigation_semantic_path_ambiguous*'
    }
    It 'Stops before creating an unfinished consumer state when only the completion reserve remains' {
        $script:driver.clock = [pscustomobject]@{ Elapsed = [timespan]::FromSeconds(110) }
        $script:driver.seconds = 120
        $page = @{ states = [Collections.Generic.List[object]]::new() }
        { Capture-NavigationState $page @{ nodes = $script:nodes } } | Should -Throw '*session_deadline*'
        $page.states.Count | Should -Be 0
        $script:driver.states | Should -Be 0
    }
    It 'Saves a verified budget checkpoint without navigating and retains the original session baseline' {
        $script:nodes[4].selected = $true
        $script:nodes += New-NavigationNode '[A]' '[4]' 'CurrentPage' 'Microsoft.UI.Xaml.Controls.NavigationViewItem' 50007
        $script:checkpointSnapshot = @{ rootRuntimeId = '[1]'; width = 640; height = 480; dpi = 96
            nodes = $script:nodes; tabs = @(); scrollContainers = @() }
        $baseline = $script:checkpointSnapshot | ConvertTo-Json -Depth 10 | ConvertFrom-Json -AsHashtable
        $script:nodes[4].selected = $false
        $script:nodes[-1].selected = $true
        $script:driver.original = $baseline
        $script:driver.deferRestoration = $true
        $script:driver.rebaseBoundary = $false
        $script:driver.safeToRestore = $true
        $script:driver.report.stopReason = 'session_deadline'
        $script:driver.report.restoration = @{ status = 'not_attempted'; reason = $null }
        Mock Read-Navigation { return $script:checkpointSnapshot }
        Mock Move-Navigation { throw 'Unexpected navigation during checkpoint.' }
        Mock Invoke-NavigationProcess { throw 'Unexpected action during checkpoint.' }
        Save-NavigationDeferredCheckpoint | Should -BeTrue
        $script:driver.report.restoration.status | Should -Be 'deferred_to_session_end'
        $restoredBaseline = Confirm-NavigationDeferredResume $script:driver.report $script:checkpointSnapshot
        @($restoredBaseline.nodes | Where-Object selected)[0].runtimeId | Should -Be '[5]'
        @($script:checkpointSnapshot.nodes | Where-Object selected)[0].runtimeId | Should -Be '[A]'
        Should -Invoke Move-Navigation -Times 0 -Exactly
        Should -Invoke Invoke-NavigationProcess -Times 0 -Exactly
    }
    It 'Does not defer final completion, unsafe collection, or an unknown action' -TestCases @(
        @{ Reason = 'page_limit'; Safe = $true; Unknown = $false },
        @{ Reason = 'session_deadline'; Safe = $false; Unknown = $false },
        @{ Reason = 'session_deadline'; Safe = $true; Unknown = $true }
    ) {
        param($Reason, $Safe, $Unknown)
        $script:driver.deferRestoration = $true
        $script:driver.rebaseBoundary = $false
        $script:driver.safeToRestore = $Safe
        $script:driver.original = @{ rootRuntimeId = '[1]' }
        $script:driver.report.stopReason = $Reason
        if ($Unknown) { $script:driver.report.actions.Add(@{ status = 'unknown' }) }
        Mock Read-Navigation { throw 'No observation should start.' }
        Save-NavigationDeferredCheckpoint | Should -BeFalse
        Should -Invoke Read-Navigation -Times 0 -Exactly
    }
    It 'Does not save a resumable checkpoint after foreground loss' {
        $script:driver.deferRestoration = $true
        $script:driver.rebaseBoundary = $false
        $script:driver.safeToRestore = $true
        $script:driver.original = @{ rootRuntimeId = '[1]' }
        $script:driver.report.stopReason = 'session_deadline'
        $script:driver.report.restoration = @{ status = 'not_attempted'; reason = $null }
        Mock Read-Navigation { Stop-Navigation 'foreground_changed' }
        Save-NavigationDeferredCheckpoint | Should -BeTrue
        $script:driver.report.restoration.status | Should -Be 'not_attempted'
        $script:driver.report.restoration.reason | Should -Be 'foreground_changed'
    }
    It 'Rejects changed navigation, tabs, scrolling, geometry, and unknown actions at checkpoint resume' -TestCases @(
        @{ Changed = 'navigation' }, @{ Changed = 'tabs' }, @{ Changed = 'scroll' }, @{ Changed = 'geometry' }, @{ Changed = 'unknown' }
    ) {
        param($Changed)
        $snapshot = @{ rootRuntimeId = '[1]'; width = 640; height = 480; dpi = 96; nodes = $script:nodes
            tabs = @(@{ runtimeId = '[9]'; groupId = '[8]'; selected = $true })
            scrollContainers = @(@{ runtimeId = '[8]'; axis = 'vertical'; percent = 0; viewSizePercent = 25 }) }
        $previous = @{ actions = @(); restorationBaseline = @{ rootRuntimeId = '[1]'; width = 640; height = 480; dpi = 96 }
            checkpoint = @{ signature = Get-NavigationCheckpointSignature $snapshot } }
        switch ($Changed) {
            'navigation' { $script:nodes[4].selected = $true }
            'tabs' { $snapshot.tabs[0].selected = $false }
            'scroll' { $snapshot.scrollContainers[0].percent = 10 }
            'geometry' { $snapshot.width = 800 }
            'unknown' { $previous.actions = @(@{ status = 'unknown' }) }
        }
        { Confirm-NavigationDeferredResume $previous $snapshot } | Should -Throw '*deferred_checkpoint_changed*'
    }
    It 'Pins the native-tree consumer identity and reports omitted branches rather than hiding them' {
        $consumer = New-UiExplorationTreeStateConsumer (Join-Path $PSHOME 'pwsh.exe')
        $context = @{ target = @{ windowHandle = 123; processId = 456; processStartedUtc = [datetime]::UnixEpoch } }
        $spec = & $consumer.Prepare $context
        $spec.Arguments | Should -Be @('--discover-window', '123', '456', [string][datetime]::UnixEpoch.Ticks)
        $tree = @{ status = 'available'; target = $context.target; snapshot = @{ nodes = @(@{ runtimeId = '[1]' })
            omittedBranches = @(@{ runtimeId = '[2]'; reason = 'ambiguous_runtime_identity' }) } } | ConvertTo-Json -Depth 8
        $result = & $consumer.Validate $context @{ stdout = $tree }
        $result.Data.nodeCount | Should -Be 1
        $result.Data.omittedBranches[0].reason | Should -Be 'ambiguous_runtime_identity'
        $context.target.processId = 789
        { & $consumer.Validate $context @{ stdout = $tree } } | Should -Throw '*wrong_target_raw_ui_tree*'
    }
    It 'Visits every discovered tab choice and restores the original choice' {
        $script:driver.clock = [Diagnostics.Stopwatch]::StartNew()
        $script:driver.report.pages = [Collections.Generic.List[object]]::new()
        $script:driver.report.routes.Add(@{ key = 'page'; name = 'DiscoveredPage'; status = 'pending'; reason = $null })
        $script:nodes += New-NavigationNode '[A]' '[8]' 'SecondTab' 'TabItem' 50019
        $script:nodes += New-NavigationNode '[B]' '[8]' 'ThirdTab' 'TabItem' 50019
        $script:snapshot = @{ nodes = $script:nodes; omittedBranches = @(); scrollContainers = @()
            tabs = @(
                @{ runtimeId = '[9]'; groupId = '[8]'; selected = $true },
                @{ runtimeId = '[A]'; groupId = '[8]'; selected = $false },
                @{ runtimeId = '[B]'; groupId = '[8]'; selected = $false }) }
        Mock Get-NavigationSettled { Update-NavigationRoutes $script:snapshot; return $script:snapshot }
        Mock Capture-NavigationState {}
        Mock Invoke-NavigationProcess {
            param($Executable, $Arguments)
            foreach ($tab in $script:snapshot.tabs) { $tab.selected = $tab.runtimeId -eq $Arguments[6] }
            @{ stdout = '{"status":"available","actionApplied":true}' }
        }
        Collect-NavigationPage $script:driver.report.routes[0]
        $script:driver.report.pages[0].tabActions.Count | Should -Be 2
        @($script:snapshot.tabs | Where-Object selected)[0].runtimeId | Should -Be '[9]'
        @($script:driver.report.routes | Where-Object runtimeId -EQ '[B]')[0].status | Should -Be 'visited'
        $script:driver.report.pages[0].status | Should -Be 'collected'
        Should -Invoke Invoke-NavigationProcess -Times 3 -Exactly
    }
    It 'Collects unfinished containers and reuses completed scrolling only for the same tab state and extent' -TestCases @(
        @{ Completed = $false; Profile = ''; Extent = 25; Expected = 2 },
        @{ Completed = $true; Profile = ''; Extent = 25; Expected = 1 },
        @{ Completed = $true; Profile = 'different-tab'; Extent = 25; Expected = 2 },
        @{ Completed = $true; Profile = ''; Extent = 50; Expected = 2 }
    ) {
        param($Completed, $Profile, $Extent, $Expected)
        $script:driver.clock = [Diagnostics.Stopwatch]::StartNew()
        $script:driver.seconds = 120
        $script:driver.output = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        $script:driver.probe = Join-Path $PSHOME 'pwsh.exe'
        $script:driver.scrollCollector = 'Invoke-TestScrollCollection'
        $script:driver.consumers = @(@{ Name = 'test' })
        $script:driver.report.pages = [Collections.Generic.List[object]]::new()
        $script:driver.report.routes.Add(@{ key = 'page'; name = 'DiscoveredPage'; runtimeId = '[5]'; status = 'pending'; reason = $null })
        $script:nodes[4].selected = $true
        if ($Completed) {
            $script:driver.report.completedScrolls.Add(@{ page = 'page'; runtimeId = '[8]'; axis = 'vertical'
                tabState = $Profile; viewSizePercent = $Extent })
        }
        $script:nodes += New-NavigationNode '[A]' '[1]' 'SecondScroll'
        $script:snapshot = @{ nodes = $script:nodes; omittedBranches = @(); tabs = @()
            scrollContainers = @(@{ runtimeId = '[8]'; axis = 'vertical'; viewSizePercent = 25 },
                @{ runtimeId = '[A]'; axis = 'vertical'; viewSizePercent = 25 }) }
        Mock Get-NavigationSettled { Update-NavigationRoutes $script:snapshot; return $script:snapshot }
        Mock Read-Navigation { return $script:snapshot }
        Mock Capture-NavigationState {}
        Mock Invoke-TestScrollCollection {
            param($OutputPath, $StateGuard)
            & $StateGuard $false $null
            $null = New-Item -ItemType Directory -Path $OutputPath
            @{ stopReason = 'reached_bottom'; states = @(); actions = @()
                restoration = @{ status = 'unchanged' } } |
                ConvertTo-Json -Depth 8 | Set-Content (Join-Path $OutputPath 'exploration.json')
        }
        Collect-NavigationPage $script:driver.report.routes[0]
        $script:driver.report.pages[0].scrolls.Count | Should -Be $Expected
        @($script:driver.report.routes | Where-Object runtimeId -EQ '[A]')[0].status | Should -Be 'visited'
        $script:driver.report.completedScrolls.Count | Should -Be ($Expected + [int]$Completed)
        Should -Invoke Invoke-TestScrollCollection -Times $Expected -Exactly
    }
}

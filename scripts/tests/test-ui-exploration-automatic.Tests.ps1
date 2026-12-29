# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.

BeforeAll {
    . (Join-Path $PSScriptRoot '..\UiExploration.ps1')
    $source = Join-Path $PSScriptRoot '..\collect-ui-exploration.ps1'
    $tokens = $null; $errors = $null
    $ast = [Management.Automation.Language.Parser]::ParseFile($source, [ref]$tokens, [ref]$errors)
    if ($errors.Count) { throw ($errors -join "`n") }
    foreach ($definition in $ast.FindAll({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] }, $false)) {
        . ([scriptblock]::Create($definition.Extent.Text))
    }
    $script:automaticRun = [scriptblock]::Create(($ast.EndBlock.Statements |
        Where-Object { $_ -is [Management.Automation.Language.TryStatementAst] }).Extent.Text)
    $cleanupText = ($ast.EndBlock.Statements | Where-Object { $_ -is [Management.Automation.Language.TryStatementAst] }).Finally.Extent.Text
    $script:automaticCleanup = [scriptblock]::Create($cleanupText.Substring(1, $cleanupText.Length - 2))
    $script:saveAutomaticEvidence = ($ast.Find({
        param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Save-Auto'
    }, $true)).Body.GetScriptBlock()
    function New-AutoSnapshot {
        @{ rootRuntimeId = '[1]'; structure = 'page-a'; width = 640; height = 480; dpi = 96
            tabs = @(@{ groupId = '[2]'; runtimeId = '[3]'; selected = $true; available = $true },
                @{ groupId = '[2]'; runtimeId = '[4]'; selected = $false; available = $true })
            scrollContainers = @() }
    }
    $script:siblingRunner = Join-Path $PSScriptRoot '..\test-ui-sibling-exploration.ps1'
    $siblingAst = [Management.Automation.Language.Parser]::ParseFile($script:siblingRunner, [ref]$tokens, [ref]$errors)
    if ($errors.Count) { throw ($errors -join "`n") }
    $definition = $siblingAst.Find({
        param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Confirm-SiblingCollection'
    }, $true)
    . ([scriptblock]::Create($definition.Extent.Text))
}

Describe 'Prepared sibling acceptance without desktop authorization' {
    It 'Rejects a launch request before resolving binaries or reading the desktop' {
        { & $script:siblingRunner -FixturePath missing -WinAppPath missing -ProbePath missing `
            -OutputPath (Join-Path $TestDrive 'must-not-exist') -DesktopAuthorized:$false } |
            Should -Throw '*Separate desktop authorization required*'
        Join-Path $TestDrive 'must-not-exist' | Should -Not -Exist
    }

    It 'Rejects purported coverage that did not discover a third sibling' {
        $report = @{ initialObservation = @{ tabs = @(); scrollContainers = @(@{}, @{}) }
            tabActions = @(); stopReason = 'permitted_routes_exhausted'; states = 13; actions = 10
            pages = @(@{ status = 'collected'; scrolls = @(@{}, @{})
                lastObservation = @{ scrollContainers = @(@{}, @{}) } }) }
        { Confirm-SiblingCollection $report 'full' } | Should -Throw '*sibling_discovery_not_demonstrated*'
    }

    It 'Accepts a budget-limited route only when its original scroll position is restored' {
        $result = @{ originalScroll = @{ percent = 0 }
            restoration = @{ status = 'restored_scroll_position'; after = @{ percent = 0 } }
            actions = @(@{ status = 'applied' })
            states = @(@{ positionStable = $true; captures = @(@{ status = 'completed' }) },
                @{ positionStable = $true; captures = @(@{ status = 'completed' }) }) }
        $report = @{ initialObservation = @{ tabs = @(); scrollContainers = @(@{}, @{}) }
            tabActions = @(); stopReason = 'state_limit'; states = 2; actions = 1
            pages = @(@{ scrolls = @(@{ result = $result }); unexploredScrollContainers = @(@{}, @{}) }) }
        { Confirm-SiblingCollection $report 'state-limit' } | Should -Not -Throw
        $result.restoration.after.percent = 37.5
        { Confirm-SiblingCollection $report 'state-limit' } | Should -Throw '*unverified_scroll_restoration*'
    }
}

Describe 'Automatic route discovery without starting apps or reading the desktop' {
    BeforeEach {
        $script:snapshot = New-AutoSnapshot
        $script:auto = @{
            original = $script:snapshot; group = '[2]'; currentTab = '[3]'
            states = 0; maxStates = 4; actions = 0; maxActions = 3; cleanup = $false
            safeToRestore = $true; initialTab = '[3]'; cleanupDeadline = $null; restorationDeadline = $null
            visitedTabs = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
            app = ([pscustomobject]@{} | Add-Member -MemberType ScriptMethod -Name Dispose -Value {} -PassThru)
            output = $TestDrive; target = @{ windowHandle = 123 }
            clock = [Diagnostics.Stopwatch]::StartNew(); seconds = 120
            consumers = @(@{
                Name = 'example'
                Prepare = { @{ Executable = 'fake'; Arguments = @(); ExitCodes = @(0); StdoutFile = 'evidence.txt' } }
                Validate = { @{ Artifacts = @('evidence.txt'); Data = @{ independentConsumer = $true } } }
            })
            session = @{ pages = [Collections.Generic.List[object]]::new(); tabActions = [Collections.Generic.List[object]]::new()
                lastObservation = $null; unexploredTabs = @()
                restoration = @{ status = 'not_attempted'; reason = $null } }
        }
        Mock Save-Auto {}
        Mock Start-Sleep {}
        Mock Invoke-AutoProbe { @{ snapshot = $script:snapshot; actionApplied = $true } }
        Mock Invoke-AutoProcess { @{ exitCode = 0; stdout = 'independent evidence' } }
    }

    It 'Captures an initially discovered page with no scroll container using the shared consumer' {
        Collect-AutoPage
        $script:auto.session.pages.Count | Should -Be 1
        $script:auto.session.pages[0].status | Should -Be 'collected'
        $script:auto.session.pages[0].captures[0].status | Should -Be 'completed'
        Get-Content -LiteralPath (Join-Path $TestDrive 'page-000\example\evidence.txt') -Raw | Should -Be 'independent evidence'
        $script:auto.actions | Should -Be 0
        Should -Invoke Invoke-AutoProcess -Times 1 -Exactly -ParameterFilter { $Executable -eq 'fake' }
    }

    It 'Rejects changed root identities and geometry instead of guessing an equivalent page' -TestCases @(
        @{ Field = 'rootRuntimeId'; Value = '[9]' }, @{ Field = 'width'; Value = 641 }, @{ Field = 'dpi'; Value = 144 }
    ) {
        param($Field, $Value)
        $changed = $script:snapshot.Clone(); $changed[$Field] = $Value
        { Confirm-AutoRoute $changed } | Should -Throw '*window_identity_or_geometry_changed*'
    }

    It 'Rejects a second selection group rather than choosing the first group' {
        $script:snapshot.tabs += @{ groupId = '[9]'; runtimeId = '[A]'; selected = $true; available = $true }
        { Confirm-AutoRoute $script:snapshot } | Should -Throw '*multiple_tab_groups_unsupported*'
    }

    It 'Stops when the current tab changes outside the authorized transition' {
        $script:snapshot.tabs[0].selected = $false; $script:snapshot.tabs[1].selected = $true
        { Confirm-AutoRoute $script:snapshot } | Should -Throw '*tab_selection_changed*'
    }

    It 'Does not mistake two unselected or two selected headers for a route' -TestCases @(@{ Selected = $false }, @{ Selected = $true }) {
        param($Selected)
        foreach ($tab in $script:snapshot.tabs) { $tab.selected = $Selected }
        { Confirm-AutoRoute $script:snapshot } | Should -Throw '*tab_selection_ambiguous*'
    }

    It 'Requires two equal observations, including after a newly discovered page changes' {
        $script:reads = 0
        Mock Invoke-AutoProbe {
            $script:reads++
            $next = $script:snapshot.Clone()
            $next.structure = if ($script:reads -eq 1) { 'loading' } else { 'settled' }
            @{ snapshot = $next }
        }
        (Get-AutoSettled).structure | Should -Be 'settled'
        Should -Invoke Invoke-AutoProbe -Times 3 -Exactly
    }

    It 'Does not claim business readiness when the observed structure never settles' {
        $script:reads = 0
        Mock Invoke-AutoProbe {
            $next = $script:snapshot.Clone(); $next.structure = [string]($script:reads++)
            @{ snapshot = $next }
        }
        { Get-AutoSettled } | Should -Throw '*structure_not_settled*'
        Should -Invoke Invoke-AutoProbe -Times 12 -Exactly
    }

    It 'Retains an unknown tab action and never retries after an interrupted action' {
        Mock Invoke-AutoProbe { throw 'phase_deadline' } -ParameterFilter { $Operation -and $Operation[0] -eq '--select-tab-window' }
        { Select-AutoTab '[4]' } | Should -Throw '*phase_deadline*'
        $script:auto.session.tabActions[0].status | Should -Be 'unknown'
        $script:auto.currentTab | Should -Be '[3]'
        Should -Invoke Invoke-AutoProbe -Times 1 -Exactly -ParameterFilter { $Operation -and $Operation[0] -eq '--select-tab-window' }
    }

    It 'Stops before capture when the global state budget is exhausted' {
        $script:auto.states = $script:auto.maxStates
        { Collect-AutoPage } | Should -Throw '*state_limit*'
        Should -Invoke Invoke-AutoProcess -Times 0 -Exactly
    }

    It 'Finishes every consumer in the last allowed state before stopping at the next page' {
        $script:auto.maxStates = 1
        $script:auto.consumers += @{
            Name = 'second'
            Prepare = { @{ Executable = 'fake'; Arguments = @(); ExitCodes = @(0); StdoutFile = 'evidence.txt' } }
            Validate = { @{ Artifacts = @('evidence.txt'); Data = @{} } }
        }
        Collect-AutoPage
        $script:auto.states | Should -Be 1
        $script:auto.session.pages[0].status | Should -Be 'collected'
        @($script:auto.session.pages[0].captures | Where-Object status -EQ 'completed').Count | Should -Be 2
        { Collect-AutoPage } | Should -Throw '*state_limit*'
        Should -Invoke Invoke-AutoProcess -Times 2 -Exactly
    }

    It 'Reobserves sibling containers and gives the second only the remaining global budget' {
        $script:auto.maxActions = 4; $script:auto.maxStates = 6
        $script:snapshot.scrollContainers = @(
            @{ runtimeId = '[5]'; parentScrollId = $null },
            @{ runtimeId = '[6]'; parentScrollId = $null })
        $script:scrollOrder = [Collections.Generic.List[string]]::new()
        Mock Invoke-AutoScroll {
            $script:scrollOrder.Add("$Container/$Actions")
            @{ stopReason = 'reached_bottom'; restoration = @{ status = 'restored_scroll_position' }
                actions = @(@{ status = 'applied' }, @{ status = 'applied' }); states = @(@{}, @{}, @{}) }
        }
        Collect-AutoPage
        ($script:scrollOrder -join ',') | Should -Be '[5]/4,[6]/2'
        $script:auto.actions | Should -Be 4
        $script:auto.states | Should -Be 6
        $script:auto.safeToRestore | Should -BeTrue
        $script:auto.session.pages[0].status | Should -Be 'collected'
        $script:auto.session.pages[0].unexploredScrollContainers.Count | Should -Be 0
        Should -Invoke Invoke-AutoProcess -Times 0 -Exactly
    }

    It 'Discovers a new sibling after the first container finishes without revisiting the first identity' {
        $script:auto.maxActions = 4; $script:auto.maxStates = 6
        $script:snapshot.scrollContainers = @(@{ runtimeId = '[5]'; parentScrollId = $null })
        Mock Invoke-AutoScroll {
            if ($Container -eq '[5]') {
                $script:snapshot.scrollContainers += @{ runtimeId = '[7]'; parentScrollId = $null }
                $script:snapshot.structure = 'new sibling'
            }
            @{ stopReason = 'reached_bottom'; restoration = @{ status = 'unchanged' }
                actions = @(@{ status = 'applied' }); states = @(@{}, @{}) }
        }
        Collect-AutoPage
        $script:auto.session.pages[0].scrolls.containerRuntimeId | Should -Be @('[5]', '[7]')
        $script:auto.session.pages[0].lastObservation.structure | Should -Be 'new sibling'
        Should -Invoke Invoke-AutoScroll -Times 1 -Exactly -ParameterFilter { $Container -eq '[5]' }
        Should -Invoke Invoke-AutoScroll -Times 1 -Exactly -ParameterFilter { $Container -eq '[7]' }
    }
    It 'Passes a discovered horizontal axis to the shared collector' {
        $script:snapshot.scrollContainers = @(@{ runtimeId = '[5]'; parentScrollId = $null; axis = 'horizontal' })
        Mock Invoke-AutoScroll {
            @{ stopReason = 'reached_bottom'; restoration = @{ status = 'unchanged' }
                actions = @(@{ status = 'applied' }); states = @(@{}, @{}) }
        }
        Collect-AutoPage
        $script:auto.session.pages[0].scrolls[0].axis | Should -Be 'horizontal'
        Should -Invoke Invoke-AutoScroll -Times 1 -Exactly -ParameterFilter { $Container -eq '[5]' -and $Axis -eq 'horizontal' }
    }
    It 'Explores both axes of the same container with a shared remaining budget' {
        $script:auto.maxActions = 4; $script:auto.maxStates = 6
        $script:snapshot.scrollContainers = @(
            @{ runtimeId = '[5]'; parentScrollId = $null; axis = 'vertical' },
            @{ runtimeId = '[5]'; parentScrollId = $null; axis = 'horizontal' })
        $script:scrollOrder = [Collections.Generic.List[string]]::new()
        Mock Invoke-AutoScroll {
            $script:scrollOrder.Add("$Container/$Axis/$Actions")
            @{ stopReason = 'reached_bottom'; restoration = @{ status = 'restored_scroll_position' }
                actions = @(@{ status = 'applied' }, @{ status = 'applied' }); states = @(@{}, @{}, @{}) }
        }
        Collect-AutoPage
        ($script:scrollOrder -join ',') | Should -Be '[5]/vertical/4,[5]/horizontal/2'
        $script:auto.actions | Should -Be 4
        $script:auto.states | Should -Be 6
        $script:auto.session.pages[0].scrolls.axis | Should -Be @('vertical', 'horizontal')
        $script:auto.session.pages[0].unexploredScrollContainers.Count | Should -Be 0
        $script:auto.safeToRestore | Should -BeTrue
    }

    It 'Does not execute a stale sibling removed by the preceding scroll route' {
        $script:snapshot.scrollContainers = @(
            @{ runtimeId = '[5]'; parentScrollId = $null },
            @{ runtimeId = '[6]'; parentScrollId = $null })
        Mock Invoke-AutoScroll {
            $script:snapshot.scrollContainers = @(@{ runtimeId = '[5]'; parentScrollId = $null })
            $script:snapshot.structure = 'sibling removed'
            @{ stopReason = 'reached_bottom'; restoration = @{ status = 'unchanged' }
                actions = @(@{ status = 'applied' }); states = @(@{}, @{}) }
        }
        Collect-AutoPage
        $script:auto.session.pages[0].status | Should -Be 'collected'
        Should -Invoke Invoke-AutoScroll -Times 1 -Exactly -ParameterFilter { $Container -eq '[5]' }
        Should -Invoke Invoke-AutoScroll -Times 0 -Exactly -ParameterFilter { $Container -eq '[6]' }
    }

    It 'Leaves the next sibling unvisited when the first uses the last allowed state' {
        $script:auto.maxStates = 2
        $script:snapshot.scrollContainers = @(
            @{ runtimeId = '[5]'; parentScrollId = $null },
            @{ runtimeId = '[6]'; parentScrollId = $null })
        Mock Invoke-AutoScroll {
            @{ stopReason = 'reached_bottom'; restoration = @{ status = 'restored_scroll_position' }
                actions = @(@{ status = 'applied' }); states = @(@{}, @{}) }
        }
        { Collect-AutoPage } | Should -Throw '*state_limit*'
        $script:auto.states | Should -Be 2
        $script:auto.session.pages[0].unexploredScrollContainers.runtimeId | Should -Be @('[6]')
        Should -Invoke Invoke-AutoScroll -Times 1 -Exactly -ParameterFilter { $Container -eq '[5]' -and $Actions -eq 1 }
        Should -Invoke Invoke-AutoScroll -Times 0 -Exactly -ParameterFilter { $Container -eq '[6]' }
    }

    It 'Records an unknown scroll action and blocks both the next sibling and tab restoration' {
        $script:auto.currentTab = '[4]'
        $script:snapshot.tabs[0].selected = $false; $script:snapshot.tabs[1].selected = $true
        $script:snapshot.scrollContainers = @(
            @{ runtimeId = '[5]'; parentScrollId = $null },
            @{ runtimeId = '[6]'; parentScrollId = $null })
        Mock Invoke-AutoScroll {
            @{ stopReason = 'session_deadline'; restoration = @{ status = 'not_attempted' }
                actions = @(@{ status = 'unknown' }); states = @(@{}) }
        }
        { Collect-AutoPage } | Should -Throw '*session_deadline*'
        $script:auto.session.pages[0].scrolls[0].result.actions[0].status | Should -Be 'unknown'
        $script:auto.actions | Should -Be 1
        $script:auto.states | Should -Be 1
        $script:auto.safeToRestore | Should -BeFalse
        $script:auto.session.stopReason = 'session_deadline'
        Mock Select-AutoTab {}
        & $script:automaticCleanup
        Should -Invoke Select-AutoTab -Times 0 -Exactly
        Should -Invoke Invoke-AutoScroll -Times 1 -Exactly
    }

    It 'Stops on a rebuilt window identity before starting another sibling route' {
        $script:snapshot.scrollContainers = @(
            @{ runtimeId = '[5]'; parentScrollId = $null },
            @{ runtimeId = '[6]'; parentScrollId = $null })
        Mock Invoke-AutoScroll {
            $script:snapshot = $script:snapshot.Clone()
            $script:snapshot.rootRuntimeId = '[9]'
            @{ stopReason = 'reached_bottom'; restoration = @{ status = 'unchanged' }
                actions = @(@{ status = 'applied' }); states = @(@{}, @{}) }
        }
        { Collect-AutoPage } | Should -Throw '*window_identity_or_geometry_changed*'
        Should -Invoke Invoke-AutoScroll -Times 1 -Exactly
    }

    It 'Checks scroll restoration with its own bounded deadline without reopening the collection budget' {
        $script:auto.seconds = 0
        $deadline = [datetime]::UtcNow.AddSeconds(5)
        Mock Assert-AutoTarget {
            if (-not $script:auto.cleanup -or $script:auto.cleanupDeadline -le [datetime]::UtcNow) {
                throw 'collection_deadline_used_during_restoration'
            }
        }
        Confirm-AutoScrollRoute $false $deadline
        $script:auto.cleanup | Should -BeFalse
        $script:auto.cleanupDeadline | Should -BeNullOrEmpty
        $script:auto.restorationDeadline | Should -Be $deadline
        Should -Invoke Assert-AutoTarget -Times 1 -Exactly
        Should -Invoke Invoke-AutoProbe -Times 1 -Exactly
    }

    It 'Does not reset the expired-session restoration allowance between scroll and tab cleanup' {
        $script:auto.seconds = 0
        $deadline = [datetime]::UtcNow.AddSeconds(4)
        $script:auto.restorationDeadline = $deadline
        Mock Assert-AutoTarget {
            $script:auto.cleanupDeadline | Should -Be $deadline
        }
        Confirm-AutoScrollRoute $false ([datetime]::UtcNow.AddSeconds(5))
        $script:auto.currentTab = '[4]'
        $script:auto.session.stopReason = 'session_deadline'
        Mock Select-AutoTab {
            $script:auto.cleanupDeadline | Should -Be $deadline
        }
        & $script:automaticCleanup
        Should -Invoke Select-AutoTab -Times 1 -Exactly
        $script:auto.session.restoration.status | Should -Be 'original_tab_verified'
    }

    It 'Keeps identity guards during scroll cleanup and clears the temporary cleanup scope after failure' {
        $script:snapshot.rootRuntimeId = '[9]'
        $script:auto.original = New-AutoSnapshot
        Mock Assert-AutoTarget {}
        { Confirm-AutoScrollRoute $false ([datetime]::UtcNow.AddSeconds(5)) } |
            Should -Throw '*window_identity_or_geometry_changed*'
        $script:auto.cleanup | Should -BeFalse
        $script:auto.cleanupDeadline | Should -BeNullOrEmpty
    }

    It 'Does not accept a scroll restoration deadline beyond the six-second allowance' {
        Mock Assert-AutoTarget {}
        { Confirm-AutoScrollRoute $false ([datetime]::UtcNow.AddSeconds(30)) } |
            Should -Throw '*restoration_deadline*'
        $script:auto.cleanup | Should -BeFalse
        Should -Invoke Assert-AutoTarget -Times 0 -Exactly
        Should -Invoke Invoke-AutoProbe -Times 0 -Exactly
    }

    It 'Stops expired scroll restoration before reading the target or foreground' {
        { Confirm-AutoScrollRoute $false ([datetime]::UtcNow.AddSeconds(-1)) } |
            Should -Throw '*restoration_deadline*'
        $script:auto.cleanup | Should -BeFalse
        Should -Invoke Invoke-AutoProbe -Times 0 -Exactly
    }

    It 'Leaves the capture unconfirmed when the page changes while a consumer is running' {
        Mock Invoke-AutoProcess {
            $script:snapshot.structure = 'changed during capture'
            @{ exitCode = 0; stdout = 'partial evidence' }
        }
        Mock Get-AutoSettled { $script:snapshot.Clone() }
        { Collect-AutoPage } | Should -Throw '*state_changed_during_capture*'
        $script:auto.session.pages[0].captures[0].status | Should -Be 'unknown'
    }

    It 'Records nested containers but never calls the scroll driver for them' {
        $script:snapshot.scrollContainers = @(@{ runtimeId = '[5]'; parentScrollId = '[6]' })
        { Collect-AutoPage } | Should -Throw '*nested_scroll_unsupported*'
        $script:auto.session.pages[0].observation.scrollContainers.Count | Should -Be 1
        $script:auto.session.pages[0].scrolls.Count | Should -Be 0
        $script:auto.session.pages[0].unexploredScrollContainers[0].runtimeId | Should -Be '[5]'
    }

    It 'Respects a zero global action budget without selecting a discovered unvisited tab' {
        $script:auto.maxActions = 0
        Mock Assert-AutoTarget {}
        Mock Collect-AutoPage {}
        Mock Select-AutoTab {}
        & $script:automaticRun
        $script:auto.session.stopReason | Should -Be 'action_limit'
        Should -Invoke Select-AutoTab -Times 0 -Exactly
    }

    It 'Stops before selecting an unvisited tab when no capture state remains' {
        $script:auto.maxStates = 1
        Mock Assert-AutoTarget {}
        Mock Collect-AutoPage { $script:auto.states++ }
        Mock Select-AutoTab {}
        & $script:automaticRun
        $script:auto.session.stopReason | Should -Be 'state_limit'
        $script:auto.states | Should -Be 1
        $script:auto.actions | Should -Be 0
        Should -Invoke Select-AutoTab -Times 0 -Exactly
    }

    It 'Never restores a tab after an unknown action or unverified scroll cleanup' -TestCases @(
        @{ SafeScroll = $true; UnknownAction = $true }, @{ SafeScroll = $false; UnknownAction = $false }
    ) {
        param($SafeScroll, $UnknownAction)
        $script:auto.currentTab = '[4]'; $script:auto.safeToRestore = $SafeScroll
        $script:auto.session.stopReason = 'action_limit'
        if ($UnknownAction) { $script:auto.session.tabActions.Add(@{ status = 'unknown' }) }
        Mock Select-AutoTab {}
        & $script:automaticCleanup
        Should -Invoke Select-AutoTab -Times 0 -Exactly
        $script:auto.session.restoration.status | Should -Be 'not_attempted'
    }

    It 'Keeps disabled and budget-limited tab routes visible in the persisted evidence' {
        $script:auto.session.lastObservation = $script:snapshot
        $script:snapshot.tabs[1].available = $false
        $null = $script:auto.visitedTabs.Add('[3]')
        & $script:saveAutomaticEvidence
        $saved = Get-Content -LiteralPath (Join-Path $TestDrive 'exploration.json') -Raw | ConvertFrom-Json
        $saved.unexploredTabs.Count | Should -Be 1
        $saved.unexploredTabs[0].runtimeId | Should -Be '[4]'
        $saved.unexploredTabs[0].reason | Should -Be 'unavailable'
        $script:snapshot.tabs[1].available = $true
        & $script:saveAutomaticEvidence
        $saved = Get-Content -LiteralPath (Join-Path $TestDrive 'exploration.json') -Raw | ConvertFrom-Json
        $saved.unexploredTabs[0].reason | Should -Be 'not_visited'
    }
}

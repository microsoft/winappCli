# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.

BeforeAll {
    . (Join-Path $PSScriptRoot '..\UiExploration.ps1')
    function Invoke-TestUi {}
    function Confirm-TestPage {}
    function Read-TestPage {}
    function New-PageSnapshot {
        @{
            tab = @{
                properties = @{ IsSelected = 'True' }
                element = @{ type = 'TabItem'; automationId = 'FixtureTabB'; isOffscreen = $false; selector = 'tab-b-1234' }
            }
            ready = @{
                element = @{
                    automationId = 'FixturePageBReady'; name = 'Page B ready'; isOffscreen = $false
                    width = 180; height = 30; selector = 'page-b-ready-5678'
                }
            }
        }
    }
}

Describe 'Controlled tab boundaries without starting apps' {
    BeforeEach {
        $script:WinAppPath = 'fixture-test-cli'
        $script:hwnd = 123
        $script:snapshot = New-PageSnapshot
        $script:page = @{ TabSelector = 'FixtureTabB'; ReadySelector = 'FixturePageBReady'; ReadyName = 'Page B ready' }
    }

    It 'Requires both the selected tab and its visible ready content' {
        { Confirm-UiPageState $script:snapshot $script:page } | Should -Not -Throw
        $script:snapshot.ready = $null
        { Confirm-UiPageState $script:snapshot $script:page } | Should -Throw '*page_not_ready*'
    }

    It 'Rejects stale content from the other page' {
        $script:snapshot.ready.element.automationId = 'FixturePageAReady'
        $script:snapshot.ready.element.name = 'Page A ready'
        { Confirm-UiPageState $script:snapshot $script:page } | Should -Throw '*page_not_ready*'
    }

    It 'Rejects content not yet displayed' -TestCases @(
        @{ Property = 'isOffscreen'; Value = $true },
        @{ Property = 'width'; Value = 0 },
        @{ Property = 'height'; Value = 0 }
    ) {
        param($Property, $Value)
        $script:snapshot.ready.element[$Property] = $Value
        { Confirm-UiPageState $script:snapshot $script:page } | Should -Throw '*page_not_ready*'
    }

    It 'Does not try to read hidden page content when its header is not selected' {
        $script:snapshot.tab.properties.IsSelected = 'False'
        Mock Invoke-TestUi { $script:snapshot.tab | ConvertTo-Json -Depth 6 }
        $actual = Get-UiPageState $script:page 'Tabs' 123 { param($arguments, $allowed) Invoke-TestUi $arguments $allowed }
        { Confirm-UiPageState $actual $script:page } | Should -Throw '*page_not_selected*'
        Should -Invoke Invoke-TestUi -Times 1 -Exactly
    }

    It 'Rejects a ready-content replacement between the two observations' {
        $script:reads = 0
        Mock Read-TestPage {
            $script:reads++
            $result = New-PageSnapshot
            if ($script:reads -gt 1) { $result.ready.element.selector = 'replacement-ready-9012' }
            $result
        }
        { Confirm-UiStablePage $script:page { param($page) Read-TestPage $page } } | Should -Throw '*page_identity_changed*'
    }

    It 'Does not select another tab when the current page is unverified' {
        Mock Confirm-TestPage { throw 'page_not_ready' }
        Mock Invoke-TestUi {}
        { Select-UiExplorationPage @{} $script:page 'Tabs' 123 { param($page) Confirm-TestPage $page } { param($arguments, $allowed) Invoke-TestUi $arguments $allowed } } |
            Should -Throw '*page_not_ready*'
        Should -Invoke Invoke-TestUi -Times 0 -Exactly
    }

    It 'Rejects an action result naming a different window before accepting the destination' {
        Mock Confirm-TestPage { New-PageSnapshot }
        Mock Invoke-TestUi { '{"pattern":"SelectionItemPattern","requestedAction":"select","performedAction":"select","hwnd":999}' }
        { Select-UiExplorationPage @{} $script:page 'Tabs' 123 { param($page) Confirm-TestPage $page } { param($arguments, $allowed) Invoke-TestUi $arguments $allowed } } |
            Should -Throw '*page_selection_unverified*'
        Should -Invoke Confirm-TestPage -Times 1 -Exactly
    }

    It 'Accepts authorized target activation observed when the action subprocess exits' {
        $script:guardChecks = 0
        $guard = {
            param($allowed)
            $script:guardChecks++
            if ($script:guardChecks -gt 1 -and -not $allowed) { throw 'foreground_changed' }
        }
        $actual = Invoke-UiExplorationProcess -File (Join-Path $PSHOME 'pwsh.exe') `
            -Arguments @('-NoProfile', '-Command', 'Write-Output checked') -Guard $guard -MayActivateTarget $true
        $actual.Trim() | Should -Be 'checked'
        $script:guardChecks | Should -BeGreaterThan 1
    }
}

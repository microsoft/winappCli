# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.

BeforeAll {
    $source = Join-Path $PSScriptRoot '..\test-accessibility-scroll.ps1'
    $tokens = $null
    $errors = $null
    $ast = [Management.Automation.Language.Parser]::ParseFile($source, [ref]$tokens, [ref]$errors)
    if ($errors.Count -gt 0) { throw ($errors -join "`n") }
    foreach ($name in @('Stop-Collection', 'Confirm-Foreground', 'Confirm-ScrollState', 'Restore-Scroll', 'Read-OrScroll', 'Write-Session')) {
        $definition = $ast.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name }, $true)
        . ([scriptblock]::Create($definition.Extent.Text))
    }

}

Describe 'Saved scroll session evidence' {
    It 'Keeps the earlier state and displays an interrupted action outcome as unknown' {
        $script:OutputPath = Join-Path $TestDrive 'session'
        $null = New-Item -ItemType Directory -Path $script:OutputPath
        $script:MaxScrollActions = 1
        $script:TimeoutSeconds = 5
        $script:clock = [pscustomobject]@{ ElapsedMilliseconds = 5000 }
        $script:session = [ordered]@{
            elapsedMilliseconds = 0
            stopReason = 'phase_timeout'
            sampledFromTop = $true
            restoration = @{ status = 'not_attempted'; reason = 'boundary_or_uncertain_state' }
            states = @(@{ id = 'state-000'; positionBeforeCapture = 0; positionAfterCapture = 0; positionStable = $true; scrollBeforeCapture = @{ viewSizePercent = 10 }; scanStatus = 'partial' })
            actions = @(@{ index = 0; direction = 'down'; status = 'unknown'; beforePercent = 0; afterPercent = $null })
        }

        Write-Session

        $html = Get-Content -LiteralPath (Join-Path $script:OutputPath 'index.html') -Raw
        $json = Get-Content -LiteralPath (Join-Path $script:OutputPath 'session.json') -Raw | ConvertFrom-Json
        $html | Should -Match '0% to unknown'
        $html | Should -Match 'state-000/report.json'
        $json.states[0].id | Should -Be 'state-000'
        $json.actions[0].status | Should -Be 'unknown'
        $json.actions[0].afterPercent | Should -BeNullOrEmpty
        $html | Should -Match 'Bottom observed after sampling from top: False'
        $html | Should -Match '25% viewport overlap'
        $html | Should -Match 'not_attempted'
    }

    Describe 'Scroll extent and bounded restoration without starting apps' {
        BeforeEach {
            $script:original = [pscustomobject]@{ percent = 50; viewSizePercent = 10; windowWidth = 360; windowHeight = 240; dpi = 96 }
            $script:session = @{
                originalScroll = $script:original
                stopReason = 'reached_bottom'
                foregroundChange = $null
                actions = @(@{ status = 'applied' })
                lastProbe = @{ after = @{ percent = 100; viewSizePercent = 10; windowWidth = 360; windowHeight = 240; dpi = 96 } }
                restoration = @{ status = 'not_attempted'; reason = $null; before = $null; after = $null }
            }
            Mock Read-OrScroll {
                param($Operation, $Expected, $Destination, [switch]$Cleanup)
                $state = [pscustomobject]@{ percent = $(if ($Operation -eq 'read') { 100 } else { $Destination }); viewSizePercent = 10; windowWidth = 360; windowHeight = 240; dpi = 96 }
                return @{ after = $state }
            }
        }

        It 'Keeps geometry separate from position and rejects capture drift' {
            $changed = $script:original.PSObject.Copy()
            $changed.percent = 75
            { Confirm-ScrollState $script:original $changed -IgnorePosition } | Should -Not -Throw
            { Confirm-ScrollState $script:original $changed } | Should -Throw '*scroll_position_changed*'
            $changed.viewSizePercent = 9
            { Confirm-ScrollState $script:original $changed -IgnorePosition } | Should -Throw '*scroll_extent_changed*'
        }

        It 'Restores the verified original percentage with a cleanup deadline' {
            Restore-Scroll
            $script:session.restoration.status | Should -Be 'restored_scroll_position'
            $script:session.restoration.after.percent | Should -Be 50
            Should -Invoke Read-OrScroll -Times 1 -Exactly -ParameterFilter { $Operation -eq 'restore' -and $Destination -eq 50 -and $Cleanup }
        }

        It 'Does not move when the original percentage is already current' {
            $script:session.originalScroll.percent = 100
            Restore-Scroll
            $script:session.restoration.status | Should -Be 'unchanged'
            Should -Invoke Read-OrScroll -Times 0 -Exactly -ParameterFilter { $Operation -eq 'restore' }
        }

        It 'Does not restore after a foreground boundary violation' {
            $script:session.foregroundChange = @{ observedRootHandle = 3 }
            Restore-Scroll
            $script:session.restoration.reason | Should -Be 'boundary_or_uncertain_state'
            Should -Invoke Read-OrScroll -Times 0 -Exactly
        }

        It 'Does not restore after an interrupted action with an unknown outcome' {
            $script:session.actions[0].status = 'unknown'
            Restore-Scroll
            $script:session.restoration.status | Should -Be 'not_attempted'
            Should -Invoke Read-OrScroll -Times 0 -Exactly
        }

        It 'Does not issue restoration against a changed content extent' {
            Mock Read-OrScroll { return @{ after = @{ percent = 100; viewSizePercent = 9; windowWidth = 360; windowHeight = 240; dpi = 96 } } }
            Restore-Scroll
            $script:session.restoration.status | Should -Be 'incomplete'
            $script:session.restoration.reason | Should -Be 'scroll_extent_changed'
            Should -Invoke Read-OrScroll -Times 0 -Exactly -ParameterFilter { $Operation -eq 'restore' }
        }

        It 'Does not overwrite an unexpected position change during cleanup' {
            Mock Read-OrScroll { return @{ after = @{ percent = 80; viewSizePercent = 10; windowWidth = 360; windowHeight = 240; dpi = 96 } } }
            Restore-Scroll
            $script:session.restoration.status | Should -Be 'incomplete'
            $script:session.restoration.reason | Should -Be 'scroll_position_changed'
            Should -Invoke Read-OrScroll -Times 0 -Exactly -ParameterFilter { $Operation -eq 'restore' }
        }
    }
}

Describe 'Controlled scroll foreground policy without starting apps' {
    BeforeEach {
        $script:foreground = [IntPtr]1
        $script:identity = @{ WindowHandle = 2L }
        $script:session = @{
            actions = @(@{ index = 0 })
            foregroundTransitions = [Collections.Generic.List[object]]::new()
            foregroundChange = $null
        }
    }

    It 'Accepts an unchanged foreground without rebasing it' {
        { Confirm-Foreground 1 } | Should -Not -Throw
        $script:session.foregroundTransitions.Count | Should -Be 0
    }

    It 'Allows the owned fixture only after an authorized action and preserves that baseline for reads' {
        Confirm-Foreground 2 $true
        { Confirm-Foreground 2 } | Should -Not -Throw
        $script:foreground | Should -Be ([IntPtr]2)
        $script:session.foregroundTransitions.Count | Should -Be 1
        $script:session.foregroundTransitions[0].reason | Should -Be 'authorized_owned_fixture_activation'
    }

    It 'Stops a change to the fixture during a passive phase' {
        { Confirm-Foreground 2 } | Should -Throw '*foreground_changed*'
        $script:foreground | Should -Be ([IntPtr]1)
        $script:session.foregroundTransitions.Count | Should -Be 0
    }

    It 'Never accepts a different app even during an authorized action' {
        { Confirm-Foreground 3 $true } | Should -Throw '*foreground_changed*'
        $script:foreground | Should -Be ([IntPtr]1)
        $script:session.foregroundChange.observedRootHandle | Should -Be 3
    }
}

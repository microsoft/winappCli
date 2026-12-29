# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.

BeforeAll {
    . (Join-Path $PSScriptRoot '..\UiExploration.ps1')
    $source = Join-Path $PSScriptRoot '..\collect-ui-scroll.ps1'
    $tokens = $null
    $errors = $null
    $ast = [Management.Automation.Language.Parser]::ParseFile($source, [ref]$tokens, [ref]$errors)
    if ($errors.Count -gt 0) { throw ($errors -join "`n") }
    foreach ($name in @('Stop-Collection', 'Confirm-Foreground', 'Confirm-ScrollState', 'Invoke-StateConsumers', 'Restore-Scroll', 'Read-OrScroll', 'Write-Session', 'Invoke-Phase')) {
        $definition = $ast.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name }, $true)
        . ([scriptblock]::Create($definition.Extent.Text))
    }

}

Describe 'UI-tree consumer output validation without an accessibility worker' {
    It 'Rejects wrong-window and empty trees' -TestCases @(
        @{ Window = 999; Count = 1 }, @{ Window = 456; Count = 0 }
    ) {
        param($Window, $Count)
        $consumer = New-UiTreeStateConsumer -WinAppPath (Join-Path $PSHOME 'pwsh.exe')
        $json = @{ windows = @(@{ hwnd = $Window; elementCount = $Count; elements = @(@{ type = 'Button' }) }) } | ConvertTo-Json -Depth 6
        { & $consumer.Validate @{ target = @{ windowHandle = 456 } } @{ stdout = $json } } |
            Should -Throw '*empty_or_wrong_window_ui_tree*'
    }

    It 'Accepts the expected window without reading an accessibility report' {
        $consumer = New-UiTreeStateConsumer -WinAppPath (Join-Path $PSHOME 'pwsh.exe') -RootSelector 'AuthorizedRoot'
        $json = '{"windows":[{"hwnd":456,"elementCount":1,"elements":[{"type":"Button"}]}]}'
        $result = & $consumer.Validate @{ target = @{ windowHandle = 456 } } @{ stdout = $json }
        $result.Data.kind | Should -Be 'ui-tree'
        $result.Artifacts | Should -Contain 'tree.json'
    }
}

Describe 'Shared collector boundaries without starting apps' {
    It 'Pins the supplied container for both explicit applications and later fixture phases' -TestCases @(
        @{ Mode = '' }, @{ Mode = 'scroll' }
    ) {
        param($Mode)
        $script:FixtureMode = $Mode
        $script:identity = @{ WindowHandle = 456 }
        $script:app = @{ Id = 123 }
        $script:startedTicks = [datetime]::UnixEpoch.Ticks
        $script:session = @{ containerRuntimeId = '[2A,1]'; lastProbe = $null }
        Mock Invoke-Phase {
            @{ exitCode = 0; stdout = '{"status":"available","containerRuntimeId":"[2A,1]","target":{"processId":123,"windowHandle":456,"processStartedUtc":"1970-01-01T00:00:00Z"},"beforePercent":0,"afterPercent":0,"before":{},"after":{}}' }
        }
        $null = Read-OrScroll 'read'
        Should -Invoke Invoke-Phase -Times 1 -Exactly -ParameterFilter {
            $Arguments[0] -eq '--scroll-window' -and $Arguments[1] -eq '456' -and $Arguments[5] -eq '[2A,1]'
        }
        $script:session.containerRuntimeId = '[2A,2]'
        { Read-OrScroll 'read' } | Should -Throw '*scroll_probe_invalid*'
    }
    It 'Uses the discovered identity for horizontal movement without changing the vertical protocol' {
        $script:identity = @{ WindowHandle = 456 }
        $script:app = @{ Id = 123 }
        $script:startedTicks = [datetime]::UnixEpoch.Ticks
        $script:session = @{ containerRuntimeId = '[2A,1]'; lastProbe = $null }
        $script:Axis = 'horizontal'
        Mock Invoke-Phase {
            @{ exitCode = 0; stdout = '{"status":"available","containerRuntimeId":"[2A,1]","target":{"processId":123,"windowHandle":456,"processStartedUtc":"1970-01-01T00:00:00Z"},"beforePercent":0,"afterPercent":0,"before":{},"after":{}}' }
        }
        try {
            $null = Read-OrScroll 'read'
            Should -Invoke Invoke-Phase -Times 1 -Exactly -ParameterFilter {
                $Arguments[0] -eq '--scroll-horizontal-window' -and $Arguments[5] -eq '[2A,1]'
            }
        } finally { $script:Axis = 'vertical' }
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
            states = @(@{ id = 'state-000'; positionBeforeCapture = 0; positionAfterCapture = 0; positionStable = $true; captures = @(@{ name = 'example'; artifacts = @('capture.json') }) })
            actions = @(@{ index = 0; direction = 'down'; status = 'unknown'; beforePercent = 0; afterPercent = $null })
        }

        Write-Session

        $html = Get-Content -LiteralPath (Join-Path $script:OutputPath 'index.html') -Raw
        $json = Get-Content -LiteralPath (Join-Path $script:OutputPath 'exploration.json') -Raw | ConvertFrom-Json
        $html | Should -Match '0% to unknown'
        $html | Should -Match 'state-000/example/capture.json'
        $json.states[0].id | Should -Be 'state-000'
        $json.actions[0].status | Should -Be 'unknown'
        $json.actions[0].afterPercent | Should -BeNullOrEmpty
        $html | Should -Match 'Bottom observed after sampling from top: False'
        $html | Should -Match '25% viewport overlap'
        $html | Should -Match 'not_attempted'
    }

    Describe 'Consumer-independent state collection without starting apps' {
        BeforeEach {
            $script:OutputPath = $TestDrive
            $script:CaptureTimeoutSeconds = 8
            $script:session = @{ target = @{ windowHandle = 456 } }
            $script:order = [Collections.Generic.List[string]]::new()
            $script:position = @{ afterPercent = 0; after = @{ percent = 0; viewSizePercent = 10; windowWidth = 360; windowHeight = 240; dpi = 96 } }
            $script:state = @{
                id = 'state-000'; positionAfterCapture = $null; positionStable = $false
                scrollBeforeCapture = $script:position.after; scrollAfterCapture = $null
                captures = [Collections.Generic.List[object]]::new()
            }
            $script:Consumers = @(
                @{ Name = 'first'; Prepare = { $script:order.Add('prepare-first'); @{ Executable = 'fake'; Arguments = @(); ExitCodes = @(0) } }
                    Validate = { $script:order.Add('validate-first'); @{ Artifacts = @('one.txt'); Data = @{ custom = 'one' } } } },
                @{ Name = 'second'; Prepare = { $script:order.Add('prepare-second'); @{ Executable = 'fake'; Arguments = @(); ExitCodes = @(0) } }
                    Validate = { $script:order.Add('validate-second'); @{ Artifacts = @('two.txt'); Data = @{ unrelated = 'two' } } } }
            )
            Mock Write-Session {}
            Mock Invoke-Phase { $script:order.Add('run'); @{ exitCode = 0; stdout = '' } }
            Mock Read-OrScroll { $script:order.Add('verify-position'); $script:position }
        }

        It 'Completes and brackets both consumers before returning the state to the movement loop' {
            $null = Invoke-StateConsumers $script:state $script:position
            ($script:order -join ',') | Should -Be 'prepare-first,run,validate-first,verify-position,prepare-second,run,validate-second,verify-position'
            $script:state.captures.Count | Should -Be 2
            $script:state.captures[0].data.custom | Should -Be 'one'
            $script:state.captures[1].data.unrelated | Should -Be 'two'
            Should -Invoke Read-OrScroll -Times 2 -Exactly -ParameterFilter { $Operation -eq 'read' }
        }

        It 'Does not run another consumer after the first capture changed the viewport' {
            Mock Read-OrScroll {
                $changed = $script:position.after.Clone()
                $changed.percent = 37.5
                @{ afterPercent = 37.5; after = $changed }
            }
            { Invoke-StateConsumers $script:state $script:position } | Should -Throw '*scroll_position_changed*'
            $script:state.positionStable | Should -BeFalse
            $script:order | Should -Not -Contain 'prepare-second'
        }

        It 'Retains the earlier capture but stops before the next consumer when output validation fails' {
            $script:Consumers[1].Validate = { throw 'unavailable_consumer_output' }
            { Invoke-StateConsumers $script:state $script:position } | Should -Throw '*unavailable_consumer_output*'
            $script:state.captures[0].status | Should -Be 'completed'
            $script:state.captures[1].status | Should -Be 'unknown'
            Should -Invoke Read-OrScroll -Times 1 -Exactly
        }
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
        $script:session.foregroundTransitions[0].reason | Should -Be 'authorized_target_scroll_activation'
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

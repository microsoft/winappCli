#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0' }
# Tests for setup-runner.ps1 and the scripts its scheduled tasks run. Nothing here changes the machine: system
# calls are replaced, and scheduled tasks are only built as objects, never registered.

BeforeAll {
    $script:Runner = Join-Path $PSScriptRoot '..'
    $script:State = Join-Path $TestDrive 'state'
    New-Item -ItemType Directory $State -Force | Out-Null
    . (Join-Path $Runner 'watchdog.ps1') -StateDir $State
    . (Join-Path $Runner 'keeper.ps1') -StateDir $State
    . (Join-Path $Runner '..\setup-runner.ps1') -Box box-1 -ControlDir (Join-Path $TestDrive 'control') -StateDir $State

    $script:Connected = @(
        ' SESSIONNAME       USERNAME                 ID  STATE   TYPE        DEVICE '
        '>services                                    0  Disc                        '
        ' rdp-tcp#3         jaylynbarbee              2  Active                      '
        ' console                                     1  Conn                        '
        ' rdp-tcp                                 65536  Listen                      ')
    $script:Disconnected = @(
        ' SESSIONNAME       USERNAME                 ID  STATE   TYPE        DEVICE '
        '>services                                    0  Disc                        '
        '                   jaylynbarbee              2  Disc                        '
        ' console                                     1  Conn                        '
        ' rdp-tcp                                 65536  Listen                      ')
    $script:User = 'AzureAD\jaylynbarbee'

    function New-ActiveRun([string]$Name, [int]$ProcessId = 4242) {
        $runDir = Join-Path $TestDrive $Name
        New-Item -ItemType Directory $runDir -Force | Out-Null
        @{ runDir = $runDir; pid = $ProcessId; startedAt = '2026-12-01T10:00:00Z' } | ConvertTo-Json | Set-Content (Join-Path $State 'active-run.json')
        return $runDir
    }
    function Set-BoxJson {
        @{ box = 'box-1'; user = $User; devBox = @{ name = 'winappcli-benchmark-1'; project = 'WinDevelopment'
                endpoint = 'https://tenant-windev.eastus2.devcenter.azure.com/'; devCenter = $null }; repo = 'D:\repo' } |
            ConvertTo-Json -Depth 4 | Set-Content (Join-Path $State 'box.json')
    }
    $script:Now = [datetime]::new(2026, 12, 1, 18, 0, 0, [DateTimeKind]::Utc)
}

Describe 'Console handoff on disconnect' {
    It 'parses query session output, including a disconnected session with no session name' {
        $s = @(ConvertFrom-QuerySession -Text $Disconnected)
        $s.Count | Should -Be 4
        $mine = $s | Where-Object id -EQ 2
        $mine.name | Should -BeNullOrEmpty
        $mine.user | Should -Be 'jaylynbarbee'
        $mine.state | Should -Be 'Disc'
        ($s | Where-Object id -EQ 65536).state | Should -Be 'Listen'
        ($s | Where-Object id -EQ 1).user | Should -BeNullOrEmpty
    }

    It 'moves the disconnected session of the benchmark user' {
        $pick = Select-SessionToMove -Sessions (ConvertFrom-QuerySession -Text $Disconnected) -User $User
        $pick.session.id | Should -Be 2
    }

    It 'never moves a session that is still connected' {
        $pick = Select-SessionToMove -Sessions (ConvertFrom-QuerySession -Text $Connected) -User $User
        $pick.session | Should -BeNullOrEmpty
        $pick.reason | Should -Match 'still Active'
    }

    It 'does nothing when the user also has a connected session, or two disconnected ones' {
        $sessions = @(
            [pscustomobject]@{ id = 2; name = $null; user = 'jaylynbarbee'; domain = 'AzureAD'; state = 'Disc' }
            [pscustomobject]@{ id = 3; name = 'RDP-Tcp#4'; user = 'jaylynbarbee'; domain = 'AzureAD'; state = 'Active' })
        (Select-SessionToMove -Sessions $sessions -User $User).session | Should -BeNullOrEmpty
        $sessions[1].state = 'Disc'
        (Select-SessionToMove -Sessions $sessions -User $User).reason | Should -Match '2 disconnected sessions'
    }

    It "ignores other users' sessions and accepts names cut to 20 characters" {
        $other = [pscustomobject]@{ id = 5; name = $null; user = 'someoneelse'; domain = 'AzureAD'; state = 'Disc' }
        (Select-SessionToMove -Sessions @($other) -User $User).session | Should -BeNullOrEmpty
        $long = [pscustomobject]@{ id = 6; name = $null; user = 'averyveryverylongnam'; domain = $null; state = 'Disc' }
        (Select-SessionToMove -Sessions @($long) -User 'AzureAD\averyveryverylongname').session.id | Should -Be 6
    }

    It 'checks again before tscon and leaves a session that reconnected' {
        $log = New-Item -ItemType Directory (Join-Path $TestDrive 'handoff-1') -Force
        $script:reads = 0; $script:moved = @()
        $get = { $script:reads++; if ($script:reads -eq 1) { ConvertFrom-QuerySession -Text $Disconnected } else { ConvertFrom-QuerySession -Text $Connected } }
        $tscon = { param($Id) $script:moved += $Id; 0 }
        Invoke-ConsoleHandoff -User $User -LogDir $log -SettleSeconds 0 -GetSessions $get -Tscon $tscon | Should -Be 'none'
        $script:moved | Should -BeNullOrEmpty
        Get-Content (Join-Path $log 'console-handoff.log') -Raw | Should -Match 'session=2 action=none reason=reconnected'
    }

    It 'runs tscon for a disconnected session and logs the exit code' {
        $log = New-Item -ItemType Directory (Join-Path $TestDrive 'handoff-2') -Force
        $script:moved = @()
        $tscon = { param($Id) $script:moved += $Id; 0 }
        Invoke-ConsoleHandoff -User $User -LogDir $log -SettleSeconds 0 -GetSessions { ConvertFrom-QuerySession -Text $Disconnected } -Tscon $tscon | Should -Be 'moved:2'
        $script:moved | Should -Be @(2)
        Get-Content (Join-Path $log 'console-handoff.log') -Raw | Should -Match '\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ session=2 action=tscon exit=0'
    }

    It 'takes the user only from the task''s -BenchUser argument, never from box.json, which the user can edit' {
        # box.json names the benchmark user, but the SYSTEM task must not trust a file the user can write.
        Set-BoxJson
        $log = New-Item -ItemType Directory (Join-Path $TestDrive 'handoff-3') -Force
        $script:moved = @()
        $tscon = { param($Id) $script:moved += $Id; 0 }
        Invoke-ConsoleHandoff -LogDir $log -SettleSeconds 0 -GetSessions { ConvertFrom-QuerySession -Text $Disconnected } -Tscon $tscon | Should -Be 'none'
        $script:moved | Should -BeNullOrEmpty
        Get-Content (Join-Path $log 'console-handoff.log') -Raw | Should -Match 'no -BenchUser argument'
    }

    It 'logs only to a folder setup-runner made, under Program Files by default' {
        (Get-Command Invoke-ConsoleHandoff).Parameters.ContainsKey('StateDir') | Should -BeFalse
        $LogDir | Should -Be (Join-Path $env:ProgramFiles 'WinappBench\logs')
        $missing = Join-Path $TestDrive 'not-created'
        Invoke-ConsoleHandoff -LogDir $missing -SettleSeconds 0 | Should -Be 'none'
        Test-Path $missing | Should -BeFalse -Because 'SYSTEM must not create the folder with inherited, possibly user-writable permissions'
    }
}

Describe 'Watchdog' {
    BeforeEach { Remove-Item (Join-Path $State 'active-run.json') -ErrorAction SilentlyContinue }

    It 'decides what to do from the run state' {
        $run = [pscustomobject]@{ runDir = 'x'; pid = 1; startedAt = $Now.AddHours(-5); stopped = $false }
        (Get-WatchdogDecision -Run $null -ProcessAlive $false -Now $Now).action | Should -Be 'none'
        (Get-WatchdogDecision -Run ([pscustomobject]@{ runDir = 'x'; pid = 1; startedAt = $null; stopped = $true }) -ProcessAlive $false -Now $Now).action | Should -Be 'none'
        (Get-WatchdogDecision -Run $run -ProcessAlive $true -Now $Now).action | Should -Be 'none'
        (Get-WatchdogDecision -Run $run -ProcessAlive $false -Now $Now).action | Should -Be 'restart'
        (Get-WatchdogDecision -Run ([pscustomobject]@{ runDir = 'x'; pid = 1; startedAt = $null; stopped = $false; finished = $true; runId = 'r' }) -ProcessAlive $false -Now $Now).action | Should -Be 'none'
        (Get-WatchdogDecision -Run ([pscustomobject]@{ runDir = 'x'; pid = 1; startedAt = $null; stopped = $false; finished = $false; runId = 'validate-wave1a' }) -ProcessAlive $false -Now $Now).action | Should -Be 'none'
        (Get-WatchdogDecision -Run $run -ProcessAlive $false -RecentRestarts @($Now.AddMinutes(-4)) -Now $Now).action | Should -Be 'wait'
        (Get-WatchdogDecision -Run $run -ProcessAlive $false -RecentRestarts @($Now.AddMinutes(-50), $Now.AddMinutes(-35), $Now.AddMinutes(-20)) -Now $Now).action | Should -Be 'give-up'
    }

    It 'treats a reused process id as a dead run' {
        $run = [pscustomobject]@{ pid = 4242; startedAt = $Now.AddHours(-5) }
        Test-RunProcessAlive -Run $run -GetProcess { $null } | Should -BeFalse
        Test-RunProcessAlive -Run $run -GetProcess { [pscustomobject]@{ ProcessName = 'notepad'; StartTime = $Now.AddHours(-5) } } | Should -BeFalse
        Test-RunProcessAlive -Run $run -GetProcess { [pscustomobject]@{ ProcessName = 'pwsh'; StartTime = $Now.AddHours(-1) } } | Should -BeFalse
        Test-RunProcessAlive -Run $run -GetProcess { [pscustomobject]@{ ProcessName = 'pwsh'; StartTime = $Now.AddHours(-5).AddSeconds(3) } } | Should -BeTrue
    }

    It 'restarts a dead run once, notes it in interventions.log, then waits' {
        Set-BoxJson
        $runDir = New-ActiveRun 'run-dead'
        $script:starts = 0
        $start = { param($Repo) $script:starts++; 'test' }
        (Invoke-Watchdog -StateDir $State -Now $Now -GetProcess { $null } -StartRun $start -NoHeartbeat).action | Should -Be 'restart'
        (Invoke-Watchdog -StateDir $State -Now $Now.AddMinutes(5) -GetProcess { $null } -StartRun $start -NoHeartbeat).action | Should -Be 'wait'
        $script:starts | Should -Be 1
        Get-Content (Join-Path $runDir 'interventions.log') | Should -Match 'watchdog restarted run.ps1 after the process exited'
    }

    It 'leaves a stopped run alone' {
        $runDir = New-ActiveRun 'run-stopped'
        '{}' | Set-Content (Join-Path $runDir 'stopped.json')
        $script:starts = 0
        (Invoke-Watchdog -StateDir $State -Now $Now -GetProcess { $null } -StartRun { $script:starts++ } -NoHeartbeat).action | Should -Be 'none'
        $script:starts | Should -Be 0
    }
}

Describe 'Keeper' {
    BeforeAll {
        function New-Az([System.Collections.Specialized.OrderedDictionary]$Map) {
            $calls = [System.Collections.Generic.List[string]]::new()
            $invoker = {
                param([string[]]$AzArgs)
                $line = $AzArgs -join ' '; $calls.Add($line)
                foreach ($k in $Map.Keys) { if ($line -match $k) { $v = $Map[$k]; if ($v -is [scriptblock]) { return & $v } return $v } }
                throw "unexpected az call: $line"
            }.GetNewClosure()
            [pscustomobject]@{ Invoker = $invoker; Calls = $calls }
        }
        $script:Actions = @(@{ name = 'schedule-default'; actionType = 'Stop'; sourceId = '/projects/WinDevelopment/pools/p/schedules/default'
                next = @{ scheduledTime = '2026-12-02T01:00:00+00:00' } }) | ConvertTo-Json -Depth 4 -AsArray
    }
    BeforeEach {
        Remove-Item (Join-Path $State 'active-run.json'), (Join-Path $State 'alerts') -Recurse -ErrorAction SilentlyContinue
        Set-BoxJson
    }

    It 'does nothing without an active run' {
        $az = New-Az ([ordered]@{})
        (Invoke-Keeper -StateDir $State -Invoker $az.Invoker -Now $Now).status | Should -Be 'idle'
        $az.Calls.Count | Should -Be 0
    }

    It 'skips tonight''s stop and logs it' {
        $null = New-ActiveRun 'run-keep'
        $az = New-Az ([ordered]@{ 'get-access-token' = '"2026-12-01 19:00:00"'; 'list-action' = $Actions; 'skip-action' = '{}' })
        $r = Invoke-Keeper -StateDir $State -Invoker $az.Invoker -Now $Now
        $r.status | Should -Be 'ok'
        Get-Content (Join-Path $State 'logs\keeper.log') -Raw | Should -Match 'schedule-default at 2026-12-02 01:00 UTC: skipped via az skip-action'
    }

    It 'asks a person to sign in again when az is signed out, once an hour' {
        $runDir = New-ActiveRun 'run-signedout'
        $az = New-Az ([ordered]@{ 'get-access-token' = { throw 'AADSTS700082: The refresh token has expired' } })
        $r = Invoke-Keeper -StateDir $State -Invoker $az.Invoker -Now $Now -AzRetrySeconds 1
        $r.status | Should -Be 'signed-out'
        @($az.Calls | Where-Object { $_ -match 'get-access-token' }).Count | Should -Be 2 -Because 'it tries once more before alerting'
        Get-Content $r.alert -Raw | Should -Match 'Azure CLI said: AADSTS700082: The refresh token has expired'
        Get-Content $r.alert -Raw | Should -Match 'Next step: Sign in again: .*az login'
        $null = Invoke-Keeper -StateDir $State -Invoker $az.Invoker -Now $Now.AddMinutes(15) -AzRetrySeconds 0
        @(Get-ChildItem (Join-Path $State 'alerts') -Filter 'keeper-*.txt').Count | Should -Be 1
        @(Get-Content (Join-Path $runDir 'interventions.log')).Count | Should -Be 1
    }

    It 'doesn''t alert when one token request fails and the retry works' {
        $null = New-ActiveRun 'run-blip'
        $script:blip = 0
        $az = New-Az ([ordered]@{ 'get-access-token' = { if ($script:blip++ -eq 0) { throw 'az is being upgraded' } '"2026-12-01 19:00:00"' }; 'list-action' = $Actions; 'skip-action' = '{}' })
        (Invoke-Keeper -StateDir $State -Invoker $az.Invoker -Now $Now -AzRetrySeconds 1).status | Should -Be 'ok'
    }

    It 'raises an alert when the stop cannot be skipped or delayed' {
        $null = New-ActiveRun 'run-fail'
        $az = New-Az ([ordered]@{ 'get-access-token' = '"x"'; 'list-action' = $Actions; 'skip|delay' = { throw 'Forbidden' } })
        $r = Invoke-Keeper -StateDir $State -Invoker $az.Invoker -Now $Now
        $r.status | Should -Be 'failed'
        Get-Content $r.alert -Raw | Should -Match 'Could not skip or delay the Dev Box stop'
    }
}

Describe 'setup-runner.ps1 steps' {
    BeforeEach { $script:Steps.Clear() }

    It 'reports DRIFT in -Check mode and changes nothing' {
        $Check = $true
        $script:applied = 0
        Invoke-Step -What 'Thing' -Test { $false } -Apply { $script:applied++ } 6>$null
        $script:applied | Should -Be 0
        $script:Steps[-1].Status | Should -Be 'DRIFT'
    }

    It 'reports CHANGED after a fix, and FAILED when the fix does not stick' {
        $Check = $false
        $script:value = 1
        Invoke-Step -What 'Thing' -Test { $script:value -eq 0 } -Apply { $script:value = 0 } 6>$null
        $script:Steps[-1].Status | Should -Be 'CHANGED'
        Invoke-Step -What 'Other' -Test { $false } -Apply { } -Next 'Do it by hand.' 6>$null
        $script:Steps[-1].Status | Should -Be 'FAILED'
        $script:Steps[-1].Next | Should -Be 'Do it by hand.'
    }

    It 'reports a setting a policy controls as a managed limit (WARN), names the policy, and never changes it' {
        $Check = $false
        $policy = 'HKCU:\Software\Policies\Microsoft\Windows\Control Panel\Desktop'
        Mock Get-RegValue { if ($Path -eq $policy) { '1' } else { '0' } }
        Mock Set-RegValue { }
        Invoke-RegistrySetting -What 'Screen saver lock: off' -Path 'HKCU:\Control Panel\Desktop' -Name 'ScreenSaverIsSecure' -Value '0' -Type String `
            -Policies @(@{ Path = $policy; Name = 'ScreenSaverIsSecure' }) 6>$null
        $script:Steps[-1].Status | Should -Be 'WARN'
        $script:Steps[-1].What | Should -Match ([regex]::Escape("a policy sets it to 1 at $policy\ScreenSaverIsSecure"))
        Should -Invoke Set-RegValue -Times 0
    }

    It 'turns Windows Sandbox on when it is off, asks for a restart, and never touches it in -Check mode' {
        $Check = $false; $script:IsElevated = $true; $script:NeedsRestart = $false
        $script:sbState = 'Disabled'; $script:enabled = 0
        Invoke-SandboxStep -GetState { $script:sbState } -HasWsb { $false } -Enable { $script:enabled++; $script:sbState = 'EnablePending' } 6>$null
        $script:enabled | Should -Be 1
        $script:Steps[-1].Status | Should -Be 'CHANGED'
        $script:NeedsRestart | Should -BeTrue
        # Before the restart, a rerun reports it as not done yet and asks for the restart again.
        Invoke-SandboxStep -GetState { 'EnablePending' } -HasWsb { $false } -Enable { throw 'not again' } 6>$null
        $script:Steps[-1].Status | Should -Be 'DRIFT'
        $script:Steps[-1].Next | Should -Match 'restart'
        Invoke-SandboxStep -GetState { 'Enabled' } -HasWsb { $true } -Enable { throw 'not needed' } 6>$null
        $script:Steps[-1].Status | Should -Be 'OK'
        $Check = $true; $script:enabled = 0
        Invoke-SandboxStep -GetState { 'Disabled' } -HasWsb { $false } -Enable { $script:enabled++ } 6>$null
        $script:enabled | Should -Be 0
        $script:Steps[-1].Status | Should -Be 'DRIFT'
    }

    It 'reports OK for Windows Sandbox turned on by hand, and records whether setup or someone else turned it on' {
        $Check = $false; $script:IsElevated = $true
        Remove-Item (Join-Path $State 'sandbox.json') -ErrorAction SilentlyContinue
        Invoke-SandboxStep -GetState { 'Enabled' } -HasWsb { $true } -Enable { throw 'not needed' } 6>$null
        $script:Steps[-1].Status | Should -Be 'OK'
        $script:Steps[-1].What | Should -Match 'already on before setup ran'
        (Get-Content (Join-Path $State 'sandbox.json') -Raw | ConvertFrom-Json).how | Should -Be 'before-setup'
        Remove-Item (Join-Path $State 'sandbox.json')
        $script:sbState = 'Disabled'
        Invoke-SandboxStep -GetState { $script:sbState } -HasWsb { $script:sbState -eq 'Enabled' } -Enable { $script:sbState = 'EnablePending' } 6>$null
        $script:sbState = 'Enabled'
        Invoke-SandboxStep -GetState { $script:sbState } -HasWsb { $true } 6>$null
        $script:Steps[-1].What | Should -Match 'turned on by setup-runner.ps1'
    }

    It 'puts the pinned Windows SDK Build Tools in the NuGet cache, and fails when a newer one would win' {
        $Check = $false
        $profile = [pscustomobject]@{ pins = [pscustomobject]@{ windowsSdkBuildTools = '10.0.28000.2957' } }
        $script:bt = @()
        Invoke-BuildToolsStep -RunnerProfile $profile -GetVersions { $script:bt } -Install { param($v) $script:bt = @($v) } 6>$null
        $script:Steps[-1].Status | Should -Be 'CHANGED'
        Invoke-BuildToolsStep -RunnerProfile $profile -GetVersions { @('10.0.28000.2957', '10.0.26100.4188') } -Install { throw 'not needed' } 6>$null
        $script:Steps[-1].Status | Should -Be 'OK'
        Invoke-BuildToolsStep -RunnerProfile $profile -GetVersions { @('10.0.28100.1', '10.0.28000.2957') } -Install { throw 'not needed' } 6>$null
        $script:Steps[-1].Status | Should -Be 'FAILED'
        $script:Steps[-1].What | Should -Match 'found newer: 10\.0\.28100\.1'
        $Check = $true
        Invoke-BuildToolsStep -RunnerProfile $profile -GetVersions { @() } -Install { throw 'never in -Check' } 6>$null
        $script:Steps[-1].Status | Should -Be 'DRIFT'
    }

    It 'checks the Windows Sandbox app version against the pin, and fails a mismatch or a missing app' {
        $profile = [pscustomobject]@{ pins = [pscustomobject]@{ windowsSandbox = '0.8.114.0' } }
        Invoke-SandboxVersionStep -RunnerProfile $profile -GetVersion { '0.8.114.0' } 6>$null
        $script:Steps[-1].Status | Should -Be 'OK'
        Invoke-SandboxVersionStep -RunnerProfile $profile -GetVersion { '0.9.2.0' } 6>$null
        $script:Steps[-1].Status | Should -Be 'FAILED'
        $script:Steps[-1].What | Should -Match 'found 0\.9\.2\.0'
        Invoke-SandboxVersionStep -RunnerProfile $profile -GetVersion { $null } 6>$null
        $script:Steps[-1].What | Should -Match 'not installed'
    }

    It 'reports a box where Windows Sandbox is on but wsb is missing, or where turning it on is refused' {
        $Check = $false; $script:IsElevated = $true
        Invoke-SandboxStep -GetState { 'Enabled' } -HasWsb { $false } 6>$null
        $script:Steps[-1].Status | Should -Be 'FAILED'
        $script:Steps[-1].Next | Should -Match 'Microsoft Store'
        Invoke-SandboxStep -GetState { 'Disabled' } -HasWsb { $false } -Enable { throw 'The requested operation is not supported.' } 6>$null
        $script:Steps[-1].Status | Should -Be 'FAILED'
        $script:Steps[-1].What | Should -Match 'not supported'
    }

    It 'reads the Windows Sandbox state without elevation, as run.ps1''s -Check does' {
        Mock Get-WindowsOptionalFeature { throw 'The requested operation requires elevation.' }
        Mock Get-CimInstance { [pscustomobject]@{ InstallState = 1 } }
        Get-SandboxFeatureState | Should -Be 'Enabled'
        Mock Get-CimInstance { }
        Get-SandboxFeatureState | Should -Be 'Absent'
        Mock Get-CimInstance { throw 'no CIM' }
        Get-SandboxFeatureState | Should -Be 'Unknown'
    }

    It 'reads the plugged-in value from powercfg output' {
        $standby = @(
            'Power Scheme GUID: 381b4222-f694-41f0-9685-ff5bb260df2e  (Balanced)'
            '  Subgroup GUID: 238c9fa8-0aad-41ed-83f4-97be242c8f20  (Sleep)'
            '    Power Setting GUID: 29f6c1db-86da-48c5-9fdb-f2b67b1f44da  (Sleep after)'
            '      Minimum Possible Setting: 0x00000000'
            '      Maximum Possible Setting: 0xffffffff'
            '      Possible Settings increment: 0x00000001'
            '      Possible Settings units: Seconds'
            '    Current AC Power Setting Index: 0x00000708'
            '    Current DC Power Setting Index: 0x00000384')
        Get-PowerAcValue $standby | Should -Be 1800
        $hybrid = @('      Possible Setting Index: 000', '      Possible Setting Friendly Name: Off', '      Possible Setting Index: 001',
            '    Current AC Power Setting Index: 0x00000000', '    Current DC Power Setting Index: 0x00000001')
        Get-PowerAcValue $hybrid | Should -Be 0
    }

    It 'builds the automatic sign-in user name' {
        $u = Resolve-AutologonUser -Upn 'jaylyn@contoso.com' -Domain 'AzureAD' -User 'jaylyn'
        $u.DefaultUserName | Should -Be 'AzureAD\jaylyn@contoso.com'
        $u.DefaultDomainName | Should -Be 'AzureAD'
        (Resolve-AutologonUser -Domain 'REDMOND' -User 'jaylyn').DefaultUserName | Should -Be 'REDMOND\jaylyn'
        (Resolve-AutologonUser -Requested 'jaylyn@contoso.com').DefaultDomainName | Should -Be ''
    }

    It 'compares installed tool versions with pins' {
        Test-VersionPin -Installed @('22.11.0') -Pin '22.11' | Should -BeTrue
        Test-VersionPin -Installed @('9.0.300', '10.0.100') -Pin '10.0.100' | Should -BeTrue
        Test-VersionPin -Installed @('22.1.0') -Pin '22.11' | Should -BeFalse
        Test-VersionPin -Installed @() -Pin '1.0' | Should -BeFalse
        (Resolve-ToolPin $null) | Should -BeNullOrEmpty
        (Resolve-ToolPin ([pscustomobject]@{ version = '10.0.100'; wingetId = 'Microsoft.DotNet.SDK.10' })).wingetId | Should -Be 'Microsoft.DotNet.SDK.10'
        Get-ToolWingetId -Key 'dotnetSdk' -Pin (Resolve-ToolPin '9.0.300') | Should -Be 'Microsoft.DotNet.SDK.9'
    }

    It 'builds a repeating, interactive, single-instance task for the signed-in user' {
        $t = New-UserBenchTask -Script 'D:\repo\benchmarks\runner\control-poll.ps1' -RepeatMinutes 1 -TimeLimit ([TimeSpan]::FromMinutes(30)) -User 'AzureAD\jaylyn'
        $t.Triggers[0].CimClass.CimClassName | Should -Be 'MSFT_TaskLogonTrigger'
        $t.Triggers[0].Repetition.Interval | Should -Be 'PT1M'
        # Also starts in the session that is signed in now: setup never signs in again, and unlocking isn't a sign-in.
        $t.Triggers[1].CimClass.CimClassName | Should -Be 'MSFT_TaskTimeTrigger'
        $t.Triggers[1].Repetition.Interval | Should -Be 'PT1M'
        $t.Principal.LogonType | Should -Be 'Interactive'
        $t.Principal.RunLevel | Should -Be 'Limited'
        $t.Settings.MultipleInstances | Should -Be 'IgnoreNew'
        $t.Actions[0].Execute | Should -Match 'conhost\.exe$'
        $t.Actions[0].Arguments | Should -Match '^--headless ".*pwsh\.exe" -NoProfile -ExecutionPolicy Bypass -File "D:\\repo\\benchmarks\\runner\\control-poll\.ps1"$'
        $resume = New-UserBenchTask -Script 'D:\repo\benchmarks\run.ps1' -Arguments @('-Resume') -DelayMinutes 2 -TimeLimit ([TimeSpan]::Zero) -User 'AzureAD\jaylyn'
        $resume.Triggers[0].Delay | Should -Be 'PT2M'
        @($resume.Triggers).Count | Should -Be 1 -Because 'resume runs only after a real sign-in'
        $resume.Settings.ExecutionTimeLimit | Should -Be 'PT0S'
        $resume.Actions[0].Arguments | Should -Match 'run\.ps1" -Resume$'
    }

    It 'builds the disconnect task as SYSTEM on remote disconnect' {
        $t = New-ConsoleHandoffTask -User 'AzureAD\jaylyn'
        $t.Triggers[0].CimClass.CimClassName | Should -Be 'MSFT_TaskSessionStateChangeTrigger'
        $t.Triggers[0].StateChange | Should -Be 4
        $t.Principal.UserId | Should -Be 'SYSTEM'
        # SYSTEM runs the administrator-only copy, never the user-writable checkout, and gets the user and log folder
        # from its own arguments, which only administrators can change.
        $t.Actions[0].Arguments | Should -Match ([regex]::Escape("-File ""$env:ProgramFiles\WinappBench\console-on-disconnect.ps1"" -BenchUser ""AzureAD\jaylyn"" -LogDir ""$env:ProgramFiles\WinappBench\logs""") + '$')
    }

    It 'sees the disconnect task as changed when it is for another user' {
        Get-TaskFingerprint (New-ConsoleHandoffTask -User 'AzureAD\jaylyn') | Should -Not -Be (Get-TaskFingerprint (New-ConsoleHandoffTask -User 'AzureAD\other'))
    }

    It 'trusts a folder for the SYSTEM log only when only administrators can change it' {
        Test-AdminOnlyWrite $env:ProgramFiles | Should -BeTrue
        Test-AdminOnlyWrite (Join-Path $env:SystemRoot 'System32') | Should -BeTrue
        Test-AdminOnlyWrite $TestDrive | Should -BeFalse -Because 'the user owns and can write their temp folder'
    }

    It 'refuses the SYSTEM task when pwsh.exe is outside Program Files' {
        Test-UnderProgramFiles (Join-Path $env:ProgramFiles 'PowerShell\7\pwsh.exe') | Should -BeTrue
        Test-UnderProgramFiles (Join-Path $env:LOCALAPPDATA 'Microsoft\powershell\pwsh.exe') | Should -BeFalse
        Test-UnderProgramFiles "$($env:ProgramFiles)Evil\pwsh.exe" | Should -BeFalse
        $saved = $script:Pwsh
        try {
            $script:Pwsh = Join-Path $env:LOCALAPPDATA 'Microsoft\powershell\pwsh.exe'
            Mock Invoke-TaskStep { }
            Mock Write-Step { }
            Invoke-HandoffTaskStep
            Should -Invoke Invoke-TaskStep -Times 0
            Should -Invoke Write-Step -Times 1 -ParameterFilter { $Status -eq 'FAILED' -and $What -match 'outside|isn''t under' }
        }
        finally { $script:Pwsh = $saved }
    }

    It 'sees a task as changed when its schedule differs' {
        $a = New-UserBenchTask -Script 'D:\x.ps1' -RepeatMinutes 5 -User 'AzureAD\jaylyn'
        $b = New-UserBenchTask -Script 'D:\x.ps1' -RepeatMinutes 5 -User 'AzureAD\jaylyn'
        $c = New-UserBenchTask -Script 'D:\x.ps1' -RepeatMinutes 15 -User 'AzureAD\jaylyn'
        Get-TaskFingerprint $a | Should -Be (Get-TaskFingerprint $b)
        Get-TaskFingerprint $a | Should -Not -Be (Get-TaskFingerprint $c)
    }

    It 'writes box.json with the lane, user, Dev Box and setup hash' {
        $id = [pscustomobject]@{ name = 'winappcli-benchmark-1'; project = 'WinDevelopment'; endpoint = 'https://e/'; devCenter = $null }
        $p = [pscustomobject]@{ devBox = [pscustomobject]@{ project = 'WinDevelopment'; devCenter = 'windev'; endpoint = $null } }
        $r = New-BoxRecord -Identity $id -RunnerProfile $p -Existing $null -Now $Now
        $r.box | Should -Be 'box-1'
        $r.user | Should -Match '\\'
        $r.devBox.name | Should -Be 'winappcli-benchmark-1'
        $r.devBox.devCenter | Should -Be 'windev'
        $r.setupHash | Should -Match '^sha256:[0-9a-f]{64}$'
        $r.setupAt | Should -Be '2026-12-01T18:00:00Z'
        # Re-running setup later is not drift: setupAt is left out of the comparison.
        $later = New-BoxRecord -Identity $id -RunnerProfile $p -Existing $null -Now $Now.AddDays(1)
        Get-BoxRecordKey ([pscustomobject]$later) | Should -Be (Get-BoxRecordKey ([pscustomobject]$r))
    }
}

Describe 'setup-runner.ps1 -Check from run.ps1 (not elevated, no prompts)' {
    BeforeEach {
        $script:Steps.Clear()
        $Check = $true
        $script:IsElevated = $false
        Mock Read-Host { throw 'setup must not prompt during -Check' }
        Mock Test-LsaSecret { throw 'LSA secrets need elevation' }
    }

    It 'does not fail just because it is not elevated' {
        Test-Prerequisites 6>$null | Out-Null
        ($script:Steps | Where-Object What -Like 'Running elevated*').Status | Should -Be 'SKIPPED'
    }

    It 'checks the automatic sign-in that setup recorded, without reading the LSA secret' {
        $saved = [pscustomobject]@{ autologon = [pscustomobject]@{ user = 'AzureAD\jaylyn@contoso.com'; domain = 'AzureAD' } }
        $script:Autologon = Resolve-AutologonPlan -Saved $saved
        Mock Get-RegValue {
            switch ($Name) { 'DefaultUserName' { 'AzureAD\jaylyn@contoso.com' } 'DefaultDomainName' { 'AzureAD' } 'AutoAdminLogon' { '1' } default { $null } }
        }
        Invoke-AutologonStep 6>$null
        @($script:Steps | Where-Object Status -In 'FAILED', 'DRIFT') | Should -BeNullOrEmpty
        ($script:Steps | Where-Object What -Like 'Sign-in password*').Status | Should -Be 'SKIPPED'
        Should -Invoke Test-LsaSecret -Times 0
        Should -Invoke Read-Host -Times 0
    }

    It 'passes a box that was set up with -SkipAutologon' {
        $script:Autologon = Resolve-AutologonPlan -Saved ([pscustomobject]@{ autologon = $null })
        $script:Autologon | Should -BeNullOrEmpty
        Invoke-AutologonStep 6>$null
        $script:Steps[-1].Status | Should -Be 'SKIPPED'
    }

    It 'reports "not signed in to Azure CLI" instead of running az login' {
        $script:azCalls = @()
        function az { $script:azCalls += ($args -join ' '); $global:LASTEXITCODE = 0 }
        Mock Get-AzCliVersion { [version]'2.80.0' }
        Mock Test-AzSignedIn { $false }
        Mock Get-DevBoxIdentity { throw 'must not look up the Dev Box when signed out' }
        Invoke-AzureCliSteps -RunnerProfile ([pscustomobject]@{}) 6>$null | Should -BeNullOrEmpty
        $failed = @($script:Steps | Where-Object Status -EQ 'FAILED')
        $failed.Count | Should -Be 1
        $failed[0].What | Should -Be 'not signed in to Azure CLI'
        $script:azCalls | Should -Not -Contain 'login --only-show-errors --output none'
        @($script:azCalls | Where-Object { $_ -match 'login' }).Count | Should -Be 0
    }
}
Describe 'Lock settings an earlier setup turned off' {
    It 'puts back only the values that earlier setup wrote, and leaves any other value alone' {
        $script:Steps.Clear(); $Check = $false
        $values = @{
            'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System|InactivityTimeoutSecs' = 0
            'HKCU:\Control Panel\Desktop|ScreenSaverIsSecure' = '0'
            'HKCU:\Software\Microsoft\Windows NT\CurrentVersion\Winlogon|EnableGoodbye' = 1
        }
        Mock Get-RegValue { $values["$Path|$Name"] }
        Mock Set-RegValue { }
        Mock Remove-ItemProperty { }
        Invoke-LockRestoreSteps 6>$null
        Should -Invoke Remove-ItemProperty -Times 1 -ParameterFilter { $Name -eq 'InactivityTimeoutSecs' }
        Should -Invoke Set-RegValue -Times 1 -ParameterFilter { $Name -eq 'ScreenSaverIsSecure' -and $Value -eq '1' }
        Should -Invoke Remove-ItemProperty -Times 0 -ParameterFilter { $Name -eq 'EnableGoodbye' }
        @($script:Steps | Where-Object Status -eq 'CHANGED').Count | Should -Be 2
    }
    It 'never writes a lock setting in -Check mode' {
        $script:Steps.Clear(); $Check = $true
        Mock Get-RegValue { if ($Name -eq 'ScreenSaverIsSecure') { '0' } }
        Mock Set-RegValue { }
        Invoke-LockRestoreSteps 6>$null
        Should -Invoke Set-RegValue -Times 0
        $script:Steps[-1].Status | Should -Be 'DRIFT'
    }
    It 'only reads the idle lock, and reports a managed one as WARN' {
        $script:Steps.Clear(); $Check = $false
        Mock Get-ManagedPolicyLimits { [pscustomobject]@{ idleLockMinutes = 60; idleLockSource = 'DeviceLock (Intune)'; updatePauseBlocked = $true; updatePauseSource = 'x' } }
        Mock Set-RegValue { }
        Mock Get-RegValue { 0 }
        Invoke-NoLockSteps 6>$null
        ($script:Steps | Where-Object What -match 'locks after 60').Status | Should -Be 'WARN'
        Should -Invoke Set-RegValue -Times 0 -ParameterFilter { $Name -match 'ScreenSaver|InactivityTimeout|EnableGoodbye' }
    }
}

Describe '.NET desktop runtimes for the benchmark' {
    It 'installs the base and desktop runtime of each pinned version, skipping the ones already there' {
        $Check = $false
        $script:Steps.Clear()
        $script:desk = @('8.0.34', '9.0.23', '10.0.15'); $script:core = @('10.0.15')
        Mock Get-BenchDotnet { [pscustomobject]@{ root = 'x'; exe = 'x'; sdks = @('10.0.404'); runtimes = $script:desk; coreRuntimes = $script:core } }
        Mock Get-DotnetInstaller { 'dotnet-install.ps1' }
        Mock Install-DotnetRuntime { if ($Runtime -eq 'dotnet') { $script:core += $Version } else { $script:desk += $Version } }
        Invoke-DotnetRuntimeStep -RunnerProfile ([pscustomobject]@{ pins = [pscustomobject]@{ dotnetRuntimes = @('8.0.34', '9.0.23', '10.0.15') } }) 6>$null
        Should -Invoke Install-DotnetRuntime -Times 2 -Exactly
        Should -Invoke Install-DotnetRuntime -Times 1 -Exactly -ParameterFilter { $Runtime -eq 'dotnet' -and $Version -eq '8.0.34' }
        Should -Invoke Install-DotnetRuntime -Times 1 -Exactly -ParameterFilter { $Runtime -eq 'dotnet' -and $Version -eq '9.0.23' }
        $script:Steps[-1].Status | Should -Be 'CHANGED'
        # A fresh box gets both runtimes of every version.
        $script:Steps.Clear(); $script:desk = @(); $script:core = @()
        Invoke-DotnetRuntimeStep -RunnerProfile ([pscustomobject]@{ pins = [pscustomobject]@{ dotnetRuntimes = @('8.0.34') } }) 6>$null
        Should -Invoke Install-DotnetRuntime -Times 1 -Exactly -ParameterFilter { $Runtime -eq 'windowsdesktop' -and $Version -eq '8.0.34' }
        Should -Invoke Install-DotnetRuntime -Times 2 -Exactly -ParameterFilter { $Runtime -eq 'dotnet' -and $Version -eq '8.0.34' }
    }
}

Describe 'Copilot CLI pin' {
    It 'runner-profile.json pins the same Copilot CLI the harness installs, so trials and the fingerprint agree' {
        $root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
        $profilePin = (Get-Content (Join-Path $root 'runner-profile.json') -Raw | ConvertFrom-Json).pins.copilotCli
        $pkg = (Get-Content (Join-Path $root 'apps\package.json') -Raw | ConvertFrom-Json).overrides.'@github/copilot'
        $profilePin | Should -Not -BeNullOrEmpty
        $profilePin | Should -Be $pkg
    }
}

#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0' }

BeforeAll {
    Import-Module (Join-Path $PSScriptRoot '..\lib\DevBox.psm1') -Force

    $script:RunnerProfile = @'
{ "arch": "x64", "cores": 32, "memoryGb": 128, "region": "eastus2",
  "devBox": { "project": "WinDevelopment", "devCenter": null, "endpoint": null },
  "image": { "name": null, "allowedVersions": [] },
  "pins": { "copilotCli": null, "dotnetSdk": null, "node": null, "pwsh": null, "git": null } }
'@ | ConvertFrom-Json

    $script:Endpoint = 'https://72f988bf-86f1-41af-91ab-2d7cd011db47-windev.eastus2.devcenter.azure.com/'
    function New-DevBoxRecord([int]$N) {
        [ordered]@{
            name = "winappcli-benchmark-$N"; projectName = 'WinDevelopment'; poolName = 'winappcli-bench-pool'; location = 'eastus2'
            hibernateSupport = 'Enabled'; powerState = 'Running'; localAdministrator = 'Enabled'; provisioningState = 'Succeeded'
            uri = "$($script:Endpoint)projects/WinDevelopment/users/me/devboxes/winappcli-benchmark-$N"
            user = '0d2b6f5e-1b7a-4a3c-9a52-6a0c2f1b0c11'
            hardwareProfile = [ordered]@{ skuName = 'general_i_32c128gb1024ssd_v2'; vCPUs = 32; memoryGB = 128 }
            storageProfile = [ordered]@{ osDisk = [ordered]@{ diskSizeGB = 1024 } }
            imageReference = [ordered]@{ name = 'microsoftwindowsdesktop_windows-ent-cpc_win11-24h2-ent-cpc'; version = '1.0.0'
                operatingSystem = 'Windows11'; osBuildNumber = '24H2'; publishedDate = '2026-10-01T00:00:00+00:00' }
            createdTime = '2026-11-20T15:04:05.1234567+00:00'
        }
    }
    $script:FourBoxes = (1..4 | ForEach-Object { New-DevBoxRecord $_ }) | ConvertTo-Json -Depth 5

    # A fake az: the first pattern that matches the joined arguments wins. A scriptblock value can throw (az failed).
    function New-AzFake([System.Collections.Specialized.OrderedDictionary]$Map) {
        $calls = [System.Collections.Generic.List[string]]::new()
        $ep = $script:Endpoint
        $invoker = {
            param([string[]]$AzArgs)
            $line = $AzArgs -join ' '
            $calls.Add($line)
            # The dev center lookup (Resource Graph) answers with the test endpoint unless a test maps it.
            if ($line -match '^graph query' -and -not @($Map.Keys | Where-Object { $line -match $_ })) { return (@{ count = 1; data = @(@{ uri = $ep }) } | ConvertTo-Json -Depth 4) }
            foreach ($k in $Map.Keys) {
                if ($line -match $k) {
                    $v = $Map[$k]
                    if ($v -is [scriptblock]) { return & $v $line }
                    return $v
                }
            }
            throw "unexpected az call: $line"
        }.GetNewClosure()
        return [pscustomobject]@{ Invoker = $invoker; Calls = $calls }
    }

    function New-ActionJson([string]$Name, [datetime]$At, [Nullable[datetime]]$SuspendedUntil, [string]$Type = 'Stop') {
        $o = [ordered]@{ name = $Name; actionType = $Type; sourceId = '/projects/WinDevelopment/pools/winappcli-bench-pool/schedules/default'
            next = [ordered]@{ scheduledTime = $At.ToString('yyyy-MM-ddTHH:mm:ss+00:00') } }
        if ($SuspendedUntil) { $o.suspendedUntil = $SuspendedUntil.ToString('yyyy-MM-ddTHH:mm:ss+00:00') }
        return $o
    }
    $script:Identity = [pscustomobject]@{ name = 'winappcli-benchmark-1'; project = 'WinDevelopment'; endpoint = $Endpoint; devCenter = $null }
    $script:Now = [datetime]::new(2026, 12, 1, 18, 0, 0, [DateTimeKind]::Utc)
}

Describe 'Get-DevBoxIdentity' {
    It 'matches this computer name case-insensitively and reads the record' {
        $az = New-AzFake ([ordered]@{ 'dev-box list' = $FourBoxes })
        $hostName = 'WINAPPCLI-BENCHMARK-2'
        $id = Get-DevBoxIdentity -RunnerProfile $RunnerProfile -ComputerName $hostName -StateDir $TestDrive -Invoker $az.Invoker
        $id.name | Should -Be 'winappcli-benchmark-2'
        $id.matchedBy | Should -Be 'computer name'
        $id.project | Should -Be 'WinDevelopment'
        $id.pool | Should -Be 'winappcli-bench-pool'
        $id.location | Should -Be 'eastus2'
        $id.hibernateSupport | Should -Be 'Enabled'
        $id.image.version | Should -Be '1.0.0'
        $id.hardwareProfile.vCPUs | Should -Be 32
        $id.endpoint | Should -Be $Endpoint
        $list = @($az.Calls | Where-Object { $_ -match 'dev-box list' })[0]
        $list | Should -Match '--project WinDevelopment'
        $list | Should -Match '--user-id me'
        $list | Should -Match ([regex]::Escape("--endpoint $Endpoint"))
    }

    It 'falls back to the name saved in box.json' {
        $dir = Join-Path $TestDrive 'saved'; New-Item -ItemType Directory $dir | Out-Null
        @{ devBox = @{ name = 'winappcli-benchmark-3' } } | ConvertTo-Json | Set-Content (Join-Path $dir 'box.json')
        $az = New-AzFake ([ordered]@{ 'dev-box list' = $FourBoxes })
        $hostName = 'CPC-jaylb-ABC12'
        $id = Get-DevBoxIdentity -RunnerProfile $RunnerProfile -ComputerName $hostName -StateDir $dir -Invoker $az.Invoker
        $id.name | Should -Be 'winappcli-benchmark-3'
        $id.matchedBy | Should -Be 'box.json'
    }

    It 'lets the person pick once when several boxes match nothing' {
        $az = New-AzFake ([ordered]@{ 'dev-box list' = $FourBoxes })
        $script:picks = 0
        $picker = { param($Records) $script:picks++; $Records[3] }
        $hostName = 'CPC-jaylb-ABC12'
        $id = Get-DevBoxIdentity -RunnerProfile $RunnerProfile -ComputerName $hostName -StateDir $TestDrive -AllowPrompt -Picker $picker -Invoker $az.Invoker
        $id.name | Should -Be 'winappcli-benchmark-4'
        $id.matchedBy | Should -Be 'picked'
        $script:picks | Should -Be 1
    }

    It 'returns $null with a reason when it cannot tell and may not ask' {
        $az = New-AzFake ([ordered]@{ 'dev-box list' = $FourBoxes })
        $reason = $null
        $hostName = 'CPC-jaylb-ABC12'
        $id = Get-DevBoxIdentity -RunnerProfile $RunnerProfile -ComputerName $hostName -StateDir $TestDrive -Invoker $az.Invoker -FailureReason ([ref]$reason) -WarningAction SilentlyContinue
        $id | Should -BeNullOrEmpty
        $reason | Should -Match 'Found 4 Dev Boxes'
    }

    It 'takes the only Dev Box and passes the endpoint from the profile' {
        $p = $RunnerProfile | ConvertTo-Json -Depth 5 | ConvertFrom-Json
        $p.devBox.endpoint = $Endpoint
        $az = New-AzFake ([ordered]@{ 'dev-box list' = ((New-DevBoxRecord 1) | ConvertTo-Json -Depth 5) })
        $hostName = 'CPC-1'
        $id = Get-DevBoxIdentity -RunnerProfile $p -ComputerName $hostName -StateDir $TestDrive -Invoker $az.Invoker
        $id.matchedBy | Should -Be 'only Dev Box'
        $az.Calls[0] | Should -Match ([regex]::Escape("--endpoint $Endpoint"))
    }

    It 'returns $null with the az error when listing fails' {
        $az = New-AzFake ([ordered]@{ 'dev-box list' = { throw "ERROR: Please run 'az login' to setup account." } })
        $reason = $null
        Get-DevBoxIdentity -RunnerProfile $RunnerProfile -StateDir $TestDrive -Invoker $az.Invoker -FailureReason ([ref]$reason) -WarningAction SilentlyContinue | Should -BeNullOrEmpty
        $reason | Should -Match 'az login'
    }

    It 'returns $null right away when Azure CLI is not installed' {
        Mock -ModuleName DevBox Get-Command { $null } -ParameterFilter { $Name -eq 'az' }
        $reason = $null
        Get-DevBoxIdentity -FailureReason ([ref]$reason) -WarningAction SilentlyContinue | Should -BeNullOrEmpty
        $reason | Should -Be 'Azure CLI (az) is not installed.'
    }
}

Describe 'Get-DevBoxActions' {
    It 'reads actions as UTC times, with skipped actions counted from suspendedUntil' {
        $json = @((New-ActionJson 'schedule-default' $Now.AddHours(7) $Now.AddHours(31))) | ConvertTo-Json -Depth 5 -AsArray
        $az = New-AzFake ([ordered]@{ 'list-action' = $json })
        $a = @(Get-DevBoxActions -Identity $Identity -Invoker $az.Invoker)
        $a.Count | Should -Be 1
        $a[0].scheduledTime.Kind | Should -Be 'Utc'
        $a[0].scheduledTime | Should -Be $Now.AddHours(7)
        $a[0].effectiveTime | Should -Be $Now.AddHours(31)
        $a[0].sourceType | Should -Be 'Schedule'
    }

    It 'falls back to the REST API, which wraps actions in value' {
        $rest = @{ value = @(New-ActionJson 'schedule-default' $Now.AddHours(7) $null) } | ConvertTo-Json -Depth 6
        $az = New-AzFake ([ordered]@{ 'list-action' = { throw 'list-action is not a command' }; '^rest --method get' = $rest })
        $a = @(Get-DevBoxActions -Identity $Identity -Invoker $az.Invoker)
        $a[0].name | Should -Be 'schedule-default'
        $az.Calls[1] | Should -Match 'devboxes/winappcli-benchmark-1/actions'
    }
}

Describe 'Invoke-DevBoxKeep' {
    It 'skips actions before Until and leaves later ones alone' {
        $actions = @(
            (New-ActionJson 'schedule-default' $Now.AddHours(7) $null)
            (New-ActionJson 'schedule-weekend' $Now.AddHours(40) $null)) | ConvertTo-Json -Depth 5 -AsArray
        $az = New-AzFake ([ordered]@{ 'list-action' = $actions; 'skip-action' = '{"name":"schedule-default","suspendedUntil":"2026-12-03T01:00:00+00:00"}' })
        $r = Invoke-DevBoxKeep -Identity $Identity -Until $Now.AddHours(26) -Invoker $az.Invoker
        $r.failures | Should -BeNullOrEmpty
        ($r.results | Where-Object name -EQ 'schedule-default').status | Should -Be 'skipped'
        ($r.results | Where-Object name -EQ 'schedule-default').newTime | Should -Be ([datetime]::new(2026, 12, 3, 1, 0, 0, [DateTimeKind]::Utc))
        ($r.results | Where-Object name -EQ 'schedule-weekend').status | Should -Be 'not-needed'
        @($az.Calls | Where-Object { $_ -match 'skip-action' }).Count | Should -Be 1
        ($az.Calls | Where-Object { $_ -match 'skip-action' }) | Should -Match '--action-name schedule-default'
    }

    It 'falls back to delaying by at most 8 hours when skipping fails' {
        $actions = @(@{ name = 'schedule-default'; actionType = 'Stop'; scheduledTime = $Now.AddHours(3); effectiveTime = $Now.AddHours(3); suspendedUntil = $null })
        $az = New-AzFake ([ordered]@{ 'skip-action' = { throw 'skip failed' }; ':skip' = { throw 'rest skip failed' }; 'delay-action' = '{}' })
        $r = Invoke-DevBoxKeep -Identity $Identity -Until $Now.AddHours(26) -Actions $actions -Invoker $az.Invoker
        $r.results[0].status | Should -Be 'delayed'
        $r.results[0].method | Should -Be 'az delay-action'
        $r.results[0].newTime | Should -Be $Now.AddHours(11)
        ($az.Calls | Where-Object { $_ -match 'delay-action' }) | Should -Match '--delay-time 08:00'
        $r.failures | Should -BeNullOrEmpty
    }

    It 'delays only as far as Until when that is sooner than 8 hours' {
        $actions = @(@{ name = 'schedule-default'; actionType = 'Stop'; scheduledTime = $Now.AddHours(1); effectiveTime = $Now.AddHours(1); suspendedUntil = $null })
        $az = New-AzFake ([ordered]@{ 'skip-action' = { throw 'no' }; ':skip' = { throw 'no' }; 'delay-action' = '{}' })
        $r = Invoke-DevBoxKeep -Identity $Identity -Until $Now.AddHours(3).AddMinutes(30) -Actions $actions -Invoker $az.Invoker
        ($az.Calls | Where-Object { $_ -match 'delay-action' }) | Should -Match '--delay-time 02:30'
        $r.results[0].newTime | Should -Be $Now.AddHours(3).AddMinutes(30)
    }

    It 'reports a failure with every error when nothing works' {
        $actions = @(@{ name = 'schedule-default'; actionType = 'Stop'; scheduledTime = $Now.AddHours(3); effectiveTime = $Now.AddHours(3); suspendedUntil = $null })
        $az = New-AzFake ([ordered]@{ '.' = { throw 'AuthorizationFailed' } })
        $r = Invoke-DevBoxKeep -Identity $Identity -Until $Now.AddHours(26) -Actions $actions -Invoker $az.Invoker
        $r.results[0].status | Should -Be 'failed'
        $r.failures.Count | Should -Be 1
        $r.failures[0] | Should -Match 'schedule-default'
        $r.failures[0] | Should -Match 'az skip-action: AuthorizationFailed'
        $r.failures[0] | Should -Match 'REST delay: AuthorizationFailed'
    }

    It 'does not try to delay an action already delayed the full 8 hours' {
        $actions = @(@{ name = 'schedule-default'; actionType = 'Stop'; scheduledTime = $Now.AddHours(1); effectiveTime = $Now.AddHours(9); suspendedUntil = $Now.AddHours(9) })
        $az = New-AzFake ([ordered]@{ 'skip' = { throw 'cannot skip' } })
        $r = Invoke-DevBoxKeep -Identity $Identity -Until $Now.AddHours(26) -Actions $actions -Invoker $az.Invoker
        $r.results[0].status | Should -Be 'failed'
        $r.results[0].error | Should -Match 'already delayed'
        @($az.Calls | Where-Object { $_ -match 'delay' }).Count | Should -Be 0
    }

    It 'reports a failure when the schedule cannot be read' {
        $az = New-AzFake ([ordered]@{ '.' = { throw 'token expired' } })
        $r = Invoke-DevBoxKeep -Identity $Identity -Until $Now.AddHours(26) -Invoker $az.Invoker
        $r.failures[0] | Should -Match 'Could not read the Dev Box schedule'
    }
}

Describe 'Test-RunFitsSchedule' {
    It 'fits when nothing is scheduled before the expected finish' {
        $actions = @(@{ name = 'schedule-default'; actionType = 'Stop'; effectiveTime = $Now.AddHours(30); sourceType = 'Schedule' })
        $r = Test-RunFitsSchedule -Identity $Identity -ExpectedFinish $Now.AddHours(20) -Actions $actions
        $r.fits | Should -BeTrue
        $r.nextAction.name | Should -Be 'schedule-default'
    }

    It 'does not fit when a stop comes first, and says when' {
        $actions = @(@{ name = 'schedule-default'; actionType = 'Stop'; effectiveTime = $Now.AddHours(7); sourceType = 'Schedule' })
        $r = Test-RunFitsSchedule -Identity $Identity -ExpectedFinish $Now.AddHours(20) -Actions $actions
        $r.fits | Should -BeFalse
        $r.message | Should -Match 'will stop at 2026-12-02 01:00 UTC \(schedule-default\)'
    }

    It 'fits when the action is suspended until after the finish' {
        $json = @((New-ActionJson 'schedule-default' $Now.AddHours(7) $Now.AddHours(31))) | ConvertTo-Json -Depth 5 -AsArray
        $az = New-AzFake ([ordered]@{ 'list-action' = $json })
        (Test-RunFitsSchedule -Identity $Identity -ExpectedFinish $Now.AddHours(20) -Invoker $az.Invoker).fits | Should -BeTrue
    }

    It 'does not fit when the schedule cannot be read' {
        $az = New-AzFake ([ordered]@{ '.' = { throw 'not signed in' } })
        $r = Test-RunFitsSchedule -Identity $Identity -ExpectedFinish $Now.AddHours(20) -Invoker $az.Invoker
        $r.fits | Should -BeFalse
        $r.message | Should -Match 'az login'
    }

    It 'warns about hibernate on disconnect' {
        $actions = @(@{ name = 'idle-hibernateondisconnect'; actionType = 'Hibernate'; effectiveTime = $null; sourceType = 'Idle' })
        $r = Test-RunFitsSchedule -Identity $Identity -ExpectedFinish $Now.AddHours(20) -Actions $actions
        $r.fits | Should -BeTrue
        $r.message | Should -Match 'Remote Desktop disconnects'
    }
}

Describe 'Compare-RunnerProfile' {
    BeforeAll {
        function New-Machine([hashtable]$Change = @{}) {
            $m = [ordered]@{ cpu = 'Intel Xeon'; cores = 32; memoryGb = 127.9; osBuild = '26100.2605'; arch = 'x64'; region = 'East US 2'
                project = 'WinDevelopment'; image = 'win11-24h2'; imageVersion = '1.0.0' }
            foreach ($k in $Change.Keys) { $m[$k] = $Change[$k] }
            [pscustomobject]$m
        }
    }

    It 'matches when values agree, ignoring region spelling and small memory differences' {
        $r = Compare-RunnerProfile -Profile $RunnerProfile -Machine (New-Machine)
        $r.matches | Should -BeTrue
        $r.mismatches | Should -BeNullOrEmpty
        $r.notes | Should -Contain 'Image name is not pinned yet.'
        $r.notes | Should -Contain 'Image version is not pinned yet.'
    }

    It 'explains a region mismatch in a plain sentence' {
        $r = Compare-RunnerProfile -Profile $RunnerProfile -Machine (New-Machine @{ region = 'westus2' })
        $r.matches | Should -BeFalse
        $r.mismatches | Should -Be @('This box is in westus2; release runs need eastus2.')
    }

    It 'refuses an image version that is not allowed' {
        $p = $RunnerProfile | ConvertTo-Json -Depth 5 | ConvertFrom-Json
        $p.image.name = 'win11-24h2'; $p.image.allowedVersions = @('2.0.0', '2.0.1')
        $r = Compare-RunnerProfile -Profile $p -Machine (New-Machine)
        $r.mismatches | Should -Be @('This box uses image version 1.0.0; release runs allow only 2.0.0, 2.0.1.')
        $r.notes | Should -Not -Contain 'Image name is not pinned yet.'
    }

    It 'refuses a box on a different Windows build than the pinned one' {
        $p = $RunnerProfile | ConvertTo-Json -Depth 5 | ConvertFrom-Json
        $p | Add-Member -Force pins ([pscustomobject]@{ windowsBuild = '26300.9974' })
        (Compare-RunnerProfile -Profile $p -Machine (New-Machine @{ osBuild = '26300.9974' })).matches | Should -BeTrue
        (Compare-RunnerProfile -Profile $p -Machine (New-Machine)).mismatches | Should -Be @('This box runs Windows build 26100.2605; release runs need 26300.9974 (every box must be on the same build).')
    }
    It 'counts a pinned runtime only when both its base and desktop runtimes are there' {
        $pins = @('8.0.34', '9.0.23', '10.0.15')
        Get-DotnetRuntimeMismatch -Desktop $pins -Core $pins -Pins $pins -Root 'C:\winapp-bench\dotnet' | Should -BeNullOrEmpty
        Get-DotnetRuntimeMismatch -Desktop $pins -Core @('10.0.15') -Pins $pins -Root 'C:\winapp-bench\dotnet' |
            Should -Be 'Microsoft.NETCore.App 8.0.34, Microsoft.NETCore.App 9.0.23 are missing from C:\winapp-bench\dotnet, which runner-profile.json pins.dotnetRuntimes requires. Rerun setup-runner.ps1.'
        Get-DotnetRuntimeMismatch -Desktop @('8.0.34') -Core @('8.0.34', '9.0.23') -Pins @('8.0.34', '9.0.23') -Root 'C:\winapp-bench\dotnet' |
            Should -Match '^Microsoft\.WindowsDesktop\.App 9\.0\.23 is missing from C:\\winapp-bench\\dotnet'
    }
    It 'reads base and desktop runtime versions from dotnet --list-runtimes' {
        $r = ConvertFrom-DotnetRuntimeList @(
            'Microsoft.AspNetCore.App 10.0.15 [C:\winapp-bench\dotnet\shared\Microsoft.AspNetCore.App]'
            'Microsoft.NETCore.App 10.0.15 [C:\winapp-bench\dotnet\shared\Microsoft.NETCore.App]'
            'Microsoft.WindowsDesktop.App 8.0.34 [C:\winapp-bench\dotnet\shared\Microsoft.WindowsDesktop.App]'
            'Microsoft.WindowsDesktop.App 10.0.15 [C:\winapp-bench\dotnet\shared\Microsoft.WindowsDesktop.App]')
        $r.core | Should -Be @('10.0.15')
        $r.desktop | Should -Be @('8.0.34', '10.0.15')
        (ConvertFrom-DotnetRuntimeList $null).core | Should -BeNullOrEmpty
    }
    It 'refuses a box whose Hyper-V state differs from the recorded baseline' {
        $p = $RunnerProfile | ConvertTo-Json -Depth 5 | ConvertFrom-Json
        $p | Add-Member -Force pins ([pscustomobject]@{ hyperV = 'Disabled' })
        (Compare-RunnerProfile -Profile $p -Machine (New-Machine @{ hyperV = 'Disabled' })).matches | Should -BeTrue
        (Compare-RunnerProfile -Profile $p -Machine (New-Machine @{ hyperV = 'Enabled' })).mismatches | Should -Be @('This box has Hyper-V Enabled; the other boxes have it Disabled, so release runs refuse it until it matches.')
    }
    It 'reports hardware and unknown values' {
        $r = Compare-RunnerProfile -Profile $RunnerProfile -Machine (New-Machine @{ cores = 16; memoryGb = 64; region = $null; arch = 'arm64' })
        $r.mismatches | Should -Contain 'This box has 16 logical processors; release runs need 32.'
        $r.mismatches | Should -Contain 'This box has 64 GB of memory; release runs need 128 GB (within 2 GB).'
        $r.mismatches | Should -Contain "Could not read this box's region; release runs need eastus2."
        $r.mismatches | Should -Contain 'This box is arm64; release runs need x64.'
    }
}

Describe 'Get-MachineDetails' {
    BeforeEach {
        Mock -ModuleName DevBox Get-LocalHardware { [pscustomobject]@{ cpu = 'Intel Xeon'; cores = 32; memoryGb = 128.0; osBuild = '26100.2605'; arch = 'x64' } }
        Mock -ModuleName DevBox Get-HyperVState { 'Disabled' }
        $script:dir = Join-Path $TestDrive ([guid]::NewGuid())
        New-Item -ItemType Directory $dir | Out-Null
    }

    It 'combines local hardware with the Dev Box record and holds no names' {
        $id = [pscustomobject]@{ name = 'winappcli-benchmark-1'; location = 'eastus2'; project = 'WinDevelopment'; image = [pscustomobject]@{ name = 'img'; version = '1.0.0' } }
        $m = Get-MachineDetails -Identity $id -StateDir $dir
        $m.region | Should -Be 'eastus2'
        $m.imageVersion | Should -Be '1.0.0'
        $m.cores | Should -Be 32
        @($m.PSObject.Properties.Name) | Should -Be @('cpu', 'cores', 'memoryGb', 'osBuild', 'arch', 'region', 'vmSize', 'project', 'image', 'imageVersion', 'hyperV')
        ($m | ConvertTo-Json) | Should -Not -Match 'winappcli-benchmark-1'
    }

    It 'uses a fresh cache without calling az' {
        Save-DevBoxIdentityCache -Identity ([pscustomobject]@{ name = 'b'; location = 'eastus2'; image = @{ name = 'img'; version = '1' } }) -StateDir $dir -Now $Now.AddHours(-1)
        $az = New-AzFake ([ordered]@{})
        (Get-MachineDetails -StateDir $dir -RunnerProfile $RunnerProfile -Invoker $az.Invoker -Now $Now).region | Should -Be 'eastus2'
        $az.Calls.Count | Should -Be 0
    }

    It 'refreshes a cache older than 6 hours, and keeps the old one when Dev Box cannot be reached' {
        Save-DevBoxIdentityCache -Identity ([pscustomobject]@{ name = 'winappcli-benchmark-1'; location = 'westus2'; image = @{ name = 'img'; version = '1' } }) -StateDir $dir -Now $Now.AddHours(-7)
        $down = New-AzFake ([ordered]@{ '.' = { throw 'offline' } })
        (Get-MachineDetails -StateDir $dir -RunnerProfile $RunnerProfile -Invoker $down.Invoker -Now $Now).region | Should -Be 'westus2'
        $up = New-AzFake ([ordered]@{ 'dev-box list' = ((New-DevBoxRecord 1) | ConvertTo-Json -Depth 5) })
        (Get-MachineDetails -StateDir $dir -RunnerProfile $RunnerProfile -Invoker $up.Invoker -Now $Now).region | Should -Be 'eastus2'
        (Get-Content (Join-Path $dir 'devbox.json') -Raw | ConvertFrom-Json).identity.location | Should -Be 'eastus2'
    }

    It 'returns null Dev Box fields when there is no cache and no Dev Box' {
        $down = New-AzFake ([ordered]@{ '.' = { throw 'offline' } })
        $m = Get-MachineDetails -StateDir $dir -RunnerProfile $RunnerProfile -Invoker $down.Invoker -Now $Now
        $m.region | Should -BeNullOrEmpty
        $m.image | Should -BeNullOrEmpty
    }
}

Describe 'Get-ActiveRun' {
    It 'reads active-run.json and notices stopped.json' {
        $dir = Join-Path $TestDrive 'active'; $runDir = Join-Path $dir 'run1'
        New-Item -ItemType Directory $runDir -Force | Out-Null
        @{ runDir = $runDir; pid = 4242; startedAt = '2026-12-01T10:00:00Z' } | ConvertTo-Json | Set-Content (Join-Path $dir 'active-run.json')
        $r = Get-ActiveRun -StateDir $dir
        $r.pid | Should -Be 4242
        $r.stopped | Should -BeFalse
        '{}' | Set-Content (Join-Path $runDir 'stopped.json')
        (Get-ActiveRun -StateDir $dir).stopped | Should -BeTrue
        Get-ActiveRun -StateDir (Join-Path $TestDrive 'none') | Should -BeNullOrEmpty
    }
}

Describe 'Dev Box calls name the signed-in user' {
    It 'passes --user-id me to list-action, skip-action and delay-action' {
        $at = $Now.AddHours(3)
        $az = New-AzFake ([ordered]@{ 'list-action' = (@(New-ActionJson 'schedule-default' $at $null) | ConvertTo-Json -Depth 5 -AsArray); 'skip-action' = '' })
        $null = Invoke-DevBoxKeep -Identity $Identity -Until $Now.AddHours(26) -Invoker $az.Invoker
        @($az.Calls | Where-Object { $_ -match 'list-action|skip-action' }) | ForEach-Object { $_ | Should -Match '--user-id me' }
        @($az.Calls | Where-Object { $_ -match 'skip-action' }).Count | Should -Be 1
    }
}

Describe 'Get-ManagedPolicyLimits' {
    It 'reads the Intune idle lock and a blocked update pause, and changes nothing' {
        $values = @{
            'HKLM:\SOFTWARE\Microsoft\PolicyManager\current\device\DeviceLock|MaxInactivityTimeDeviceLock' = 60
            'HKLM:\SOFTWARE\Microsoft\PolicyManager\current\device\Update|SetDisablePauseUXAccess'          = 1
        }
        $limits = Get-ManagedPolicyLimits -Reader { param($Path, $Name) $values["$Path|$Name"] }.GetNewClosure()
        $limits.idleLockMinutes | Should -Be 60
        $limits.idleLockSource | Should -Match 'DeviceLock'
        $limits.updatePauseBlocked | Should -BeTrue
    }
    It 'takes the shortest lock when several policies set one' {
        $values = @{
            'HKLM:\SOFTWARE\Microsoft\PolicyManager\current\device\DeviceLock|MaxInactivityTimeDeviceLock' = 60
            'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System|InactivityTimeoutSecs'       = 900
        }
        (Get-ManagedPolicyLimits -Reader { param($Path, $Name) $values["$Path|$Name"] }.GetNewClosure()).idleLockMinutes | Should -Be 15
    }
    It 'reports no limits when no policy sets them' {
        $l = Get-ManagedPolicyLimits -Reader { param($Path, $Name) $null }
        $l.idleLockMinutes | Should -BeNullOrEmpty
        $l.updatePauseBlocked | Should -BeFalse
    }
}

Describe 'Get-MachineDetails reads Azure Instance Metadata first' {
    It 'takes region, VM size and image from IMDS, with no sign-in' {
        $imds = { '{"location":"eastus2","vmSize":"Standard_D32s_v5","storageProfile":{"imageReference":{"id":"/subscriptions/x/resourceGroups/project-26516-WinDevelopment/providers/Microsoft.Compute/galleries/g/images/windows-baseimage-prod/versions/2026.1129.0"}}}' | ConvertFrom-Json }
        $m = Get-MachineDetails -Identity ([pscustomobject]@{ project = 'WinDevelopment'; location = 'westus2' }) -ImdsFetcher $imds -StateDir $TestDrive
        $m.region | Should -Be 'eastus2'
        $m.vmSize | Should -Be 'Standard_D32s_v5'
        $m.image | Should -Be 'windows-baseimage-prod'
        $m.imageVersion | Should -Be '2026.1129.0'
        $m.project | Should -Be 'WinDevelopment'
    }
    It 'matches the pinned runner profile, and never compares the CPU model' {
        $profile = Get-Content -Raw (Join-Path $PSScriptRoot '..\..\runner-profile.json') | ConvertFrom-Json
        $m = [pscustomobject]@{ arch = 'x64'; cores = 32; memoryGb = 127.9; region = 'eastus2'; vmSize = 'Standard_D32s_v5'; project = 'WinDevelopment'; image = 'windows-baseimage-prod'; imageVersion = '2026.1129.0'; osBuild = '26300.9974'; hyperV = 'Enabled'; cpu = 'INTEL(R) XEON(R) PLATINUM 8573C' }
        $r = Compare-RunnerProfile -RunnerProfile $profile -Machine $m
        $r.matches | Should -BeTrue -Because ($r.mismatches -join ' ')
        $m.vmSize = 'Standard_D16s_v5'
        (Compare-RunnerProfile -RunnerProfile $profile -Machine $m).mismatches | Should -Contain 'This box is a Standard_D16s_v5; release runs need Standard_D32s_v5.'
    }
}

Describe 'The benchmark .NET SDK' {
    It 'judges SDKs against the repo global.json the way the .NET SDK does' {
        $gj = (Get-Content -Raw (Join-Path $PSScriptRoot '..\..\..\global.json') | ConvertFrom-Json).sdk
        Test-SdkSatisfiesGlobalJson -Sdk '10.0.404' -GlobalJsonSdk $gj | Should -BeTrue
        Test-SdkSatisfiesGlobalJson -Sdk '11.0.100' -GlobalJsonSdk $gj | Should -BeFalse   # boxes ship 9.x and 11.x only
        Test-SdkSatisfiesGlobalJson -Sdk '9.0.321' -GlobalJsonSdk $gj | Should -BeFalse
        Test-SdkSatisfiesGlobalJson -Sdk '10.0.100-rc.2.25502.107' -GlobalJsonSdk $gj | Should -BeFalse
    }
    It 'puts the benchmark .NET first for this process and its children, and drops other dotnet folders from PATH' {
        $saved = @{}; foreach ($k in 'PATH', 'DOTNET_ROOT', 'DOTNET_MULTILEVEL_LOOKUP', 'DOTNET_MSBUILD_SDK_RESOLVER_CLI_DIR', 'WINAPP_BENCH_DOTNET') { $saved[$k] = [Environment]::GetEnvironmentVariable($k) }
        try {
            $env:PATH = 'C:\Program Files\dotnet\;C:\Windows'
            Use-BenchDotnet -Root 'C:\winapp-bench\dotnet'
            ($env:PATH -split ';')[0] | Should -Be 'C:\winapp-bench\dotnet'
            $env:PATH | Should -Not -Match 'Program Files\\dotnet'
            $env:DOTNET_MULTILEVEL_LOOKUP | Should -Be '0'
            $env:WINAPP_BENCH_DOTNET | Should -Be 'C:\winapp-bench\dotnet'
        } finally { foreach ($k in $saved.Keys) { [Environment]::SetEnvironmentVariable($k, $saved[$k]) } }
    }
    It 'pins at least one SDK that builds the repo' {
        $profile = Get-Content -Raw (Join-Path $PSScriptRoot '..\..\runner-profile.json') | ConvertFrom-Json
        $gj = (Get-Content -Raw (Join-Path $PSScriptRoot '..\..\..\global.json') | ConvertFrom-Json).sdk
        @($profile.pins.dotnetSdks | Where-Object { Test-SdkSatisfiesGlobalJson -Sdk $_ -GlobalJsonSdk $gj }).Count | Should -BeGreaterThan 0
    }
}

Describe 'A Dev Box with nothing scheduled' {
    It 'keeps and fits without error when az lists no actions (<out>)' -ForEach @(@{ out = '[]' }, @{ out = '' }, @{ out = 'null' }, @{ out = '{"value": []}' }) {
        $az = New-AzFake ([ordered]@{ 'list-action' = $out })
        Set-StrictMode -Version Latest
        $k = Invoke-DevBoxKeep -Identity $Identity -Until $Now.AddHours(20) -Invoker $az.Invoker
        @($k.failures).Count | Should -Be 0
        @($k.results).Count | Should -Be 0
        (Test-RunFitsSchedule -Identity $Identity -ExpectedFinish $Now.AddHours(20) -Invoker $az.Invoker).fits | Should -BeTrue
    }
}

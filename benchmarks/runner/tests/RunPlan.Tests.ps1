#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0' }

BeforeAll {
    Import-Module (Join-Path $PSScriptRoot '..\lib\RunPlan.psm1') -Force
    $script:Config = Get-Content -Raw (Join-Path $PSScriptRoot '..\run-config.json') | ConvertFrom-Json
    $script:Categories = Get-Content -Raw (Join-Path $PSScriptRoot '..\check-categories.json') | ConvertFrom-Json
    $script:SchemaV2 = Get-Content -Raw (Join-Path $PSScriptRoot '..\..\trial.v2.schema.json')
    $script:Commit = 'a' * 40
    $script:Policy = $Config.completeness

    function New-SmallPlan([string]$Mode = 'release', [string]$Release = 'v0.9.0') {
        # Two apps (one canary), two models, all setups: small enough to reason about, still full-shaped.
        $c = $Config | ConvertTo-Json -Depth 10 | ConvertFrom-Json
        $c.models = @('claude-sonnet-5.5', 'gpt-6.1-sol')
        $c.tracks = [pscustomobject]@{ 'app-builds' = [pscustomobject]@{ runner = 'apps'; scenarios = @('calc', 'ai-journal') } }
        $c.noise.canaryApps = @('calc')
        New-RunPlan -Config $c -RunId "test-$Release" -Release $Release -Mode $Mode -Commit $Commit
    }

    function New-V2Trial($Plan, $Row, [string]$Outcome = 'valid', [string]$FingerprintHash = ('sha256:' + 'b' * 64), [int]$Attempt = 1, [bool]$ProfileMatches = $true, [string]$Mode, [string]$Release) {
        $v1 = [ordered]@{
            schemaVersion = 1; release = $Plan.release; commit = $Commit; benchmark = 'apps'; scenario = $Row.scenario; set = 'tuning'
            arm = $Row.setup; model = $Row.model; trial = $Row.trial; startedAt = '2027-01-12T10:31:00Z'; outcome = $Outcome
            passed = $Outcome -eq 'valid'; improvements = [ordered]@{ met = 1; total = 2 }
            checks = @(
                [ordered]@{ id = 'builds'; kind = 'required'; passed = $true; source = 'harness' },
                [ordered]@{ id = 'q0'; kind = 'improvement'; passed = $true; source = 'harness' },
                [ordered]@{ id = 'p3'; kind = 'improvement'; passed = $false; source = 'harness' })
            usage = [ordered]@{ tokens = [ordered]@{ input = 1; output = 2; cacheRead = 3 }; nanoAiu = 5000000000; wallClockMs = 1000 }
        }
        if ($Outcome -eq 'harness-error') { $v1.error = 'Desktop locked: UI could not be driven'; $v1.passed = $false }
        $fp = [ordered]@{ hash = $FingerprintHash; winappCommit = $Commit; winappVersion = '0.9.0'; plugins = [ordered]@{ winapp = $Commit }; skillsHash = 'sha256:' + 'c' * 64
            copilotCli = '1.0.110'; harness = $Commit; os = '10.0.26100.1'; dotnetSdk = '10.0.100'; msbuild = '18.0'; windowsAppSdk = '1.8.0' }
        $machine = [ordered]@{ box = 'box-1'; shard = $Row.shard; cpu = 'x'; cores = 32; memoryGb = 128; osBuild = '26100'; profile = [ordered]@{ matches = $ProfileMatches; mismatches = @() } }
        $t = ConvertTo-TrialV2 -Trial $v1 -Plan $Plan -Row $Row -Attempt $Attempt -Fingerprint $fp -Machine $machine -Categories $Categories -ScenarioVersion ('sha256:' + 'd' * 64) -ModelReported $Row.model
        if ($Mode) { $t.mode = $Mode }
        if ($Release) { $t.release = $Release }
        return [pscustomobject]($t | ConvertTo-Json -Depth 20 | ConvertFrom-Json)
    }
}

Describe 'New-RunPlan on GitHub-hosted runners (-Lane hosted)' {
    BeforeAll {
        $script:Hosted = New-RunPlan -Config $Config -RunId 'v0.9.0' -Release 'v0.9.0' -Mode release -Commit $Commit -Lane hosted
        $script:ByShard = @{}
        foreach ($r in $Hosted.rows) { if (-not $ByShard.ContainsKey([int]$r.shard)) { $ByShard[[int]$r.shard] = [System.Collections.Generic.List[object]]::new() }; $ByShard[[int]$r.shard].Add($r) }
    }

    It 'is the same plan in every job of one run, and never the box plan' {
        (New-RunPlan -Config $Config -RunId 'v0.9.0' -Release 'v0.9.0' -Mode release -Commit $Commit -Lane hosted).planHash | Should -Be $Hosted.planHash
        $Hosted.planHash | Should -Not -Be (New-RunPlan -Config $Config -RunId 'v0.9.0' -Release 'v0.9.0' -Mode release -Commit $Commit).planHash
        $Hosted.lane | Should -Be 'hosted'
        @($Hosted.shardKinds).Count | Should -Be $Hosted.shards
        ($Hosted.rows | ForEach-Object row) -join ',' | Should -Be ((1..$Hosted.rows.Count) -join ',')
    }

    It 'runs the full release plan' {
        $box = New-RunPlan -Config $Config -RunId 'v0.9.0' -Release 'v0.9.0' -Mode release -Commit $Commit
        @($Hosted.rows | ForEach-Object { Get-RowKey $_ } | Sort-Object) -join "`n" | Should -Be (@($box.rows | ForEach-Object { Get-RowKey $_ } | Sort-Object) -join "`n")
    }

    It 'gives each skill-scenario row and each installer-app row a runner of its own, and packs the rest' {
        for ($s = 1; $s -le $Hosted.shards; $s++) {
            $rows = @($ByShard[$s])
            $kinds = @($rows | ForEach-Object { Get-HostedShardKind -Config $Config -Track $_.track -Scenario $_.scenario } | Select-Object -Unique)
            $kinds.Count | Should -Be 1 -Because "shard $s mixes $($kinds -join ', ')"
            $Hosted.shardKinds[$s - 1] | Should -Be $kinds[0]
            if ($kinds[0] -ne 'packed') { $rows.Count | Should -Be 1 -Because "shard $s is $($kinds[0])" }
        }
        @($Hosted.rows | Where-Object { $_.scenario -in $Config.hosted.installerScenarios }).Count | Should -Be @($Hosted.shardKinds | Where-Object { $_ -eq 'installer' }).Count
    }

    It 'mixes models in every packed shard and keeps each one well under the job limit' {
        for ($s = 1; $s -le $Hosted.shards; $s++) {
            if ($Hosted.shardKinds[$s - 1] -ne 'packed') { continue }
            @($ByShard[$s] | ForEach-Object { $_.model } | Select-Object -Unique).Count | Should -BeGreaterThan 1 -Because "shard $s holds one model only"
            $Hosted.shardMinutes[$s - 1] | Should -BeLessOrEqual ($Config.hosted.shardMinutes * 1.5)
        }
    }

    It 'runs a same-box copy on the runner of the trial it repeats, and a cross-box copy on another' {
        foreach ($x in @($Hosted.rows | Where-Object { $_.copy -gt 1 })) {
            $orig = $Hosted.rows | Where-Object { $_.copy -eq 1 -and $_.scenario -eq $x.scenario -and $_.model -eq $x.model -and $_.trial -eq $x.trial -and $_.setup -eq $x.setup }
            if ($x.noise -eq 'cross-box') { $x.shard | Should -Not -Be $orig.shard } else { $x.shard | Should -Be $orig.shard }
        }
    }

    It 'sets the shard count itself, and a stand-in rehearsal is a different plan' {
        { New-RunPlan -Config $Config -RunId 'v0.9.0' -Release 'v0.9.0' -Mode release -Commit $Commit -Lane hosted -Shards 40 } | Should -Throw '*sets the number of shards*'
        $standIn = New-RunPlan -Config $Config -RunId 'v0.9.0-standin' -Release 'v0.9.0-standin' -Mode release -Commit $Commit -Lane hosted -StandIn
        $standIn.standIn | Should -BeTrue
        $standIn.planHash | Should -Not -Be (New-RunPlan -Config $Config -RunId 'v0.9.0-standin' -Release 'v0.9.0-standin' -Mode release -Commit $Commit -Lane hosted).planHash
    }

    It 'lists as installer scenarios exactly the apps whose scenario asks for the installer check' {
        $asks = @(Get-ChildItem (Join-Path $PSScriptRoot '..\..\apps\scenarios') -Filter scenario.md -Recurse | Where-Object { (Get-Content -Raw $_.FullName) -match '(?m)^\s+installs_from_file:\s*true\s*$' } | ForEach-Object { $_.Directory.Name } | Sort-Object)
        @($Config.hosted.installerScenarios | Sort-Object) | Should -Be $asks
    }
}

Describe 'Get-LaneProfile' {
    It 'compares a hosted runner with the hosted machine and the boxes'' software pins, without Sandbox or Hyper-V' {
        $rp = Get-Content -Raw (Join-Path $PSScriptRoot '..\..\runner-profile.json') | ConvertFrom-Json
        $h = Get-LaneProfile -RunnerProfile $rp -Lane hosted
        $h.cores | Should -Be $rp.hosted.cores
        $h.region | Should -BeNullOrEmpty
        $h.pins.copilotCli | Should -Be $rp.pins.copilotCli
        $h.pins.windowsSdkBuildTools | Should -Be $rp.pins.windowsSdkBuildTools
        $h.pins.windowsSandbox | Should -BeNullOrEmpty
        $h.pins.hyperV | Should -BeNullOrEmpty
        (Get-LaneProfile -RunnerProfile $rp -Lane boxes).cores | Should -Be $rp.cores
    }
}

Describe 'New-RunPlan' {
    It 'is identical on every box for the same run, so shards can be planned independently' {
        $a = New-RunPlan -Config $Config -RunId 'v0.9.0' -Release 'v0.9.0' -Mode release -Commit $Commit
        $b = New-RunPlan -Config $Config -RunId 'v0.9.0' -Release 'v0.9.0' -Mode release -Commit $Commit
        $a.planHash | Should -Be $b.planHash
        $a.rows.Count | Should -BeGreaterThan 0
    }

    It 'plans every scenario x setup x model x trial once, plus the noise copies' {
        $p = New-SmallPlan
        $main = @($p.rows | Where-Object { $_.copy -eq 1 })
        $main.Count | Should -Be (2 * 3 * 2 * 3)
        @($p.rows | Where-Object { $_.copy -eq 2 }).Count | Should -Be (1 * 2 * 3)   # calc only, both models, 3 trials
        @($p.rows | Where-Object { $_.copy -eq 3 }).Count | Should -Be 3              # calc, Sonnet only
        @($p.rows | ForEach-Object { Get-RowKey $_ } | Select-Object -Unique).Count | Should -Be $p.rows.Count
        ($p.rows | ForEach-Object row) -join ',' | Should -Be ((1..$p.rows.Count) -join ',')
    }

    It 'plans the skill-loading track once per prompt and model, CLI + skills only, spread evenly over the shards' {
        $p = New-RunPlan -Config $Config -RunId 'v0.9.0' -Release 'v0.9.0' -Mode release -Commit $Commit
        $sl = @($p.rows | Where-Object track -eq 'skill-loading')
        $sl.Count | Should -Be (@($Config.tracks.'skill-loading'.scenarios).Count * @($Config.models).Count)
        @($sl | Where-Object { $_.setup -ne 'cli-plus-skills' -or $_.copy -ne 1 -or $_.trial -ne 1 }).Count | Should -Be 0
        $perShard = @(1..$Config.shards | ForEach-Object { $n = $_; @($sl | Where-Object shard -eq $n).Count })
        (($perShard | Measure-Object -Maximum).Maximum - ($perShard | Measure-Object -Minimum).Minimum) | Should -BeLessOrEqual 2
    }

    It 'mixes models on every box, so a model difference on the skill-loading track is not a box difference' {
        $p = New-RunPlan -Config $Config -RunId 'v0.9.0' -Release 'v0.9.0' -Mode release -Commit $Commit
        foreach ($n in 1..$Config.shards) {
            @($p.rows | Where-Object { $_.shard -eq $n -and $_.track -eq 'skill-loading' } | ForEach-Object { $_.model } | Select-Object -Unique).Count | Should -BeGreaterThan 1 -Because "shard $n"
        }
        $totals = @(1..$Config.shards | ForEach-Object { $n = $_; @($p.rows | Where-Object shard -eq $n).Count })
        (($totals | Measure-Object -Maximum).Maximum - ($totals | Measure-Object -Minimum).Minimum) | Should -BeLessOrEqual 30
    }

    It 'keeps every setup of a scenario, model and trial on the same box' {
        $p = New-SmallPlan
        $p.rows | Where-Object { $_.copy -le 2 } | Group-Object { $_.block } | ForEach-Object {
            @($_.Group | ForEach-Object shard | Select-Object -Unique).Count | Should -Be 1 -Because $_.Name
        }
    }

    It 'runs the cross-box copy on a different box than the trial it repeats, and the same-box copy on the same box' {
        $p = New-SmallPlan
        foreach ($x in @($p.rows | Where-Object { $_.copy -gt 1 })) {
            $orig = $p.rows | Where-Object { $_.copy -eq 1 -and $_.scenario -eq $x.scenario -and $_.model -eq $x.model -and $_.trial -eq $x.trial -and $_.setup -eq $x.setup }
            if ($x.noise -eq 'cross-box') { $x.shard | Should -Not -Be $orig.shard } else { $x.shard | Should -Be $orig.shard }
        }
    }

    It 'balances the boxes so none has more than one block of work above another' {
        $p = New-RunPlan -Config $Config -RunId 'v0.9.0' -Release 'v0.9.0' -Mode release -Commit $Commit
        $spread = ($p.shardMinutes | Measure-Object -Maximum).Maximum - ($p.shardMinutes | Measure-Object -Minimum).Minimum
        $largestBlock = ($p.rows | Group-Object { $_.block } | ForEach-Object { ($_.Group | ForEach-Object { $_.expectedMinutes } | Measure-Object -Sum).Sum } | Measure-Object -Maximum).Maximum
        $spread | Should -BeLessOrEqual $largestBlock
    }

    It 'rotates which setup runs first, so no setup always runs first' {
        $p = New-RunPlan -Config $Config -RunId 'v0.9.0' -Release 'v0.9.0' -Mode release -Commit $Commit
        # Tracks that run every setup (skill-loading runs only CLI + skills).
        $first = $p.rows | Where-Object track -ne 'skill-loading' | Group-Object { $_.block } | ForEach-Object { ($_.Group | Sort-Object order)[0].setup }
        foreach ($s in $Config.setups) { @($first | Where-Object { $_ -eq $s }).Count | Should -BeGreaterThan ($first.Count / 6) -Because "$s should lead about a third of blocks" }
    }

    It 'refuses a subset in release mode' {
        { New-RunPlan -Config $Config -RunId 'r' -Release 'v0.9.0' -Mode release -Commit $Commit -Scenario calc } | Should -Throw '*full plan*'
        { New-RunPlan -Config $Config -RunId 'r' -Release 'v0.9.0' -Mode release -Commit $Commit -Shards 1 } | Should -Throw '*full plan*'
    }

    It 'lets a dev run pick a subset' {
        $p = New-RunPlan -Config $Config -RunId 'dev-1' -Release 'dev' -Mode dev -Commit $Commit -Scenario calc -Model claude-sonnet-5.5 -Trials 1 -Shards 1 -NoNoise
        $p.rows.Count | Should -Be 3
        @($p.rows | ForEach-Object setup) | Sort-Object | Should -Be @('barebones', 'cli-only', 'cli-plus-skills')
    }

    It 'never runs skills on a held-out app in a dev run, and runs every setup on it in a release run' {
        $held = @($Config.tracks.'app-builds'.heldOut.scenarios)
        $held | Should -Contain 'markdown-editor'
        $dev = New-RunPlan -Config $Config -RunId 'cal-1' -Release 'dev' -Mode dev -Commit $Commit -Track app-builds -Scenario ($held + 'calc') -Model claude-sonnet-5.5 -Trials 1 -Shards 1 -NoNoise
        @($dev.rows | Where-Object { $_.scenario -in $held } | ForEach-Object setup | Select-Object -Unique | Sort-Object) | Should -Be @('barebones', 'cli-only')
        @($dev.rows | Where-Object { $_.scenario -eq 'calc' }).Count | Should -Be 3
        $override = New-RunPlan -Config $Config -RunId 'cal-1' -Release 'dev' -Mode dev -Commit $Commit -Scenario markdown-editor -Model claude-sonnet-5.5 -Trials 1 -Shards 1 -NoNoise -IncludeHeldOutSetups
        @($override.rows | ForEach-Object setup) | Should -Contain 'cli-plus-skills'
        { New-RunPlan -Config $Config -RunId 'cal-1' -Release 'dev' -Mode dev -Commit $Commit -Scenario markdown-editor -Setup cli-plus-skills -Trials 1 -Shards 1 } | Should -Throw '*select no trials*'
        $release = New-RunPlan -Config $Config -RunId 'v0.9.0' -Release 'v0.9.0' -Mode release -Commit $Commit
        @($release.rows | Where-Object { $_.scenario -eq 'markdown-editor' -and $_.setup -eq 'cli-plus-skills' }).Count | Should -BeGreaterThan 0
    }

    It 'lists as held out exactly the app scenarios whose scenario.md says set: held-out' {
        $scenarios = Join-Path $PSScriptRoot '..\..\apps\scenarios'
        $marked = foreach ($name in $Config.tracks.'app-builds'.scenarios) {
            # Same lookup as the apps harness: scenarios\<name>\scenario.md, or one group folder deeper.
            $file = @((Join-Path $scenarios "$name\scenario.md"), (Get-ChildItem $scenarios -Directory | ForEach-Object { Join-Path $_.FullName "$name\scenario.md" })) | Where-Object { Test-Path $_ } | Select-Object -First 1
            $file | Should -Not -BeNullOrEmpty -Because "$name needs a scenario.md"
            if ((Get-Content -Raw $file) -match '(?m)^set:\s*held-out\s*$') { $name }
        }
        @($marked | Sort-Object) | Should -Be @($Config.tracks.'app-builds'.heldOut.scenarios | Sort-Object)
    }
}

Describe 'ConvertTo-TrialV2' {
    It 'writes a file that matches trial schema 2, with check categories' {
        $p = New-SmallPlan; $row = $p.rows | Where-Object { $_.copy -eq 1 } | Select-Object -First 1
        $t = New-V2Trial $p $row
        Test-Json -Json ($t | ConvertTo-Json -Depth 20) -Schema $SchemaV2 | Should -BeTrue
        ($t.checks | Where-Object id -eq 'q0').category | Should -Be 'user-facing'
        ($t.checks | Where-Object id -eq 'p3').category | Should -Be 'technique'
        $t.planRow | Should -Be $row.row
        $t.planHash | Should -Be $p.planHash
    }

    It 'carries how the agent built the app, the Sandbox guest build, and the box''s .NET runtimes, into a trial that matches the schema' {
        $p = New-SmallPlan; $row = $p.rows | Where-Object { $_.copy -eq 1 } | Select-Object -First 1
        $base = New-V2Trial $p $row
        $machine = $base.machine | ConvertTo-Json -Depth 5 | ConvertFrom-Json -AsHashtable; $machine.dotnetRuntimes = @('8.0.34', '9.0.23', '10.0.15')
        $v1 = [ordered]@{ scenario = $row.scenario; model = $row.model; trial = $row.trial; arm = $row.setup; startedAt = '2027-01-12T10:31:00Z'; outcome = 'valid'; passed = $true
            improvements = [ordered]@{ met = 0; total = 0 }; checks = @(); usage = [ordered]@{ tokens = [ordered]@{ input = 1; output = 2; cacheRead = 3 }; nanoAiu = 1; wallClockMs = 1 }
            app = [ordered]@{ targetFramework = 'net8.0-windows10.0.19041.0'; selfContained = $false; packaged = $null }
            environment = [ordered]@{ sandboxOsBuild = '26100.9974'; sandboxOsVersion = '24H2'; extra = 'dropped' } }
        $t = ConvertTo-TrialV2 -Trial $v1 -Plan $p -Row $row -Attempt 1 -Fingerprint $base.fingerprint -Machine $machine -Categories $Categories -ScenarioVersion $base.scenarioVersion
        $t.app.targetFramework | Should -Be 'net8.0-windows10.0.19041.0'
        $t.environment.sandboxOsBuild | Should -Be '26100.9974'
        @($t.environment.Keys) | Should -Be @('sandboxOsBuild', 'sandboxOsVersion')
        Test-Json -Json ($t | ConvertTo-Json -Depth 20) -Schema $SchemaV2 | Should -BeTrue
        $t.app.extra = 1
        Test-Json -Json ($t | ConvertTo-Json -Depth 20) -Schema $SchemaV2 -ErrorAction SilentlyContinue | Should -BeFalse
    }

    It 'makes a technique an outcome only in a scenario whose prompt asks for it' {
        Get-CheckCategory -CheckId 'v1' -Scenario 'photo-organizer' -Categories $Categories | Should -Be 'outcome-when-asked'
        Get-CheckCategory -CheckId 'v1' -Scenario 'calc' -Categories $Categories | Should -Be 'technique'
        Get-CheckCategory -CheckId 'p3' -Scenario 'native-aot-photo-library' -Categories $Categories | Should -Be 'technique'
        Get-CheckCategory -CheckId 'requirement-7' -Scenario 'calc' -Categories $Categories | Should -Be 'works'
        Get-CheckCategory -CheckId 'g5' -Scenario 'markdown-editor' -Categories $Categories | Should -Be 'outcome-when-asked'
        Get-CheckCategory -CheckId 'g7' -Scenario 'download-watcher' -Categories $Categories | Should -Be 'outcome-when-asked'
    }

    It 'refuses a trial file that belongs to a different plan row' {
        $p = New-SmallPlan; $rows = @($p.rows | Where-Object { $_.copy -eq 1 })
        $a = $rows[0]; $b = $rows | Where-Object { $_.setup -ne $a.setup } | Select-Object -First 1
        $v1 = @{ scenario = $a.scenario; model = $a.model; trial = $a.trial; arm = $a.setup; checks = @(); usage = @{ tokens = @{} } }
        { ConvertTo-TrialV2 -Trial $v1 -Plan $p -Row $b -Attempt 1 -Fingerprint @{} -Machine @{} -Categories $Categories -ScenarioVersion 'x' } | Should -Throw
    }
}

Describe 'Retry policy' {
    It 'never retries an agent failure' {
        foreach ($o in 'valid', 'app-failed', 'build-failed', 'timed-out', 'asked-before-admin') {
            (Get-RetryDecision -Outcome $o -ErrorText $null -Attempt 1).Retry | Should -BeFalse -Because $o
        }
    }
    It 'retries a named harness error at most twice' {
        (Get-RetryDecision -Outcome 'harness-error' -ErrorText 'Desktop locked: UI could not be driven' -Attempt 1).Retry | Should -BeTrue
        (Get-RetryDecision -Outcome 'harness-error' -ErrorText 'Desktop locked: UI could not be driven' -Attempt 2).Retry | Should -BeTrue
        (Get-RetryDecision -Outcome 'harness-error' -ErrorText 'Desktop locked: UI could not be driven' -Attempt 3).Retry | Should -BeFalse
        (Get-RetryDecision -Outcome 'harness-error' -ErrorText 'SDK worker exited' -Attempt 1).Reason | Should -Be 'worker-exited'
        (Get-RetryDecision -Outcome 'harness-error' -ErrorText 'Validation timed out' -Attempt 1).Reason | Should -Be 'judge-not-run'
        # Every requirement not-run usually means the app crashed; rerunning the agent would hide a real failure.
        (Get-RetryDecision -Outcome 'harness-error' -ErrorText 'Validation ruled on no requirements' -Attempt 1).Retry | Should -BeFalse
    }
    It 'never retries a model the service refused, even when the reason quotes a number like 401' {
        (Get-RetryDecision -Outcome 'harness-error' -ErrorText 'model unavailable: sdk_session_failed: exit 1 — Execution failed: 400 The requested model is not supported. (Request ID: 2401:401:0)' -Attempt 1).Retry | Should -BeFalse
    }
    It 'does not retry a harness error it cannot name' {
        (Get-RetryDecision -Outcome 'harness-error' -ErrorText 'something new' -Attempt 1).Retry | Should -BeFalse
    }
    It 'stops after 3 harness errors in a row, or when more than 5% of trials needed a retry' {
        (Test-RunHealth -Planned 100 -RetriedTrials 0 -ConsecutiveHarnessErrors 3 -Policy $Config.retry).Stop | Should -BeTrue
        (Test-RunHealth -Planned 100 -RetriedTrials 5 -ConsecutiveHarnessErrors 0 -Policy $Config.retry).Stop | Should -BeFalse
        (Test-RunHealth -Planned 100 -RetriedTrials 6 -ConsecutiveHarnessErrors 0 -Policy $Config.retry).Stop | Should -BeTrue
    }
}

Describe 'Test-RunCompleteness' {
    BeforeAll {
        $script:P = New-SmallPlan
        $script:All = @($P.rows | ForEach-Object { New-V2Trial $P $_ })
    }

    It 'passes a complete run' {
        $m = Test-RunCompleteness -Plan $P -Trials $All -Policy $Policy
        $m.verdict | Should -Be 'complete' -Because ($m.problems -join '; ')
        $m.planned | Should -Be $P.rows.Count
        $m.valid | Should -Be $P.rows.Count
    }

    It 'refuses a run with a missing trial' {
        $m = Test-RunCompleteness -Plan $P -Trials @($All | Select-Object -Skip 1) -Policy $Policy
        $m.verdict | Should -Be 'incomplete'
        $m.missing | Should -Be 1
        $m.problems -join ' ' | Should -Match 'no trial file'
    }

    It 'refuses a run with more than 2% harness errors after retries' {
        $bad = @($All | ForEach-Object { $_ })
        $n = [Math]::Floor($P.rows.Count * 0.02) + 1
        for ($i = 0; $i -lt $n; $i++) { $bad[$i] = New-V2Trial $P $P.rows[$i] -Outcome 'harness-error' }
        $m = Test-RunCompleteness -Plan $P -Trials $bad -Policy $Policy
        $m.verdict | Should -Be 'incomplete'
        $m.problems -join ' ' | Should -Match 'harness error'
    }

    It 'refuses a run where a cell has fewer than 2 measured trials' {
        $cell = @($P.rows | Where-Object { $_.copy -eq 1 -and $_.scenario -eq 'ai-journal' -and $_.setup -eq 'barebones' -and $_.model -eq 'gpt-6.1-sol' })
        $rowsToBreak = @($cell[0].row, $cell[1].row)
        $bad = @($P.rows | ForEach-Object { New-V2Trial $P $_ -Outcome ($_.row -in $rowsToBreak ? 'harness-error' : 'valid') })
        $p2 = $Policy | ConvertTo-Json | ConvertFrom-Json; $p2.maxFinalHarnessErrorShare = 1
        $m = Test-RunCompleteness -Plan $P -Trials $bad -Policy $p2
        $m.verdict | Should -Be 'incomplete'
        $m.cellsBelowMinimum | Should -Contain 'app-builds|ai-journal|barebones|gpt-6.1-sol'
    }

    It 'needs only the trials a dev plan asked for, but always the full minimum in a release plan' {
        $dev = New-RunPlan -Config $Config -RunId 'dev-1' -Release 'dev' -Mode dev -Commit $Commit -Scenario calc -Model claude-sonnet-5.5 -Trials 1 -Shards 1 -NoNoise
        $t = @($dev.rows | ForEach-Object { New-V2Trial $dev $_ })
        (Test-RunCompleteness -Plan $dev -Trials $t -Policy $Policy).verdict | Should -Be 'complete'
        $forged = $dev | ConvertTo-Json -Depth 8 | ConvertFrom-Json -AsHashtable; $forged.mode = 'release'; $forged.release = 'v0.9.0'
        $t2 = @($dev.rows | ForEach-Object { New-V2Trial $forged $_ })
        (Test-RunCompleteness -Plan $forged -Trials $t2 -Policy $Policy).cellsBelowMinimum.Count | Should -Be 3
    }

    It 'needs the one planned trial per skill-loading prompt in a release plan' {
        $rel = New-RunPlan -Config $Config -RunId 'v0.9.0' -Release 'v0.9.0' -Mode release -Commit $Commit
        $sl = @($rel.rows | Where-Object track -eq 'skill-loading')
        $t = @($sl | ForEach-Object { New-V2Trial $rel $_ })
        $c = Test-RunCompleteness -Plan $rel -Trials $t -Policy $Policy
        @($c.cellsBelowMinimum | Where-Object { $_ -like 'skill-loading|*' }).Count | Should -Be 0
    }

    It 'counts an agent failure as a result, not a gap' {
        $mixed = @($P.rows | ForEach-Object { New-V2Trial $P $_ -Outcome ($_.row % 3 -eq 0 ? 'build-failed' : 'valid') })
        $p2 = $Policy | ConvertTo-Json | ConvertFrom-Json; $p2.minValidTrialsPerCell = 1
        $m = Test-RunCompleteness -Plan $P -Trials $mixed -Policy $p2
        $m.verdict | Should -Be 'complete' -Because ($m.problems -join '; ')
        $m.agentFailures | Should -BeGreaterThan 0
    }

    It 'refuses a run whose versions changed mid-run' {
        $bad = @($All | ForEach-Object { $_ }); $bad[0] = New-V2Trial $P $P.rows[0] -FingerprintHash ('sha256:' + 'e' * 64)
        (Test-RunCompleteness -Plan $P -Trials $bad -Policy $Policy).problems -join ' ' | Should -Match 'fingerprints'
    }

    It 'refuses dev trials, another release, a box off profile, a trial outside the plan, and a duplicate' {
        $cases = @(
            @{ name = 'dev'; make = { $b = @($All | ForEach-Object { $_ }); $b[0] = New-V2Trial $P $P.rows[0] -Mode dev; $b }; expect = 'release mode' }
            @{ name = 'release'; make = { $b = @($All | ForEach-Object { $_ }); $b[0] = New-V2Trial $P $P.rows[0] -Release 'v0.8.0'; $b }; expect = 'not from release' }
            @{ name = 'profile'; make = { $b = @($All | ForEach-Object { $_ }); $b[0] = New-V2Trial $P $P.rows[0] -ProfileMatches $false; $b }; expect = 'runner-profile' }
            @{ name = 'extra'; make = { $x = New-V2Trial $P $P.rows[0]; $x.trial = 9; @($All) + $x }; expect = 'not in the plan' }
            @{ name = 'duplicate'; make = { @($All) + $All[0] }; expect = 'Two trial files' }
        )
        foreach ($c in $cases) {
            $m = Test-RunCompleteness -Plan $P -Trials (& $c.make) -Policy $Policy
            $m.verdict | Should -Be 'incomplete' -Because $c.name
            $m.problems -join ' ' | Should -Match $c.expect -Because $c.name
        }
    }
}

Describe 'Get-PhaseSummary' {
    It 'sums each phase over every start and leaves paused time out of the per-trial estimate' {
        $t = @(
            [pscustomobject]@{ phase = 'setup'; startedAt = '2026-12-01T10:00:00Z'; seconds = 120 }
            [pscustomobject]@{ phase = 'preflight'; startedAt = '2026-12-01T10:02:00Z'; seconds = 60 }
            [pscustomobject]@{ phase = 'trials'; startedAt = '2026-12-01T10:03:00Z'; seconds = 3600 }
            [pscustomobject]@{ phase = 'setup'; startedAt = '2026-12-01T12:00:00Z'; seconds = 60 }
            [pscustomobject]@{ phase = 'trials'; startedAt = '2026-12-01T12:01:00Z'; seconds = 1800 })
        $log = @('2026-12-01T10:30:00Z  Resumed after 20 min paused.', '2026-12-01T12:10:00Z  Row 3 attempt 1: harness error')
        $s = Get-PhaseSummary -Timings $t -Interventions $log -TrialsDone 14 -Now ([datetime]'2026-12-01T13:00:00Z')
        $s.starts | Should -Be 2
        $s.setupMinutes | Should -Be 3
        $s.trialsMinutes | Should -Be 90
        $s.pausedMinutes | Should -Be 20
        $s.minutesPerTrial | Should -Be 5
        $s.wallMinutes | Should -Be 180
        # timings.json read back with ConvertFrom-Json gives UTC dates; the start must not move by the PC's UTC offset.
        $read = $t | ConvertTo-Json | ConvertFrom-Json
        (Get-PhaseSummary -Timings $read -Interventions $log -TrialsDone 14 -Now ([datetime]'2026-12-01T13:00:00Z')).wallMinutes | Should -Be 180
    }
}

Describe 'Get-NotMeasuredCounts' {
    It 'counts trials per setup, model and check, so a setup that avoids a check shows up' {
        $c = { param($id, $nm) $o = [pscustomobject]@{ id = $id; passed = $false }; if ($nm) { $o | Add-Member notMeasured $true }; $o }
        $trials = @(
            [pscustomobject]@{ setup = 'cli-only'; model = 'm1'; checks = @((& $c 'g4' $true), (& $c 'g5' $true)) }
            [pscustomobject]@{ setup = 'cli-only'; model = 'm1'; checks = @((& $c 'g4' $true)) }
            [pscustomobject]@{ setup = 'barebones'; model = 'm1'; checks = @((& $c 'g4' $false)) })
        $n = @(Get-NotMeasuredCounts -Trials $trials)
        $n.Count | Should -Be 2
        ($n | ForEach-Object { "$($_.setup)/$($_.model)/$($_.check)=$($_.trials)" }) -join ',' | Should -Be 'cli-only/m1/g4=2,cli-only/m1/g5=1'
        @(Get-NotMeasuredCounts -Trials @()).Count | Should -Be 0
    }
}

Describe 'Candidate scenarios' {
    It 'lets a dev run name a draft scenario but keeps it out of the default plan and release runs' {
        $cfg = Get-Content -Raw (Join-Path $PSScriptRoot '..\run-config.json') | ConvertFrom-Json
        $draft = @($cfg.tracks.'skill-scenarios'.candidates)[0]
        $draft | Should -Not -BeNullOrEmpty
        $base = @{ Config = $cfg; RunId = 'x'; Release = 'dev'; Commit = ('a' * 40); HarnessCommit = ('a' * 40); Shards = 1 }
        $named = New-RunPlan @base -Mode dev -Scenario $draft -Model claude-haiku-5.5 -Trials 1
        @($named.rows | Where-Object scenario -eq $draft).Count | Should -BeGreaterThan 0
        $default = New-RunPlan @base -Mode dev -Track skill-scenarios -Model claude-haiku-5.5 -Trials 1
        @($default.rows | Where-Object scenario -eq $draft).Count | Should -Be 0
        $release = New-RunPlan @base -Mode release -Release v0.8.0 -Shards $cfg.shards
        @($release.rows | Where-Object scenario -eq $draft).Count | Should -Be 0
    }
    It 'lists only tasks that exist' {
        $cfg = Get-Content -Raw (Join-Path $PSScriptRoot '..\run-config.json') | ConvertFrom-Json
        foreach ($id in @($cfg.tracks.'skill-scenarios'.candidates)) { Test-Path (Join-Path $PSScriptRoot "..\..\tasks\tasks\$id\task.json") | Should -BeTrue -Because $id }
    }
}

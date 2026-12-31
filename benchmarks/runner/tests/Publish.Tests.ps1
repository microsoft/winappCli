#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0' }
# A broken or incomplete run must be refused by every step that could publish it: collect.ps1, publish-results.ps1
# and the dashboard build. These tests build a complete release folder, break it one way at a time, and check
# each step refuses it.

BeforeAll {
    Import-Module (Join-Path $PSScriptRoot '..\lib\RunPlan.psm1') -Force
    $script:Bench = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
    $script:Pwsh = (Get-Process -Id $PID).Path
    $script:Config = Get-Content -Raw (Join-Path $Bench 'runner\run-config.json') | ConvertFrom-Json
    $script:Categories = Get-Content -Raw (Join-Path $Bench 'runner\check-categories.json') | ConvertFrom-Json
    $script:Commit = 'a' * 40

    function New-ReleaseFolder([string]$Dir, [string]$Mode = 'release', [switch]$Hosted, [switch]$StandIn) {
        $c = $Config | ConvertTo-Json -Depth 10 | ConvertFrom-Json
        $c.models = @('claude-sonnet-5.5'); $c.noise.canaryApps = @()
        $c.tracks = [pscustomobject]@{ 'app-builds' = [pscustomobject]@{ runner = 'apps'; scenarios = @('calc', 'ai-journal') } }
        $release = $Mode -eq 'release' ? ($StandIn ? 'v0.9.0-standin' : 'v0.9.0') : 'dev'
        $lane = $Hosted ? @{ Lane = 'hosted'; StandIn = [bool]$StandIn } : @{ Shards = 4 }
        $plan = New-RunPlan -Config $c -RunId ($Mode -eq 'release' ? $release : 'v0.9.0') -Release $release -Mode $Mode -Commit $Commit @lane
        New-Item -ItemType Directory -Force $Dir | Out-Null
        $c | ConvertTo-Json -Depth 10 | Set-Content (Join-Path (Split-Path $Dir) 'run-config.json')
        New-Item -ItemType Directory -Force (Join-Path $Dir 'trials\app-builds') | Out-Null
        $plan | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $Dir 'plan.json')
        $fp = [ordered]@{ hash = 'sha256:' + 'b' * 64; winappCommit = $Commit; winappVersion = '0.9.0'; plugins = [ordered]@{ winapp = $Commit }; skillsHash = 'sha256:' + 'c' * 64
            copilotCli = '1.0.96'; harness = $Commit; os = '10.0.26100.1'; dotnetSdk = '10.0.100'; msbuild = '18.0'; windowsAppSdk = $null }
        $all = foreach ($row in $plan.rows) {
            $v1 = [ordered]@{ scenario = $row.scenario; arm = $row.setup; model = $row.model; trial = $row.trial; set = 'tuning'; startedAt = '2027-01-12T10:31:00Z'; outcome = 'valid'; passed = $true
                improvements = [ordered]@{ met = 0; total = 0 }; checks = @([ordered]@{ id = 'builds'; kind = 'required'; passed = $true; source = 'harness' })
                usage = [ordered]@{ tokens = [ordered]@{ input = 1; output = 1; cacheRead = 0 }; nanoAiu = 1; wallClockMs = 1 } }
            $machine = [ordered]@{ box = "box-$($row.shard)"; shard = $row.shard; cpu = 'x'; cores = 32; memoryGb = 128; osBuild = '26100.1'; profile = [ordered]@{ matches = $true; mismatches = @() } }
            $t = ConvertTo-TrialV2 -Trial $v1 -Plan $plan -Row $row -Attempt 1 -Fingerprint $fp -Machine $machine -Categories $Categories -ScenarioVersion ('sha256:' + 'd' * 64) -ModelReported $null
            $t | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $Dir "trials\$(Get-TrialFileName $row)")
            $t
        }
        $verdict = Test-RunCompleteness -Plan $plan -Trials @($all | ForEach-Object { [pscustomobject]$_ | ConvertTo-Json -Depth 20 | ConvertFrom-Json }) -Policy $Config.completeness
        $m = [ordered]@{ runId = $plan.runId; release = $release; mode = $Mode }; foreach ($k in $verdict.Keys) { $m[$k] = $verdict[$k] }
        $m | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $Dir 'manifest.json')
        return $Dir
    }
    function Invoke-Publish([string]$Dir) {
        $out = & $Pwsh -NoProfile -File (Join-Path $Bench 'publish-results.ps1') -Path $Dir -OutDir (Join-Path $TestDrive "pub-$([guid]::NewGuid().ToString('n'))") -PlanConfig (Join-Path (Split-Path $Dir) 'run-config.json') 2>&1 | Out-String
        [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = $out }
    }
    function Invoke-SiteGate([string]$Root) {
        $js = "import('$([Uri]::new((Join-Path $Bench 'dashboard\build.mjs')).AbsoluteUri)').then(m => { const r = m.checkPublishable(['$($Root.Replace('\', '/'))']); console.log(JSON.stringify(r)); })"
        $json = & node --input-type=module -e $js
        if ($LASTEXITCODE) { throw "site gate failed: $json" }
        $json | ConvertFrom-Json
    }
}

Describe 'Publishing refuses anything but a complete release run' {
    It 'accepts a complete release run on GitHub-hosted runners, and refuses its stand-in rehearsal' {
        $r = Invoke-Publish (New-ReleaseFolder (Join-Path $TestDrive 'hosted\v0.9.0') -Hosted)
        $r.ExitCode | Should -Be 0 -Because $r.Output
        $r = Invoke-Publish (New-ReleaseFolder (Join-Path $TestDrive 'standin\v0.9.0-standin') -Hosted -StandIn)
        $r.ExitCode | Should -Not -Be 0
        $r.Output | Should -Match 'stand-in rehearsal'
    }

    It 'accepts a complete release folder (publish preview and site build gate)' {
        $d = New-ReleaseFolder (Join-Path $TestDrive 'ok\v0.9.0')
        $r = Invoke-Publish $d
        $r.ExitCode | Should -Be 0 -Because $r.Output
        $r.Output | Should -Match 'Staged release v0.9.0'
        @(Invoke-SiteGate (Join-Path $TestDrive 'ok')).Count | Should -Be 0
    }

    It 'refuses <name>' -ForEach @(
        @{ name = 'a run with a missing trial'; expect = 'no trial file'; break = { param($d) Get-ChildItem (Join-Path $d 'trials') -Recurse -File | Select-Object -First 1 | Remove-Item } }
        @{ name = 'a manifest that claims more than the files show'; expect = 'does not match'; break = { param($d) $m = Get-Content -Raw (Join-Path $d 'manifest.json') | ConvertFrom-Json; $m.valid = 999; $m | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $d 'manifest.json') } }
        @{ name = 'a manifest that says incomplete'; expect = 'says the run is incomplete'; break = { param($d) $m = Get-Content -Raw (Join-Path $d 'manifest.json') | ConvertFrom-Json; $m.verdict = 'incomplete'; $m | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $d 'manifest.json') } }
        @{ name = 'versions that changed mid-run'; expect = 'fingerprints'; break = { param($d) $f = Get-ChildItem (Join-Path $d 'trials') -Recurse -File | Select-Object -First 1; $t = Get-Content -Raw $f.FullName | ConvertFrom-Json; $t.fingerprint.hash = 'sha256:' + 'e' * 64; $t | ConvertTo-Json -Depth 20 | Set-Content $f.FullName } }
        @{ name = 'a trial run in dev mode'; expect = 'release mode'; break = { param($d) $f = Get-ChildItem (Join-Path $d 'trials') -Recurse -File | Select-Object -First 1; $t = Get-Content -Raw $f.FullName | ConvertFrom-Json; $t.mode = 'dev'; $t | ConvertTo-Json -Depth 20 | Set-Content $f.FullName } }
        @{ name = 'a box that does not match the runner profile'; expect = 'runner-profile'; break = { param($d) $f = Get-ChildItem (Join-Path $d 'trials') -Recurse -File | Select-Object -First 1; $t = Get-Content -Raw $f.FullName | ConvertFrom-Json; $t.machine.profile.matches = $false; $t | ConvertTo-Json -Depth 20 | Set-Content $f.FullName } }
        @{ name = 'harness errors above 2%'; expect = 'harness error'; break = { param($d) foreach ($f in Get-ChildItem (Join-Path $d 'trials') -Recurse -File | Select-Object -First 2) { $t = Get-Content -Raw $f.FullName | ConvertFrom-Json; $t.outcome = 'harness-error'; $t.passed = $false; $t | Add-Member error 'Desktop locked' -Force; $t | ConvertTo-Json -Depth 20 | Set-Content $f.FullName } } }
        @{ name = 'an empty trial file'; expect = 'is not valid JSON'; break = { param($d) Get-ChildItem (Join-Path $d 'trials') -Recurse -File | Select-Object -First 1 | Set-Content -Value '' } }
        @{ name = 'an old schema 1 trial'; expect = 'not schema version 2'; break = { param($d) $f = Get-ChildItem (Join-Path $d 'trials') -Recurse -File | Select-Object -First 1; $t = Get-Content -Raw $f.FullName | ConvertFrom-Json; $t.schemaVersion = 1; $t | ConvertTo-Json -Depth 20 | Set-Content $f.FullName } }
    ) {
        $root = Join-Path $TestDrive ([guid]::NewGuid().ToString('n'))
        $d = New-ReleaseFolder (Join-Path $root 'v0.9.0')
        & $break $d
        $r = Invoke-Publish $d
        $r.ExitCode | Should -Not -Be 0
        $r.Output | Should -Match $expect
        $gate = @(Invoke-SiteGate $root)
        $gate.Count | Should -Be 1
        ($gate[0].problems -join ' ') | Should -Match $expect
    }

    It 'refuses a plan with a whole cell removed after the run, even when its manifest and trials agree' {
        $d = New-ReleaseFolder (Join-Path $TestDrive 'cut\v0.9.0')
        $plan = Get-Content -Raw (Join-Path $d 'plan.json') | ConvertFrom-Json
        $cut = { param($r) $r.scenario -eq 'ai-journal' -and $r.setup -eq 'cli-only' }
        $plan.rows = @($plan.rows | Where-Object { -not (& $cut $_) })
        $plan | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $d 'plan.json')
        Get-ChildItem (Join-Path $d 'trials') -Recurse -Filter 'ai-journal__cli-only__*' | Remove-Item
        $m = Get-Content -Raw (Join-Path $d 'manifest.json') | ConvertFrom-Json; $m.planned = $plan.rows.Count; $m.valid = $plan.rows.Count
        $m | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $d 'manifest.json')
        $r = Invoke-Publish $d
        $r.ExitCode | Should -Not -Be 0
        $r.Output | Should -Match "plan.json isn't the plan run-config.json gives"
    }

    It 'checks completeness against the run''s own run-config.json, not this checkout''s' {
        $d = New-ReleaseFolder (Join-Path $TestDrive 'policy\v0.9.0')
        $cfgPath = Join-Path (Split-Path $d) 'run-config.json'
        $c = Get-Content -Raw $cfgPath | ConvertFrom-Json; $c.completeness.minValidTrialsPerCell = 99
        $c | ConvertTo-Json -Depth 10 | Set-Content $cfgPath
        $r = Invoke-Publish $d
        $r.ExitCode | Should -Not -Be 0
        $r.Output | Should -Match 'fewer than 99 measured trials'
    }

    It 'never checks the data pull request against a substitute config' {
        $d = New-ReleaseFolder (Join-Path $TestDrive 'sub\v0.9.0')
        $out = & $Pwsh -NoProfile -File (Join-Path $Bench 'publish-results.ps1') -Path $d -OpenPr -PlanConfig (Join-Path (Split-Path $d) 'run-config.json') 2>&1 | Out-String
        $LASTEXITCODE | Should -Not -Be 0
        $out | Should -Match 'for previews only'
    }

    It 'refuses a development run' {
        $d = New-ReleaseFolder (Join-Path $TestDrive 'dev\v0.9.0') -Mode dev
        $r = Invoke-Publish $d
        $r.ExitCode | Should -Not -Be 0
        $r.Output | Should -Match 'dev run; only release runs are published'
    }
}

Describe 'collect.ps1' {
    BeforeAll {
        $script:Fake = (Resolve-Path (Join-Path $PSScriptRoot 'fake-runner.ps1')).Path
        $script:Home2 = Join-Path $TestDrive 'home'
        $a = @('-Dev', '-Label', 'c', '-Scenario', 'calc,sign-with-pfx', '-Model', 'claude-sonnet-5.5', '-Trials', '2', '-SkipPreflight', '-Runner', $Fake, '-BenchHome', $Home2)
        foreach ($s in '1/2', '2/2') { & $Pwsh -NoProfile -File (Join-Path $Bench 'run.ps1') @a -Shard $s *> $null }
    }

    It 'combines every shard into one complete run' {
        $out = & $Pwsh -NoProfile -File (Join-Path $Bench 'collect.ps1') -Dev -Label c -BenchHome $Home2 2>&1 | Out-String
        $LASTEXITCODE | Should -Be 0 -Because $out
        $out | Should -Match 'Complete'
        $m = Get-Content -Raw (Join-Path $Home2 'collected\dev-c\manifest.json') | ConvertFrom-Json
        $m.verdict | Should -Be 'complete'
        $m.planned | Should -Be 16
        @($m.shards).Count | Should -Be 2
        # How long the run took builds up from every run (RUNBOOK.md, Expected durations).
        $m.timing.runWallHours | Should -Not -BeNullOrEmpty
        @($m.shards | ForEach-Object { $_.timing.minutesPerTrial }).Count | Should -Be 2
    }

    It 'refuses when a box''s zip is missing' {
        $from = Join-Path $TestDrive 'one-zip'; New-Item -ItemType Directory $from | Out-Null
        Copy-Item (Join-Path $Home2 'out\dev-c-shard-1-of-2.zip') $from
        $out = & $Pwsh -NoProfile -File (Join-Path $Bench 'collect.ps1') -Dev -Label c -From $from -BenchHome $Home2 2>&1 | Out-String
        $LASTEXITCODE | Should -Not -Be 0
        $out | Should -Match 'Shard\(s\) 2 of 2 are missing'
    }

    It 'refuses to collect into the folder that holds the zips, and keeps the zips' {
        $out2 = Join-Path $TestDrive 'collected'; $from = Join-Path $out2 'dev-c'; New-Item -ItemType Directory -Force $from | Out-Null
        Copy-Item (Join-Path $Home2 'out\dev-c-shard-*-of-2.zip') $from
        $out = & $Pwsh -NoProfile -File (Join-Path $Bench 'collect.ps1') -Dev -Label c -From $from -Out $out2 -BenchHome $Home2 2>&1 | Out-String
        $LASTEXITCODE | Should -Not -Be 0
        ($out -replace '\s*\|\s*', ' ' -replace '\s+', ' ') | Should -Match 'inside the output folder'
        @(Get-ChildItem $from -Filter *.zip).Count | Should -Be 2
    }
}

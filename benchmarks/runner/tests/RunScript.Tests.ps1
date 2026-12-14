#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0' }
# Runs the real run.ps1 end to end with a fake runner (no agent, no credits), to prove retries, resume, stop rules,
# packaging and the release refusals.

BeforeAll {
    $script:Run = (Resolve-Path (Join-Path $PSScriptRoot '..\..\run.ps1')).Path
    $script:Fake = (Resolve-Path (Join-Path $PSScriptRoot 'fake-runner.ps1')).Path
    $script:Validate = (Resolve-Path (Join-Path $PSScriptRoot '..\..\validate-results.ps1')).Path
    $script:Pwsh = (Get-Process -Id $PID).Path

    function Invoke-Run([string]$BenchHome, [hashtable]$Env = @{}, [string[]]$Extra = @()) {
        $saved = @{}
        foreach ($k in 'FAKE_RUNNER_SCRIPT', 'FAKE_RUNNER_CRASH_ROW', 'FAKE_RUNNER_CRASH_ALWAYS', 'FAKE_RUNNER_THROW_ROW', 'FAKE_RUNNER_STOP_ROW') { $saved[$k] = [Environment]::GetEnvironmentVariable($k); [Environment]::SetEnvironmentVariable($k, $Env[$k]) }
        try {
            $args = @('-NoProfile', '-File', $Run) + $Extra + @('-BenchHome', $BenchHome)
            $out = & $Pwsh @args 2>&1 | Out-String
            return [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = $out }
        } finally { foreach ($k in $saved.Keys) { [Environment]::SetEnvironmentVariable($k, $saved[$k]) } }
    }
    $script:DevArgs = @('-Dev', '-Label', 't', '-Scenario', 'calc,sign-with-pfx', '-Model', 'claude-sonnet-5.5', '-Trials', '2', '-SkipPreflight', '-Runner', $Fake)
    function Get-Trials([string]$BenchHome) { @(Get-ChildItem (Join-Path $BenchHome 'runs\dev-t\shard-1\trials') -Recurse -Filter *.json -File | ForEach-Object { Get-Content -Raw $_.FullName | ConvertFrom-Json }) }
}

Describe 'run.ps1 (dev run, fake runner)' {
    It 'retries named harness errors, keeps agent failures, and writes a valid, complete zip' {
        $h = Join-Path $TestDrive 'a'
        $r = Invoke-Run $h @{ FAKE_RUNNER_SCRIPT = '{"2":["harness:Desktop locked: UI could not be driven"],"3":["nofile"],"4":["build-failed"]}' } $DevArgs
        $r.ExitCode | Should -Be 0 -Because $r.Output
        $t = Get-Trials $h
        $t.Count | Should -Be 14
        $row2 = $t | Where-Object planRow -eq 2
        $row2.attempt | Should -Be 2
        $row2.retryReasons | Should -Be @('locked-desktop')
        ($t | Where-Object planRow -eq 3).retryReasons | Should -Be @('worker-exited')
        ($t | Where-Object planRow -eq 4).outcome | Should -Be 'build-failed'
        ($t | Where-Object planRow -eq 4).attempt | Should -Be 1
        Test-Path (Join-Path $h 'out\dev-t-shard-1-of-1.zip') | Should -BeTrue
        (Get-Content -Raw (Join-Path $h 'runs\dev-t\shard-1\shard-manifest.json') | ConvertFrom-Json).verdict | Should -Be 'complete'
        $timing = (Get-Content -Raw (Join-Path $h 'runs\dev-t\shard-1\shard-manifest.json') | ConvertFrom-Json).timing
        $timing.starts | Should -Be 1
        $timing.trialsMinutes | Should -BeGreaterOrEqual 0
        $timing.minutesPerTrial | Should -Not -BeNullOrEmpty
        & $Pwsh -NoProfile -File $Validate -Path (Join-Path $h 'runs\dev-t\shard-1\trials') | Out-Null
        $LASTEXITCODE | Should -Be 0
    }

    It 'shows a box.json note as a warning without refusing the run' {
        $h = Join-Path $TestDrive 'hyperv'
        New-Item -ItemType Directory -Force $h | Out-Null
        [ordered]@{ box = 'box-4'; setupHash = 'x'; hyperV = 'on since 2026-12-08, vmlab test' } | ConvertTo-Json | Set-Content (Join-Path $h 'box.json')
        $r = Invoke-Run $h @{} $DevArgs
        $r.Output | Should -Match 'Warning: box\.json notes: on since 2026-12-08, vmlab test'
        # The warning is also kept in preflight.json, which collect.ps1 copies into the run manifest.
        (Get-Content -Raw (Join-Path $h 'runs\dev-t\shard-1\preflight.json') | ConvertFrom-Json).warnings | Should -Contain 'box.json notes: on since 2026-12-08, vmlab test'
    }
    It 'resumes after the process dies mid-trial, without rerunning finished trials' {
        $h = Join-Path $TestDrive 'b'
        $first = Invoke-Run $h @{ FAKE_RUNNER_CRASH_ROW = '5' } $DevArgs
        $first.ExitCode | Should -Be 9
        @(Get-Trials $h).Count | Should -Be 4
        $second = Invoke-Run $h @{} @('-Resume')
        $second.ExitCode | Should -Be 0 -Because $second.Output
        $t = Get-Trials $h
        $t.Count | Should -Be 14
        ($t | Where-Object planRow -eq 5).retryReasons | Should -Be @('runner-killed')
        @(Get-ChildItem (Join-Path $h 'runs\dev-t\shard-1\attempts') -Directory | Where-Object Name -like 'row-1-*').Count | Should -Be 1
        Get-Content (Join-Path $h 'runs\dev-t\shard-1\interventions.log') -Raw | Should -Match 'interrupted'
    }

    It 'reports stopped, not running, when the run fails unexpectedly' {
        $h = Join-Path $TestDrive 'throw'
        $r = Invoke-Run $h @{ FAKE_RUNNER_THROW_ROW = '2' } $DevArgs
        $r.ExitCode | Should -Not -Be 0
        $s = Get-Content -Raw (Join-Path $h 'runs\dev-t\shard-1\status.json') | ConvertFrom-Json
        $s.phase | Should -Be 'stopped'
        $s.message | Should -Match 'fake runner failed'
    }
    It 'ends a trial that kills the run on every attempt as a harness error after 3 attempts' {
        $h = Join-Path $TestDrive 'k'
        $crash = @{ FAKE_RUNNER_CRASH_ROW = '5'; FAKE_RUNNER_CRASH_ALWAYS = '1' }
        (Invoke-Run $h $crash $DevArgs).ExitCode | Should -Be 9
        (Invoke-Run $h $crash @('-Resume')).ExitCode | Should -Be 9
        (Invoke-Run $h $crash @('-Resume')).ExitCode | Should -Be 9
        $last = Invoke-Run $h $crash @('-Resume')
        $t = Get-Trials $h
        $t.Count | Should -Be 14 -Because $last.Output
        $row5 = $t | Where-Object planRow -eq 5
        $row5.outcome | Should -Be 'harness-error'
        $row5.attempt | Should -Be 3
        $row5.retryReasons | Should -Be @('runner-killed', 'runner-killed')
        Test-Path (Join-Path $h 'active-run.json') | Should -BeFalse -Because 'a finished shard must not be resumed again'
    }

    It 'keeps going when the desktop stops drawing mid-trial several times in a row, and still caps each trial' {
        $h = Join-Path $TestDrive 'lock'
        $lock = 'harness:Desktop not rendering during the trial: No window has the foreground (locked desktop or secure desktop).'
        $r = Invoke-Run $h @{ FAKE_RUNNER_SCRIPT = (@{ '1' = @($lock, $lock, $lock); '2' = @($lock) } | ConvertTo-Json -Compress) } $DevArgs
        $r.Output | Should -Not -Match 'harness errors in a row'
        $t = Get-Trials $h
        $t.Count | Should -Be 14
        ($t | Where-Object planRow -eq 1).outcome | Should -Be 'harness-error'
        ($t | Where-Object planRow -eq 1).attempt | Should -Be 3
        ($t | Where-Object planRow -eq 2).outcome | Should -Be 'valid'
    }
    It 'stops on request before retrying a trial, not after one more attempt' {
        $h = Join-Path $TestDrive 'stopretry'
        $r = Invoke-Run $h @{ FAKE_RUNNER_SCRIPT = '{"2":["harness:Desktop locked: UI could not be driven"]}'; FAKE_RUNNER_STOP_ROW = '2' } $DevArgs
        $r.ExitCode | Should -Be 5 -Because $r.Output
        @(Get-ChildItem (Join-Path $h 'runs\dev-t\shard-1\attempts') -Directory | Where-Object Name -like 'row-2-*').Count | Should -Be 1
        Test-Path (Join-Path $h 'runs\dev-t\shard-1\stopped.json') | Should -BeTrue
    }
    It 'stops after three harness errors in a row and resumes from there' {        $h = Join-Path $TestDrive 'c'
        $bad = '["harness:something unknown"]'
        $r = Invoke-Run $h @{ FAKE_RUNNER_SCRIPT = "{`"1`":$bad,`"2`":$bad,`"3`":$bad}" } $DevArgs
        $r.ExitCode | Should -Be 4
        $r.Output | Should -Match 'harness errors in a row'
        Test-Path (Join-Path $h 'runs\dev-t\shard-1\stopped.json') | Should -BeTrue
        @(Get-Trials $h).Count | Should -Be 3
        (Get-Content -Raw (Join-Path $h 'runs\dev-t\shard-1\status.json') | ConvertFrom-Json).phase | Should -Be 'stopped'
        # The sign-in resume task must not restart a stopped run; the same command, started by a person, continues it.
        $auto = Invoke-Run $h @{} @('-Resume')
        $auto.Output | Should -Match 'Not resuming automatically'
        @(Get-Trials $h).Count | Should -Be 3
        $again = Invoke-Run $h @{} $DevArgs
        @(Get-Trials $h).Count | Should -Be 14
        # The 3 unexplained harness errors stay final (they weren't retryable), so the run is complete but not publishable.
        $again.ExitCode | Should -Be 1
        $again.Output | Should -Match '3 trial\(s\) ended in a harness error'
        Get-Content -Raw (Join-Path $h 'runs\dev-t\shard-1\interventions.log') | Should -Match 'Resumed after a stop'
    }

    It 'refuses to reuse a run folder for a different plan' {
        $h = Join-Path $TestDrive 'd'
        (Invoke-Run $h @{} $DevArgs).ExitCode | Should -Be 0
        $other = @('-Dev', '-Label', 't', '-Scenario', 'calc', '-Model', 'claude-sonnet-5.5', '-Trials', '1', '-SkipPreflight', '-Runner', $Fake)
        $r = Invoke-Run $h @{} $other
        $r.ExitCode | Should -Not -Be 0
        $r.Output | Should -Match 'different plan'
    }

    It 'splits a dev run across shards with no trial on two boxes' {
        $h = Join-Path $TestDrive 'e'
        $a = @('-Dev', '-Label', 't', '-Scenario', 'calc,sign-with-pfx', '-Model', 'claude-sonnet-5.5', '-Trials', '2', '-SkipPreflight', '-Runner', $Fake)
        (Invoke-Run $h @{} ($a + @('-Shard', '1/2'))).ExitCode | Should -Be 0
        (Invoke-Run $h @{} ($a + @('-Shard', '2/2'))).ExitCode | Should -Be 0
        $one = @(Get-ChildItem (Join-Path $h 'runs\dev-t\shard-1\trials') -Recurse -File | ForEach-Object Name)
        $two = @(Get-ChildItem (Join-Path $h 'runs\dev-t\shard-2\trials') -Recurse -File | ForEach-Object Name)
        ($one.Count + $two.Count) | Should -Be 16   # 12 measured + 2 same-box + 2 cross-box noise copies
        @($one | Where-Object { $_ -in $two }).Count | Should -Be 0
    }
}

Describe 'run.ps1 (release refusals)' {
    It 'refuses a release that is not a tag on this checkout, before building anything' {
        $h = Join-Path $TestDrive 'r'
        $r = Invoke-Run $h @{} @('-Release', 'v99.0.0', '-Shard', '1/4')
        $r.ExitCode | Should -Be 3 -Because $r.Output
        $r.Output | Should -Match "Tag v99.0.0 doesn't exist"
        $r.Output | Should -Not -Match 'Building the winapp CLI'
        Test-Path (Join-Path $h 'active-run.json') | Should -BeFalse
    }
    It 'refuses a release run on fewer boxes than planned' {
        $r = Invoke-Run (Join-Path $TestDrive 's') @{} @('-Release', 'v99.0.0', '-Shard', '1/1')
        $r.ExitCode | Should -Be 3
        $r.Output | Should -Match 'uses 4 boxes'
    }
    It 'refuses a release subset' {
        $r = Invoke-Run (Join-Path $TestDrive 'u') @{} @('-Release', 'v99.0.0', '-Shard', '1/4', '-Scenario', 'calc')
        $r.ExitCode | Should -Not -Be 0
    }
}

Describe 'run.ps1 -Product (dev runs of a published release)' {
    It 'refuses a tag this checkout does not have' {
        $r = Invoke-Run (Join-Path $TestDrive 'p1') @{} @('-Dev', '-Label', 'p', '-Product', 'v99.0.0', '-Scenario', 'calc', '-Trials', '1', '-SkipPreflight', '-Runner', $Fake)
        $r.ExitCode | Should -Not -Be 0
        $r.Output | Should -Match "Tag v99.0.0 doesn't exist"
    }
    It 'plans against the tag and tests its plugins, not this checkout' -Skip:(-not (& git -C (Join-Path $PSScriptRoot '..\..\..') rev-parse --verify --quiet 'refs/tags/v0.8.0^{commit}' 2>$null)) {
        $h = Join-Path $TestDrive 'p2'
        $repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
        $tag = (& git -C $repo rev-parse 'refs/tags/v0.8.0^{commit}').Trim()
        try {
            $r = Invoke-Run $h @{} @('-Dev', '-Label', 'p', '-Product', 'v0.8.0', '-Scenario', 'calc', '-Model', 'claude-sonnet-5.5', '-Trials', '1', '-NoNoise', '-SkipPreflight', '-Runner', $Fake)
            $r.ExitCode | Should -Be 0 -Because $r.Output
            (Get-Content -Raw (Join-Path $h 'runs\dev-p\shard-1\plan.json') | ConvertFrom-Json).commit | Should -Be $tag
            (& git -C (Join-Path $h 'product\v0.8.0') rev-parse HEAD).Trim() | Should -Be $tag
        } finally { & git -C $repo worktree remove --force (Join-Path $h 'product\v0.8.0') 2>$null; & git -C $repo worktree prune }
    }
}

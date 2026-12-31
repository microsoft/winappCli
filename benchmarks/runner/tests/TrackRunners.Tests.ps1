#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0' }
# The real runners' process handling, which the -Runner test hook in run.ps1 never reaches.

BeforeAll {
    Import-Module (Join-Path $PSScriptRoot '..\lib\TrackRunners.psm1') -Force
    $script:Pwsh = (Get-Process -Id $PID).Path
}

Describe 'Invoke-LoggedCommand' {
    It 'logs a child''s output and errors, passes quoted arguments and environment, and returns its exit code' {
        $d = Join-Path $TestDrive 'a dir'; New-Item -ItemType Directory $d | Out-Null
        Set-Content "$d\t.ps1" 'param($a) 1..2000 | % { "line $_" }; [Console]::Error.WriteLine("err"); "arg=[$a] env=[$env:WB_TEST]"; exit 7'
        $r = Invoke-LoggedCommand -File $Pwsh -Arguments @('-NoProfile', '-File', "$d\t.ps1", 'x y "q"') -WorkingDirectory $d -Environment @{ WB_TEST = 'a b' } -LogPath "$d\runner.log" -TimeoutMinutes 2
        $r.ExitCode | Should -Be 7
        $r.TimedOut | Should -BeFalse
        (Get-Content "$d\runner.log").Count | Should -Be 2001
        Get-Content "$d\runner.log" -Tail 1 | Should -Be 'arg=[x y "q"] env=[a b]'
        Get-Content "$d\runner.err.log" | Should -Be 'err'
        $env:WB_TEST | Should -BeNullOrEmpty
    }
    It 'kills a child that outlives its time limit' {
        $r = Invoke-LoggedCommand -File $Pwsh -Arguments @('-NoProfile', '-Command', 'Start-Sleep 300') -WorkingDirectory $TestDrive -Environment @{} -LogPath "$TestDrive\slow.log" -TimeoutMinutes 0
        $r.TimedOut | Should -BeTrue
    }
}

Describe 'Get-AppsTrialApp' {
    It 'reads how the agent built the app from the results.json next to the trial file' {
        $dir = Join-Path $TestDrive 'calc'; New-Item -ItemType Directory -Force $dir | Out-Null
        $trial = Join-Path $dir 'trial-result.json'; Set-Content $trial '{}'
        Get-AppsTrialApp -TrialPath $trial | Should -BeNullOrEmpty
        '{"app":{"targetFramework":"net8.0-windows10.0.19041.0","selfContained":false,"packaged":null,"extra":1}}' | Set-Content (Join-Path $dir 'results.json')
        $app = Get-AppsTrialApp -TrialPath $trial
        @($app.Keys) | Should -Be @('targetFramework', 'selfContained', 'packaged')
        $app.targetFramework | Should -Be 'net8.0-windows10.0.19041.0'
        $app.selfContained | Should -BeFalse
    }
}

Describe 'Get-AppsJudgeNanoAiu' {
    It 'reads the judge''s credits from results.json, and gives $null when they are missing or null' {
        $dir = Join-Path $TestDrive 'judge'; New-Item -ItemType Directory -Force $dir | Out-Null
        $trial = Join-Path $dir 'trial-result.json'; Set-Content $trial '{}'
        Get-AppsJudgeNanoAiu -TrialPath $trial | Should -BeNullOrEmpty
        '{"judge_usage":{"nanoAiu":null}}' | Set-Content (Join-Path $dir 'results.json')
        Get-AppsJudgeNanoAiu -TrialPath $trial | Should -BeNullOrEmpty
        '{"judge_usage":{"nanoAiu":1250000000}}' | Set-Content (Join-Path $dir 'results.json')
        Get-AppsJudgeNanoAiu -TrialPath $trial | Should -Be 1250000000
    }
}

Describe 'Invoke-AppsTrial' {
    It 'tells the apps harness the commit the plugins under test come from' {
        Mock -ModuleName TrackRunners Get-Command { [pscustomobject]@{ Source = 'node.exe' } } -ParameterFilter { $Name -eq 'node' }
        Mock -ModuleName TrackRunners Invoke-LoggedCommand { $script:seenEnv = $Environment; [pscustomobject]@{ ExitCode = 0; TimedOut = $false } }
        $row = [pscustomobject]@{ scenario = 'calc'; setup = 'cli-plus-skills'; model = 'm'; trial = 1 }
        $tag = 'a' * 40
        $null = Invoke-AppsTrial -Row $row -AttemptDir $TestDrive -RepoRoot $TestDrive -Release 'v0.8.0' -Commit $tag -JudgeModel 'j' -WinappDir $TestDrive
        $script:seenEnv.BENCH_PRODUCT_COMMIT | Should -Be $tag
        $script:seenEnv.BENCH_RELEASE | Should -Be 'v0.8.0'
    }
}

Describe 'Invoke-TasksTrial' {
    It 'tells the tasks harness the release in a release run, and nothing in a dev run' {
        Mock -ModuleName TrackRunners Invoke-LoggedCommand { $script:seenEnv = $Environment; [pscustomobject]@{ ExitCode = 0; TimedOut = $false } }
        $row = [pscustomobject]@{ scenario = 'sign-with-pfx'; setup = 'cli-only'; model = 'm' }
        $null = Invoke-TasksTrial -Row $row -AttemptDir $TestDrive -RepoRoot $TestDrive -CopilotVersion '1.0.0' -Release 'v0.8.0'
        $script:seenEnv.BENCH_RELEASE | Should -Be 'v0.8.0'
        $null = Invoke-TasksTrial -Row $row -AttemptDir $TestDrive -RepoRoot $TestDrive -CopilotVersion '1.0.0' -Release 'dev'
        $script:seenEnv.Contains('BENCH_RELEASE') | Should -BeFalse
    }
}

Describe 'ConvertFrom-AgentsRun' {
    BeforeAll {
        Import-Module (Join-Path $PSScriptRoot '..\lib\RunPlan.psm1') -Force
        $script:Config = Get-Content -Raw (Join-Path $PSScriptRoot '..\run-config.json') | ConvertFrom-Json
        $script:Categories = Get-Content -Raw (Join-Path $PSScriptRoot '..\check-categories.json') | ConvertFrom-Json
        $script:SchemaV2 = Get-Content -Raw (Join-Path $PSScriptRoot '..\..\trial.v2.schema.json')
        $script:Plan = New-RunPlan -Config $Config -RunId 'dev-sl' -Release 'dev' -Mode dev -Commit ('a' * 40) -Track 'skill-loading' -Model 'claude-sonnet-5.5' -Scenario 'aspnet-iis-500' -Trials 1
        function ConvertTo-V2($Record) {
            $row = $Plan.rows[0]
            $v1 = ConvertFrom-AgentsRun -Record ([pscustomobject]$Record) -Row $row
            $fp = [ordered]@{ hash = 'sha256:' + 'b' * 64; winappCommit = 'a' * 40; winappVersion = '0.9.0'; plugins = [ordered]@{ winapp = 'a' * 40 }; skillsHash = 'sha256:' + 'c' * 64
                copilotCli = '1.0.110'; harness = 'a' * 40; os = '10.0.26100.1'; dotnetSdk = '10.0.100'; msbuild = '18.0'; windowsAppSdk = '1.8.0' }
            $machine = [ordered]@{ box = 'box-1'; shard = 1; cpu = 'x'; cores = 32; memoryGb = 128; osBuild = '26100'; profile = [ordered]@{ matches = $true; mismatches = @() } }
            ConvertTo-TrialV2 -Trial $v1 -Plan $Plan -Row $row -Attempt 1 -Fingerprint $fp -Machine $machine -Categories $Categories -ScenarioVersion ('sha256:' + 'd' * 64) -ModelReported $row.model
        }
        $script:Base = @{ set = 'heldout'; cohort = 'near-miss'; skillsLoaded = @('winapp-package'); tokens = @{ input = 10; output = 5; cacheRead = 2 }; aiCredits = 1.5; durationMs = 60000 }
    }
    It 'records routing only: a pass passes, a partial or fail does not, and every result matches the schema' {
        foreach ($s in 'pass', 'partial', 'fail') {
            $t = ConvertTo-V2 ($Base + @{ status = $s; answer = 'pass' })
            $t.outcome | Should -Be 'valid'
            $t.passed | Should -Be ($s -eq 'pass')
            @($t.checks.id) | Should -Be @('routing')
            $t.set | Should -Be 'held-out'
            $t.usage.nanoAiu | Should -Be 1500000000
            $t.Contains('targetSkill') | Should -BeFalse -Because 'no per-skill rate may be computed for this track'
            Test-Json -Json ($t | ConvertTo-Json -Depth 20) -Schema $SchemaV2 | Should -BeTrue -Because $s
        }
    }
    It 'keeps a timeout, an n/a and a harness failure as results instead of dropping them' {
        (ConvertTo-V2 ($Base + @{ status = 'timeout' })).outcome | Should -Be 'timed-out'
        $na = ConvertTo-V2 ($Base + @{ status = 'n/a' })
        $na.outcome | Should -Be 'valid'; $na.passed | Should -BeFalse; $na.checks[0].notMeasured | Should -BeTrue
        $he = ConvertTo-V2 ($Base + @{ status = 'preflight_failed'; reason = 'plugin install failed' })
        $he.outcome | Should -Be 'harness-error'
        $he.error | Should -Match 'preflight_failed: plugin install failed'
        foreach ($t in $na, $he) { Test-Json -Json ($t | ConvertTo-Json -Depth 20) -Schema $SchemaV2 | Should -BeTrue }
    }
}

Describe 'Get-AppsSessionFailure' {
    It 'reads the apps harness''s own reason and the credits a session used when it wrote no trial file' {
        $run = Join-Path $TestDrive 'attempt\run1\000_markdown-editor'; New-Item -ItemType Directory -Force "$run\session-logs-dir", "$run\app" | Out-Null
        @{ fail_reason = 'sdk_session_failed: exit 1 — Execution failed: 400 The requested model is not supported.' } | ConvertTo-Json | Set-Content "$run\results.json"
        # The agent's own workspace can't plant a results.json the harness reads.
        @{ fail_reason = 'planted' } | ConvertTo-Json | Set-Content "$run\app\results.json"
        @(
            '{"type":"assistant.usage","data":{"model":"claude-haiku-5.5","copilotUsage":{"totalNanoAiu":164559500}}}'
            '{"type":"tool.shell_output","data":{}}'
            '{"type":"assistant.usage","data":{"model":"claude-haiku-5.5","copilotUsage":{"totalNanoAiu":835440500}}}'
        ) | Set-Content "$run\session-logs-dir\build-events.jsonl"
        $f = Get-AppsSessionFailure -AttemptDir (Join-Path $TestDrive 'attempt')
        $f.Reason | Should -Match 'requested model is not supported'
        $f.NanoAiu | Should -Be 1000000000
    }
    It 'returns nothing when the harness wrote no results.json' {
        New-Item -ItemType Directory -Force (Join-Path $TestDrive 'empty') | Out-Null
        Get-AppsSessionFailure -AttemptDir (Join-Path $TestDrive 'empty') | Should -BeNullOrEmpty
    }
}
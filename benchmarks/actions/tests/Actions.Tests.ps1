#Requires -Version 7.4
# Tests for the GitHub Actions benchmark scripts: one job per trial, the credit cap, and refusing mixed runner images.

BeforeAll {
    $script:dir = Join-Path $PSScriptRoot '..'
    $script:pwsh = (Get-Process -Id $PID).Path
    function Invoke-Script([string]$Name, [string[]]$Arguments) {
        $out = & $script:pwsh -NoProfile -File (Join-Path $script:dir $Name) @Arguments 2>&1 | Out-String
        [pscustomobject]@{ Exit = $LASTEXITCODE; Text = $out }
    }
    function New-Trial([string]$Path, [string]$Setup, [int]$Trial, [string]$Box, [string]$Hash = 'h1', [string]$Outcome = 'valid', [bool]$Passed = $true, [string]$Copilot = '1.0.96') {
        $t = [ordered]@{ schemaVersion = 2; planRow = $Trial; scenario = 'calc'; model = 'claude-sonnet-5.5'; setup = $Setup; trial = $Trial; outcome = $Outcome; passed = $Passed
            usage = @{ nanoAiu = 90000000000; wallClockMs = 360000 }; fingerprint = @{ hash = $Hash; copilotCli = $Copilot; dotnetSdk = '10.0.404'; windowsSdkBuildTools = '10.0.28000.2957'; plugins = @{ winapp = 'c0ffee' } }; judge = @{ model = 'gpt-6.1-sol' }; machine = @{ box = $Box } }
        # As run.ps1 packages it: the trial file inside the job's shard zip.
        $stage = Join-Path ([IO.Path]::GetTempPath()) "trial-$([guid]::NewGuid().ToString('n'))"
        New-Item -ItemType Directory -Force "$stage\trials\app-builds", (Split-Path $Path) | Out-Null
        $t | ConvertTo-Json -Depth 5 | Set-Content (Join-Path "$stage\trials\app-builds" (Split-Path $Path -Leaf))
        Compress-Archive "$stage\*" (Join-Path (Split-Path $Path) "dev-$Setup-shard-$Trial-of-9.zip")
        Remove-Item $stage -Recurse -Force
    }
}

Describe 'Credits.psm1' {
    It 'adds the judge price for the app when the table has one, else the track default' {
        Import-Module (Join-Path $dir 'Credits.psm1') -Force
        $table = @{ average = @{ 'app-builds' = @{ m = 10 } }; judgePerTrial = @{ 'app-builds' = @{ default = 30; byScenario = @{ calc = 20 } }; 'skill-scenarios' = 0 } }
        Get-TrialCredits -Table $table -Track 'app-builds' -Scenario 'calc' -Model 'm' -WithJudge | Should -Be 30
        Get-TrialCredits -Table $table -Track 'app-builds' -Scenario 'other' -Model 'm' -WithJudge | Should -Be 40
        Get-TrialCredits -Table $table -Track 'app-builds' -Scenario 'calc' -Model 'm' | Should -Be 10
    }
}

Describe 'plan-matrix.ps1' {
    It 'gives every trial its own matrix entry' {
        $r = Invoke-Script 'plan-matrix.ps1' @('-Track', 'app-builds', '-Scenario', 'calc', '-Model', 'claude-sonnet-5.5', '-Setup', 'barebones,cli-only', '-Trials', '2', '-MaxCredits', '1000', '-RunKey', '7')
        $r.Exit | Should -Be 0
        $m = ($r.Text -split "`r?`n" | Where-Object { $_ -like '{"include"*' }) | ConvertFrom-Json
        @($m.include).Count | Should -Be 4
        @($m.include | ForEach-Object { "$($_.setup)#$($_.trial)" } | Sort-Object -Unique).Count | Should -Be 4
        $m.include[0].label | Should -Match '^[a-z0-9][a-z0-9-]*$'
    }

    It 'gives every trial a run folder name of 40 characters or less, so packaged apps stay under the Windows path limit' {
        $r = Invoke-Script 'plan-matrix.ps1' @('-Track', 'app-builds', '-Scenario', 'native-aot-photo-library,inventory-manage-app,calc', '-Model', 'claude-sonnet-5.5,claude-haiku-5.5', '-Trials', '3', '-DryRun', '-RunKey', '48364547318')
        $r.Exit | Should -Be 0 -Because $r.Text
        $m = ($r.Text -split "`r?`n" | Where-Object { $_ -like '{"include"*' }) | ConvertFrom-Json
        foreach ($e in $m.include) { "dev-$($e.label)".Length | Should -BeLessOrEqual 40 -Because "run.ps1 -Dev -Label $($e.label) writes runs\dev-$($e.label)" }
        @($m.include | ForEach-Object { "$($_.label)-$($_.trial)" } | Sort-Object -Unique).Count | Should -Be @($m.include).Count
    }

    It 'refuses a run whose estimate is over the approved cap' {
        $r = Invoke-Script 'plan-matrix.ps1' @('-Track', 'app-builds', '-Scenario', 'calc', '-Model', 'claude-opus-5.5', '-MaxCredits', '100', '-RunKey', '7')
        $r.Exit | Should -Not -Be 0
        $r.Text | Should -Match 'over max_credits'
    }

    It 'never runs skills on a held-out app' {
        $r = Invoke-Script 'plan-matrix.ps1' @('-Track', 'app-builds', '-Scenario', 'text-editor', '-Model', 'claude-haiku-5.5', '-Trials', '1', '-MaxCredits', '1000', '-RunKey', '7')
        $m = ($r.Text -split "`r?`n" | Where-Object { $_ -like '{"include"*' }) | ConvertFrom-Json
        @($m.include | Where-Object setup -eq 'cli-plus-skills').Count | Should -Be 0
    }
    It 'marks the trials whose installer check runs on a clean runner, and only those' {
        $r = Invoke-Script 'plan-matrix.ps1' @('-Track', 'app-builds', '-Scenario', 'markdown-editor,calc', '-Model', 'claude-sonnet-5.5', '-Setup', 'barebones', '-Trials', '2', '-MaxCredits', '1000', '-RunKey', '7')
        $r.Exit | Should -Be 0
        $m = ($r.Text -split "`r?`n" | Where-Object { $_ -like '{"include"*' }) | ConvertFrom-Json
        @($m.include | Where-Object scenario -eq 'markdown-editor' | Where-Object { $_.PSObject.Properties['cleanPc'] -and $_.cleanPc }).Count | Should -Be 2
        @($m.include | Where-Object scenario -eq 'calc' | Where-Object { $_.PSObject.Properties['cleanPc'] }).Count | Should -Be 0
    }
    It 'prices a model name typed in another case like its configured spelling' {
        $r = Invoke-Script 'plan-matrix.ps1' @('-Track', 'skill-scenarios', '-Scenario', 'find-ui-title-bar', '-Model', 'CLAUDE-HAIKU-5.5', '-Setup', 'barebones', '-Trials', '1', '-MaxCredits', '0.5', '-RunKey', '7')
        $r.Exit | Should -Not -Be 0
        $r.Text | Should -Match 'over max_credits'
    }
    It 'never runs a scenario marked privateUntilRelease' {
        $tasks = Join-Path $TestDrive 'tasks'
        New-Item -ItemType Directory -Force "$tasks\find-ui-title-bar" | Out-Null
        @{ id = 'find-ui-title-bar'; scenario = @{ privateUntilRelease = $true } } | ConvertTo-Json | Set-Content "$tasks\find-ui-title-bar\task.json"
        $r = Invoke-Script 'plan-matrix.ps1' @('-Track', 'skill-scenarios', '-Scenario', 'find-ui-title-bar', '-Model', 'claude-haiku-5.5', '-Setup', 'barebones', '-Trials', '1', '-MaxCredits', '75', '-RunKey', '7', '-TasksRoot', $tasks)
        $r.Exit | Should -Not -Be 0
        $r.Text | Should -Match 'privateUntilRelease'
    }
}
Describe 'plan-release.ps1' {
    BeforeAll {
        # A small release: two apps (one asks for the installer check), one skill scenario, two models.
        $c = Get-Content -Raw (Join-Path $PSScriptRoot '..\..\runner\run-config.json') | ConvertFrom-Json
        $c.models = @('claude-sonnet-5.5', 'claude-haiku-5.5')
        foreach ($t in @($c.tracks.PSObject.Properties.Name | Where-Object { $_ -notin 'app-builds', 'skill-scenarios' })) { $c.tracks.PSObject.Properties.Remove($t) }
        $c.tracks.'app-builds'.scenarios = @('calc', 'markdown-editor'); $c.tracks.'app-builds'.heldOut.scenarios = @('markdown-editor')
        $c.tracks.'skill-scenarios'.scenarios = @('find-api-telemetry-upgrade')
        $script:smallConfig = Join-Path $TestDrive 'run-config.json'
        $c | ConvertTo-Json -Depth 20 | Set-Content $smallConfig
        # Paid runs: no skill scenarios, whose CLI + skills setup the tasks harness refuses until the held-out draw.
        $c.tracks.'skill-scenarios'.scenarios = @()
        $script:appsConfig = Join-Path $TestDrive 'run-config-apps.json'
        $c | ConvertTo-Json -Depth 20 | Set-Content $appsConfig
        $script:paid = @('-Release', 'v0.9.0', '-Commit', ('a' * 40), '-ConfigPath', $appsConfig)
        $script:base = @('-Release', 'v0.9.0', '-Commit', ('a' * 40), '-ConfigPath', $smallConfig)
        function Read-Outputs([string]$Path) { $o = @{}; foreach ($l in Get-Content $Path) { $k, $v = $l -split '=', 2; $o[$k] = $v }; $o }
        function Invoke-Plan([string[]]$Arguments) {
            $saved = $env:GITHUB_OUTPUT; $env:GITHUB_OUTPUT = Join-Path $TestDrive "out-$([guid]::NewGuid().ToString('n')).txt"
            try { $r = Invoke-Script 'plan-release.ps1' $Arguments; $r | Add-Member Outputs ((Test-Path $env:GITHUB_OUTPUT) ? (Read-Outputs $env:GITHUB_OUTPUT) : @{}); $r }
            finally { $env:GITHUB_OUTPUT = $saved }
        }
    }

    It 'lists every shard once, installer shards in their own matrix, with the stand-in run named apart from the release' {
        $r = Invoke-Plan ($base + @('-StandIn', '-MaxParallel', '10'))
        $r.Exit | Should -Be 0 -Because $r.Text
        $r.Outputs.run_id | Should -Be 'v0.9.0-standin'
        $r.Outputs.run_id.Length | Should -BeLessOrEqual 40
        $general = @(foreach ($n in 1..3) { if ($r.Outputs["general_$n"]) { @(($r.Outputs["general_$n"] | ConvertFrom-Json).include) } })
        $installer = @(($r.Outputs.installer | ConvertFrom-Json).include)
        @($installer | Where-Object kind -ne 'installer').Count | Should -Be 0
        $installer.Count | Should -Be 18   # markdown-editor: 2 models x 3 setups x 3 trials
        @($general | Where-Object kind -eq 'installer').Count | Should -Be 0
        @($general | Where-Object kind -eq 'solo-skill').Count | Should -Be 18
        @(@($general) + @($installer) | ForEach-Object shard | Sort-Object) -join ',' | Should -Be ((1..[int]$r.Outputs.shards) -join ',')
        [int]$r.Outputs.parallel_installer | Should -BeLessOrEqual 8
    }

    It 'refuses a paid release whose estimate is over the approved cap' {
        $r = Invoke-Plan ($paid + @('-MaxCredits', '10'))
        $r.Exit | Should -Not -Be 0
        $r.Text | Should -Match 'over max_credits'
    }

    It 'prices a stand-in rehearsal too, so a trial with no price stops the rehearsal, not the paid run' {
        $c = Get-Content -Raw $appsConfig | ConvertFrom-Json
        $c.models = @('claude-haiku-5.5', 'unpriced-model-1')
        $unpriced = Join-Path $TestDrive 'run-config-unpriced.json'
        $c | ConvertTo-Json -Depth 20 | Set-Content $unpriced
        $ok = Invoke-Plan ($paid + @('-StandIn'))
        $ok.Exit | Should -Be 0 -Because $ok.Text
        $ok.Text | Should -Match 'needs max_credits of at least \d+'
        $r = Invoke-Plan @('-Release', 'v0.9.0', '-Commit', ('a' * 40), '-ConfigPath', $unpriced, '-StandIn')
        $r.Exit | Should -Not -Be 0
        $r.Text | Should -Match 'no price for unpriced-model-1'
    }

    It 'never plans a release that holds a scenario marked privateUntilRelease, even a rehearsal' {
        $tasks = Join-Path $TestDrive 'tasks'
        New-Item -ItemType Directory -Force "$tasks\find-api-telemetry-upgrade" | Out-Null
        @{ id = 'find-api-telemetry-upgrade'; scenario = @{ privateUntilRelease = $true } } | ConvertTo-Json | Set-Content "$tasks\find-api-telemetry-upgrade\task.json"
        $r = Invoke-Plan ($base + @('-StandIn', '-TasksRoot', $tasks))
        $r.Exit | Should -Not -Be 0
        $r.Text | Should -Match 'privateUntilRelease'
    }
}

Describe 'summarize-run.ps1' {
    It 'tables a run whose trials ran on one image' {
        New-Trial "TestDrive:\one\a\t1.json" 'barebones' 1 'actions-win25-20261129.326.1'
        New-Trial "TestDrive:\one\b\t2.json" 'barebones' 2 'actions-win25-20261129.326.1' -Passed $false
        $r = Invoke-Script 'summarize-run.ps1' @('-From', (Join-Path $TestDrive 'one'))
        $r.Exit | Should -Be 0
        $r.Text | Should -Match '1 of 2 valid trials passed'
    }

    It 'refuses a run whose trials ran on two runner images' {
        New-Trial "TestDrive:\two\a\t1.json" 'barebones' 1 'actions-win25-20261129.326.1'
        New-Trial "TestDrive:\two\b\t2.json" 'barebones' 2 'actions-win25-20261206.400.1'
        $r = Invoke-Script 'summarize-run.ps1' @('-From', (Join-Path $TestDrive 'two'))
        $r.Exit | Should -Be 1
        $r.Text | Should -Match '2 runner images'
    }
    It 'refuses a run whose versions differ from a box run''s pins' {
        New-Trial "TestDrive:\pins\a\t1.json" 'barebones' 1 'actions-win25-20261129.326.1' -Copilot '1.0.118'
        $r = Invoke-Script 'summarize-run.ps1' @('-From', (Join-Path $TestDrive 'pins'), '-PluginsCommit', 'c0ffee')
        $r.Exit | Should -Be 1
        $r.Text | Should -Match 'copilotCli is 1\.0\.118, not 1\.0\.96'
    }

    It 'refuses a run with a planned trial that has no result, and ignores trial-shaped files outside the shard zips' {
        New-Trial "TestDrive:\miss\a\t1.json" 'barebones' 1 'actions-win25-20261129.326.1'
        # The agent's own folder, uploaded next to the shard zip: a file shaped like trial 2 must not stand in for it.
        New-Item -ItemType Directory -Force "TestDrive:\miss\b\runs\app" | Out-Null
        @{ schemaVersion = 2; planRow = 2; scenario = 'calc'; model = 'claude-sonnet-5.5'; setup = 'barebones'; trial = 2; outcome = 'valid'; passed = $true } | ConvertTo-Json | Set-Content "TestDrive:\miss\b\runs\app\results.json"
        $matrix = @{ include = @(foreach ($n in 1, 2) { @{ scenario = 'calc'; model = 'claude-sonnet-5.5'; setup = 'barebones'; trial = $n } }) } | ConvertTo-Json -Depth 4 -Compress
        $r = Invoke-Script 'summarize-run.ps1' @('-From', (Join-Path $TestDrive 'miss'), '-Matrix', $matrix)
        $r.Exit | Should -Be 1
        $r.Text | Should -Match '1 planned trial has no result \(calc claude-sonnet-5\.5 barebones #2\)'
    }
}

Describe 'export-trial.ps1' {
    It 'removes the token from text files and the shard zip, and deletes binary files that hold it' {
        $home_ = Join-Path $TestDrive 'bench'; $secret = 'github_pat_TEST' + ([guid]::NewGuid().ToString('n'))
        New-Item -ItemType Directory -Force "$home_\out", "$home_\runs\r\attempts\row-1-1\app\bin", "$TestDrive\zipsrc" | Out-Null
        Set-Content "$home_\runs\r\attempts\row-1-1\runner.log" "env COPILOT_GITHUB_TOKEN=$secret done"
        [IO.File]::WriteAllBytes("$home_\runs\r\attempts\row-1-1\dump.bin", [byte[]](0, 1) + [Text.Encoding]::Unicode.GetBytes($secret))
        Set-Content "$home_\runs\r\attempts\row-1-1\app\bin\App.dll" 'build output'
        Set-Content "$TestDrive\zipsrc\trial.json" "{ ""error"": ""$secret"" }"
        Compress-Archive "$TestDrive\zipsrc\*" "$home_\out\shard.zip"
        $env:WINAPP_BENCH_SECRET = $secret
        try { $r = Invoke-Script 'export-trial.ps1' @('-Out', (Join-Path $TestDrive 'export'), '-BenchHome', $home_) } finally { $env:WINAPP_BENCH_SECRET = $null }
        $r.Exit | Should -Be 0
        $out = Join-Path $TestDrive 'export'
        Get-Content "$out\runs\r\attempts\row-1-1\runner.log" -Raw | Should -Match '<redacted>'
        Get-Content "$out\runs\r\attempts\row-1-1\runner.log" -Raw | Should -Not -Match ([regex]::Escape($secret))
        Test-Path "$out\runs\r\attempts\row-1-1\dump.bin" | Should -BeFalse
        Test-Path "$out\runs\r\attempts\row-1-1\app\bin" | Should -BeFalse
        Expand-Archive "$out\shard.zip" "$TestDrive\check" -Force
        Get-Content "$TestDrive\check\trial.json" -Raw | Should -Not -Match ([regex]::Escape($secret))
    }

    It 'cleans zips inside the run folder and the base64 form of the token' {
        $home_ = Join-Path $TestDrive 'bench2'; $secret = 'github_pat_TEST' + ([guid]::NewGuid().ToString('n'))
        $b64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($secret))
        New-Item -ItemType Directory -Force "$home_\runs\r", "$TestDrive\inner" | Out-Null
        Set-Content "$home_\runs\r\auth.log" "Authorization: Basic $b64"
        Set-Content "$TestDrive\inner\env.txt" "COPILOT_GITHUB_TOKEN=$secret"
        Compress-Archive "$TestDrive\inner\*" "$home_\runs\r\agent-made.zip"
        $env:WINAPP_BENCH_SECRET = $secret
        try { $r = Invoke-Script 'export-trial.ps1' @('-Out', (Join-Path $TestDrive 'export2'), '-BenchHome', $home_) } finally { $env:WINAPP_BENCH_SECRET = $null }
        $r.Exit | Should -Be 0
        Get-Content "$TestDrive\export2\runs\r\auth.log" -Raw | Should -Not -Match ([regex]::Escape($b64))
        Expand-Archive "$TestDrive\export2\runs\r\agent-made.zip" "$TestDrive\check2" -Force
        Get-Content "$TestDrive\check2\env.txt" -Raw | Should -Not -Match ([regex]::Escape($secret))
    }

    It 'leaves nothing to upload when it fails' {
        $home_ = Join-Path $TestDrive 'bench3'; New-Item -ItemType Directory -Force "$home_\runs\r" | Out-Null
        $secret = 'github_pat_TEST' + ([guid]::NewGuid().ToString('n'))
        Set-Content "$home_\runs\r\runner.log" "token $secret"
        # Named like a zip but isn't one, so the export fails partway through.
        Set-Content "$home_\runs\r\broken.zip" 'not a zip'
        $env:WINAPP_BENCH_SECRET = $secret
        try { $r = Invoke-Script 'export-trial.ps1' @('-Out', (Join-Path $TestDrive 'export3'), '-BenchHome', $home_) } finally { $env:WINAPP_BENCH_SECRET = $null }
        $r.Exit | Should -Not -Be 0
        Test-Path (Join-Path $TestDrive 'export3') | Should -BeFalse
    }

    It 'deletes an app package that holds the token from the shard zip' {
        $home_ = Join-Path $TestDrive 'bench4'; $secret = 'github_pat_TEST' + ([guid]::NewGuid().ToString('n'))
        New-Item -ItemType Directory -Force "$home_\out", "$TestDrive\pkg4", "$TestDrive\shard4" | Out-Null
        Set-Content "$TestDrive\pkg4\appsettings.json" "{ ""token"": ""$secret"" }"
        Compress-Archive "$TestDrive\pkg4\*" "$TestDrive\shard4\App.zip"; Move-Item "$TestDrive\shard4\App.zip" "$TestDrive\shard4\App.msix"
        Set-Content "$TestDrive\shard4\trial.json" '{}'
        Compress-Archive "$TestDrive\shard4\*" "$home_\out\shard.zip"
        $env:WINAPP_BENCH_SECRET = $secret
        try { $r = Invoke-Script 'export-trial.ps1' @('-Out', (Join-Path $TestDrive 'export4'), '-BenchHome', $home_) } finally { $env:WINAPP_BENCH_SECRET = $null }
        $r.Exit | Should -Be 0
        Expand-Archive "$TestDrive\export4\shard.zip" "$TestDrive\check4" -Force
        Test-Path "$TestDrive\check4\App.msix" | Should -BeFalse
        Test-Path "$TestDrive\check4\trial.json" | Should -BeTrue
    }
}

Describe 'export-trial.ps1 -Check' {
    BeforeAll {
        $script:secret = 'github_pat_TEST' + ([guid]::NewGuid().ToString('n'))
        function New-Bundle([string]$Name, [string]$Content) {
            # in\App.msixbundle holds App.msix, which holds $Content: two packages deep, as a bundled installer is.
            $b = Join-Path $TestDrive $Name; $src = Join-Path $TestDrive "$Name-src"
            New-Item -ItemType Directory -Force "$b\in", "$src\msix", "$src\bundle" | Out-Null
            Set-Content "$src\msix\config.json" $Content
            Compress-Archive "$src\msix\*" "$src\bundle\App.zip"; Move-Item "$src\bundle\App.zip" "$src\bundle\App.msix"
            Compress-Archive "$src\bundle\*" "$src\b.zip"; Move-Item "$src\b.zip" "$b\in\App.msixbundle"
            Set-Content "$b\probe.json" '{}'
            return $b
        }
    }

    It 'fails, changing nothing, when the token is inside a package in the bundle' {
        $b = New-Bundle 'leaky' "{ ""t"": ""$secret"" }"
        $before = (Get-FileHash "$b\in\App.msixbundle").Hash
        $env:WINAPP_BENCH_SECRET = $secret
        try { $r = Invoke-Script 'export-trial.ps1' @('-Check', $b) } finally { $env:WINAPP_BENCH_SECRET = $null }
        $r.Exit | Should -Not -Be 0
        $r.Text | Should -Match 'The token is in 1 file\(s\)'
        $r.Text | Should -Match 'App\.msixbundle'
        (Get-FileHash "$b\in\App.msixbundle").Hash | Should -Be $before
    }

    It 'passes a bundle without the token, and a dry run that has no token' {
        $b = New-Bundle 'clean' '{ "t": "nothing here" }'
        $env:WINAPP_BENCH_SECRET = $secret
        try { $r = Invoke-Script 'export-trial.ps1' @('-Check', $b) } finally { $env:WINAPP_BENCH_SECRET = $null }
        $r.Exit | Should -Be 0
        $r = Invoke-Script 'export-trial.ps1' @('-Check', (New-Bundle 'dry' "{ ""t"": ""$secret"" }"))
        $r.Exit | Should -Be 0
        $r.Text | Should -Match 'nothing to check'
    }
}

Describe 'prepare-runner.ps1' {
    It 'stops before installing anything when the runner image differs from the run''s' {
        $saved = @{}; foreach ($n in 'GITHUB_ACTIONS', 'ImageOS', 'ImageVersion', 'GITHUB_OUTPUT') { $saved[$n] = [Environment]::GetEnvironmentVariable($n) }
        try {
            $env:GITHUB_ACTIONS = 'true'; $env:ImageOS = 'win25-vs2026'; $env:ImageVersion = '20261206.400.1'; $env:GITHUB_OUTPUT = $null
            $r = Invoke-Script 'prepare-runner.ps1' @('-ExpectedImageVersion', '20261129.326.1', '-StateDir', (Join-Path $TestDrive 'state'))
        } finally { foreach ($n in $saved.Keys) { [Environment]::SetEnvironmentVariable($n, $saved[$n]) } }
        $r.Exit | Should -Not -Be 0
        $r.Text | Should -Match 'never mixes runner images'
        Test-Path (Join-Path $TestDrive 'state') | Should -BeFalse
    }

    It 'lets a release job on a newer image run only with the run''s Windows build and Visual Studio' {
        $saved = @{}; foreach ($n in 'GITHUB_ACTIONS', 'ImageOS', 'ImageVersion', 'GITHUB_OUTPUT') { $saved[$n] = [Environment]::GetEnvironmentVariable($n) }
        try {
            $env:GITHUB_ACTIONS = 'true'; $env:ImageOS = 'win25-vs2026'; $env:ImageVersion = '20261207.335.1'; $env:GITHUB_OUTPUT = Join-Path $TestDrive 'record.txt'
            $rec = Invoke-Script 'prepare-runner.ps1' @('-RecordOnly', '-StateDir', (Join-Path $TestDrive 'state2'))
            $toolchain = ((Get-Content $env:GITHUB_OUTPUT | Where-Object { $_ -like 'toolchain=*' }) -replace '^toolchain=', '')
            $env:GITHUB_OUTPUT = $null
            $r = Invoke-Script 'prepare-runner.ps1' @('-ExpectedToolchain', 'Windows 26100.1, Visual Studio 18.0.0', '-StateDir', (Join-Path $TestDrive 'state2'))
        } finally { foreach ($n in $saved.Keys) { [Environment]::SetEnvironmentVariable($n, $saved[$n]) } }
        $rec.Exit | Should -Be 0 -Because $rec.Text
        $toolchain | Should -Match '^Windows \d+\.\d+, Visual Studio '
        $r.Exit | Should -Not -Be 0
        $r.Text | Should -Match 'never mixes Windows builds or Visual Studio versions'
        Test-Path (Join-Path $TestDrive 'state2') | Should -BeFalse
    }
}

Describe 'tasks\run.ps1 -Isolation Runner' {
    BeforeAll {
        $script:tasksRun = Join-Path $PSScriptRoot '..\..\tasks\run.ps1'
        function Invoke-Tasks([hashtable]$Env, [string[]]$Arguments) {
            $saved = @{}; foreach ($k in 'GITHUB_ACTIONS', 'ImageOS', 'RUNNER_ENVIRONMENT') { $saved[$k] = [Environment]::GetEnvironmentVariable($k); [Environment]::SetEnvironmentVariable($k, $Env[$k]) }
            try { & $script:pwsh -NoProfile -File $script:tasksRun @Arguments 2>&1 | Out-String }
            finally { foreach ($k in $saved.Keys) { [Environment]::SetEnvironmentVariable($k, $saved[$k]) } }
        }
    }

    It 'refuses to run directly on a machine that is not a hosted runner' {
        Invoke-Tasks @{} @('-Validate', '-Isolation', 'Runner', '-Task', 'winui-toolbar-names', '-ValidateMode', 'noop', '-OutDir', (Join-Path $TestDrive 'a')) |
            Should -Match 'throwaway GitHub-hosted'
    }

    It 'refuses -ValidateMode without -Validate, which would start agent runs' {
        Invoke-Tasks @{ ImageOS = 'win25' } @('-Task', 'winui-toolbar-names', '-ValidateMode', 'noop', '-OutDir', (Join-Path $TestDrive 'c')) |
            Should -Match 'only for checker validation'
    }
    It 'refuses more than one run on one runner' {
        Invoke-Tasks @{ ImageOS = 'win25' } @('-Validate', '-Isolation', 'Runner', '-Task', 'winui-toolbar-names', '-ValidateMode', 'solve,noop', '-OutDir', (Join-Path $TestDrive 'b')) |
            Should -Match 'exactly one run per runner'
    }
}

Describe 'installer-handover.ps1' {
    BeforeAll {
        $script:fakeTrial = Join-Path $PSScriptRoot 'fake-handover-trial.ps1'
        function Invoke-Courier([string]$Handover, [string]$Arguments) {
            $outputs = Join-Path $TestDrive "outputs-$([guid]::NewGuid().ToString('n')).txt"
            $env:WINAPP_BENCH_INSTALLER_HANDOVER = $Handover; $env:GITHUB_OUTPUT = $outputs
            try { $text = & $script:pwsh -NoProfile -Command "& '$(Join-Path $script:dir 'installer-handover.ps1')' $Arguments; exit `$LASTEXITCODE" 2>&1 | Out-String; $code = $LASTEXITCODE }
            finally { $env:WINAPP_BENCH_INSTALLER_HANDOVER = $null; $env:GITHUB_OUTPUT = $null }
            [pscustomobject]@{ Exit = $code; Text = $text; Outputs = (Test-Path $outputs) ? (Get-Content -Raw $outputs) : '' }
        }
    }

    It 'returns at the handover, then gives the harness an error when the upload failed and exits with the trial''s code' {
        $h = Join-Path $TestDrive 'h1'; $seen = Join-Path $TestDrive 'seen.json'
        $start = Invoke-Courier $h "-Start -Script '$script:fakeTrial' -Arguments @{ Seen = '$seen' }"
        $start.Exit | Should -Be 0 -Because $start.Text
        $start.Outputs | Should -Match 'started=true'
        $start.Outputs | Should -Match 'handover=true'
        $deliver = Invoke-Courier $h '-Deliver -UploadOutcome failure -ResultArtifact clean-pc-result-x'
        $deliver.Exit | Should -Be 3
        $deliver.Text | Should -Match 'trial finished'
        (Get-Content -Raw $seen | ConvertFrom-Json).harnessError | Should -Match 'uploading the installer for the clean-PC check failed \(failure\)'
    }

    It 'runs a trial that never hands over to the end and exits with its code' {
        $r = Invoke-Courier (Join-Path $TestDrive 'h2') "-Start -Script '$script:fakeTrial' -Arguments @{ NoHandover = `$true }"
        $r.Exit | Should -Be 4
        $r.Text | Should -Match 'trial started'
        $r.Outputs | Should -Not -Match 'handover=true'
    }

    It 'refuses a clean-PC wait for a key that could change the artifact names it reads' {
        $env:GH_TOKEN = 'x'; $env:GITHUB_REPOSITORY = 'o/r'; $env:GITHUB_RUN_ID = '1'; $env:GITHUB_RUN_ATTEMPT = '1'
        try { $r = Invoke-Courier (Join-Path $TestDrive 'h3') '-Await -Key ''a&b=c'' -PollSeconds 1' }
        finally { 'GH_TOKEN', 'GITHUB_REPOSITORY', 'GITHUB_RUN_ID', 'GITHUB_RUN_ATTEMPT' | ForEach-Object { Remove-Item "env:$_" -ErrorAction SilentlyContinue } }
        $r.Exit | Should -Not -Be 0
        $r.Text | Should -Match "unexpected key 'a&b=c'"
    }
}

Describe 'clean-pc-check.ps1' {
    It 'refuses to change a machine that is not a throwaway GitHub-hosted runner' {
        $saved = $env:GITHUB_ACTIONS
        try {
            $env:GITHUB_ACTIONS = $null
            $r = Invoke-Script 'clean-pc-check.ps1' @('-Bundle', (Join-Path $TestDrive 'none'), '-Out', (Join-Path $TestDrive 'out'))
        } finally { $env:GITHUB_ACTIONS = $saved }
        $r.Exit | Should -Not -Be 0
        ($r.Text -replace '\s*\|?\s*\r?\n\s*\|?\s*', ' ') | Should -Match 'only on a throwaway\s+GitHub-hosted runner'
        Join-Path $TestDrive 'out' | Should -Not -Exist
    }
}
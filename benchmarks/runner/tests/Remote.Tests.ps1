#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0' }
# remote.ps1 (your machine) and control-poll.ps1 (each box) talk only through the shared control folder. These tests
# use a temporary control folder and a stub run.ps1, so nothing real starts.

BeforeAll {
    $script:Bench = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
    $script:Pwsh = (Get-Process -Id $PID).Path
    # Spaces in the path, like the real work OneDrive folder ("OneDrive - Microsoft").
    $script:Control = Join-Path $TestDrive 'OneDrive - Contoso\control'
    $script:BoxHome = Join-Path $TestDrive 'box-home'
    $script:FakeRepo = Join-Path $TestDrive 'repo'
    New-Item -ItemType Directory -Force $Control, $BoxHome, (Join-Path $FakeRepo 'benchmarks') | Out-Null
    # Stub run.ps1: records the arguments it was started with.
    Set-Content (Join-Path $FakeRepo 'benchmarks\run.ps1') "Set-Content '$((Join-Path $TestDrive 'started.txt'))' (`$args -join ' ')"
    & git -C $FakeRepo init -q; & git -C $FakeRepo -c user.email=t@t -c user.name=t commit -q --allow-empty -m stub
    $script:FakeHead = (& git -C $FakeRepo rev-parse HEAD).Trim()
    [ordered]@{ box = 'box-1'; controlDir = $Control; repo = $FakeRepo } | ConvertTo-Json | Set-Content (Join-Path $BoxHome 'box.json')
    function Invoke-Remote([string[]]$A) { & $Pwsh -NoProfile -File (Join-Path $Bench 'remote.ps1') @A -ControlDir $Control -WaitSeconds 0 2>&1 | Out-String }
    # Never count or stop the real machine's benchmark processes: another session may be running them.
    $env:WINAPP_BENCH_TEST_ISOLATED = '1'
    function Invoke-Poll { & $Pwsh -NoProfile -File (Join-Path $Bench 'runner\control-poll.ps1') -BenchHome $BoxHome 2>&1 | Out-String }
}

# git writes its object files read-only, and Pester can't delete TestDrive with them in it.
AfterAll { Remove-Item Env:WINAPP_BENCH_TEST_ISOLATED -ErrorAction SilentlyContinue; Get-ChildItem $TestDrive -Recurse -File -Force -ErrorAction SilentlyContinue | ForEach-Object { $_.IsReadOnly = $false } }

Describe 'Remote control through the shared folder' {
    It 'writes a heartbeat the remote status can read' {
        Invoke-Poll | Out-Null
        Join-Path $Control 'boxes\box-1\heartbeat.json' | Should -Exist
        Invoke-Remote @('status') | Should -Match 'box-1\s+idle \(heartbeat 0 min ago'
        # A heartbeat 30 minutes old is reported as missing, whatever this PC's UTC offset is.
        $hbPath = Join-Path $Control 'boxes\box-1\heartbeat.json'
        $hb = Get-Content -Raw $hbPath | ConvertFrom-Json; $hb.at = (Get-Date).ToUniversalTime().AddMinutes(-30).ToString('o'); $hb | ConvertTo-Json -Depth 5 | Set-Content $hbPath
        Invoke-Remote @('status') | Should -Match 'box-1\s+no heartbeat for 30 min'
        Invoke-Poll | Out-Null
    }

    It 'refuses a commit origin doesn''t have, instead of running the last one fetched' {
        Invoke-Remote @('start', '-Dev', '-Label', 'nofetch', '-Ref', ('f' * 40)) | Out-Null
        Invoke-Poll | Out-Null
        $ack = Get-Content -Raw (Join-Path $Control 'boxes\box-1\ack.json') | ConvertFrom-Json
        $ack.ok | Should -BeFalse
        $ack.message | Should -Match "Couldn't fetch f{40} from origin"
        (& git -C $FakeRepo rev-parse HEAD).Trim() | Should -Be $FakeHead
    }

    It 'says in the heartbeat whether a Copilot sign-in is usable, never the token' {
        $hb = Join-Path $Control 'boxes\box-1\heartbeat.json'
        (Get-Content -Raw $hb | ConvertFrom-Json).copilotSignIn | Should -BeFalse
        # A stand-in for the harness module that finds a sign-in.
        $lib = Join-Path $FakeRepo 'benchmarks\tasks\lib'; New-Item -ItemType Directory -Force $lib | Out-Null
        Set-Content (Join-Path $lib 'TaskBench.psm1') "function Get-CopilotSignIn { [pscustomobject]@{ Token = 'gho_stand_in_secret'; Source = 'gh-cli' } }
function Read-GenericCredential { }"
        Invoke-Poll | Out-Null
        (Get-Content -Raw $hb | ConvertFrom-Json).copilotSignIn | Should -BeTrue
        (Get-Content -Raw $hb | ConvertFrom-Json).copilotSignInSource | Should -Be 'gh-cli'
        Get-Content -Raw $hb | Should -Not -Match 'gho_stand_in_secret'
        Remove-Item (Join-Path $lib 'TaskBench.psm1')
    }

    It 'reports why the Azure CLI sign-in fails, with the error code and the keeper''s log, never a token' {
        $bin = Join-Path $TestDrive 'fake-az'; New-Item -ItemType Directory -Force $bin | Out-Null
        Set-Content (Join-Path $bin 'az.cmd') "@echo ERROR: AADSTS70043: The refresh token has expired due to sign-in frequency checks by conditional access. eyJhbGciOi.eyJzdWIiOi.c2lnbmF0dXJl 1>&2`r`n@exit /b 1"
        New-Item -ItemType Directory -Force (Join-Path $BoxHome 'logs') | Out-Null
        Set-Content (Join-Path $BoxHome 'logs\keeper.log') '2026-12-08T01:00:00Z schedule-default at 2026-12-09T00:00:00Z: skipped via az skip-action'
        Invoke-Poll | Out-Null
        Invoke-Remote @('signin', '-Box', 'box-1') | Out-Null
        $oldPath = $env:PATH; $env:PATH = "$bin;$env:PATH"
        try { Invoke-Poll | Out-Null } finally { $env:PATH = $oldPath }
        $ack = Get-Content -Raw (Join-Path $Control 'boxes\box-1\ack.json') | ConvertFrom-Json
        $ack.message | Should -Match 'AADSTS70043'
        $report = Get-Content -Raw (Join-Path $Control 'boxes\box-1\signin.json')
        ($report | ConvertFrom-Json).keeperLog | Should -Match 'schedule-default at 2026-12-09'
        $report | Should -Not -Match 'eyJhbGciOi'
    }

    It 'reports read-only diagnostics for a quiet box: boot time, Remote Desktop state and session' {
        Invoke-Remote @('diag', '-Box', 'box-1') | Out-Null
        Invoke-Poll | Out-Null
        (Get-Content -Raw (Join-Path $Control 'boxes\box-1\ack.json') | ConvertFrom-Json).ok | Should -BeTrue
        $d = Get-Content -Raw (Join-Path $Control 'boxes\box-1\diag.json') | ConvertFrom-Json
        $d.lastBoot | Should -BeOfType [datetime]
        $d.session.thisSessionId | Should -Not -BeNullOrEmpty
        $d.PSObject.Properties.Name | Should -Contain 'remoteDesktop'
        # This box home has no benchmark .NET, so the entry names its folder and lists nothing.
        $d.benchDotnet.root | Should -Be (Join-Path $BoxHome 'dotnet')
        @($d.benchDotnet.runtimes).Count | Should -Be 0
    }
    It 'starts a dev run on the box, in its own desktop session, with the box''s shard' {
        Invoke-Remote @('start', '-Dev', '-Label', 'smoke', '-Scenario', 'calc', '-Trials', '1', '-Ref', $FakeHead) | Out-Null
        Join-Path $Control 'boxes\box-1\command.json' | Should -Exist
        Invoke-Poll | Out-Null
        $ack = Get-Content -Raw (Join-Path $Control 'boxes\box-1\ack.json') | ConvertFrom-Json
        $ack.ok | Should -BeTrue -Because $ack.message
        $deadline = (Get-Date).AddSeconds(20)
        while (-not (Test-Path (Join-Path $TestDrive 'started.txt')) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
        $started = Get-Content -Raw (Join-Path $TestDrive 'started.txt')
        $started | Should -Match '-Dev -Label smoke -Shard 1/1 -Scenario calc -Trials 1'
    }

    It 'passes a pinned product tag and -NoNoise to a dev run, and refuses a tag that is not vX.Y.Z' {
        Invoke-Remote @('start', '-Dev', '-Label', 'pilot', '-Product', 'v0.8', '-Ref', $FakeHead) | Should -Match "isn't a release tag"
        Remove-Item (Join-Path $TestDrive 'started.txt') -ErrorAction SilentlyContinue
        & git -C $FakeRepo tag v0.8.0 $FakeHead
        Invoke-Remote @('start', '-Dev', '-Label', 'pilot', '-Scenario', 'calc', '-Product', 'v0.8.0', '-NoNoise', '-Ref', $FakeHead) | Out-Null
        Invoke-Poll | Out-Null
        $ack = Get-Content -Raw (Join-Path $Control 'boxes\box-1\ack.json') | ConvertFrom-Json
        $ack.ok | Should -BeTrue -Because $ack.message
        $deadline = (Get-Date).AddSeconds(20)
        while (-not (Test-Path (Join-Path $TestDrive 'started.txt')) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
        $started = Get-Content -Raw (Join-Path $TestDrive 'started.txt')
        $started | Should -Match '-Product v0\.8\.0'
        $started | Should -Match '-NoNoise'
    }

    It 'refuses -Product on a box whose control code predates it' {
        $hbPath = Join-Path $Control 'boxes\box-1\heartbeat.json'
        $old = Get-Content -Raw $hbPath | ConvertFrom-Json; $old.features = @($old.features | Where-Object { $_ -ne 'product-pin' }); $old | ConvertTo-Json | Set-Content $hbPath
        Invoke-Remote @('start', '-Dev', '-Label', 'pilot', '-Product', 'v0.8.0', '-Ref', $FakeHead) | Should -Match 'too old for product-pin'
        Invoke-Poll | Out-Null
    }

    It 'answers each command once' {
        $before = (Get-Item (Join-Path $Control 'boxes\box-1\ack.json')).LastWriteTimeUtc
        Start-Sleep -Milliseconds 50
        Invoke-Poll | Out-Null
        (Get-Item (Join-Path $Control 'boxes\box-1\ack.json')).LastWriteTimeUtc | Should -Be $before
    }

    It 'refuses a release start unless every box has checked in' {
        $out = Invoke-Remote @('start', '-Release', 'v0.8.0', '-Ref', $FakeHead)
        $out | Should -Match 'needs all 4 boxes'
    }

    It 'stops nothing when no run is going, and says so' {
        Invoke-Remote @('stop') | Out-Null
        Invoke-Poll | Out-Null
        (Get-Content -Raw (Join-Path $Control 'boxes\box-1\ack.json') | ConvertFrom-Json).message | Should -Match 'No run is going'
    }

    It 'asks a running shard to stop after its current trial' {
        $runDir = Join-Path $BoxHome 'runs\dev-x\shard-1'; New-Item -ItemType Directory -Force $runDir | Out-Null
        [ordered]@{ runId = 'dev-x'; shard = 1; runDir = $runDir; pid = $PID } | ConvertTo-Json | Set-Content (Join-Path $BoxHome 'active-run.json')
        Invoke-Remote @('stop') | Out-Null
        Invoke-Poll | Out-Null
        Join-Path $runDir 'stop-request.json' | Should -Exist
        Remove-Item (Join-Path $BoxHome 'active-run.json')
    }
}

Describe 'Checker validation started remotely' {
    BeforeAll {
        # Pester empties TestDrive between Describe blocks, so the box checks in again, as a real box does every minute.
        Invoke-Poll | Out-Null
        # The real job script, and a stub tasks run.ps1 that records its arguments and ends the way the real one does.
        New-Item -ItemType Directory -Force (Join-Path $FakeRepo 'benchmarks\runner'), (Join-Path $FakeRepo 'benchmarks\tasks') | Out-Null
        Copy-Item (Join-Path $Bench 'runner\validate-job.ps1') (Join-Path $FakeRepo 'benchmarks\runner\validate-job.ps1')
        Copy-Item (Join-Path $Bench 'runner\lib') (Join-Path $FakeRepo 'benchmarks\runner\lib') -Recurse -Force
        $script:ExitFile = Join-Path $TestDrive 'stub-exit.txt'
        Set-Content (Join-Path $FakeRepo 'benchmarks\tasks\run.ps1') @"
Set-Content '$((Join-Path $TestDrive 'validate-args.txt'))' (`$args -join ' ')
`$out = `$args[[array]::IndexOf(`$args, '-OutDir') + 1]; New-Item -ItemType Directory -Force `$out | Out-Null
Set-Content (Join-Path `$out 'runs.jsonl') '{"status":"pass"}'
New-Item -ItemType Directory -Force (Join-Path `$out 'runs\001-a') | Out-Null
Set-Content (Join-Path `$out 'runs\001-a\events.jsonl') '{"type":"tool.execution_complete","data":{"result":"gho_0123456789abcdefghijABCDEFGHIJ left over"}}'
foreach (`$f in 'run-x\calc\results.json', 'run-x\calc\validation-run.log', 'run-x\calc\launch-output.txt', 'run-x\calc\.attempts\results.json', 'run-x\calc\app\results.json', 'run-x\calc\bin\Debug\validation-run.log', 'run-x\calc\obj\launch-output.txt', 'run-x\calc\node_modules\p\results.json') {
    New-Item -ItemType Directory -Force (Split-Path (Join-Path `$out `$f)) | Out-Null; Set-Content (Join-Path `$out `$f) 'x' }
# A checker's screenshot next to its check.json comes back; a PNG over 2 MB or in build output doesn't.
foreach (`$f in 'run-x\shot\check.json', 'run-x\shot\contrast-shot.png', 'run-x\shot\bin\icon.png', 'run-x\shot\bin\check.json', 'run-x\big\check.json') { New-Item -ItemType Directory -Force (Split-Path (Join-Path `$out `$f)) | Out-Null; Set-Content (Join-Path `$out `$f) 'x' }
[IO.File]::WriteAllBytes((Join-Path `$out 'run-x\big\huge.png'), [byte[]]::new(2MB + 1))
'[1/2] 001-a'
# With lock.txt present, hold status.json locked, the way the control task's copy can, while a trial finishes.
`$lock = if (Test-Path '$((Join-Path $TestDrive 'lock.txt'))') { [IO.File]::Open((Join-Path (Split-Path `$out) 'status.json'), 'OpenOrCreate', 'ReadWrite', 'None') }
'  -> pass in 1.0 min, 2.5 credits'; Start-Sleep -Seconds 2
if (`$lock) { `$lock.Dispose() }
Copy-Item (Join-Path (Split-Path `$out) 'status.json') '$((Join-Path $TestDrive 'mid-status.json'))' -ErrorAction SilentlyContinue
`$code = [int](Get-Content '$ExitFile')
if (`$code) { 'Checker validation failed:' } else { 'Checker validation passed: every run matched what it should do (3 runs).' }
exit `$code
"@
        function Wait-Finished([string]$Label) {
            $deadline = (Get-Date).AddSeconds(60)
            $report = Join-Path $Control "reports\box-1-validate-$Label.md"
            while (-not (Test-Path $report) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
            $active = Get-Content -Raw (Join-Path $BoxHome 'active-run.json') | ConvertFrom-Json
            while (-not (Test-Path (Join-Path $active.runDir 'finished.json')) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
            return $report
        }
    }

    It 'runs the named task validation on the box and puts a report in the control folder' {
        Set-Content $ExitFile 0
        Invoke-Remote @('validate', '-Box', 'box-1', '-Suite', 'tasks', '-Label', 'hidden', '-Task', 'winui-hidden-button', '-Variant', 'overlay', '-Repeat', '2', '-Ref', $FakeHead) | Out-Null
        Invoke-Poll | Out-Null
        $ack = Get-Content -Raw (Join-Path $Control 'boxes\box-1\ack.json') | ConvertFrom-Json
        $ack.ok | Should -BeTrue -Because $ack.message
        $report = Wait-Finished 'hidden'
        Get-Content -Raw $report | Should -Match 'Validation hidden on box-1: PASSED'
        Get-Content -Raw $report | Should -Match 'Run 2: exit 0'
        Get-Content -Raw (Join-Path $TestDrive 'validate-args.txt') | Should -Match '-Validate -OutDir .+run-2 -Task winui-hidden-button -Variant overlay'
        Join-Path $Control 'reports\box-1-validate-hidden-run1.zip' | Should -Exist
        # Each app fixture's results and log come back; build output and packages stay on the box.
        $zip = [IO.Compression.ZipFile]::OpenRead((Join-Path $Control 'reports\box-1-validate-hidden-run1.zip'))
        try { $names = @($zip.Entries | ForEach-Object { $_.FullName -replace '\\', '/' } | Where-Object { $_ -like 'run-x/*' } | Sort-Object) } finally { $zip.Dispose() }
        $names | Should -Be @('run-x/big/check.json', 'run-x/calc/.attempts/results.json', 'run-x/calc/launch-output.txt', 'run-x/calc/results.json', 'run-x/calc/validation-run.log', 'run-x/shot/check.json', 'run-x/shot/contrast-shot.png')
    }

    It 'reports a failed validation as FAILED' {
        Set-Content $ExitFile 1
        Invoke-Remote @('validate', '-Box', 'box-1', '-Suite', 'tasks', '-Label', 'broken', '-Ref', $FakeHead) | Out-Null
        Invoke-Poll | Out-Null
        Get-Content -Raw (Wait-Finished 'broken') | Should -Match 'FAILED[\s\S]+Checker validation failed'
    }

    It 'refuses to start a validation while another job is running' {
        $runDir = Join-Path $BoxHome 'runs\busy'; New-Item -ItemType Directory -Force $runDir | Out-Null
        [ordered]@{ runId = 'dev-x'; shard = 1; runDir = $runDir; pid = $PID } | ConvertTo-Json | Set-Content (Join-Path $BoxHome 'active-run.json')
        Invoke-Remote @('validate', '-Box', 'box-1', '-Suite', 'apps', '-Label', 'g5', '-Ref', $FakeHead) | Out-Null
        Invoke-Poll | Out-Null
        $ack = Get-Content -Raw (Join-Path $Control 'boxes\box-1\ack.json') | ConvertFrom-Json
        $ack.ok | Should -BeFalse
        $ack.message | Should -Match 'Busy'
        Remove-Item (Join-Path $BoxHome 'active-run.json')
    }

    It 'needs a suite, a label and the boxes to run on' {
        Invoke-Remote @('validate', '-Suite', 'tasks', '-Label', 'x', '-Ref', $FakeHead) | Should -Match 'Pass -Box'
        Invoke-Remote @('validate', '-Box', 'box-1', '-Label', 'x', '-Ref', $FakeHead) | Should -Match 'Pass -Suite'
    }

    It 'starts calibration agent runs with every setting it was given, and reports the runs' {
        Set-Content $ExitFile 0
        Invoke-Remote @('tasks', '-Box', 'box-1', '-Label', 'w1', '-Task', 'find-api-secret-store,find-ui-title-bar', '-Setup', 'barebones,cli-only', '-Model', 'claude-sonnet-5.5', '-Trials', '3', '-MaxCredits', '200', '-Ref', $FakeHead) | Out-Null
        Invoke-Poll | Out-Null
        $ack = Get-Content -Raw (Join-Path $Control 'boxes\box-1\ack.json') | ConvertFrom-Json
        $ack.ok | Should -BeTrue -Because $ack.message
        $report = Get-Content -Raw (Wait-Finished 'w1')
        $report | Should -Match 'Runs recorded: 1'
        # The agent's events travel in the private report zip, with anything shaped like a GitHub token redacted.
        $zip = [IO.Compression.ZipFile]::OpenRead((Join-Path $Control 'reports\box-1-validate-w1-run1.zip'))
        try { $e = $zip.Entries | Where-Object Name -eq 'events.jsonl'; $e | Should -Not -BeNullOrEmpty; $sr = [IO.StreamReader]::new($e.Open()); $body = $sr.ReadToEnd(); $sr.Dispose() } finally { $zip.Dispose() }
        $body | Should -Match '\*\*\* left over'
        $body | Should -Not -Match 'gho_'
        $started = Get-Content -Raw (Join-Path $TestDrive 'validate-args.txt')
        $started | Should -Not -Match '-Validate'
        $started | Should -Match '-Task find-api-secret-store,find-ui-title-bar -Configuration barebones,cli-only -Model claude-sonnet-5.5 -Iterations 3 -MaxCredits 200'
        # While the runs go, status.json says how many trials are done and the credits so far.
        (Get-Content -Raw (Join-Path $TestDrive 'mid-status.json') | ConvertFrom-Json).message | Should -Match '^agent runs: 2 tasks x barebones\+cli-only .+1 of 2 trials done, 2.5 credits, last: pass'
    }

    It 'keeps going when status.json is locked, and -Resume continues the same job' {
        Set-Content $ExitFile 0
        $first = (Get-Content -Raw (Join-Path $BoxHome 'active-run.json') | ConvertFrom-Json).runDir
        Set-Content (Join-Path $TestDrive 'lock.txt') 'x'
        try {
            Invoke-Remote @('tasks', '-Box', 'box-1', '-Label', 'w1', '-Task', 'a', '-Setup', 'barebones', '-Model', 'm', '-Trials', '1', '-MaxCredits', '5', '-Resume', '-Ref', $FakeHead) | Out-Null
            Invoke-Poll | Out-Null
            Get-Content -Raw (Wait-Finished 'w1') | Should -Match 'Validation w1 on box-1: PASSED'
        } finally { Remove-Item (Join-Path $TestDrive 'lock.txt') }
        (Get-Content -Raw (Join-Path $BoxHome 'active-run.json') | ConvertFrom-Json).runDir | Should -Be $first
        Get-Content -Raw (Join-Path $TestDrive 'validate-args.txt') | Should -Match ([regex]::Escape((Join-Path $first 'runs')))
    }

    It 'refuses new work while a leftover run.ps1 or Sandbox from an earlier job is alive, and says so in the heartbeat' {
        $env:WINAPP_BENCH_FAKE_LEFTOVER = 'benchmarks\tasks\run.ps1 (pid 4242)'
        try {
            Invoke-Remote @('tasks', '-Box', 'box-1', '-Label', 'w9', '-Task', 'a', '-Setup', 'barebones', '-Model', 'm', '-Trials', '1', '-MaxCredits', '5', '-Resume', '-Ref', $FakeHead) | Out-Null
            Invoke-Poll | Out-Null
            $ack = Get-Content -Raw (Join-Path $Control 'boxes\box-1\ack.json') | ConvertFrom-Json
            $ack.ok | Should -BeFalse
            $ack.message | Should -Match 'still running from an earlier job: benchmarks\\tasks\\run\.ps1 \(pid 4242\)'
            $hb = Get-Content -Raw (Join-Path $Control 'boxes\box-1\heartbeat.json') | ConvertFrom-Json
            $hb.running | Should -BeTrue
            @($hb.busyWith) | Should -Contain 'benchmarks\tasks\run.ps1 (pid 4242)'
        } finally { Remove-Item Env:WINAPP_BENCH_FAKE_LEFTOVER }
    }

    It 'never overwrites the report of a different job with the same label' {
        Set-Content $ExitFile 0
        $before = Get-Content -Raw (Join-Path $Control 'reports\box-1-validate-w1.md')
        Invoke-Remote @('tasks', '-Box', 'box-1', '-Label', 'w1', '-Task', 'a', '-Setup', 'barebones', '-Model', 'm', '-Trials', '1', '-MaxCredits', '5', '-Ref', $FakeHead) | Out-Null
        Invoke-Poll | Out-Null
        $deadline = (Get-Date).AddSeconds(60); $second = Join-Path $Control 'reports\box-1-validate-w1-2.md'
        while (-not (Test-Path $second) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
        $second | Should -Exist
        Get-Content -Raw (Join-Path $Control 'reports\box-1-validate-w1.md') | Should -Be $before
        $active = Get-Content -Raw (Join-Path $BoxHome 'active-run.json') | ConvertFrom-Json
        while (-not (Test-Path (Join-Path $active.runDir 'finished.json')) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
    }

    It '-ResumeRun continues the named earlier job even when a newer one has the same label' {
        Set-Content $ExitFile 0
        $first = (Get-Content -Raw (Join-Path $BoxHome 'active-run.json') | ConvertFrom-Json).runDir
        $newer = Join-Path $BoxHome 'runs\validate-w1-29991231-000000\runs'; New-Item -ItemType Directory -Force $newer | Out-Null; Set-Content (Join-Path $newer 'runs.jsonl') '{}'
        Invoke-Remote @('tasks', '-Box', 'box-1', '-Label', 'w1', '-Task', 'a', '-Setup', 'barebones', '-Model', 'm', '-Trials', '1', '-MaxCredits', '5', '-Resume', '-ResumeRun', (Split-Path $first -Leaf), '-Ref', $FakeHead) | Out-Null
        Invoke-Poll | Out-Null
        Wait-Finished 'w1' | Out-Null
        (Get-Content -Raw (Join-Path $BoxHome 'active-run.json') | ConvertFrom-Json).runDir | Should -Be $first
        Remove-Item (Split-Path $newer) -Recurse -Force
    }

    It 'refuses -Resume on a box whose control code predates it, and stop ends a remote job instead of only asking' {
        $hbPath = Join-Path $Control 'boxes\box-1\heartbeat.json'
        @((Get-Content -Raw $hbPath | ConvertFrom-Json).features) | Should -Contain 'resume'
        $old = Get-Content -Raw $hbPath | ConvertFrom-Json; $old.PSObject.Properties.Remove('features'); $old | ConvertTo-Json | Set-Content $hbPath
        Invoke-Remote @('tasks', '-Box', 'box-1', '-Label', 'w1', '-Task', 'a', '-Setup', 'barebones', '-Model', 'm', '-Trials', '1', '-MaxCredits', '5', '-Resume', '-Ref', $FakeHead) | Should -Match 'too old for resume'
        Invoke-Poll | Out-Null
        $env:WINAPP_BENCH_FAKE_LEFTOVER = 'benchmarks\tasks\run.ps1 (pid 4343)'
        try {
            Invoke-Remote @('stop', '-Box', 'box-1') | Out-Null
            Invoke-Poll | Out-Null
            $ack = Get-Content -Raw (Join-Path $Control 'boxes\box-1\ack.json') | ConvertFrom-Json
            $ack.message | Should -Match 'Stopped: benchmarks\\tasks\\run\.ps1 \(pid 4343\)'
        } finally { Remove-Item Env:WINAPP_BENCH_FAKE_LEFTOVER -ErrorAction SilentlyContinue }
    }

    It 'refuses agent runs without a credit cap' {
        Invoke-Remote @('tasks', '-Box', 'box-1', '-Label', 'w1', '-Task', 'x', '-Setup', 'barebones', '-Model', 'm', '-Trials', '1', '-Ref', $FakeHead) | Should -Match 'MaxCredits'
    }

    It 'sends the full SHA for an abbreviated -Ref, because a box can''t fetch a short one' {
        $full = (& git -C $Bench rev-parse HEAD).Trim()
        Invoke-Remote @('validate', '-Box', 'box-1', '-Suite', 'tasks', '-Label', 'x', '-Ref', $full.Substring(0, 7)) | Out-Null
        (Get-Content -Raw (Join-Path $Control 'boxes\box-1\command.json') | ConvertFrom-Json).args.ref | Should -Be $full
        Invoke-Remote @('validate', '-Box', 'box-1', '-Suite', 'tasks', '-Label', 'x', '-Ref', 'no-such-ref') | Should -Match "isn't a commit"
    }

    It 'splits a comma list of boxes and refuses a box that never checked in' {
        Invoke-Remote @('validate', '-Box', 'box-1,box-9', '-Suite', 'tasks', '-Label', 'x', '-Ref', $FakeHead) | Should -Match 'No box named box-9'
        Join-Path $Control 'boxes\box-1,box-9' | Should -Not -Exist
    }
}

Describe 'Exporting a run shard remotely' {
    BeforeAll {
        Invoke-Poll | Out-Null
        Copy-Item (Join-Path $Bench 'export-results.ps1') (Join-Path $FakeRepo 'benchmarks\export-results.ps1') -Force
        Remove-Item (Join-Path $BoxHome 'active-run.json') -ErrorAction SilentlyContinue
        $shard = Join-Path $BoxHome 'runs\dev-pilot\shard-1'
        foreach ($f in 'attempts\row-1-1\results.json', 'attempts\row-1-1\events.jsonl', 'attempts\row-1-1\app\results.json', 'attempts\row-1-1\app\App.csproj', 'trials\x.json', 'shard-manifest.json', 'plan.json', 'interventions.log') {
            New-Item -ItemType Directory -Force (Split-Path (Join-Path $shard $f)) | Out-Null; Set-Content (Join-Path $shard $f) '{}' }
        function Send-Raw($CmdArgs) {
            [ordered]@{ id = [guid]::NewGuid().ToString('n'); action = 'export'; args = $CmdArgs; at = (Get-Date).ToUniversalTime().ToString('o') } | ConvertTo-Json | Set-Content (Join-Path $Control 'boxes\box-1\command.json')
            Invoke-Poll | Out-Null
            Get-Content -Raw (Join-Path $Control 'boxes\box-1\ack.json') | ConvertFrom-Json
        }
    }

    It 'zips the shard''s result files, attempts included, into reports, without app folders' {
        Invoke-Remote @('export', '-Box', 'box-1', '-Dev', '-Label', 'pilot') | Out-Null
        Invoke-Poll | Out-Null
        $ack = Get-Content -Raw (Join-Path $Control 'boxes\box-1\ack.json') | ConvertFrom-Json
        $ack.ok | Should -BeTrue -Because $ack.message
        $ack.message | Should -Match 'Exported 5 files to reports\\box-1-export-dev-pilot-shard-1\.zip \(.+ KB\)'
        $zip = [IO.Compression.ZipFile]::OpenRead((Join-Path $Control 'reports\box-1-export-dev-pilot-shard-1.zip'))
        try { $names = @($zip.Entries | ForEach-Object { $_.FullName -replace '\\', '/' } | Sort-Object) } finally { $zip.Dispose() }
        $names | Should -Be @('attempts/row-1-1/results.json', 'interventions.log', 'plan.json', 'shard-manifest.json', 'trials/x.json')
        Invoke-Remote @('export', '-Box', 'box-1', '-Dev', '-Label', 'pilot', '-IncludeLogs') | Out-Null
        Invoke-Poll | Out-Null
        $zip = [IO.Compression.ZipFile]::OpenRead((Join-Path $Control 'reports\box-1-export-dev-pilot-shard-1.zip'))
        try { $names = @($zip.Entries | ForEach-Object { $_.FullName -replace '\\', '/' }) } finally { $zip.Dispose() }
        $names | Should -Contain 'attempts/row-1-1/events.jsonl'
    }

    It 'refuses a shard that is not on the box' {
        (Send-Raw ([ordered]@{ runId = 'dev-pilot'; shard = 2 })).message | Should -Match 'No run folder runs\\dev-pilot\\shard-2'
    }

    It 'refuses a run id that leaves the runs folder' {
        $ack = Send-Raw ([ordered]@{ runId = '..\box-home'; shard = 1 })
        $ack.ok | Should -BeFalse
        $ack.message | Should -Match "isn't a run folder name"
    }
}
Describe 'UI-check replay started remotely' {
    BeforeAll {
        Invoke-Poll | Out-Null
        Remove-Item (Join-Path $BoxHome 'active-run.json') -ErrorAction SilentlyContinue
        New-Item -ItemType Directory -Force (Join-Path $FakeRepo 'benchmarks\runner') | Out-Null
        Copy-Item (Join-Path $Bench 'runner\replay-job.ps1') (Join-Path $FakeRepo 'benchmarks\runner\replay-job.ps1') -Force
        Copy-Item (Join-Path $Bench 'runner\lib') (Join-Path $FakeRepo 'benchmarks\runner') -Recurse -Force
        # A fake origin: one commit without the replay script, then one with a stub that writes the two result files.
        $script:Origin = Join-Path $TestDrive 'origin'
        New-Item -ItemType Directory -Force (Join-Path $Origin 'benchmarks\actions') | Out-Null
        & git -C $Origin init -q; & git -C $Origin config uploadpack.allowAnySHA1InWant true
        Set-Content (Join-Path $Origin 'README.md') 'origin'
        & git -C $Origin add -A; & git -C $Origin -c user.email=t@t -c user.name=t commit -q -m 'no replay script'
        $script:NoScript = (& git -C $Origin rev-parse HEAD).Trim()
        Set-Content (Join-Path $Origin 'benchmarks\actions\replay-ui-checks.ps1') @"
param([string]`$Out, [string]`$Label, [int[]]`$Cores, [int]`$Repeat, [string]`$DotnetDir, [string]`$WinappDir)
New-Item -ItemType Directory -Force `$Out | Out-Null
Set-Content (Join-Path `$Out 'replay.jsonl') ('{"label":"' + `$Label + '","cores":"' + (`$Cores -join ',') + '","repeat":' + `$Repeat + '}')
Set-Content (Join-Path `$Out 'replay.md') '# Replay'
"replayed `$Label cores `$(`$Cores -join ',') x `$Repeat"
"@
        & git -C $Origin add -A; & git -C $Origin -c user.email=t@t -c user.name=t commit -q -m 'replay script'
        $script:WithScript = (& git -C $Origin rev-parse HEAD).Trim()
        & git -C $FakeRepo remote remove origin 2>$null; & git -C $FakeRepo remote add origin $Origin
        function Send-Replay($CmdArgs) {
            [ordered]@{ id = [guid]::NewGuid().ToString('n'); action = 'replay'; args = $CmdArgs; at = (Get-Date).ToUniversalTime().ToString('o') } | ConvertTo-Json | Set-Content (Join-Path $Control 'boxes\box-1\command.json')
            Invoke-Poll | Out-Null
            Get-Content -Raw (Join-Path $Control 'boxes\box-1\ack.json') | ConvertFrom-Json
        }
    }

    It 'runs the replay from a separate worktree, copies its results, removes the worktree and leaves the checkout alone' {
        $head = (& git -C $FakeRepo rev-parse HEAD).Trim()
        Invoke-Remote @('replay', '-Box', 'box-1', '-Ref', $WithScript, '-Label', 'hosted', '-Cores', '0,4', '-Repeat', '2') | Out-Null
        Invoke-Poll | Out-Null
        $ack = Get-Content -Raw (Join-Path $Control 'boxes\box-1\ack.json') | ConvertFrom-Json
        $ack.ok | Should -BeTrue -Because $ack.message
        $report = Join-Path $Control 'reports\box-1-replay-hosted.md'
        $deadline = (Get-Date).AddSeconds(90)
        while (-not (Test-Path $report) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
        $text = Get-Content -Raw $report
        $text | Should -Match 'Replay hosted on box-1: PASSED'
        $text | Should -Match 'Replay worktree removed: yes'
        $text | Should -Match 'Box checkout HEAD unchanged: yes'
        $text | Should -Match 'replayed box-1 cores 0,4 x 2'
        Get-Content -Raw (Join-Path $Control 'reports\box-1-replay-hosted\replay.jsonl') | Should -Match '"cores":"0,4","repeat":2'
        Join-Path $Control 'reports\box-1-replay-hosted\replay.md' | Should -Exist
        Join-Path $BoxHome 'replay-src' | Should -Not -Exist
        @(& git -C $FakeRepo worktree list) | Should -HaveCount 1
        (& git -C $FakeRepo rev-parse HEAD).Trim() | Should -Be $head
    }

    It 'refuses a commit without the replay script, and removes the worktree it made' {
        $ack = Send-Replay ([ordered]@{ label = 'x'; ref = $NoScript; cores = @(0); repeat = 1 })
        $ack.ok | Should -BeFalse
        $ack.message | Should -Match 'has no benchmarks\\actions\\replay-ui-checks\.ps1'
        Join-Path $BoxHome 'replay-src' | Should -Not -Exist
    }

    It 'refuses a label with characters a folder name can''t safely use' {
        foreach ($bad in '..\x', '..', '.') {
            $ack = Send-Replay ([ordered]@{ label = $bad; ref = $WithScript; cores = @(0); repeat = 1 })
            $ack.ok | Should -BeFalse -Because $bad
            $ack.message | Should -Match 'must start with a letter or digit'
        }
        Invoke-Remote @('replay', '-Box', 'box-1', '-Ref', $WithScript, '-Label', '..') | Should -Match 'a letter or digit first'
    }

    It 'refuses while another job is running' {
        $runDir = Join-Path $BoxHome 'runs\busy-replay'; New-Item -ItemType Directory -Force $runDir | Out-Null
        [ordered]@{ runId = 'dev-x'; shard = 1; runDir = $runDir; pid = $PID } | ConvertTo-Json | Set-Content (Join-Path $BoxHome 'active-run.json')
        try { (Send-Replay ([ordered]@{ label = 'y'; ref = $WithScript; cores = @(0); repeat = 1 })).message | Should -Match '^Busy' }
        finally { Remove-Item (Join-Path $BoxHome 'active-run.json') }
    }
}
Describe 'Remote jobs from a bundle in the private control folder' {
    BeforeAll {
        Invoke-Poll | Out-Null
        Remove-Item (Join-Path $BoxHome 'active-run.json') -ErrorAction SilentlyContinue
        & git -C $FakeRepo checkout -q --detach $FakeHead
        function New-Commit([string]$Name) {
            $d = Join-Path $TestDrive $Name; & git clone -q $FakeRepo $d 2>$null; Set-Content (Join-Path $d "$Name.txt") $Name
            & git -C $d add -A; & git -C $d -c user.email=t@t -c user.name=t commit -q -m $Name; return $d
        }
        # A pushed commit on a fake origin, and a held-out commit that exists only in a bundle.
        $script:Pushed = New-Commit 'pushed'; $script:PushedSha = (& git -C $Pushed rev-parse HEAD).Trim()
        & git -C $Pushed config uploadpack.allowAnySHA1InWant true
        & git -C $FakeRepo remote remove origin 2>$null; & git -C $FakeRepo remote add origin $Pushed
        $held = New-Commit 'held'; $script:HeldSha = (& git -C $held rev-parse HEAD).Trim()
        New-Item -ItemType Directory -Force (Join-Path $Control 'bundles') | Out-Null
        & git -C $held bundle create -q (Join-Path $Control 'bundles\batch2.bundle') HEAD --branches 2>$null
        function Wait-Job {
            $deadline = (Get-Date).AddSeconds(60)
            $a = Get-Content -Raw (Join-Path $BoxHome 'active-run.json') | ConvertFrom-Json
            while (-not (Test-Path (Join-Path $a.runDir 'finished.json')) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
        }
        function Send-Validate($CmdArgs) {
            [ordered]@{ id = [guid]::NewGuid().ToString('n'); action = 'validate'; args = $CmdArgs; at = (Get-Date).ToUniversalTime().ToString('o') } | ConvertTo-Json | Set-Content (Join-Path $Control 'boxes\box-1\command.json')
            Invoke-Poll | Out-Null
            Get-Content -Raw (Join-Path $Control 'boxes\box-1\ack.json') | ConvertFrom-Json
        }
    }
    AfterAll { & git -C $FakeRepo checkout -q --detach $FakeHead }

    It 'checks out the bundle''s commit' {
        Invoke-Remote @('validate', '-Box', 'box-1', '-Suite', 'tasks', '-Label', 'b2', '-Bundle', 'batch2.bundle', '-Ref', $HeldSha) | Out-Null
        (Get-Content -Raw (Join-Path $Control 'boxes\box-1\command.json') | ConvertFrom-Json).args.bundle | Should -Be 'batch2.bundle'
        Invoke-Poll | Out-Null
        $ack = Get-Content -Raw (Join-Path $Control 'boxes\box-1\ack.json') | ConvertFrom-Json
        $ack.ok | Should -BeTrue -Because $ack.message
        (& git -C $FakeRepo rev-parse HEAD).Trim() | Should -Be $HeldSha
        Wait-Job
    }

    It 'refuses a commit that is not a branch tip in the bundle' {
        $ack = Send-Validate ([ordered]@{ suite = 'tasks'; label = 'b2'; ref = $PushedSha; bundle = 'batch2.bundle' })
        $ack.ok | Should -BeFalse
        $ack.message | Should -Be "$PushedSha isn't a branch tip in batch2.bundle."
    }

    It 'refuses a bad bundle name, on the box and before sending' {
        (Send-Validate ([ordered]@{ suite = 'tasks'; label = 'b2'; ref = $HeldSha; bundle = '..\x.bundle' })).message | Should -Match "isn't a file name"
        Invoke-Remote @('validate', '-Box', 'box-1', '-Suite', 'tasks', '-Label', 'b2', '-Bundle', 'x.zip', '-Ref', $HeldSha) | Should -Match 'must be a file name'
    }

    It 'refuses a bundle that is not in the control folder' {
        (Send-Validate ([ordered]@{ suite = 'tasks'; label = 'b2'; ref = $HeldSha; bundle = 'missing.bundle' })).message | Should -Be 'No bundle missing.bundle in the control folder.'
    }

    It 'still fetches from origin without -Bundle' {
        Invoke-Remote @('validate', '-Box', 'box-1', '-Suite', 'tasks', '-Label', 'o1', '-Ref', $PushedSha) | Out-Null
        Invoke-Poll | Out-Null
        $ack = Get-Content -Raw (Join-Path $Control 'boxes\box-1\ack.json') | ConvertFrom-Json
        $ack.ok | Should -BeTrue -Because $ack.message
        (& git -C $FakeRepo rev-parse HEAD).Trim() | Should -Be $PushedSha
        Wait-Job
    }

    It 'fetches a release tag published after the box reached the harness commit, and refuses one origin lacks' {
        & git -C $Pushed tag v9.9.0 $PushedSha
        Remove-Item (Join-Path $BoxHome 'active-run.json') -ErrorAction SilentlyContinue
        $send = { param($A) [ordered]@{ id = [guid]::NewGuid().ToString('n'); action = 'start'; args = $A; at = (Get-Date).ToUniversalTime().ToString('o') } | ConvertTo-Json | Set-Content (Join-Path $Control 'boxes\box-1\command.json'); Invoke-Poll | Out-Null; Get-Content -Raw (Join-Path $Control 'boxes\box-1\ack.json') | ConvertFrom-Json }
        $ack = & $send ([ordered]@{ label = 'pin'; shard = '1/1'; product = 'v9.9.0'; ref = $PushedSha })
        $ack.ok | Should -BeTrue -Because $ack.message
        (& git -C $FakeRepo rev-parse 'refs/tags/v9.9.0^{commit}').Trim() | Should -Be $PushedSha
        $ack = & $send ([ordered]@{ label = 'pin'; shard = '1/1'; product = 'v9.9.1'; ref = $PushedSha })
        $ack.ok | Should -BeFalse
        $ack.message | Should -Be "Couldn't fetch tag v9.9.1 from origin on this box. Is it published?"
    }
}
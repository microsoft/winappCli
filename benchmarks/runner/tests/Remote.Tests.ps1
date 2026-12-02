#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0' }
# remote.ps1 (your machine) and control-poll.ps1 (each box) talk only through the shared control folder. These tests
# use a temporary control folder and a stub run.ps1, so nothing real starts.

BeforeAll {
    $script:Bench = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
    $script:Pwsh = (Get-Process -Id $PID).Path
    $script:Control = Join-Path $TestDrive 'control'
    $script:BoxHome = Join-Path $TestDrive 'box-home'
    $script:FakeRepo = Join-Path $TestDrive 'repo'
    New-Item -ItemType Directory -Force $Control, $BoxHome, (Join-Path $FakeRepo 'benchmarks') | Out-Null
    # Stub run.ps1: records the arguments it was started with.
    Set-Content (Join-Path $FakeRepo 'benchmarks\run.ps1') "Set-Content '$((Join-Path $TestDrive 'started.txt'))' (`$args -join ' ')"
    & git -C $FakeRepo init -q; & git -C $FakeRepo -c user.email=t@t -c user.name=t commit -q --allow-empty -m stub
    $script:FakeHead = (& git -C $FakeRepo rev-parse HEAD).Trim()
    [ordered]@{ box = 'box-1'; controlDir = $Control; repo = $FakeRepo } | ConvertTo-Json | Set-Content (Join-Path $BoxHome 'box.json')
    function Invoke-Remote([string[]]$A) { & $Pwsh -NoProfile -File (Join-Path $Bench 'remote.ps1') @A -ControlDir $Control -WaitSeconds 0 2>&1 | Out-String }
    function Invoke-Poll { & $Pwsh -NoProfile -File (Join-Path $Bench 'runner\control-poll.ps1') -BenchHome $BoxHome 2>&1 | Out-String }
}

# git writes its object files read-only, and Pester can't delete TestDrive with them in it.
AfterAll { Get-ChildItem $TestDrive -Recurse -File -Force -ErrorAction SilentlyContinue | ForEach-Object { $_.IsReadOnly = $false } }

Describe 'Remote control through the shared folder' {
    It 'writes a heartbeat the remote status can read' {
        Invoke-Poll | Out-Null
        Join-Path $Control 'boxes\box-1\heartbeat.json' | Should -Exist
        Invoke-Remote @('status') | Should -Match 'box-1\s+idle'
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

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

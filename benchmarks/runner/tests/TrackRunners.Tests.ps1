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

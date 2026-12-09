#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0' }

BeforeAll { Import-Module (Join-Path $PSScriptRoot '..\lib\BoxProbe.psm1') -Force }

Describe 'Get-Fingerprint' {
    It 'records the product under test (release tag) apart from the harness that measured it' {
        $repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
        $harness = 'h' * 40 -replace 'h', '1'; $product = '2' * 40
        $invoker = { param($File, $Arguments) if ($File -eq 'git') { [pscustomobject]@{ ExitCode = 0; Output = @($harness) } } else { [pscustomobject]@{ ExitCode = 0; Output = @('0.8.0') } } }
        $fp = Get-Fingerprint -RepoRoot $repo -ProductRoot $repo -ProductCommit $product -WinappExe 'winapp.exe' -Invoker $invoker
        $fp.harness | Should -Be $harness
        $fp.winappCommit | Should -Be $product
        $fp.plugins.winapp | Should -Be $product
        $fp.winappVersion | Should -Be '0.8.0'
        $other = Get-Fingerprint -RepoRoot $repo -ProductRoot $repo -ProductCommit ('3' * 40) -WinappExe 'winapp.exe' -Invoker $invoker
        $other.hash | Should -Not -Be $fp.hash
    }
}

Describe 'The pinned Copilot CLI' {
    It 'runs as the version the harness pins once auto-update is off (no newer downloaded CLI takes over)' {
        Import-Module (Join-Path $PSScriptRoot '..\lib\BoxProbe.psm1') -Force
        $repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
        $arch = $env:PROCESSOR_ARCHITECTURE -eq 'ARM64' ? 'arm64' : 'x64'
        $exe = Join-Path $repo "benchmarks\apps\node_modules\@github\copilot-win32-$arch\copilot.exe"
        if (-not (Test-Path $exe)) { Set-ItResult -Skipped -Because 'benchmarks\apps\node_modules is not installed'; return }
        $saved = $env:COPILOT_AUTO_UPDATE
        try {
            $env:COPILOT_AUTO_UPDATE = 'false'
            (& $exe --version 2>&1 | Out-String) | Should -Match ([regex]::Escape((Get-PinnedCopilotVersion -RepoRoot $repo)))
        } finally { $env:COPILOT_AUTO_UPDATE = $saved }
    }
}

Describe 'Reset-RunEnvironment' {
    It 'drops what an agent shell injects (its git, tokens, Copilot flags) and keeps registry and benchmark variables' {
        $names = 'GIT_EXEC_PATH', 'GH_TOKEN', 'COPILOT_CLI_ENABLED_FEATURE_FLAGS', 'COPILOT_CLI_DIST_DIR', 'WINAPP_BENCH_HOME', 'FAKE_RUNNER_SCRIPT'
        $saved = @{}; foreach ($n in $names + 'PATH') { $saved[$n] = [Environment]::GetEnvironmentVariable($n) }
        try {
            $env:GIT_EXEC_PATH = 'C:\agent\git'; $env:GH_TOKEN = 'secret'; $env:COPILOT_CLI_ENABLED_FEATURE_FLAGS = 'X'; $env:COPILOT_CLI_DIST_DIR = 'C:\pkg\1.0.118-3'
            $env:WINAPP_BENCH_HOME = 'C:\b'; $env:FAKE_RUNNER_SCRIPT = '{}'
            $env:PATH = 'C:\agent\git\cmd;' + $env:PATH
            $removed = Reset-RunEnvironment
            $removed | Should -Contain 'GIT_EXEC_PATH'; $removed | Should -Contain 'GH_TOKEN'; $removed | Should -Contain 'COPILOT_CLI_ENABLED_FEATURE_FLAGS'; $removed | Should -Contain 'COPILOT_CLI_DIST_DIR'
            $env:GIT_EXEC_PATH | Should -BeNullOrEmpty
            $env:WINAPP_BENCH_HOME | Should -Be 'C:\b'
            $env:FAKE_RUNNER_SCRIPT | Should -Be '{}'
            $env:PATH | Should -Not -Match 'agent\\git'
            $env:SystemRoot | Should -Not -BeNullOrEmpty
        } finally { foreach ($n in $saved.Keys) { [Environment]::SetEnvironmentVariable($n, $saved[$n]) } }
    }
}

Describe 'Test-PinnedCopilot' {
    BeforeAll {
        $script:fake = Join-Path $TestDrive 'copilot.ps1'
        Set-Content $script:fake 'param($a) $v = Get-Content (Join-Path $PSScriptRoot "v.txt"); if ($a -eq "--binary-version") { "Copilot binary version: $v" } else { "GitHub Copilot CLI $v." }'
    }
    It 'reinstalls when the binary is not the pinned build, then passes' {
        Set-Content (Join-Path $TestDrive 'v.txt') '1.0.118-3'
        $r = Test-PinnedCopilot -Exe $script:fake -Version '1.0.96' -Repair { Set-Content (Join-Path $TestDrive 'v.txt') '1.0.96' }
        $r.Repaired | Should -BeTrue; $r.Ok | Should -BeTrue; $r.BinaryBefore | Should -Match '1.0.118-3'
    }
    It 'fails when a repair does not help, and does not repair a correct binary' {
        Set-Content (Join-Path $TestDrive 'v.txt') '1.0.118-3'
        (Test-PinnedCopilot -Exe $script:fake -Version '1.0.96' -Repair { }).Ok | Should -BeFalse
        Set-Content (Join-Path $TestDrive 'v.txt') '1.0.96'
        $r = Test-PinnedCopilot -Exe $script:fake -Version '1.0.96' -Repair { throw 'should not repair' }
        $r.Ok | Should -BeTrue; $r.Repaired | Should -BeFalse
    }
}

Describe 'Stop-DesktopSampler' {
    It 'summarizes a samples file that has no locked field instead of failing the run' {
        $out = Join-Path $TestDrive 'desktop-samples.json'
        '[{"at":"x","renders":true,"idleSeconds":5,"session":"console"}]' | Set-Content $out
        $job = Start-ThreadJob { }
        $r = Stop-DesktopSampler -Job $job -OutPath $out
        $r.samples | Should -Be 1; $r.lockedSamples | Should -Be 0; $r.maxIdleSeconds | Should -Be 5
    }
}

Describe 'Resolve-DesktopState' {
    It 'names what is wrong instead of calling every failure locked' {
        (Resolve-DesktopState -Session 'console' -PixelMatches $true).State | Should -Be 'draws'
        (Resolve-DesktopState -Session 'console' -Locked $true).State | Should -Be 'locked'
        $covered = Resolve-DesktopState -Session 'remote' -CoveredBy 'GitHub Copilot' -Seen '(13,17,23)'
        $covered.State | Should -Be 'covered'; $covered.Renders | Should -BeFalse
        $covered.Reason | Should -Match 'GitHub Copilot'; $covered.Reason | Should -Not -Match 'lock'
        $dark = Resolve-DesktopState -Session 'console' -Seen '(13,17,23)'
        $dark.State | Should -Be 'not-drawing'; $dark.Reason | Should -Not -Match 'lock'
        (Resolve-DesktopState -Session 'disconnected').State | Should -Be 'disconnected'
    }
}

Describe 'Get-InsiderState' {
    BeforeAll {
        function New-Reader([hashtable]$Values) { { param($Path, $Name) $Values["$(Split-Path $Path -Leaf)\$Name"] }.GetNewClosure() }
        $script:Build = @{ 'CurrentVersion\BuildBranch' = 'ge_release'; 'CurrentVersion\CurrentBuild' = '26300'; 'CurrentVersion\UBR' = 9974; 'CurrentVersion\DisplayVersion' = '26H2' }
    }
    It 'says a machine with no Insider settings is not enrolled' {
        $s = Get-InsiderState -ReadValue (New-Reader ($Build + @{ 'Applicability\EnablePreviewBuilds' = 0; 'WindowsUpdate\ManagePreviewBuildsPolicyValue' = 1 }))
        $s.enrolled | Should -BeFalse
        $s.applicability.EnablePreviewBuilds | Should -Be 0
        $s.policy.ManagePreviewBuildsPolicyValue | Should -Be 1
        $s.build.UBR | Should -Be 9974
    }
    It 'says a machine on the Dev channel is enrolled' {
        $s = Get-InsiderState -ReadValue (New-Reader ($Build + @{ 'Applicability\BranchName' = 'Dev'; 'Applicability\Ring' = 'External' }))
        $s.enrolled | Should -BeTrue
        $s.applicability.BranchName | Should -Be 'Dev'
    }
    It 'records $null for every missing value and is not enrolled' {
        $s = Get-InsiderState -ReadValue { param($Path, $Name) $null }
        $s.enrolled | Should -BeFalse
        @($s.applicability.Keys) | Should -Be @('BranchName', 'Ring', 'ContentType', 'EnablePreviewBuilds')
        @($s.selection.Values + $s.policy.Values + $s.build.Values + $s.applicability.Values | Where-Object { $null -ne $_ }).Count | Should -Be 0
    }
}

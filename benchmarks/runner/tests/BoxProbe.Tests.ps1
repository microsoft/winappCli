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

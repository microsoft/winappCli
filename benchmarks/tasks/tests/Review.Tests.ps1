#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0' }
# Runs review.ps1 end to end on a throwaway scenario: agent review, the human-review draw, and the wave 1 gate.

BeforeAll {
    $script:Review = (Resolve-Path (Join-Path $PSScriptRoot '..\review.ps1')).Path
    $script:Pwsh = (Get-Process -Id $PID).Path
    function New-Scenario([string]$Root, [string]$Id) {
        $dir = Join-Path $Root $Id; New-Item -ItemType Directory -Force $dir | Out-Null
        Set-Content (Join-Path $dir 'check.ps1') 'return @{}'; Set-Content (Join-Path $dir 'solve.ps1') '# good'; Set-Content (Join-Path $dir 'break.ps1') '# wrong'
        [ordered]@{ prompt = "Do $Id."; cluster = 'c'; workspace = 'C:\src\Demo'; checks = @('works'); scenario = [ordered]@{ role = 'claim'; wave = 0; randomized = @('names') } } |
            ConvertTo-Json -Depth 5 | Set-Content (Join-Path $dir 'task.json')
    }
    function Invoke-Review([string[]]$A) { $out = & $Pwsh -NoProfile -File $Review @A -Root $script:root -SamplePath $script:sample 2>&1 | Out-String; [pscustomobject]@{ Code = $LASTEXITCODE; Out = $out } }
}

Describe 'review.ps1' {
    BeforeEach {
        $script:root = Join-Path $TestDrive ([guid]::NewGuid().ToString('n')); $script:sample = Join-Path $root 'sample.json'
        'a', 'b', 'c', 'd', 'e' | ForEach-Object { New-Scenario $root $_ }
    }
    It 'refuses to draw until every scenario has an agent review, and the gate stays closed' {
        (Invoke-Review @('record-agent', '-Task', 'a', '-Verdict', 'ok', '-Reviewer', 'gpt')).Code | Should -Be 0
        (Invoke-Review @('draw')).Out | Should -Match 'Missing or stale: b, c, d, e'
        (Invoke-Review @('gate')).Code | Should -Be 1
    }
    It 'draws about 20% plus every flagged one, repeatably, and opens the gate only after those human reviews' {
        foreach ($id in 'a', 'b', 'c', 'd') { [void](Invoke-Review @('record-agent', '-Task', $id, '-Verdict', 'ok', '-Reviewer', 'gpt')) }
        [void](Invoke-Review @('record-agent', '-Task', 'e', '-Verdict', 'flagged', '-Reviewer', 'gpt', '-Notes', 'break.ps1 fails only an optional check'))
        (Invoke-Review @('draw', '-Seed', '7')).Code | Should -Be 0
        $s = Get-Content -Raw $sample | ConvertFrom-Json
        $s.seed | Should -Be 7
        @($s.sampled).Count | Should -Be 1
        @($s.flagged) | Should -Be @('e')
        (Invoke-Review @('gate')).Code | Should -Be 1
        foreach ($id in @($s.sampled) + 'e') { [void](Invoke-Review @('record-human', '-Task', $id, '-Verdict', 'ok', '-By', 'jaylyn')) }
        (Invoke-Review @('gate')).Code | Should -Be 0
        # Changing a checker after review closes the gate again.
        Set-Content (Join-Path $root 'a\check.ps1') 'return @{ changed = $true }'
        (Invoke-Review @('gate')).Out | Should -Match 'a: stale'
        # At the review-round limit the owner accepts the validated checker; a later change makes it stale again.
        (Invoke-Review @('record-limit', '-Task', 'a', '-By', 'jaylyn', '-Notes', 'validation passed')).Code | Should -Be 0
        (Invoke-Review @('gate')).Code | Should -Be 0
        Set-Content (Join-Path $root 'a\check.ps1') 'return @{ changed = 2 }'
        (Invoke-Review @('gate')).Out | Should -Match 'a: stale'
    }
}

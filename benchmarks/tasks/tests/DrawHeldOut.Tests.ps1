#Requires -Version 7.4
# draw-held-out.ps1: the held-out rules decided Dec 8, 2026 (Q5).

BeforeAll {
    $script:Draw = Join-Path $PSScriptRoot '..\draw-held-out.ps1'
    function New-FakeTask([string]$Root, [string]$Id, [string]$Skill, [string]$Decision, [int]$Passes, [string]$Never) {
        $dir = New-Item -ItemType Directory -Force (Join-Path $Root $Id)
        $scenario = [ordered]@{ calibration = [ordered]@{ decision = $Decision; passes = $Passes } }
        if ($Never) { $scenario.neverHeldOut = $Never }
        [ordered]@{ prompt = 'x'; cluster = 'c'; workspace = 'C:\src\x'; skill = $Skill; set = 'tuning'; scenario = $scenario } |
            ConvertTo-Json -Depth 5 | Set-Content (Join-Path $dir 'task.json')
        Set-Content (Join-Path $dir 'check.ps1') '# check'
    }
}

Describe 'Held-out draw' {
    BeforeEach {
        $script:Tasks = Join-Path $TestDrive "tasks-$([guid]::NewGuid().ToString('n'))"
        $script:Public = Join-Path $TestDrive "draw-$([guid]::NewGuid().ToString('n')).json"
        $script:Private = Join-Path $TestDrive "private-$([guid]::NewGuid().ToString('n'))"
        1..10 | ForEach-Object { New-FakeTask $Tasks "sign-$_" 'winapp-signing' 'keep' 2 }
        New-FakeTask $Tasks 'sign-never' 'winapp-signing' 'keep' 3 'examined in review'
        New-FakeTask $Tasks 'sign-zero' 'winapp-signing' 'keep' 0
        New-FakeTask $Tasks 'sign-dropped' 'winapp-signing' 'drop' 6
        1..5 | ForEach-Object { New-FakeTask $Tasks "pack-$_" 'winapp-package' 'keep' 1 }
        $script:Common = @{ TasksDir = $Tasks; DrawPath = $Public; PrivateDir = $Private; Skill = 'winapp-signing', 'winapp-package' }
    }

    It 'draws 3 eligible scenarios for a skill with 10 kept ones, privately, and waits for a skill with fewer' {
        & $Draw -Draw @Common -Seed 'abc' 6>&1 | Out-String | Should -Match 'winapp-package: waiting, 5 of 10'
        $public = Get-Content -Raw $Public | ConvertFrom-Json -AsHashtable
        $public.Keys | Should -Be @('winapp-signing')
        $public['winapp-signing'].count | Should -Be 3
        $public['winapp-signing'].Keys | Should -Not -Contain 'heldOut'
        $private = Get-Content -Raw (Join-Path $Private 'held-out-draw.private.json') | ConvertFrom-Json -AsHashtable
        $picked = @($private['winapp-signing'].heldOut)
        $picked.Count | Should -Be 3
        $picked | Should -Not -Contain 'sign-never'
        $picked | Should -Not -Contain 'sign-zero'
        $picked | Should -Not -Contain 'sign-dropped'
        $private['winapp-signing'].seed | Should -Be 'abc'
    }

    It 'gives the same draw for the same seed, and refuses to draw a skill twice' {
        & $Draw -Draw @Common -Seed 'abc' 6>$null
        $first = (Get-Content -Raw (Join-Path $Private 'held-out-draw.private.json') | ConvertFrom-Json).'winapp-signing'.heldOut
        $again = & $Draw -Draw @Common -Seed 'zzz' 6>&1 | Out-String
        $again | Should -Match 'already drawn'
        (Get-Content -Raw (Join-Path $Private 'held-out-draw.private.json') | ConvertFrom-Json).'winapp-signing'.heldOut | Should -Be $first
    }

    It 'refuses a private folder inside the repository' {
        $inside = Join-Path $PSScriptRoot 'not-here'
        { & $Draw -Draw -TasksDir $Tasks -DrawPath $Public -PrivateDir $inside -Skill 'winapp-signing' 6>$null } | Should -Throw '*inside the repository*'
    }

    It 'reveals only a list that matches the commitment, then retires it to tuning' {
        & $Draw -Draw @Common -Seed 'abc' 6>$null
        $privatePath = Join-Path $Private 'held-out-draw.private.json'
        $good = Get-Content -Raw $privatePath
        $tampered = $good | ConvertFrom-Json -AsHashtable
        $tampered['winapp-signing'].heldOut = @('sign-1', 'sign-2', 'sign-3')
        if (@(($good | ConvertFrom-Json).'winapp-signing'.heldOut) -join ',' -ne 'sign-1,sign-2,sign-3') {
            $tampered | ConvertTo-Json -Depth 5 | Set-Content $privatePath
            { & $Draw -Reveal @Common -Release v0.9.0 6>$null } | Should -Throw '*doesn''t match*'
            Set-Content $privatePath $good
        }
        & $Draw -Reveal @Common -Release v0.9.0 6>$null
        $revealed = (Get-Content -Raw $Public | ConvertFrom-Json).'winapp-signing'
        $revealed.revealed | Should -BeTrue
        $revealed.seed | Should -Be 'abc'
        & $Draw -Retire @Common -Release v0.9.0 6>$null
        (Get-Content -Raw $Public | ConvertFrom-Json -AsHashtable).Keys | Should -Not -Contain 'winapp-signing'
        foreach ($id in $revealed.heldOut) { (Get-Content -Raw (Join-Path $Tasks "$id\task.json") | ConvertFrom-Json).scenario.neverHeldOut | Should -Match 'v0.9.0' }
    }
}

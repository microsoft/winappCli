#Requires -Version 7.4
# draw-held-out.ps1: the held-out rules decided Dec 8, 2026 (Q5).

BeforeAll {
    $script:Draw = Join-Path $PSScriptRoot '..\draw-held-out.ps1'
    function New-FakeTask([string]$Root, [string]$Id, [string]$Skill, [string]$Decision, [int]$Passes, [string]$Never, [bool]$Private = $true) {
        $dir = New-Item -ItemType Directory -Force (Join-Path $Root $Id)
        $scenario = [ordered]@{ calibration = [ordered]@{ decision = $Decision; passes = $Passes } }
        if ($Private) { $scenario.privateUntilRelease = $true }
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

    It 'draws only scenarios marked privateUntilRelease' {
        New-FakeTask $Tasks 'sign-public' 'winapp-signing' 'keep' 5 -Private $false
        & $Draw -Draw @Common -Seed 'abc' 6>$null
        $candidates = @((Get-Content -Raw (Join-Path $Private 'held-out-draw.private.json') | ConvertFrom-Json).'winapp-signing'.candidates)
        $candidates | Should -Not -Contain 'sign-public'
        $candidates | Should -Contain 'sign-1'
        $candidates.Count | Should -Be 10
    }

    It 'refuses a flagged scenario that a branch of the public repository already tracks' {
        $origin = Join-Path $TestDrive "origin-$([guid]::NewGuid().ToString('n')).git"
        $clone = Join-Path $TestDrive "clone-$([guid]::NewGuid().ToString('n'))"
        git init -q --bare $origin
        git init -q -b main $clone
        $repoTasks = Join-Path $clone 'benchmarks\tasks\tasks'
        1..10 | ForEach-Object { New-FakeTask $repoTasks "sign-$_" 'winapp-signing' 'keep' 2 }
        git -C $clone add -A
        git -C $clone -c user.name=t -c user.email=t@example.com commit -q -m tasks
        # A public checkout: origin is github.com/microsoft/winappCli (redirected to a local bare repo).
        git -C $clone config "url.$origin.insteadOf" 'https://github.com/microsoft/winappCli.git'
        git -C $clone remote add origin 'https://github.com/microsoft/winappCli.git'
        git -C $clone push -q origin main 2>$null
        git -C $clone fetch -q origin
        { & $Draw -Draw -TasksDir $repoTasks -DrawPath $Public -PrivateDir $Private -Skill 'winapp-signing' -Seed 'abc' 6>$null } |
            Should -Throw '*already public*sign-1 (on origin/main)*'
        Test-Path (Join-Path $Private 'held-out-draw.private.json') | Should -BeFalse
    }

    It 'draws from a private checkout whose origin is the private repository' {
        $privateRepo = Join-Path $TestDrive "private-$([guid]::NewGuid().ToString('n')).git"
        $publicRepo = Join-Path $TestDrive "public-$([guid]::NewGuid().ToString('n')).git"
        $clone = Join-Path $TestDrive "clone-$([guid]::NewGuid().ToString('n'))"
        git init -q --bare $privateRepo
        git init -q --bare $publicRepo
        git init -q -b main $clone
        Set-Content (Join-Path $clone 'README.md') 'public'
        git -C $clone add -A
        git -C $clone -c user.name=t -c user.email=t@example.com commit -q -m public
        git -C $clone push -q $publicRepo main 2>$null
        $repoTasks = Join-Path $clone 'benchmarks\tasks\tasks'
        1..10 | ForEach-Object { New-FakeTask $repoTasks "sign-$_" 'winapp-signing' 'keep' 2 }
        git -C $clone add -A
        git -C $clone -c user.name=t -c user.email=t@example.com commit -q -m private-tasks
        git -C $clone remote add origin $privateRepo
        git -C $clone push -q origin main 2>$null
        git -C $clone fetch -q origin
        { & $Draw -Draw -TasksDir $repoTasks -DrawPath $Public -PrivateDir $Private -Skill 'winapp-signing' -Seed 'abc' 6>$null } |
            Should -Throw '*no remote for github.com/microsoft/winappCli*remote add public https://github.com/microsoft/winappCli.git*'
        git -C $clone config "url.$publicRepo.insteadOf" 'https://github.com/microsoft/winappCli.git'
        git -C $clone remote add public 'https://github.com/microsoft/winappCli.git'
        git -C $clone fetch -q public
        & $Draw -Draw -TasksDir $repoTasks -DrawPath $Public -PrivateDir $Private -Skill 'winapp-signing' -Seed 'abc' 6>$null
        @((Get-Content -Raw (Join-Path $Private 'held-out-draw.private.json') | ConvertFrom-Json).'winapp-signing'.heldOut).Count | Should -Be 3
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

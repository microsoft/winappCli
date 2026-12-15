#Requires -Version 7.4
<#
.SYNOPSIS
    Draws, reveals and retires each claimed skill's held-out scenarios.
.DESCRIPTION
    Held-out scenarios are never looked at while improving a skill. Their rules (decided Dec 8, 2026, Q5):
    - After calibration, a script (this one) draws 3 per skill from its kept scenarios, with a recorded random seed.
    - A skill is drawn only once it has at least -MinKept kept scenarios (default 10). Until then nothing is drawn.
    - A scenario can be held out only if it passed at least once in calibration, and isn't marked neverHeldOut.
    - The draw stays private until the release run: the list and seed go to -PrivateDir (outside the repository);
      the repository gets only tasks\held-out-draw.json with a SHA-256 commitment, so anyone can check later that
      the published list is the one drawn before the release.
    - After the release run, -Reveal publishes each skill's list and seed and checks them against the commitment.
    - After each release, -Retire moves that skill's held-out scenarios to tuning; write 3 new ones, then draw again.
    - Only never-public scenarios can be held out (decided Dec 9, 2026): a scenario is eligible only if its task.json
      has scenario.privateUntilRelease = true. Their files stay private (a private repo or the private control folder)
      until the release run, so draw from a private checkout with -TasksDir <private checkout>\benchmarks\tasks\tasks.
      The draw refuses any eligible scenario whose folder is tracked on a branch of the public repository: the remote
      of the checkout that holds -TasksDir whose URL is github.com/microsoft/winappCli. A checkout without that remote
      can't be checked, so the draw stops and says how to add it.
    Calibration decisions come from each task.json's scenario.calibration block ({ decision: keep|drop, passes }).
.EXAMPLE
    pwsh benchmarks\tasks\draw-held-out.ps1 -Draw -PrivateDir "$env:OneDriveCommercial\winapp-benchmark-private"
.EXAMPLE
    pwsh benchmarks\tasks\draw-held-out.ps1 -Status
.EXAMPLE
    pwsh benchmarks\tasks\draw-held-out.ps1 -Reveal -Release v0.9.0 -PrivateDir "$env:OneDriveCommercial\winapp-benchmark-private"
#>
[CmdletBinding(DefaultParameterSetName = 'Status')]
param(
    [Parameter(ParameterSetName = 'Status')][switch]$Status,
    [Parameter(ParameterSetName = 'Draw', Mandatory)][switch]$Draw,
    [Parameter(ParameterSetName = 'Reveal', Mandatory)][switch]$Reveal,
    [Parameter(ParameterSetName = 'Retire', Mandatory)][switch]$Retire,
    [string[]]$Skill,
    [Parameter(ParameterSetName = 'Reveal', Mandatory)][Parameter(ParameterSetName = 'Retire', Mandatory)][string]$Release,
    [string]$PrivateDir = $env:WINAPP_BENCH_PRIVATE,
    [int]$PerSkill = 3,
    [int]$MinKept = 10,
    # Tests only: a fixed seed and other folders.
    [string]$Seed,
    [string]$TasksDir = (Join-Path $PSScriptRoot 'tasks'),
    [string]$DrawPath = (Join-Path $PSScriptRoot 'held-out-draw.json')
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot 'lib\TaskBench.psm1') -Force
$config = Get-Content -Raw (Join-Path $PSScriptRoot 'config.json') | ConvertFrom-Json
$skills = @($Skill ? $Skill : $config.claimSkills)

function Get-Sha256([string]$Text) { [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($Text))).ToLowerInvariant() }
function Get-Commitment([string]$SkillName, [string]$SeedValue, [string[]]$Ids) { Get-HeldOutCommitment -Skill $SkillName -Seed $SeedValue -Ids $Ids }
# Keep dates exactly as written when this file is saved again. -DateKind needs PowerShell 7.5; on 7.4 they are read as dates.
$jsonDates = ($PSVersionTable.PSVersion -ge [version]'7.5') ? @{ DateKind = 'String' } : @{}
function Read-Json([string]$Path) { (Test-Path -LiteralPath $Path) ? (Get-Content -Raw -LiteralPath $Path | ConvertFrom-Json -AsHashtable @jsonDates) : [ordered]@{} }
function Save-Json($Value, [string]$Path) { $Value | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $Path -Encoding utf8NoBOM }
function Get-Prop($o, [string]$n) { if ($null -eq $o) { return $null }; if ($o -is [System.Collections.IDictionary]) { return $o[$n] }; $p = $o.PSObject.Properties[$n]; $p ? $p.Value : $null }
function Assert-PrivateDir {
    if (-not $PrivateDir) { throw 'Pass -PrivateDir (or set WINAPP_BENCH_PRIVATE): a folder outside the repository that only the benchmark owners can read.' }
    $repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
    $full = [IO.Path]::GetFullPath($PrivateDir)
    if ($full.StartsWith($repo, [StringComparison]::OrdinalIgnoreCase)) { throw "-PrivateDir is inside the repository ($full); held-out lists must stay out of it until the release run." }
    New-Item -ItemType Directory -Force $full | Out-Null
    Join-Path $full 'held-out-draw.private.json'
}

# Candidates per skill, from each task's calibration result.
$tasks = @(Get-TaskDefinitions -Root $TasksDir | Where-Object { $_.Skill -in $skills })
function Get-Pool([string]$SkillName) {
    $mine = @($tasks | Where-Object Skill -eq $SkillName)
    $kept = @($mine | Where-Object { (Get-Prop (Get-Prop $_.Scenario 'calibration') 'decision') -eq 'keep' })
    $eligible = @($kept | Where-Object {
            [int](Get-Prop (Get-Prop $_.Scenario 'calibration') 'passes') -ge 1 -and -not (Get-Prop $_.Scenario 'neverHeldOut') -and $_.Set -ne 'retired-held-out' -and
            (Get-Prop $_.Scenario 'privateUntilRelease') -eq $true
        })
    [pscustomobject]@{ Skill = $SkillName; Scenarios = $mine.Count; Kept = $kept.Count; Eligible = @($eligible | ForEach-Object Id | Sort-Object) }
}

function Get-PublicScenarioIds {
    # Scenario folders under -TasksDir that a branch of the public repository (the remote whose URL is
    # github.com/microsoft/winappCli) tracks: they are public. In a private checkout, origin is the private repository,
    # so origin's branches don't say what is public. Not a git checkout (the private control folder): nothing to check.
    $top = git -C $TasksDir rev-parse --show-toplevel 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $top) { return @{} }
    $rel = [IO.Path]::GetRelativePath($top, [IO.Path]::GetFullPath($TasksDir)).Replace('\', '/').TrimEnd('/')
    $remotes = @(git -C $top config --get-regexp '^remote\..*\.url$' 2>$null | Where-Object { $_ -match '^remote\.(.+)\.url\s+\S*github\.com[:/]microsoft/winappcli(\.git)?/?$' } | ForEach-Object { ($_ -split '\s+')[0] -replace '^remote\.|\.url$' })
    $addHint = "git -C `"$top`" remote add public https://github.com/microsoft/winappCli.git; git -C `"$top`" fetch public"
    if (-not $remotes) { throw "Can't tell which scenarios are already public: the checkout at $top has no remote for github.com/microsoft/winappCli. Add one, then draw again: $addHint" }
    $refs = @(foreach ($r in $remotes) { git -C $top for-each-ref --format='%(refname:short)' "refs/remotes/$r" 2>$null | Where-Object { $_ -and $_ -ne "$r/HEAD" -and $_ -ne $r } })
    if (-not $refs) { throw "Can't tell which scenarios are already public: remote $($remotes -join ', ') for github.com/microsoft/winappCli has no fetched branches. Run: git -C `"$top`" fetch $($remotes[0])" }
    $found = @{}
    foreach ($ref in $refs) {
        foreach ($path in @(git -C $top ls-tree -r --name-only $ref -- $rel 2>$null)) {
            $id = ($path.Substring($rel.Length).TrimStart('/') -split '/')[0]
            if ($id -and -not $found.ContainsKey($id)) { $found[$id] = $ref }
        }
    }
    return $found
}

$public = Read-Json $DrawPath

switch ($PSCmdlet.ParameterSetName) {
    'Status' {
        foreach ($s in $skills) {
            $pool = Get-Pool $s; $d = Get-Prop $public $s
            $state = if ($d -and (Get-Prop $d 'revealed')) { "revealed for $(Get-Prop $d 'release')" } elseif ($d) { "drawn $(Get-Prop $d 'drawnAt') (private)" } elseif ($pool.Kept -lt $MinKept) { "waiting: $($pool.Kept) of $MinKept kept scenarios" } else { 'ready to draw' }
            Write-Host ('{0,-22} {1,3} scenarios, {2,3} kept, {3,3} eligible   {4}' -f $s, $pool.Scenarios, $pool.Kept, $pool.Eligible.Count, $state)
        }
    }
    'Draw' {
        $privatePath = Assert-PrivateDir
        $private = Read-Json $privatePath
        $publicIds = Get-PublicScenarioIds
        $leaked = @(foreach ($s in $skills) { foreach ($id in (Get-Pool $s).Eligible) { if ($publicIds.ContainsKey($id)) { "$id (on $($publicIds[$id]))" } } })
        if ($leaked) { throw "These scenarios are marked privateUntilRelease but are already public, so they can't be held out: $($leaked -join ', '). Remove the flag, or remove them from the public branch and write new ones." }
        $drew = 0
        foreach ($s in $skills) {
            if (Get-Prop $public $s) { Write-Host "$s`: already drawn; -Retire it after its release before drawing again."; continue }
            $pool = Get-Pool $s
            if ($pool.Kept -lt $MinKept) { Write-Host "$s`: waiting, $($pool.Kept) of $MinKept kept scenarios. Not drawn."; continue }
            if ($pool.Eligible.Count -lt $PerSkill) { throw "$s has only $($pool.Eligible.Count) kept scenarios that passed at least once in calibration; it needs $PerSkill to draw." }
            $seedValue = $Seed ? $Seed : [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)).ToLowerInvariant()
            # Order by a hash of seed and id: reproducible from the seed, unpredictable without it.
            $picked = @($pool.Eligible | Sort-Object { Get-Sha256 "$seedValue`n$_" } | Select-Object -First $PerSkill | Sort-Object)
            $now = (Get-Date).ToUniversalTime().ToString('o')
            $private[$s] = [ordered]@{ drawnAt = $now; seed = $seedValue; heldOut = $picked; candidates = $pool.Eligible }
            $public[$s] = [ordered]@{ drawnAt = $now; count = $picked.Count; candidates = $pool.Eligible.Count; commitment = Get-Commitment $s $seedValue $picked; revealed = $false }
            Write-Host "$s`: drew $($picked.Count) of $($pool.Eligible.Count) (private)."
            $drew++
        }
        if ($drew) { Save-Json $private $privatePath; Save-Json $public $DrawPath; Write-Host "Private list: $privatePath. Commit $DrawPath (it holds only the commitments)." }
    }
    'Reveal' {
        $private = Read-Json (Assert-PrivateDir)
        foreach ($s in $skills) {
            $d = Get-Prop $public $s; $p = Get-Prop $private $s
            if (-not $d -or (Get-Prop $d 'revealed')) { continue }
            if (-not $p) { throw "$s was drawn, but the private list isn't in -PrivateDir." }
            if ((Get-Commitment $s $p.seed @($p.heldOut)) -ne $d.commitment) { throw "$s`: the private list doesn't match the committed draw. Stop: don't publish." }
            $d.revealed = $true; $d.release = $Release; $d.seed = $p.seed; $d.heldOut = @($p.heldOut)
            Write-Host "$s`: revealed $(@($p.heldOut) -join ', ') for $Release; matches the commitment."
        }
        Save-Json $public $DrawPath
    }
    'Retire' {
        foreach ($s in $skills) {
            $d = Get-Prop $public $s
            if (-not $d) { continue }
            if (-not (Get-Prop $d 'revealed')) { throw "$s isn't revealed yet; run -Reveal -Release $Release first." }
            foreach ($id in @($d.heldOut)) {
                $path = Join-Path $TasksDir "$id\task.json"
                $j = Get-Content -Raw -LiteralPath $path | ConvertFrom-Json -AsHashtable @jsonDates
                $j.set = 'tuning'
                $j.scenario ??= [ordered]@{}
                $j.scenario.neverHeldOut = "Held out for $Release, then moved to tuning (Q5)."
                $j | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $path -Encoding utf8NoBOM
            }
            $history = Read-Json ($DrawPath -replace '\.json$', '.history.json')
            $history["$s@$Release"] = $d
            Save-Json $history ($DrawPath -replace '\.json$', '.history.json')
            $public.Remove($s)
            Write-Host "$s`: $(@($d.heldOut) -join ', ') moved to tuning. Write $PerSkill new scenarios for $s, calibrate them, then -Draw again."
        }
        Save-Json $public $DrawPath
    }
}

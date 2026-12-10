#Requires -Version 7.4
<#
.SYNOPSIS
    Plans a release run on GitHub-hosted runners: the same plan run.ps1 computes in every job (one runner per shard),
    split into the workflow's matrices, with a credit estimate for the whole plan. Refuses the run before any job
    starts when the plan holds a hidden scenario, when the tasks harness refuses its skill scenarios, or when the
    estimate is over the approved cap.
.DESCRIPTION
    Writes to GITHUB_OUTPUT: run_id, plan_hash, shards, estimate, and for each matrix (general_1 to general_3, installer)
    its JSON ({"include": [...]}, empty when it has no shards) and its max-parallel. Each entry is one shard:
    shard, of, kind (packed, solo-skill or installer), trials and name. Long packed shards come first, so they start first.
    Also writes the plan to -OutPlan when given.
.EXAMPLE
    pwsh benchmarks\actions\plan-release.ps1 -Release v0.9.0 -MaxCredits 60000 -MaxParallel 40
.EXAMPLE
    pwsh benchmarks\actions\plan-release.ps1 -Release v0.9.0 -StandIn -MaxParallel 10
#>
param(
    [Parameter(Mandatory)][string]$Release,
    # A no-credit rehearsal with the harness's stand-in runner (run.ps1 -StandIn): no cap; it prints the paid estimate.
    [switch]$StandIn,
    # The credit cap the person starting the run approved. Required unless -StandIn.
    [double]$MaxCredits,
    # Jobs running at once across the general matrices (GitHub's own limit for the account also applies).
    [ValidateRange(1, 256)][int]$MaxParallel = 20,
    # Installer shards may run before the clean-PC check (G4, G5) works on hosted runners only in a stand-in rehearsal;
    # the workflow passes this once it provides that check.
    [switch]$InstallerCheckReady,
    [string]$OutPlan,
    # Where skill scenarios' task.json files are (tests point it elsewhere).
    [string]$TasksRoot,
    # Tests only: a run-config.json to plan from instead of the checkout's, and the tested commit instead of the tag's.
    [string]$ConfigPath,
    [string]$Commit
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
Import-Module (Join-Path $repo 'benchmarks\runner\lib\RunPlan.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'Credits.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'Refusals.psm1') -Force
if ($Release -notmatch '^v\d+\.\d+\.\d+$') { throw "The release must be a tag like v0.9.0, not '$Release'." }
if (-not $StandIn -and -not $PSBoundParameters.ContainsKey('MaxCredits')) { throw '-MaxCredits is required for a run that spends credits.' }
$config = Get-Content -Raw ($ConfigPath ? $ConfigPath : (Join-Path $repo 'benchmarks\runner\run-config.json')) | ConvertFrom-Json

# The same arguments run.ps1 passes in a release on hosted runners, so every job computes this plan.
$commit = $Commit ? $Commit : (& git -C $repo rev-parse --verify --quiet "refs/tags/$Release^{commit}" 2>$null)
if (-not $commit) { throw "Tag $Release doesn't exist in this checkout." }
$runId = $StandIn ? "$Release-standin" : $Release
$planArgs = @{ Config = $config; RunId = $runId; Release = $runId; Mode = 'release'; Commit = "$commit".Trim(); HarnessCommit = (& git -C $repo rev-parse HEAD).Trim(); Lane = 'hosted' }
if ($StandIn) { $planArgs.StandIn = $true }
$plan = New-RunPlan @planArgs

# --- Refusals ------------------------------------------------------------------------------------------------
$skill = @($plan.rows | Where-Object { $config.tracks.($_.track).runner -eq 'tasks' })
$skillScenarios = @($skill | ForEach-Object scenario | Select-Object -Unique)
if ($skillScenarios) {
    $private = @(Get-PrivateScenarios -Scenario $skillScenarios -TasksRoot ($TasksRoot ? $TasksRoot : (Join-Path $repo 'benchmarks\tasks\tasks')))
    if ($private) { throw "The release plan holds $($private -join ', '), marked privateUntilRelease. This workflow's logs and artifacts are public, so it never runs a hidden scenario." }
    $refusal = Get-TasksHarnessRefusal -RepoRoot $repo -Scenario $skillScenarios -Setup @($skill | ForEach-Object setup | Select-Object -Unique) -Model @($skill | ForEach-Object model | Select-Object -Unique)
    # A stand-in runs no agent, so the tasks harness never sees its rows; a paid release must pass its rules.
    if ($refusal -and $StandIn) { Write-Warning "A paid release would be refused now. The tasks harness says: $refusal" }
    elseif ($refusal) { throw "The tasks harness refuses the release's skill scenarios: $refusal" }
}
$installerShards = @(for ($i = 1; $i -le $plan.shards; $i++) { if ($plan.shardKinds[$i - 1] -eq 'installer') { $i } })
if ($installerShards -and -not $StandIn -and -not $InstallerCheckReady) {
    throw "$($installerShards.Count) installer shards ($(@($config.hosted.installerScenarios) -join ', ')) need the clean-PC check (G4, G5), which this workflow doesn't provide yet. Their trials would spend credits and end as harness errors."
}

# --- Credits -------------------------------------------------------------------------------------------------
# A stand-in rehearsal prices the plan too, so a trial with no price stops the rehearsal rather than the paid run,
# and the rehearsal shows the cap the paid run needs.
$credits = Get-CreditTable
$estimate = [Math]::Round(($plan.rows | ForEach-Object { Get-TrialCredits -Table $credits -Track $_.track -Scenario $_.scenario -Model $_.model -Setup $_.setup -WithJudge } | Measure-Object -Sum).Sum)
if (-not $StandIn -and $estimate -gt $MaxCredits) { throw "The estimate ($estimate credits for $($plan.rows.Count) trials, judge included) is over max_credits ($MaxCredits). Enter the cap you got approved as max_credits." }

# --- Matrices ------------------------------------------------------------------------------------------------
$rowsOf = @{}; foreach ($r in $plan.rows) { if (-not $rowsOf.ContainsKey($r.shard)) { $rowsOf[$r.shard] = [System.Collections.Generic.List[object]]::new() }; $rowsOf[$r.shard].Add($r) }
$entries = for ($i = 1; $i -le $plan.shards; $i++) {
    $kind = $plan.shardKinds[$i - 1]
    $rows = @($rowsOf[$i])
    $name = if ($kind -eq 'packed') { "shard $i of $($plan.shards): $($rows.Count) trials" } else { $r = $rows[0]; "shard $i of $($plan.shards): $($r.scenario) $($r.model) $($r.setup) #$($r.trial)$($r.copy -gt 1 ? " copy $($r.copy)" : '')" }
    [ordered]@{ shard = $i; of = $plan.shards; kind = $kind; trials = $rows.Count; name = $name }
}
$general = @($entries | Where-Object { $_.kind -ne 'installer' })
$installer = @($entries | Where-Object { $_.kind -eq 'installer' })
$maxGeneral = 3
if ($general.Count -gt 256 * $maxGeneral) { throw "$($general.Count) shards; the workflow's $maxGeneral general matrices hold at most $(256 * $maxGeneral)." }
if ($installer.Count -gt 256) { throw "$($installer.Count) installer shards; one matrix holds at most 256." }
$chunks = @(for ($c = 0; $c -lt $maxGeneral; $c++) { , @($general | Select-Object -Skip (256 * $c) -First 256) })
$used = @($chunks | Where-Object { $_.Count }).Count
# max-parallel is per matrix, so the matrices share max_parallel: installer shards get at most a third of it (and at
# most hosted.installerParallel), the general matrices split the rest.
$installerParallel = $installer.Count ? [Math]::Min([int]$config.hosted.installerParallel, [Math]::Max(1, [int][Math]::Floor($MaxParallel / 3))) : 0
$perMatrix = [Math]::Max(1, [int][Math]::Ceiling([Math]::Max(1, $MaxParallel - $installerParallel) / [Math]::Max(1, $used)))
$out = [ordered]@{ run_id = $runId; plan_hash = $plan.planHash; shards = $plan.shards; estimate = $estimate }
for ($c = 0; $c -lt $maxGeneral; $c++) {
    $out["general_$($c + 1)"] = $chunks[$c].Count ? (@{ include = $chunks[$c] } | ConvertTo-Json -Depth 4 -Compress) : ''
    $out["parallel_$($c + 1)"] = $perMatrix
}
$out.installer = $installer.Count ? (@{ include = $installer } | ConvertTo-Json -Depth 4 -Compress) : ''
$out.parallel_installer = [Math]::Max(1, $installerParallel)

if ($OutPlan) { $plan | ConvertTo-Json -Depth 8 | Set-Content $OutPlan -Encoding utf8NoBOM }
if ($env:GITHUB_OUTPUT) { foreach ($k in $out.Keys) { "$k=$($out[$k])" | Add-Content $env:GITHUB_OUTPUT } }

$packedMinutes = @(for ($i = 1; $i -le $plan.shards; $i++) { if ($plan.shardKinds[$i - 1] -eq 'packed') { $plan.shardMinutes[$i - 1] } })
$byKind = $entries | Group-Object { $_.kind } | ForEach-Object { "$($_.Count) $($_.Name)" }
$summary = @(
    "Release $runId on GitHub-hosted runners: $($plan.rows.Count) trials in $($plan.shards) shards ($($byKind -join ', ')), plan $($plan.planHash)."
    $packedMinutes ? "Packed shards: $([Math]::Round(($packedMinutes | Measure-Object -Average).Average)) expected minutes on average, at most $(($packedMinutes | Measure-Object -Maximum).Maximum) (box times; the job limit is 360)." : $null
    $StandIn ? "Stand-in rehearsal: no agent, no credits. A paid run of this plan needs max_credits of at least $estimate (judge included)." : "About $estimate credits, judge included (cap $MaxCredits)."
    "At once: $perMatrix per general matrix ($used in use), $($out.parallel_installer) installer shards."
) | Where-Object { $_ }
if ($env:GITHUB_STEP_SUMMARY) { $summary | Add-Content $env:GITHUB_STEP_SUMMARY }
$summary | ForEach-Object { Write-Host $_ }
# The tasks harness check leaves its exit code behind; the plan itself succeeded.
exit 0

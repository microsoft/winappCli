<#
.SYNOPSIS
  Stages one complete release run for the `benchmark-data` branch and (only with -OpenPr) opens the pull request
  that publishes it.
.DESCRIPTION
  Input is the release folder collect.ps1 writes: plan.json, manifest.json, interventions.log and trials\<track>\.
  The script refuses anything that isn't publishable: a development run, an incomplete run, a manifest that
  doesn't match its trial files, trial files that fail the schema, or a method version not in method-changes.json.
  It recomputes completeness itself (runner\integrity.mjs) rather than trusting manifest.json.

  Without -OpenPr it never touches git or GitHub: it stages releases\<release>\ under -OutDir and prints a summary.
  With -OpenPr it also requires a clean checkout and the tag to point at the tested commit, then pushes `results/<release>` and opens a
  pull request into `benchmark-data` (never `main`). The merge is the publish. See benchmarks\RESULTS-FORMAT.md.
.EXAMPLE
  pwsh benchmarks\publish-results.ps1 -Path C:\winapp-bench\collected\v0.8.0            # preview
.EXAMPLE
  pwsh benchmarks\publish-results.ps1 -Path C:\winapp-bench\collected\v0.8.0 -OpenPr    # release owner
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Path,
    [string]$OutDir = (Join-Path ([IO.Path]::GetTempPath()) "winapp-bench-publish-$PID"),
    [switch]$OpenPr,
    [string]$DataBranch = 'benchmark-data',
    # Previews only (tests): check plan.json against this run-config.json instead of the release commit's.
    [string]$PlanConfig
)

$ErrorActionPreference = 'Stop'
$repoRoot = (& git -C $PSScriptRoot rev-parse --show-toplevel).Trim()
$src = [IO.Path]::GetFullPath($Path)
if (-not (Test-Path -LiteralPath (Join-Path $src 'plan.json'))) { throw "$src has no plan.json. Point -Path at the release folder collect.ps1 wrote." }

# 1. Publishable at all? Same rules as the box, collect.ps1 and the site build (runner\integrity.mjs).
$methodVersions = @((Get-Content -Raw (Join-Path $PSScriptRoot 'dashboard\method-changes.json') | ConvertFrom-Json) | ForEach-Object { $_.PSObject.Properties['methodVersion']?.Value } | Where-Object { $_ })
$problems = [System.Collections.Generic.List[string]]::new()
$plan = Get-Content -Raw (Join-Path $src 'plan.json') | ConvertFrom-Json
if ($plan.PSObject.Properties['standIn'] -and $plan.standIn) { $problems.Add("$($plan.runId) is a stand-in rehearsal: its trials came from the harness's stand-in runner, not an agent. It is never published.") }
if ($plan.methodVersion -notin $methodVersions) { $problems.Add("Method version $($plan.methodVersion) is not in dashboard\method-changes.json; record what changed before publishing.") }
# plan.json must be exactly the plan the run's harness commit (its run-config.json) gives, so no trial or cell can be
# dropped from the plan (and its trial files) after the run.
if ($PlanConfig -and $OpenPr) { throw '-PlanConfig is for previews only; the data pull request always checks the plan against the harness commit.' }
$harness = $plan.PSObject.Properties['harnessCommit'] ? $plan.harnessCommit : $plan.commit
$configText = $PlanConfig ? (Get-Content -Raw $PlanConfig) : ((& git -C $repoRoot show "${harness}:benchmarks/runner/run-config.json" 2>$null) -join "`n")
# Completeness uses the thresholds in the same run-config.json, not this checkout's, so a later change to them can't
# turn an old run complete or incomplete.
$integrityArgs = @('--release-folder', $src)
$policyFile = Join-Path ([IO.Path]::GetTempPath()) "winapp-bench-policy-$PID.json"
if ($configText) { Set-Content -LiteralPath $policyFile -Value $configText -Encoding utf8; $integrityArgs += @('--policy', $policyFile) }
try { $check = (& node (Join-Path $PSScriptRoot 'runner\integrity.mjs') @integrityArgs) -join "`n" | ConvertFrom-Json }
finally { Remove-Item -LiteralPath $policyFile -ErrorAction SilentlyContinue }
foreach ($p in @($check.problems)) { $problems.Add($p) }
if (-not $configText) { $problems.Add("Can't check plan.json against run-config.json at harness commit $($harness.Substring(0, 9)): that commit isn't in this clone. Run git fetch and try again.") }
else {
    Import-Module (Join-Path $PSScriptRoot 'runner\lib\RunPlan.psm1') -Force
    $laneArgs = @{}
    if ($plan.PSObject.Properties['lane'] -and $plan.lane -ne 'boxes') { $laneArgs.Lane = $plan.lane }
    if ($plan.PSObject.Properties['standIn'] -and $plan.standIn) { $laneArgs.StandIn = $true }
    $expected = New-RunPlan -Config ($configText | ConvertFrom-Json) -RunId $plan.runId -Release $plan.release -Mode $plan.mode -Commit $plan.commit -HarnessCommit $harness @laneArgs
    $keyOf = { param($r) '{0}|{1}' -f (Get-RowKey $r), $r.shard }
    $want = @($expected.rows | ForEach-Object { & $keyOf $_ }) -join "`n"
    $have = @($plan.rows | ForEach-Object { & $keyOf $_ }) -join "`n"
    if ($expected.planHash -ne $plan.planHash -or $want -ne $have) { $problems.Add("plan.json isn't the plan run-config.json gives for $($plan.release) with harness $($harness.Substring(0, 9)); trials may have been added or removed after the run.") }
}
& (Get-Process -Id $PID).Path -NoProfile -File (Join-Path $PSScriptRoot 'validate-results.ps1') -Path (Join-Path $src 'trials') *> $null
if ($LASTEXITCODE) { $problems.Add('Some trial files fail validate-results.ps1.') }
if ($problems.Count) {
    Write-Host "Not publishable ($src):" -ForegroundColor Red
    foreach ($p in $problems) { Write-Host "  - $p" -ForegroundColor Red }
    exit 1
}
$release = $plan.release; $commit = $plan.commit
if ($release -notmatch '^v\d+\.\d+\.\d+$') { throw "Release '$release' is not a vX.Y.Z tag." }

# 2. Stage releases\<release>\. The staging folder must never hold the source, so a preview can't overwrite it.
$stage = Join-Path ([IO.Path]::GetFullPath($OutDir)) "releases\$release"
if ($src.TrimEnd('\').StartsWith($stage.TrimEnd('\'), [StringComparison]::OrdinalIgnoreCase) -or $stage.TrimEnd('\').StartsWith($src.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw "-OutDir '$OutDir' overlaps the results being read ($src). Choose a different -OutDir."
}
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage -Force | Out-Null
foreach ($f in 'plan.json', 'manifest.json', 'interventions.log') { if (Test-Path (Join-Path $src $f)) { Copy-Item (Join-Path $src $f) $stage } }
Copy-Item (Join-Path $src 'trials') $stage -Recurse

# 3. index.json: one row per trial, so a reader loads one file instead of hundreds.
$trials = @(Get-ChildItem (Join-Path $stage 'trials') -Recurse -Filter *.json -File | ForEach-Object {
        $t = Get-Content -Raw $_.FullName | ConvertFrom-Json
        [ordered]@{
            file = [IO.Path]::GetRelativePath($stage, $_.FullName).Replace('\', '/')
            planRow = $t.planRow; track = $t.track; scenario = $t.scenario; set = $t.set; setup = $t.setup; model = $t.model; trial = $t.trial; copy = $t.copy
            outcome = $t.outcome; passed = $t.passed; improvements = $t.improvements; attempt = $t.attempt
            nanoAiu = $t.usage.nanoAiu; judgeNanoAiu = $t.usage.PSObject.Properties['judgeNanoAiu']?.Value; wallClockMs = $t.usage.wallClockMs; box = $t.machine.box
        }
    } | Sort-Object { $_.planRow })
[ordered]@{
    schemaVersion = 2; release = $release; commit = $commit; runId = $plan.runId; planHash = $plan.planHash; methodVersion = $plan.methodVersion
    generatedAt = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ'); trialCount = $trials.Count; trials = $trials
} | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $stage 'index.json') -Encoding utf8NoBOM

Write-Host "Staged release $release ($($check.result.planned) planned, $($check.result.valid) valid, $($check.result.agentFailures) agent failures, $($check.result.harnessErrors) harness errors) measured on $($commit.Substring(0, 9))."
Write-Host "Folder: $stage"
if (-not $OpenPr) { Write-Host 'Preview only. Nothing was pushed. Use -OpenPr to open the data pull request.'; return }

# 4. Guards for the one run that becomes public.
if (@(& git -C $repoRoot status --porcelain --untracked-files=no).Count) { throw 'The working tree has uncommitted changes. Publish from a clean checkout.' }
$tagCommit = (& git -C $repoRoot rev-parse --verify --quiet "refs/tags/$release^{commit}" 2>$null)
if (-not $tagCommit -or $tagCommit.Trim() -ne $commit) { throw "Tag $release does not point at $($commit.Substring(0, 9))." }

# 5. Branch off benchmark-data, add the folder, open the PR.
& git -C $repoRoot fetch origin $DataBranch 2>&1 | Out-Null
if ($LASTEXITCODE -ne 0) { throw "origin/$DataBranch does not exist. A maintainer must create it first (see RESULTS-FORMAT.md)." }
if (& git -C $repoRoot ls-tree --name-only "origin/$DataBranch" "releases/$release/") { throw "$release is already on $DataBranch. Published releases are never overwritten; publish a correction as $release-r2." }
$branch = "results/$release"
$wt = Join-Path ([IO.Path]::GetTempPath()) "winapp-bench-wt-$PID"
& git -C $repoRoot worktree add -b $branch $wt "origin/$DataBranch" | Out-Null
try {
    New-Item -ItemType Directory -Force (Join-Path $wt 'releases') | Out-Null
    Copy-Item -LiteralPath $stage -Destination (Join-Path $wt "releases\$release") -Recurse
    & git -C $wt add -- "releases/$release"
    & git -C $wt commit -q -m "Add benchmark results for $release" -m "Measured on $commit." -m 'Co-authored-by: Copilot App <223556219+Copilot@users.noreply.github.com>'
    & git -C $wt push -u origin $branch
    if ($LASTEXITCODE -ne 0) { throw "Could not push $branch." }
    $body = "Results for $release, measured on ``$commit``: $($check.result.planned) planned trials, $($check.result.valid) valid, $($check.result.agentFailures) agent failures, $($check.result.harnessErrors) harness errors after retries, 0 missing. Every check passed (complete run, one set of versions, release mode, boxes match runner-profile.json). Merging publishes them. A second person who didn't run the benchmark should review manifest.json and interventions.log."
    & gh pr create --base $DataBranch --head $branch --title "Benchmark results for $release" --body $body
    if ($LASTEXITCODE -ne 0) { throw 'gh pr create failed; the results branch was pushed but no pull request was opened.' }
}
finally {
    & git -C $repoRoot worktree remove --force $wt
}

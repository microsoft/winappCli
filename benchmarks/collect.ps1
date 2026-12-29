#Requires -Version 7.4
<#
.SYNOPSIS
    Combines the shard zips of one run into one release folder, checks it is complete, and (release runs only)
    hands it to publish-results.ps1. See benchmarks\RUNBOOK.md.
.EXAMPLE
    pwsh benchmarks\collect.ps1 -Release v0.8.0                # combine and check; preview the publish
.EXAMPLE
    pwsh benchmarks\collect.ps1 -Release v0.8.0 -OpenPr        # also open the data pull request
.EXAMPLE
    pwsh benchmarks\collect.ps1 -Dev -Label smoke -From C:\zips # a dev run: combined and checked, never published
#>
[CmdletBinding(DefaultParameterSetName = 'Release')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Release')][string]$Release,
    [Parameter(Mandatory, ParameterSetName = 'Dev')][switch]$Dev,
    [Parameter(Mandatory, ParameterSetName = 'Dev')][string]$Label,
    # Folder holding the shard zips. Default: the control folder's outbox from box.json, else <BenchHome>\out.
    [string]$From,
    [string]$Out,
    [Parameter(ParameterSetName = 'Release')][switch]$OpenPr,
    [string]$BenchHome = ($env:WINAPP_BENCH_HOME ? $env:WINAPP_BENCH_HOME : 'C:\winapp-bench')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$collectStarted = Get-Date
Import-Module (Join-Path $PSScriptRoot 'runner\lib\RunPlan.psm1') -Force
$runId = $Dev ? "dev-$Label" : $Release
if (-not $From) {
    $boxPath = Join-Path $BenchHome 'box.json'
    $box = (Test-Path $boxPath) ? (Get-Content -Raw $boxPath | ConvertFrom-Json) : $null
    $From = ($box -and $box.PSObject.Properties['controlDir'] -and $box.controlDir) ? (Join-Path $box.controlDir 'outbox') : (Join-Path $BenchHome 'out')
}
if (-not $Out) { $Out = Join-Path $BenchHome 'collected' }
if (-not (Test-Path $From)) { throw "No folder $From. Pass -From with the folder that holds the shard zips." }

# --- Every shard, exactly once ---------------------------------------------------------------------------------
$zips = @(Get-ChildItem $From -Filter "$runId-shard-*-of-*.zip" -File)
if (-not $zips) { throw "No shard zips for $runId in $From (expected names like $runId-shard-1-of-4.zip)." }
$parsed = foreach ($z in $zips) {
    if ($z.Name -notmatch "^$([regex]::Escape($runId))-shard-(\d+)-of-(\d+)\.zip$") { throw "Unexpected file name $($z.Name)." }
    [pscustomobject]@{ Zip = $z.FullName; Shard = [int]$Matches[1]; Of = [int]$Matches[2] }
}
$of = @($parsed.Of | Select-Object -Unique)
if ($of.Count -ne 1) { throw "The zips disagree on the number of boxes ($($of -join ', ')); they come from different runs." }
$of = $of[0]
$missingShards = @(1..$of | Where-Object { $_ -notin $parsed.Shard })
if ($missingShards) { throw "Shard(s) $($missingShards -join ', ') of $of are missing from $From. A run is only complete with every box's zip." }
if (@($parsed.Shard | Group-Object | Where-Object Count -gt 1)) { throw 'The same shard appears twice.' }

$dest = Join-Path $Out $runId
# The output folder is deleted and rebuilt, so it must never hold the zips being collected.
$fromFull = [IO.Path]::GetFullPath($From).TrimEnd('\') + '\'; $destFull = [IO.Path]::GetFullPath($dest).TrimEnd('\') + '\'
if ($fromFull.StartsWith($destFull, [StringComparison]::OrdinalIgnoreCase)) { throw "The shard zips are in $From, inside the output folder $dest, which collect.ps1 deletes and rebuilds. Move the zips elsewhere or pass a different -Out." }
if (Test-Path $dest) { Remove-Item $dest -Recurse -Force }
$work = Join-Path $dest '.shards'
New-Item -ItemType Directory -Force (Join-Path $dest 'trials'), $work | Out-Null
$shards = foreach ($p in $parsed | Sort-Object Shard) {
    $dir = Join-Path $work "shard-$($p.Shard)"
    Expand-Archive -LiteralPath $p.Zip -DestinationPath $dir
    $plan = Get-Content -Raw (Join-Path $dir 'plan.json') | ConvertFrom-Json
    $sm = (Test-Path (Join-Path $dir 'shard-manifest.json')) ? (Get-Content -Raw (Join-Path $dir 'shard-manifest.json') | ConvertFrom-Json) : $null
    $pf = (Test-Path (Join-Path $dir 'preflight.json')) ? (Get-Content -Raw (Join-Path $dir 'preflight.json') | ConvertFrom-Json) : $null
    [pscustomobject]@{ Shard = $p.Shard; Dir = $dir; Plan = $plan; Manifest = $sm; Preflight = $pf }
}
$hashes = @($shards | ForEach-Object { $_.Plan.planHash } | Select-Object -Unique)
if ($hashes.Count -ne 1) { throw "The boxes ran different plans ($($hashes.Count) plan hashes). Every box must start the same run from the same commit." }
$plan = $shards[0].Plan
if ($plan.runId -ne $runId) { throw "The zips are for run $($plan.runId), not $runId." }

# --- Merge ---------------------------------------------------------------------------------------------------
$seen = @{}
foreach ($s in $shards) {
    foreach ($f in Get-ChildItem (Join-Path $s.Dir 'trials') -Recurse -Filter *.json -File) {
        $rel = [System.IO.Path]::GetRelativePath((Join-Path $s.Dir 'trials'), $f.FullName)
        if ($seen.ContainsKey($rel)) { throw "Trial $rel came from shard $($seen[$rel]) and shard $($s.Shard)." }
        $seen[$rel] = $s.Shard
        $target = Join-Path $dest "trials\$rel"
        New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
        Copy-Item $f.FullName $target
    }
}
Copy-Item (Join-Path $shards[0].Dir 'plan.json') (Join-Path $dest 'plan.json')
$log = foreach ($s in $shards) {
    $l = Join-Path $s.Dir 'interventions.log'
    if (Test-Path $l) { Get-Content $l | ForEach-Object { "shard $($s.Shard) ($($s.Manifest ? $s.Manifest.box : '?')): $_" } }
}
Set-Content (Join-Path $dest 'interventions.log') ($log ?? @()) -Encoding utf8NoBOM

# --- Check the whole run -------------------------------------------------------------------------------------
$verdict = (& node (Join-Path $PSScriptRoot 'runner\integrity.mjs') --plan (Join-Path $dest 'plan.json') --trials (Join-Path $dest 'trials')) -join "`n" | ConvertFrom-Json -AsHashtable
& (Get-Process -Id $PID).Path -NoProfile -File (Join-Path $PSScriptRoot 'validate-results.ps1') -Path (Join-Path $dest 'trials') *> (Join-Path $dest 'validate.log')
$schemaOk = $LASTEXITCODE -eq 0
if (-not $schemaOk) { $verdict.verdict = 'incomplete'; $verdict.problems = @($verdict.problems) + "Some trial files fail the schema checks; see validate.log." }
$manifest = [ordered]@{
    schemaVersion = 1
    runId         = $runId
    release       = $plan.release
    mode          = $plan.mode
    commit        = $plan.commit
    methodVersion = $plan.methodVersion
    collectedAt   = (Get-Date).ToUniversalTime().ToString('o')
    interventions = @($log).Count
    shards        = @($shards | ForEach-Object { [ordered]@{ shard = $_.Shard; box = $_.Manifest ? $_.Manifest.box : $null; verdict = $_.Manifest ? $_.Manifest.verdict : $null; timing = ($_.Manifest -and $_.Manifest.PSObject.Properties['timing']) ? $_.Manifest.timing : $null
                machine = $_.Preflight ? $_.Preflight.machine : $null; preflightWarnings = $_.Preflight ? @($_.Preflight.warnings) : @() } })
}
foreach ($k in $verdict.Keys) { $manifest[$k] = $verdict[$k] }
# How long the whole run took: from the first box's first start to the last box's finish. The slowest box sets it.
$shardTimes = @($shards | Where-Object { $_.Manifest -and $_.Manifest.PSObject.Properties['timing'] -and $_.Manifest.timing.firstStartedAt })
$runStart = @($shardTimes | ForEach-Object { ([datetime]$_.Manifest.timing.firstStartedAt).ToUniversalTime() } | Sort-Object | Select-Object -First 1)
$runEnd = @($shards | Where-Object { $_.Manifest -and $_.Manifest.PSObject.Properties['finishedAt'] } | ForEach-Object { ([datetime]$_.Manifest.finishedAt).ToUniversalTime() } | Sort-Object | Select-Object -Last 1)
$manifest.timing = [ordered]@{
    runStartedAt   = $runStart ? $runStart[0].ToString('o') : $null
    runFinishedAt  = $runEnd ? $runEnd[0].ToString('o') : $null
    runWallHours   = ($runStart -and $runEnd) ? [Math]::Round(($runEnd[0] - $runStart[0]).TotalHours, 2) : $null
    collectSeconds = [Math]::Round(((Get-Date) - $collectStarted).TotalSeconds, 1)
}
# Checks not measured because of what the agent built, per setup and model, recounted from the merged trials.
$manifest.notMeasured = @(Get-NotMeasuredCounts -Trials @(Get-ChildItem (Join-Path $dest 'trials') -Recurse -Filter *.json -File | ForEach-Object { Get-Content -Raw $_.FullName | ConvertFrom-Json }))
$manifest | ConvertTo-Json -Depth 10 | Set-Content (Join-Path $dest 'manifest.json') -Encoding utf8NoBOM
Remove-Item $work -Recurse -Force

Write-Host "Run $runId ($($plan.mode)), $of box(es): $($verdict.planned) planned, $($verdict.valid) valid, $($verdict.agentFailures) agent failures, $($verdict.harnessErrors) harness errors, $($verdict.missing) missing, $($verdict.retriedTrials) retried."
Write-Host "Folder: $dest"
foreach ($n in $manifest.notMeasured) { Write-Host "Not measured: $($n.check) in $($n.trials) trial(s) of $($n.setup) / $($n.model)." -ForegroundColor Yellow }
if ($verdict.verdict -ne 'complete') {
    Write-Host "Incomplete. Kept for debugging; it can't be published:" -ForegroundColor Red
    foreach ($p in $verdict.problems) { Write-Host "  - $p" -ForegroundColor Red }
    exit 1
}
Write-Host 'Complete.' -ForegroundColor Green
if ($plan.mode -ne 'release') { Write-Host 'Development run: results stay local. Build a private dashboard with benchmarks\dashboard\build.mjs.'; exit 0 }
if ($plan.PSObject.Properties['standIn'] -and $plan.standIn) { Write-Host "Stand-in rehearsal: no agent ran, so $runId is never published. Build a private dashboard with benchmarks\dashboard\build.mjs."; exit 0 }
$publish = @('-NoProfile', '-File', (Join-Path $PSScriptRoot 'publish-results.ps1'), '-Path', $dest)
if ($OpenPr) { $publish += '-OpenPr' }
& (Get-Process -Id $PID).Path @publish
exit $LASTEXITCODE

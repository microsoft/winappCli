#Requires -Version 7.4
<#
.SYNOPSIS
    The checker review for checkpoint 3 scenarios: an independent agent reviews every checker, a person reviews a
    random ~20% plus every one the agent flagged, and wave 1 only uses scenarios that passed. See CHECKER-REVIEW.md.
.EXAMPLE
    pwsh benchmarks\tasks\review.ps1 status
.EXAMPLE
    pwsh benchmarks\tasks\review.ps1 record-agent -Task identity-toast-click -Verdict ok -Reviewer gpt-6.1-sol -Notes 'Checker reads the toast from the action center'
.EXAMPLE
    pwsh benchmarks\tasks\review.ps1 draw
.EXAMPLE
    pwsh benchmarks\tasks\review.ps1 record-human -Task identity-toast-click -Verdict ok -By jaylyn
.EXAMPLE
    pwsh benchmarks\tasks\review.ps1 record-limit -Task find-ui-title-bar -By jaylyn -Notes 'Third round; accepted after checker validation passed (reports\box-4-validate-x.md)'
.EXAMPLE
    pwsh benchmarks\tasks\review.ps1 gate
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory, Position = 0)][ValidateSet('status', 'record-agent', 'draw', 'record-human', 'record-limit', 'gate')][string]$Action,
    [string]$Task,
    [ValidateSet('ok', 'flagged', 'reject')][string]$Verdict,
    # The model that reviewed (record-agent), or who reviewed (record-human).
    [string]$Reviewer, [string]$By,
    [string[]]$Notes = @(),
    # Share of agent-approved scenarios a person reviews; flagged ones are always reviewed.
    [double]$Ratio = 0.2,
    [int]$Seed,
    [string]$Root = (Join-Path $PSScriptRoot 'tasks'),
    [string]$SamplePath = (Join-Path $PSScriptRoot 'review-sample.json')
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot 'lib\TaskBench.psm1') -Force

$scenarios = @(Get-TaskDefinitions -Root $Root | Where-Object Scenario)
$sampled = @((Test-Path $SamplePath) ? @((Get-Content -Raw $SamplePath | ConvertFrom-Json).sampled) : @())

function Get-One([string]$Id) {
    $t = $scenarios | Where-Object Id -eq $Id
    if (-not $t) { throw "No checkpoint 3 scenario named '$Id' (a task with a ""scenario"" block in task.json)." }
    return $t
}

function Save-Review([object]$T, [string]$Who, [hashtable]$Entry) {
    $path = Join-Path $T.Path 'task.json'
    $j = Get-Content -Raw $path | ConvertFrom-Json -AsHashtable
    if (-not $j.scenario.Contains('review') -or -not $j.scenario.review) { $j.scenario.review = [ordered]@{} }
    $j.scenario.review[$Who] = $Entry
    $j | ConvertTo-Json -Depth 12 | Set-Content $path -Encoding utf8NoBOM
}

switch ($Action) {
    'status' {
        $rows = foreach ($t in $scenarios) {
            $s = Get-ScenarioReviewStatus -Task $t -Sampled $sampled
            [pscustomobject]@{ Scenario = $t.Id; Skill = $t.Skill; Role = $t.Scenario.role; Wave = $t.Scenario.wave; Review = $s.Status; Why = $s.Reason }
        }
        $rows | Format-Table -AutoSize | Out-Host
        $rows | Group-Object Review | ForEach-Object { Write-Host ("{0,-12} {1}" -f $_.Name, $_.Count) }
    }
    'record-agent' {
        if (-not $Task -or $Verdict -notin 'ok', 'flagged' -or -not $Reviewer) { throw 'record-agent needs -Task, -Verdict ok|flagged and -Reviewer (the reviewing model).' }
        $t = Get-One $Task
        Save-Review $t 'agent' ([ordered]@{ reviewer = $Reviewer; at = (Get-Date).ToUniversalTime().ToString('o'); verdict = $Verdict; notes = @($Notes); checkerHash = (Get-CheckerHash $t) })
        Write-Host "Recorded the agent review of $Task ($Verdict)."
    }
    'draw' {
        # Drawn once from the scenarios the agent approved, with a recorded seed, so anyone can repeat the draw.
        if (Test-Path $SamplePath) { throw "A sample was already drawn ($SamplePath). Delete it only if the scenario list changed, and say why in the PR." }
        $pool = @($scenarios | Where-Object { (Get-ScenarioReviewStatus -Task $_).Status -eq 'ok' } | ForEach-Object Id | Sort-Object)
        $flagged = @($scenarios | Where-Object { (Get-ScenarioReviewStatus -Task $_).Status -eq 'needs-human' } | ForEach-Object Id | Sort-Object)
        $missing = @($scenarios | Where-Object { (Get-ScenarioReviewStatus -Task $_).Status -in 'missing', 'stale' } | ForEach-Object Id)
        if ($missing) { throw "Every scenario needs a current agent review before the draw. Missing or stale: $($missing -join ', ')." }
        if (-not $PSBoundParameters.ContainsKey('Seed')) { $Seed = [System.Security.Cryptography.RandomNumberGenerator]::GetInt32([int]::MaxValue) }
        $rng = [System.Random]::new($Seed)
        $count = [Math]::Ceiling($pool.Count * $Ratio)
        $pick = @($pool | Sort-Object { $rng.Next() } | Select-Object -First $count | Sort-Object)
        $commit = (& git -C $PSScriptRoot rev-parse HEAD 2>$null)
        [ordered]@{ at = (Get-Date).ToUniversalTime().ToString('o'); commit = $commit; seed = $Seed; ratio = $Ratio; pool = $pool.Count; sampled = $pick; flagged = $flagged } |
            ConvertTo-Json -Depth 4 | Set-Content $SamplePath -Encoding utf8NoBOM
        Write-Host "A person reviews $($pick.Count + $flagged.Count) scenario(s): $($pick.Count) drawn at random (seed $Seed) and $($flagged.Count) the agent flagged."
        $pick + $flagged | ForEach-Object { Write-Host "  $_" }
    }
    'record-human' {
        if (-not $Task -or $Verdict -notin 'ok', 'reject' -or -not $By) { throw 'record-human needs -Task, -Verdict ok|reject and -By (who reviewed).' }
        $t = Get-One $Task
        Save-Review $t 'human' ([ordered]@{ by = $By; at = (Get-Date).ToUniversalTime().ToString('o'); verdict = $Verdict; notes = ($Notes -join ' '); checkerHash = (Get-CheckerHash $t) })
        Write-Host "Recorded $By's review of $Task ($Verdict)."
    }
    'record-limit' {
        # The review-round limit was reached: the owner accepts the current checker after checker validation, with no further agent review.
        if (-not $Task -or -not $By -or -not $Notes) { throw 'record-limit needs -Task, -By (who decided) and -Notes (which validation passed).' }
        $t = Get-One $Task
        Save-Review $t 'roundLimit' ([ordered]@{ by = $By; at = (Get-Date).ToUniversalTime().ToString('o'); notes = ($Notes -join ' '); checkerHash = (Get-CheckerHash $t) })
        Write-Host "Recorded that the review-round limit was reached for $Task (accepted by $By)."
    }
    'gate' {
        # Before wave 1: every scenario's checker review must be done and current.
        $bad = foreach ($t in $scenarios) { $s = Get-ScenarioReviewStatus -Task $t -Sampled $sampled; if ($s.Status -ne 'ok') { "$($t.Id): $($s.Status) ($($s.Reason))" } }
        if (-not (Test-Path $SamplePath)) { $bad = @($bad) + 'No human-review sample has been drawn yet (review.ps1 draw).' }
        if ($bad) { Write-Host 'Checker review is not finished:' -ForegroundColor Red; $bad | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }; exit 1 }
        Write-Host "Checker review finished for all $($scenarios.Count) scenario(s)." -ForegroundColor Green
    }
}

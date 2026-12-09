#Requires -Version 7.4
<#
.SYNOPSIS
    Turns the benchmark workflow's inputs into a GitHub Actions matrix with one entry per trial, and refuses a run whose
    estimated credits exceed the cap a person approved.
.DESCRIPTION
    Each entry runs one trial on its own fresh runner: run.ps1 -Dev with one scenario, model and setup, and
    -Shard <trial>/<trials>, which gives every trial number its own shard (one block per trial in New-RunPlan).
    Prints the matrix and writes matrix= to GITHUB_OUTPUT.
.EXAMPLE
    pwsh benchmarks\actions\plan-matrix.ps1 -Track app-builds -Scenario calc -Model claude-sonnet-5.5 -Trials 3 -MaxCredits 900 -RunKey 12345
#>
param(
    [Parameter(Mandatory)][ValidateSet('app-builds', 'skill-scenarios')][string]$Track,
    [Parameter(Mandatory)][string[]]$Scenario,
    [Parameter(Mandatory)][string[]]$Model,
    [string[]]$Setup = @('barebones', 'cli-only', 'cli-plus-skills'),
    [ValidateRange(1, 10)][int]$Trials = 3,
    # The credit cap the person starting the run approved. The run refuses to start when the estimate is higher.
    [double]$MaxCredits,
    # A setup check that runs no agent (run.ps1 -PreflightOnly with no token): no credits, so no cap.
    [switch]$DryRun,
    # Makes run labels unique per workflow run (the run id).
    [Parameter(Mandatory)][string]$RunKey,
    # Where skill scenarios' task.json files are (tests point it elsewhere).
    [string]$TasksRoot
)
$ErrorActionPreference = 'Stop'
# `pwsh -File` passes "a,b" as one string; accept both forms.
foreach ($n in 'Scenario', 'Model', 'Setup') { Set-Variable $n @((Get-Variable $n -ValueOnly) | ForEach-Object { $_ -split ',' } | ForEach-Object Trim | Where-Object { $_ }) }
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$config = Get-Content -Raw (Join-Path $repo 'benchmarks\runner\run-config.json') | ConvertFrom-Json
Import-Module (Join-Path $PSScriptRoot 'Credits.psm1') -Force
$credits = Get-CreditTable
if (-not $DryRun -and -not $PSBoundParameters.ContainsKey('MaxCredits')) { throw '-MaxCredits is required for a run that spends credits.' }

$known = @($config.tracks.$Track.scenarios) + @($config.tracks.$Track.PSObject.Properties['candidates']?.Value)
foreach ($s in $Scenario) { if ($s -notin $known) { throw "Scenario '$s' is not in run-config.json for $Track." } }
foreach ($m in $Model) { if ($m -notin $config.models) { throw "Model '$m' is not in run-config.json." } }
foreach ($s in $Setup) { if ($s -notin $config.setups) { throw "Setup '$s' is not in run-config.json." } }
# The spelling run-config.json uses: names match there regardless of case, but prices and labels don't.
$Model = @(foreach ($m in $Model) { @($config.models | Where-Object { $_ -eq $m })[0] })
$Scenario = @(foreach ($s in $Scenario) { @($known | Where-Object { $_ -eq $s })[0] })
$Setup = @(foreach ($s in $Setup) { @($config.setups | Where-Object { $_ -eq $s })[0] })
$heldOut = $config.tracks.$Track.PSObject.Properties['heldOut']?.Value

# Hidden scenarios (scenario.privateUntilRelease in a skill scenario's task.json) stay private until the release run
# reveals them. This workflow runs in a public repository, where every log and artifact is public, so it never runs one.
if ($Track -eq 'skill-scenarios') {
    $private = @(foreach ($s in $Scenario) {
            $taskJson = Join-Path ($TasksRoot ? $TasksRoot : (Join-Path $repo 'benchmarks\tasks\tasks')) "$s\task.json"
            $scenarioInfo = (Test-Path $taskJson) ? (Get-Content -Raw $taskJson | ConvertFrom-Json).PSObject.Properties['scenario']?.Value : $null
            if ($scenarioInfo -and $scenarioInfo.PSObject.Properties['privateUntilRelease']?.Value -eq $true) { $s }
        })
    if ($private) { throw "$($private -join ', ') $(($private.Count -eq 1) ? 'is' : 'are') marked privateUntilRelease, and this workflow runs in a public repository. Run hidden scenarios on the boxes or in a private repository." }
    # The tasks harness's own rules for this selection (for example, no CLI + skills before the held-out draw), checked
    # now rather than in each paid job.
    $refusal = & (Get-Process -Id $PID).Path -NoProfile -Command {
        param($Script, $Task, $Configuration, $Model)
        try { & $Script -Plan -Task $Task -Configuration $Configuration -Model $Model *> $null } catch { $_.Exception.Message; exit 1 }
    } -args (Join-Path $repo 'benchmarks\tasks\run.ps1'), ($Scenario -join ','), ($Setup -join ','), ($Model -join ',')
    if ($LASTEXITCODE) { throw "The tasks harness refuses this selection: $(@($refusal) -join ' ')" }
}
# Scenarios whose installer check (G4, G5) runs on a second, clean runner (hosted runners have no Windows Sandbox). Their
# trial jobs hand the installer over (installer-handover.ps1); a job can do that once, so each such trial is its own job.
$installer = @(if ($Track -eq 'app-builds') { $Scenario | Where-Object { (Get-Content -Raw (Join-Path $repo "benchmarks\apps\scenarios\$_\scenario.md")) -match '(?m)^\s+installs_from_file:\s*true\s*$' } })

$entries = foreach ($s in $Scenario) { foreach ($m in $Model) { foreach ($st in $Setup) {
            # Dev runs never run skills on a held-out app, so nobody can tune the skills to it.
            if ($heldOut -and $s -in @($heldOut.scenarios) -and $st -in @($heldOut.devRunsSkipSetups)) { continue }
            foreach ($t in 1..$Trials) {
                $cell = ("$s-$m-$st" -replace '[^a-z0-9-]', '-').ToLowerInvariant()
                $e = [ordered]@{ scenario = $s; model = $m; setup = $st; trial = $t; label = "actions-$RunKey-$cell"; name = "$s $m $st #$t" }
                if ($s -in $installer) { $e.cleanPc = $true }
                $e
            } } } }
$entries = @($entries)
if (-not $entries.Count) { throw 'The inputs select no trials.' }
if ($entries.Count -gt 256) { throw "$($entries.Count) trials; a GitHub Actions matrix holds at most 256 jobs. Split the run." }
# Agent credits (a measured mean for the cell when there is one) plus the judge allowance; see credits-per-trial.json.
$estimate = [Math]::Round(($entries | ForEach-Object { Get-TrialCredits -Table $credits -Track $Track -Scenario $_.scenario -Model $_.model -Setup $_.setup -WithJudge } | Measure-Object -Sum).Sum)
if ($DryRun) {
    $estimate = 0
    Write-Host "$($entries.Count) jobs, dry run: setup checks only, no agent, no credits."
} else {
    Write-Host "$($entries.Count) trials, about $estimate credits including the judge (cap $MaxCredits)."
    if ($estimate -gt $MaxCredits) { throw "The estimate ($estimate credits) is over max_credits ($MaxCredits). Enter the cap you got approved as max_credits, or pick fewer trials." }
}

$matrix = @{ include = $entries } | ConvertTo-Json -Depth 4 -Compress
# Trials whose installer check runs on a clean runner get their own job group with a lower limit (workflow
# trial-installer), so jobs waiting for a clean runner can never hold every runner the account may start.
$installerEntries = @($entries | Where-Object { $_.Contains('cleanPc') })
$otherEntries = @($entries | Where-Object { -not $_.Contains('cleanPc') })
if ($env:GITHUB_OUTPUT) {
    "matrix=$matrix" | Add-Content $env:GITHUB_OUTPUT
    "trial_matrix=$(@{ include = $otherEntries } | ConvertTo-Json -Depth 4 -Compress)" | Add-Content $env:GITHUB_OUTPUT
    "trial_count=$($otherEntries.Count)" | Add-Content $env:GITHUB_OUTPUT
    "installer_matrix=$(@{ include = $installerEntries } | ConvertTo-Json -Depth 4 -Compress)" | Add-Content $env:GITHUB_OUTPUT
    "installer_count=$($installerEntries.Count)" | Add-Content $env:GITHUB_OUTPUT
}
$matrix

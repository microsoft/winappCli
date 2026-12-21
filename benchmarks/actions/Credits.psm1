#Requires -Version 7.4
# Used by plan-matrix.ps1: what one trial is expected to cost, from credits-per-trial.json.

function Get-CreditTable {
    param([string]$Path = (Join-Path $PSScriptRoot 'credits-per-trial.json'))
    Get-Content -Raw $Path | ConvertFrom-Json -AsHashtable
}

function Get-TrialCredits {
    # The agent's expected credits for one trial: a measured mean for this scenario, model and setup when the table has
    # one, else the track and model average. -WithJudge adds the judge allowance.
    param([Parameter(Mandatory)][hashtable]$Table, [Parameter(Mandatory)][string]$Track, [string]$Scenario, [Parameter(Mandatory)][string]$Model, [string]$Setup, [switch]$WithJudge)
    $measured = $Table['byScenario']?[$Track]?[$Scenario]?[$Model]?[$Setup]
    $price = $null -ne $measured ? $measured : $Table['average']?[$Track]?[$Model]
    # No price means no estimate; a run must never pass its credit cap by costing 0.
    if ($null -eq $price) { throw "credits-per-trial.json has no price for $Model on $Track. Add one before running it." }
    $agent = [double]$price
    if ($WithJudge) {
        # A number for the whole track, or { "default": n, "byScenario": { "<scenario>": n } } when judging costs differ by app.
        $judge = $Table['judgePerTrial']?[$Track]
        if ($judge -is [hashtable]) { $judge = $judge['byScenario']?[$Scenario] ?? $judge['default'] }
        $agent += [double]($judge ?? 0)
    }
    $agent
}

Export-ModuleMember -Function Get-CreditTable, Get-TrialCredits

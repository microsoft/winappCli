#Requires -Version 7.4
# Used by plan-matrix.ps1 (dev runs) and plan-release.ps1 (release runs): selections the workflow refuses before any job starts.

function Get-PrivateScenarios {
    # Skill scenarios marked scenario.privateUntilRelease in their task.json. They stay private until the release run
    # reveals them; this workflow runs in a public repository, where every log and artifact is public.
    param([Parameter(Mandatory)][string[]]$Scenario, [Parameter(Mandatory)][string]$TasksRoot)
    @(foreach ($s in $Scenario) {
            $taskJson = Join-Path $TasksRoot "$s\task.json"
            $info = (Test-Path $taskJson) ? (Get-Content -Raw $taskJson | ConvertFrom-Json).PSObject.Properties['scenario']?.Value : $null
            if ($info -and $info.PSObject.Properties['privateUntilRelease']?.Value -eq $true) { $s }
        })
}

function Get-TasksHarnessRefusal {
    # The tasks harness's own rules for a selection (for example, no CLI + skills before the held-out draw), checked
    # once before any job rather than in each job. Returns the refusal text, or $null when the harness accepts it.
    param([Parameter(Mandatory)][string]$RepoRoot, [Parameter(Mandatory)][string[]]$Scenario, [Parameter(Mandatory)][string[]]$Setup, [Parameter(Mandatory)][string[]]$Model)
    $refusal = & (Get-Process -Id $PID).Path -NoProfile -Command {
        param($Script, $Task, $Configuration, $Model)
        try { & $Script -Plan -Task $Task -Configuration $Configuration -Model $Model *> $null } catch { $_.Exception.Message; exit 1 }
    } -args (Join-Path $RepoRoot 'benchmarks\tasks\run.ps1'), ($Scenario -join ','), ($Setup -join ','), ($Model -join ',')
    if ($LASTEXITCODE) { return (@($refusal) -join ' ') }
    return $null
}

Export-ModuleMember -Function Get-PrivateScenarios, Get-TasksHarnessRefusal

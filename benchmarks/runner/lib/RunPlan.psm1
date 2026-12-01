#Requires -Version 7.4
<#
  Planning, stamping and completeness rules for benchmark runs. Pure functions: no machine probes,
  no processes, so every rule is unit-tested (tests\RunPlan.Tests.ps1). run.ps1 and collect.ps1 use them.
#>
Set-StrictMode -Version Latest

function Get-StableHash {
    # Deterministic 64-bit number for a string, the same on every box and every run.
    param([Parameter(Mandatory)][string]$Text)
    $bytes = [System.Security.Cryptography.SHA256]::HashData([System.Text.Encoding]::UTF8.GetBytes($Text))
    return [BitConverter]::ToUInt64($bytes, 0)
}

function Get-Sha256Text {
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Text)
    $bytes = [System.Security.Cryptography.SHA256]::HashData([System.Text.Encoding]::UTF8.GetBytes($Text))
    return 'sha256:' + [Convert]::ToHexString($bytes).ToLowerInvariant()
}

function Get-TrialFileName {
    param([Parameter(Mandatory)]$Row)
    $name = '{0}__{1}__{2}__{3}' -f $Row.scenario, $Row.setup, $Row.model, $Row.trial
    if ($Row.copy -gt 1) { $name += "__copy$($Row.copy)" }
    return "$($Row.track)/$name.json"
}

function Get-RowKey {
    param([Parameter(Mandatory)]$Row)
    return '{0}|{1}|{2}|{3}|{4}|{5}' -f $Row.track, $Row.scenario, $Row.setup, $Row.model, $Row.trial, $Row.copy
}

function New-RunPlan {
    <#
      Every planned trial, written before the first one runs. Trials are grouped in blocks: one scenario,
      model and trial number, with all its setups, so every setup comparison runs on the same box. Blocks are
      spread over shards (boxes) by expected run time, longest first, so all boxes finish at about the same
      time. The order of setups inside a block and of blocks inside a shard is shuffled with a seed from the
      run id, so a slow afternoon or a model outage doesn't always hit the same setup.
      Filters (dev runs only) pick a subset; release runs must use the full plan.
    #>
    param(
        [Parameter(Mandatory)]$Config,
        [Parameter(Mandatory)][string]$RunId,
        [Parameter(Mandatory)][string]$Release,
        [Parameter(Mandatory)][ValidateSet('dev', 'release')][string]$Mode,
        [Parameter(Mandatory)][string]$Commit,
        [int]$Shards = $Config.shards,
        [string[]]$Track,
        [string[]]$Scenario,
        [string[]]$Model,
        [string[]]$Setup,
        [int]$Trials = $Config.trialsPerCell,
        [switch]$NoNoise
    )
    if ($Mode -eq 'release' -and ($Track -or $Scenario -or $Model -or $Setup -or $Trials -ne $Config.trialsPerCell -or $NoNoise -or $Shards -ne $Config.shards)) {
        throw 'A release run must run the full plan; -Track, -Scenario, -Model, -Setup, -Trials, -Shards and -NoNoise are for dev runs.'
    }
    if ($Shards -lt 1) { throw 'Shards must be at least 1.' }
    $models = @($Config.models | Where-Object { -not $Model -or $_ -in $Model })
    $setups = @($Config.setups | Where-Object { -not $Setup -or $_ -in $Setup })
    if (-not $models) { throw "No model matches: $($Model -join ', ')" }
    if (-not $setups) { throw "No setup matches: $($Setup -join ', ')" }

    $blocks = [System.Collections.Generic.List[object]]::new()
    foreach ($trackName in $Config.tracks.PSObject.Properties.Name) {
        if ($Track -and $trackName -notin $Track) { continue }
        $minutes = $Config.expectedMinutes.$trackName
        foreach ($sc in @($Config.tracks.$trackName.scenarios)) {
            if ($Scenario -and $sc -notin $Scenario) { continue }
            foreach ($m in $models) {
                foreach ($t in 1..$Trials) {
                    $rows = [System.Collections.Generic.List[object]]::new()
                    foreach ($s in $setups) { $rows.Add([ordered]@{ track = $trackName; scenario = $sc; setup = $s; model = $m; trial = $t; copy = 1 }) }
                    $noise = $Config.noise
                    $canary = -not $NoNoise -and $trackName -eq 'app-builds' -and $sc -in @($noise.canaryApps) -and $noise.setup -in $setups
                    if ($canary) { $rows.Add([ordered]@{ track = $trackName; scenario = $sc; setup = $noise.setup; model = $m; trial = $t; copy = 2; noise = 'same-box' }) }
                    $id = "$trackName/$sc/$m/$t"
                    $perTrial = [double]($minutes.PSObject.Properties[$m]?.Value ?? 10)
                    $blocks.Add([pscustomobject]@{ id = $id; rows = $rows; minutes = $rows.Count * $perTrial; mustAvoid = $null })
                    if ($canary -and $m -eq $noise.crossBoxModel -and $Shards -gt 1) {
                        $cross = [System.Collections.Generic.List[object]]::new()
                        $cross.Add([ordered]@{ track = $trackName; scenario = $sc; setup = $noise.setup; model = $m; trial = $t; copy = 3; noise = 'cross-box' })
                        $blocks.Add([pscustomobject]@{ id = "$id/cross-box"; rows = $cross; minutes = $perTrial; mustAvoid = $id })
                    }
                }
            }
        }
    }
    if (-not $blocks.Count) { throw 'The filters select no trials.' }

    # Longest-processing-time-first: each block goes to the shard with the least work so far. Cross-box
    # copies go last and never to the shard that ran the copy they repeat.
    $load = [double[]]::new($Shards)
    $shardOf = @{}
    $ordered = @($blocks | Sort-Object @{ Expression = { $null -ne $_.mustAvoid } }, @{ Expression = 'minutes'; Descending = $true }, id)
    foreach ($b in $ordered) {
        $best = -1
        for ($i = 0; $i -lt $Shards; $i++) {
            if ($b.mustAvoid -and $shardOf[$b.mustAvoid] -eq $i + 1) { continue }
            if ($best -lt 0 -or $load[$i] -lt $load[$best]) { $best = $i }
        }
        $shardOf[$b.id] = $best + 1
        $load[$best] += $b.minutes
    }

    $planRows = [System.Collections.Generic.List[object]]::new()
    foreach ($shard in 1..$Shards) {
        $mine = @($blocks | Where-Object { $shardOf[$_.id] -eq $shard } | Sort-Object { Get-StableHash "$RunId|$($_.id)" }, id)
        $order = 0
        foreach ($b in $mine) {
            $blockId = $b.id
            foreach ($r in @($b.rows | Sort-Object { Get-StableHash "$RunId|$blockId|$($_.setup)|$($_.copy)" }, { $_.setup }, { $_.copy })) {
                $order++
                $row = [ordered]@{ row = 0; shard = $shard; order = $order; block = $b.id }
                foreach ($k in $r.Keys) { $row[$k] = $r[$k] }
                $row.expectedMinutes = [double]($Config.expectedMinutes.($r.track).PSObject.Properties[$r.model]?.Value ?? 10)
                $planRows.Add($row)
            }
        }
    }
    $n = 0; foreach ($r in $planRows) { $n++; $r.row = $n }

    $rowsJson = $planRows | ConvertTo-Json -Depth 5 -Compress
    $shardMinutes = foreach ($i in 0..($Shards - 1)) { [Math]::Round($load[$i], 1) }
    return [ordered]@{
        schemaVersion = 1
        runId         = $RunId
        release       = $Release
        mode          = $Mode
        commit        = $Commit
        methodVersion = [int]$Config.methodVersion
        shards        = $Shards
        shardMinutes  = @($shardMinutes)
        planHash      = Get-Sha256Text $rowsJson
        rows          = $planRows
    }
}

function Get-CheckCategory {
    param([Parameter(Mandatory)][string]$CheckId, [Parameter(Mandatory)][string]$Scenario, [Parameter(Mandatory)]$Categories, [string]$Track = 'app-builds')
    if ($Track -ne 'app-builds') { return 'works' }
    $asked = $Categories.whenAsked.PSObject.Properties[$Scenario]
    if ($asked -and $CheckId -in @($asked.Value)) { return 'outcome-when-asked' }
    foreach ($p in $Categories.checks.PSObject.Properties) {
        if ($p.Name -eq $CheckId -or ($p.Name.EndsWith('*') -and $CheckId.StartsWith($p.Name.TrimEnd('*')))) { return $p.Value }
    }
    return $Categories.default
}

function ConvertTo-TrialV2 {
    <#
      Turns the file a track runner wrote (schema 1) into a schema 2 trial: adds the plan row, attempt,
      retries, fingerprint, machine, and each check's category. The runner's own results are copied unchanged.
    #>
    param(
        [Parameter(Mandatory)]$Trial,
        [Parameter(Mandatory)]$Plan,
        [Parameter(Mandatory)]$Row,
        [Parameter(Mandatory)][int]$Attempt,
        [string[]]$RetryReasons = @(),
        [Parameter(Mandatory)]$Fingerprint,
        [Parameter(Mandatory)]$Machine,
        [Parameter(Mandatory)]$Categories,
        [Parameter(Mandatory)][string]$ScenarioVersion,
        [AllowNull()][string]$ModelReported,
        [AllowNull()][string]$JudgePromptHash,
        [AllowNull()][Nullable[long]]$JudgeNanoAiu
    )
    $t = if ($Trial -is [string]) { $Trial | ConvertFrom-Json -AsHashtable } elseif ($Trial -is [System.Collections.IDictionary]) { $Trial } else { $Trial | ConvertTo-Json -Depth 20 | ConvertFrom-Json -AsHashtable }
    # The plan assigns the trial number; a runner started for one trial may number it 1.
    foreach ($k in 'scenario', 'model') {
        $want = $Row.$k
        if ("$($t[$k])" -ne "$want") { throw "The trial file's $k is '$($t[$k])' but plan row $($Row.row) expects '$want'." }
    }
    if ($t['arm'] -ne $Row.setup) { throw "The trial file's setup is '$($t['arm'])' but plan row $($Row.row) expects '$($Row.setup)'." }
    $checks = @(foreach ($c in @($t['checks'])) {
            $o = [ordered]@{ id = $c.id; kind = $c.kind; category = Get-CheckCategory -CheckId $c.id -Scenario $Row.scenario -Categories $Categories -Track $Row.track; passed = [bool]$c.passed }
            if ($c.Contains('source')) { $o.source = $c.source }
            if ($c.Contains('detail')) { $o.detail = $c.detail }
            $o
        })
    $v2 = [ordered]@{
        schemaVersion   = 2
        methodVersion   = $Plan.methodVersion
        release         = $Plan.release
        mode            = $Plan.mode
        commit          = $Plan.commit
        runId           = $Plan.runId
        planHash        = $Plan.planHash
        planRow         = $Row.row
        track           = $Row.track
        scenario        = $Row.scenario
        scenarioVersion = $ScenarioVersion
        set             = $t['set'] ?? 'tuning'
    }
    if ($t['targetSkill']) { $v2.targetSkill = $t['targetSkill'] }
    $v2.setup = $Row.setup
    $v2.model = $Row.model
    $v2.modelReported = $ModelReported ? $ModelReported : $null
    $v2.trial = $Row.trial
    $v2.copy = $Row.copy
    if ($Row.Contains('noise') -and $Row.noise) { $v2.noise = $Row.noise }
    $v2.attempt = $Attempt
    $v2.retryReasons = @($RetryReasons)
    $v2.startedAt = $t['startedAt']
    $v2.outcome = $t['outcome']
    $v2.passed = [bool]$t['passed']
    $v2.improvements = $t['improvements']
    $v2.checks = $checks
    foreach ($k in 'requirementsNotRun', 'launchLevel', 'scoringVersion', 'skills', 'winappCommands') { if ($t.Contains($k)) { $v2[$k] = $t[$k] } }
    if ($t.Contains('judge')) {
        $j = [ordered]@{ model = $t['judge'].model }
        if ($JudgePromptHash) { $j.promptHash = $JudgePromptHash }
        $j.designScore = $t['judge'].designScore
        $v2.judge = $j
    }
    $usage = [ordered]@{}; foreach ($k in $t['usage'].Keys) { $usage[$k] = $t['usage'][$k] }
    $usage.judgeNanoAiu = $JudgeNanoAiu
    $v2.usage = $usage
    $v2.fingerprint = $Fingerprint
    $v2.machine = $Machine
    if ($t['error']) { $v2.error = $t['error'] }
    return $v2
}

# Harness errors that are retried. Everything else (agent failures, unknown harness errors) is final.
$script:RetryableHarnessErrors = [ordered]@{
    'locked-desktop'     = '(?i)desktop (locked|busy|not rendering)|could not be driven'
    'foreground-refused' = '(?i)foreground'
    'worker-exited'      = '(?i)(sdk )?worker exited|no trial file|runner (crashed|exited)'
    'judge-not-run'      = '(?i)judge|judging'
    'sign-in-expired'    = '(?i)(sign[- ]?in|log[- ]?in|auth\w*) (expired|required|failed)|\b401\b|unauthori[sz]ed'
    'runner-killed'      = '(?i)killed|terminated|interrupted|reboot'
}

function Get-HarnessErrorReason {
    # The named reason for a retryable harness error, or $null when the trial must not be retried.
    param([AllowNull()][string]$Outcome, [AllowNull()][string]$ErrorText)
    if ($Outcome -ne 'harness-error') { return $null }
    foreach ($k in $script:RetryableHarnessErrors.Keys) { if ($ErrorText -match $script:RetryableHarnessErrors[$k]) { return $k } }
    return $null
}

function Get-RetryDecision {
    <#
      Whether to run a trial again. Only a harness error with a named reason is retried, at most
      MaxRetries times; an agent failure is a result and is never retried.
    #>
    param([AllowNull()][string]$Outcome, [AllowNull()][string]$ErrorText, [int]$Attempt, [int]$MaxRetries = 2)
    $reason = Get-HarnessErrorReason -Outcome $Outcome -ErrorText $ErrorText
    if (-not $reason) { return [pscustomobject]@{ Retry = $false; Reason = $null } }
    return [pscustomobject]@{ Retry = ($Attempt -le $MaxRetries); Reason = $reason }
}

function Test-RunHealth {
    <#
      Stop rules while a run is going: three harness errors in a row, or retries on more than 5% of
      the planned trials (the run is then unhealthy and needs a person to look).
    #>
    param([int]$Planned, [int]$RetriedTrials, [int]$ConsecutiveHarnessErrors, $Policy)
    if ($ConsecutiveHarnessErrors -ge $Policy.stopAfterConsecutiveHarnessErrors) {
        return [pscustomobject]@{ Stop = $true; Reason = "$ConsecutiveHarnessErrors harness errors in a row. Check the desktop, sign-in and disk, then start run.ps1 again to resume." }
    }
    if ($Planned -gt 0 -and $RetriedTrials / $Planned -gt $Policy.unhealthyRetryShare) {
        return [pscustomobject]@{ Stop = $true; Reason = "$RetriedTrials of $Planned planned trials needed a retry (more than $([Math]::Round(100 * $Policy.unhealthyRetryShare))%). The run is unhealthy; find the cause before resuming." }
    }
    return [pscustomobject]@{ Stop = $false; Reason = $null }
}

function Test-RunCompleteness {
    <#
      Compares the plan with the trial files and returns the manifest verdict. A run is complete when no
      planned trial is missing, final harness errors are at most 2% of planned trials, every planned cell
      has at least 2 measured trials (a result, pass or fail, not a harness error), every trial has the same fingerprint and plan, there are no trials
      outside the plan, and (for release) every trial is a release-mode trial of this release on a box
      that matches runner-profile.json.
    #>
    # -ShardOnly: one box's share. Cells span boxes, so their minimum is checked when collect.ps1 combines the shards.
    param([Parameter(Mandatory)]$Plan, [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Trials, [Parameter(Mandatory)]$Policy, [switch]$ShardOnly)
    $problems = [System.Collections.Generic.List[string]]::new()
    $keyOf = { param($t) Get-RowKey ([pscustomobject]@{ track = $t.track; scenario = $t.scenario; setup = $t.setup; model = $t.model; trial = $t.trial; copy = $t.copy }) }
    $byKey = @{}
    foreach ($t in $Trials) {
        $k = & $keyOf $t
        if ($byKey.ContainsKey($k)) { $problems.Add("Two trial files for $k.") }
        $byKey[$k] = $t
    }
    $planned = @($Plan.rows)
    $plannedKeys = [System.Collections.Generic.HashSet[string]]::new()
    $missing = [System.Collections.Generic.List[string]]::new()
    foreach ($r in $planned) {
        $k = Get-RowKey $r; [void]$plannedKeys.Add($k)
        if (-not $byKey.ContainsKey($k)) { $missing.Add($k) }
    }
    foreach ($k in @($byKey.Keys | Where-Object { -not $plannedKeys.Contains($_) } | Sort-Object)) { $problems.Add("Trial $k is not in the plan.") }
    $present = @($byKey.Values | Where-Object { $plannedKeys.Contains((& $keyOf $_)) })

    $valid = @($present | Where-Object outcome -eq 'valid').Count
    $harness = @($present | Where-Object outcome -eq 'harness-error')
    $agentFailures = @($present | Where-Object { $_.outcome -notin 'valid', 'harness-error' }).Count
    $retried = @($present | Where-Object { $_.attempt -gt 1 }).Count

    $cells = @{}
    foreach ($r in ($planned | Where-Object { $_.copy -eq 1 })) { $cells['{0}|{1}|{2}|{3}' -f $r.track, $r.scenario, $r.setup, $r.model] = 0 }
    # A failed build or crashed app is a real result for its setup; only harness errors leave a gap.
    foreach ($t in ($present | Where-Object { $_.copy -eq 1 -and $_.outcome -ne 'harness-error' })) { $cells['{0}|{1}|{2}|{3}' -f $t.track, $t.scenario, $t.setup, $t.model]++ }
    $thinCells = @($cells.GetEnumerator() | Where-Object { $_.Value -lt $Policy.minValidTrialsPerCell } | ForEach-Object Key | Sort-Object)

    $fingerprints = @($present | ForEach-Object { $_.fingerprint.hash } | Select-Object -Unique)
    $planHashes = @($present | ForEach-Object planHash | Select-Object -Unique)
    $modes = @($present | ForEach-Object mode | Select-Object -Unique)
    $releases = @($present | ForEach-Object release | Select-Object -Unique)
    $profileMismatch = @($present | Where-Object { -not $_.machine.profile.matches })

    if ($missing.Count) { $problems.Add("$($missing.Count) planned trial(s) have no trial file.") }
    $maxHarness = [Math]::Floor($Policy.maxFinalHarnessErrorShare * $planned.Count)
    if ($harness.Count -gt $maxHarness) { $problems.Add("$($harness.Count) trial(s) ended in a harness error after retries; at most $maxHarness ($([Math]::Round(100 * $Policy.maxFinalHarnessErrorShare))% of $($planned.Count) planned) are allowed.") }
    if ($ShardOnly) { $thinCells = @() }
    if ($thinCells.Count) { $problems.Add("$($thinCells.Count) cell(s) have fewer than $($Policy.minValidTrialsPerCell) measured trials (harness errors don't count).") }
    if ($fingerprints.Count -gt 1) { $problems.Add("Trials ran with $($fingerprints.Count) different version fingerprints; one run must use one set of versions.") }
    if ($planHashes.Count -gt 1 -or ($planHashes.Count -eq 1 -and $planHashes[0] -ne $Plan.planHash)) { $problems.Add('Some trials come from a different plan than plan.json.') }
    if ($Plan.mode -eq 'release') {
        if ($present.Count -and ($modes.Count -ne 1 -or $modes[0] -ne 'release')) { $problems.Add('Some trials were not run in release mode.') }
        if ($present.Count -and ($releases.Count -ne 1 -or $releases[0] -ne $Plan.release)) { $problems.Add("Some trials are not from release $($Plan.release).") }
        if ($profileMismatch.Count) { $problems.Add("$($profileMismatch.Count) trial(s) ran on a box that doesn't match runner-profile.json.") }
    }

    return [ordered]@{
        verdict            = $problems.Count ? 'incomplete' : 'complete'
        problems           = @($problems)
        planned            = $planned.Count
        valid              = $valid
        agentFailures      = $agentFailures
        harnessErrors      = $harness.Count
        missing            = $missing.Count
        retriedTrials      = $retried
        cellsBelowMinimum  = $thinCells
        missingTrials      = @($missing)
        harnessErrorTrials = @($harness | ForEach-Object { '{0}|{1}|{2}|{3}|{4}|{5}: {6}' -f $_.track, $_.scenario, $_.setup, $_.model, $_.trial, $_.copy, $_.error })
        fingerprints       = $fingerprints
        planHash           = $Plan.planHash
    }
}

Export-ModuleMember -Function Get-StableHash, Get-Sha256Text, Get-TrialFileName, Get-RowKey, New-RunPlan, Get-CheckCategory, ConvertTo-TrialV2,
Get-HarnessErrorReason, Get-RetryDecision, Test-RunHealth, Test-RunCompleteness

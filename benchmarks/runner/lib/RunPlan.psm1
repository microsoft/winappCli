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
        # The harness commit every box must run; recorded, not part of planHash (trial fingerprints check it).
        [string]$HarnessCommit,
        [int]$Shards = $Config.shards,
        [string[]]$Track,
        [string[]]$Scenario,
        [string[]]$Model,
        [string[]]$Setup,
        [int]$Trials = $Config.trialsPerCell,
        [switch]$NoNoise,
        # Dev runs leave out the setups a track's heldOut block names for its held-out scenarios; this keeps them.
        [switch]$IncludeHeldOutSetups,
        # Where the shards run. boxes: -Shards boxes (config.shards for a release). hosted: one GitHub-hosted runner per
        # shard; Set-HostedShards sets the shards from config.hosted after the box balancer, so -Shards can't be given.
        [ValidateSet('boxes', 'hosted')][string]$Lane = 'boxes',
        # A rehearsal whose trials come from the harness's stand-in runner, not an agent. Recorded in the plan and its
        # hash, so its trials can never be mixed into, or published as, a real run.
        [switch]$StandIn
    )
    if ($Lane -eq 'hosted' -and $PSBoundParameters.ContainsKey('Shards')) { throw 'On GitHub-hosted runners the plan sets the number of shards; -Shards is for boxes.' }
    if ($Mode -eq 'release' -and ($Track -or $Scenario -or $Model -or $Setup -or $Trials -ne $Config.trialsPerCell -or $NoNoise -or ($Lane -eq 'boxes' -and $Shards -ne $Config.shards))) {
        throw 'A release run must run the full plan; -Track, -Scenario, -Model, -Setup, -Trials, -Shards and -NoNoise are for dev runs.'
    }
    if ($Lane -eq 'hosted' -and -not $Config.PSObject.Properties['hosted']) { throw 'run-config.json has no hosted block, so it has no plan for GitHub-hosted runners.' }
    if ($Shards -lt 1) { throw 'Shards must be at least 1.' }
    $models = @($Config.models | Where-Object { -not $Model -or $_ -in $Model })
    $setups = @($Config.setups | Where-Object { -not $Setup -or $_ -in $Setup })
    if (-not $models) { throw "No model matches: $($Model -join ', ')" }
    if (-not $setups) { throw "No setup matches: $($Setup -join ', ')" }

    $blocks = [System.Collections.Generic.List[object]]::new()
    foreach ($trackName in $Config.tracks.PSObject.Properties.Name) {
        if ($Track -and $trackName -notin $Track) { continue }
        $minutes = $Config.expectedMinutes.$trackName
        $heldOut = $Config.tracks.$trackName.PSObject.Properties['heldOut']?.Value
        # A track can run fewer setups and trials than the run's defaults (skill-loading: CLI + skills, one trial each).
        $trackDef = $Config.tracks.$trackName
        $trackSetups = $trackDef.PSObject.Properties['setups'] ? @($setups | Where-Object { $_ -in @($trackDef.setups) }) : $setups
        $trackTrials = ($trackDef.PSObject.Properties['trialsPerCell'] -and $Trials -eq $Config.trialsPerCell) ? [int]$trackDef.trialsPerCell : $Trials
        if (-not $trackSetups) { continue }
        # Draft scenarios still being calibrated are listed under candidates: a dev run can name them with -Scenario,
        # but they are never in the default plan or a release run until they move to scenarios (the frozen list).
        $pool = @($Config.tracks.$trackName.scenarios)
        if ($Mode -eq 'dev' -and $Scenario -and $Config.tracks.$trackName.PSObject.Properties['candidates']) { $pool = @($pool) + @($Config.tracks.$trackName.candidates | Where-Object { $_ -notin $pool }) }
        foreach ($sc in $pool) {
            if ($Scenario -and $sc -notin $Scenario) { continue }
            # Calibration and other dev runs never run skills on a held-out scenario, so nobody tunes to it.
            $skip = ($Mode -eq 'dev' -and -not $IncludeHeldOutSetups -and $heldOut -and $sc -in @($heldOut.scenarios)) ? @($heldOut.devRunsSkipSetups) : @()
            foreach ($m in $models) {
                foreach ($t in 1..$trackTrials) {
                    $rows = [System.Collections.Generic.List[object]]::new()
                    foreach ($s in $trackSetups) { if ($s -notin $skip) { $rows.Add([ordered]@{ track = $trackName; scenario = $sc; setup = $s; model = $m; trial = $t; copy = 1 }) } }
                    if (-not $rows.Count) { continue }
                    $noise = $Config.noise
                    $canary = -not $NoNoise -and $trackName -eq 'app-builds' -and $sc -in @($noise.canaryApps) -and $noise.setup -in $trackSetups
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
    # noise.crossBoxShards = [a, b]: the noise model's canary trials run on box a and their cross-box copies on box b,
    # so the box-effect pair compares two chosen boxes (for example two different CPU models).
    $pair = @($Config.noise.PSObject.Properties['crossBoxShards']?.Value)
    if ($pair.Count -eq 2 -and $Shards -ge ([int]($pair | Measure-Object -Maximum).Maximum) -and $pair[0] -ne $pair[1]) {
        foreach ($b in $blocks) {
            $isCross = $b.mustAvoid
            $origin = $isCross ? $b.mustAvoid : $b.id
            if (-not ($blocks | Where-Object { $_.mustAvoid -eq $origin })) { continue }
            $target = $isCross ? [int]$pair[1] : [int]$pair[0]
            $shardOf[$b.id] = $target; $load[$target - 1] += $b.minutes
        }
    }
    # Equal-length blocks are taken in a stable pseudo-random order, not by id: by id, every model's skill-loading blocks
    # (all the same length) would land on one box, and a model difference couldn't be told from a box difference.
    $ordered = @($blocks | Sort-Object @{ Expression = { $null -ne $_.mustAvoid } }, @{ Expression = 'minutes'; Descending = $true }, @{ Expression = { Get-StableHash "$RunId|$($_.id)" } }, id)
    foreach ($b in $ordered) {
        if ($shardOf.ContainsKey($b.id)) { continue }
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

    $shardKinds = $null
    $shardMinutes = foreach ($i in 0..($Shards - 1)) { [Math]::Round($load[$i], 1) }
    if ($Lane -eq 'hosted') {
        $hostedPlan = Set-HostedShards -Rows $planRows -Config $Config -RunId $RunId
        $planRows = $hostedPlan.rows; $Shards = $hostedPlan.shards; $shardKinds = $hostedPlan.kinds; $shardMinutes = $hostedPlan.minutes
    }

    # The hash covers what the run measures and with what: the rows, the tested commit, the harness commit, the release,
    # the mode and the method version. A run started on another commit is a different plan, never a resume. A hosted or
    # stand-in plan also hashes its lane and stand-in flag (a box plan's hash is unchanged).
    $harness = $HarnessCommit ? $HarnessCommit : $Commit
    $hashed = [ordered]@{ commit = $Commit; harnessCommit = $harness; release = $Release; mode = $Mode; methodVersion = [int]$Config.methodVersion }
    if ($Lane -ne 'boxes') { $hashed.lane = $Lane }
    if ($StandIn) { $hashed.standIn = $true }
    $hashed.rows = $planRows
    $rowsJson = $hashed | ConvertTo-Json -Depth 6 -Compress
    $plan = [ordered]@{
        schemaVersion = 1
        runId         = $RunId
        release       = $Release
        mode          = $Mode
        commit        = $Commit
        harnessCommit = $harness
        methodVersion = [int]$Config.methodVersion
        shards        = $Shards
        shardMinutes  = @($shardMinutes)
    }
    if ($Lane -ne 'boxes') { $plan.lane = $Lane; $plan.shardKinds = @($shardKinds) }
    if ($StandIn) { $plan.standIn = $true }
    $plan.planHash = Get-Sha256Text $rowsJson
    $plan.rows = $planRows
    return $plan
}

function Set-HostedShards {
    <#
      Re-shards a plan's rows for GitHub-hosted runners, one runner per shard, after the box balancer has run. A row
      whose kind is installer or solo-skill (Get-HostedShardKind) gets a shard of its own. The other rows are packed
      into shards of about hosted.shardMinutes expected minutes: each model's rows are shuffled with a seed from the run
      id and the models interleaved evenly, then cut into consecutive runs, so every packed shard mixes models and
      scenarios and a slow runner can't look like a model difference. A same-box noise copy stays on one runner with
      the trial it repeats; a cross-box copy never shares its runner. Packed shards come first, then installer shards,
      then solo-skill shards.
    #>
    param([Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Rows, [Parameter(Mandatory)]$Config, [Parameter(Mandatory)][string]$RunId)
    $trialKey = { param($r) '{0}|{1}|{2}|{3}' -f $r.track, $r.scenario, $r.model, $r.trial }
    $units = [ordered]@{}
    $solo = @{ installer = [System.Collections.Generic.List[object]]::new(); 'solo-skill' = [System.Collections.Generic.List[object]]::new() }
    foreach ($r in $Rows) {
        $kind = Get-HostedShardKind -Config $Config -Track $r.track -Scenario $r.scenario
        if ($kind -ne 'packed') { $solo[$kind].Add($r); continue }
        # copy 1 and its same-box copy 2 form one unit; a cross-box copy 3 is its own unit and avoids that one.
        $key = $r.copy -eq 3 ? "$(& $trialKey $r)|$($r.setup)|cross" : "$(& $trialKey $r)|$($r.setup)"
        if (-not $units.Contains($key)) { $units[$key] = [pscustomobject]@{ key = $key; model = $r.model; rows = [System.Collections.Generic.List[object]]::new(); minutes = 0.0; avoid = ($r.copy -eq 3 ? "$(& $trialKey $r)|$($r.setup)" : $null) } }
        $units[$key].rows.Add($r); $units[$key].minutes += [double]$r.expectedMinutes
    }
    $modelOrder = @($Config.models)
    $sequence = @($units.Values | Group-Object model | ForEach-Object {
            $list = @($_.Group | Sort-Object { Get-StableHash "$RunId|hosted|$($_.key)" }, key)
            for ($i = 0; $i -lt $list.Count; $i++) { [pscustomobject]@{ unit = $list[$i]; at = ($i + 0.5) / $list.Count; m = [Math]::Max(0, [array]::IndexOf($modelOrder, $list[$i].model)) } }
        } | Sort-Object at, m | ForEach-Object unit)
    $total = ($sequence | Measure-Object minutes -Sum).Sum
    $packedShards = 0
    if ($sequence) {
        $packedShards = [Math]::Max(1, [int][Math]::Ceiling($total / [double]$Config.hosted.shardMinutes))
        if ($packedShards -lt 2 -and @($sequence | Where-Object avoid)) { $packedShards = 2 }
    }
    $shardOf = @{}; $s = 0; $sum = 0.0
    foreach ($u in $sequence) {
        $shardOf[$u.key] = $s; $sum += $u.minutes
        if ($s -lt $packedShards - 1 -and $sum -ge $total * ($s + 1) / $packedShards) { $s++ }
    }
    foreach ($u in $sequence | Where-Object avoid) { if ($shardOf[$u.key] -eq $shardOf[$u.avoid]) { $shardOf[$u.key] = ($shardOf[$u.key] + 1) % $packedShards } }

    $groups = [System.Collections.Generic.List[object]]::new()
    for ($i = 0; $i -lt $packedShards; $i++) { $groups.Add([pscustomobject]@{ kind = 'packed'; rows = [System.Collections.Generic.List[object]]::new() }) }
    foreach ($u in $sequence) { foreach ($r in $u.rows) { $groups[$shardOf[$u.key]].rows.Add($r) } }
    foreach ($k in 'installer', 'solo-skill') {
        foreach ($r in @($solo[$k] | Sort-Object { Get-StableHash "$RunId|hosted|$(Get-RowKey $_)" }, { Get-RowKey $_ })) { $groups.Add([pscustomobject]@{ kind = $k; rows = @($r) }) }
    }
    $out = [System.Collections.Generic.List[object]]::new()
    $n = 0
    for ($g = 0; $g -lt $groups.Count; $g++) {
        $order = 0
        foreach ($r in @($groups[$g].rows | Sort-Object { Get-StableHash "$RunId|order|$(Get-RowKey $_)" }, { Get-RowKey $_ })) {
            $n++; $order++
            $row = [ordered]@{}; foreach ($k in $r.Keys) { $row[$k] = $r[$k] }
            $row.row = $n; $row.shard = $g + 1; $row.order = $order
            $out.Add($row)
        }
    }
    return [pscustomobject]@{
        rows = $out; shards = $groups.Count; kinds = @($groups | ForEach-Object kind)
        minutes = @($groups | ForEach-Object { [Math]::Round((@($_.rows | ForEach-Object { [double]$_.expectedMinutes }) | Measure-Object -Sum).Sum, 1) })
    }
}

function Get-HostedShardKind {
    <#
      How a row is placed on GitHub-hosted runners. installer: an app whose scenario asks for the installer check
      (hosted.installerScenarios), one row per shard, because each runs one clean-PC check. solo-skill: a track whose
      runner changes the machine it runs on (hosted.oneTrialPerRunner, the tasks harness runs skill scenarios directly
      on the runner), one row per shard. packed: everything else, several rows per shard (Set-HostedShards).
    #>
    param([Parameter(Mandatory)]$Config, [Parameter(Mandatory)][string]$Track, [Parameter(Mandatory)][string]$Scenario)
    $hosted = $Config.hosted
    if ($Scenario -in @($hosted.installerScenarios)) { return 'installer' }
    if ($Config.tracks.$Track.runner -in @($hosted.oneTrialPerRunner)) { return 'solo-skill' }
    return 'packed'
}

function Get-LaneProfile {
    <#
      The machine profile a run is compared with. boxes: runner-profile.json as it is. hosted: its hosted block for the
      machine (arch, cores, memory, image name, Windows build number), no Dev Box, region or VM size, and the same software
      pins as the boxes except those that need Windows Sandbox or Hyper-V (hosted.pins sets them to null).
    #>
    param([Parameter(Mandatory)][Alias('Profile')]$RunnerProfile, [ValidateSet('boxes', 'hosted')][string]$Lane = 'boxes')
    if ($Lane -eq 'boxes') { return $RunnerProfile }
    $h = $RunnerProfile.PSObject.Properties['hosted']?.Value
    if (-not $h) { throw 'runner-profile.json has no hosted block, so a GitHub-hosted runner has nothing to be compared with.' }
    $pins = [ordered]@{}
    foreach ($p in $RunnerProfile.pins.PSObject.Properties) { $pins[$p.Name] = $p.Value }
    foreach ($p in $h.pins.PSObject.Properties) { $pins[$p.Name] = $p.Value }
    return [pscustomobject][ordered]@{
        arch = $h.arch; cores = $h.cores; memoryGb = $h.memoryGb; region = $null; vmSize = $null
        devBox = [pscustomobject]@{ project = $null }; image = $h.image; windowsBuildNumber = $h.windowsBuildNumber
        minFreeDiskGb = $h.minFreeDiskGb; pins = [pscustomobject]$pins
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
            if ($c.Contains('notMeasured') -and $c.notMeasured) { $o.notMeasured = $true }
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
    foreach ($k in 'requirementsNotRun', 'launchLevel', 'app', 'scoringVersion', 'skills', 'winappCommands') { if ($t.Contains($k)) { $v2[$k] = $t[$k] } }
    if ($t['environment'] -is [System.Collections.IDictionary]) {
        # The Sandbox guest's Windows build that a task trial ran in, recorded by the tasks harness.
        $e = [ordered]@{}; foreach ($k in 'sandboxOsBuild', 'sandboxOsVersion') { if ($t['environment'].Contains($k)) { $e[$k] = $t['environment'][$k] } }
        if ($e.Count) { $v2.environment = $e }
    }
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
    'judge-not-run'      = '(?i)judge|judging|^validation (timed out|produced|infrastructure)'
    'sign-in-expired'    = '(?i)(sign[- ]?in|log[- ]?in|auth\w*) (expired|required|failed)|\b401\b|unauthori[sz]ed'
    'runner-killed'      = '(?i)killed|terminated|interrupted|reboot'
}

function Get-HarnessErrorReason {
    # The named reason for a retryable harness error, or $null when the trial must not be retried.
    param([AllowNull()][string]$Outcome, [AllowNull()][string]$ErrorText)
    if ($Outcome -ne 'harness-error') { return $null }
    # The service refused the model (run.ps1 names it): retrying the same request seconds later can't help.
    if ($ErrorText -match '^model unavailable:') { return $null }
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
      Compares the plan with the trial files and returns the verdict. The rules live in ..\integrity.mjs, the one
      implementation run.ps1, collect.ps1, publish-results.ps1 and the dashboard build all use.
      -ShardOnly: one box's share. Cells span boxes, so their minimum is checked when collect.ps1 combines the shards.
    #>
    param([Parameter(Mandatory)]$Plan, [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Trials, [Parameter(Mandatory)]$Policy, [switch]$ShardOnly)
    $tmp = Join-Path ([System.IO.Path]::GetTempPath()) "winapp-integrity-$PID-$([Guid]::NewGuid().ToString('n').Substring(0, 8))"
    New-Item -ItemType Directory -Force (Join-Path $tmp 'trials') | Out-Null
    try {
        $Plan | ConvertTo-Json -Depth 8 -Compress | Set-Content (Join-Path $tmp 'plan.json') -Encoding utf8NoBOM
        [ordered]@{ completeness = $Policy } | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $tmp 'policy.json') -Encoding utf8NoBOM
        $i = 0; foreach ($t in $Trials) { $i++; $t | ConvertTo-Json -Depth 20 -Compress | Set-Content (Join-Path $tmp "trials\$i.json") -Encoding utf8NoBOM }
        $cli = @((Join-Path $PSScriptRoot '..\integrity.mjs'), '--plan', (Join-Path $tmp 'plan.json'), '--trials', (Join-Path $tmp 'trials'), '--policy', (Join-Path $tmp 'policy.json'))
        if ($ShardOnly) { $cli += '--shard-only' }
        $json = & node @cli
        if ($LASTEXITCODE) { throw "integrity.mjs failed (exit $LASTEXITCODE)." }
        return ($json -join "`n") | ConvertFrom-Json -AsHashtable
    } finally { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }
}
function Get-PhaseSummary {
    <#
      How long a shard took, from the phase times run.ps1 records at each start (timings.json) and the pauses in
      interventions.log. Minutes are summed over every start, so a resumed run counts each phase once per start.
      minutesPerTrial leaves out paused time, so it estimates future runs on a box that doesn't pause.
    #>
    param([AllowEmptyCollection()][object[]]$Timings = @(), [AllowEmptyCollection()][string[]]$Interventions = @(), [int]$TrialsDone, [datetime]$Now = (Get-Date))
    $min = { param($phase) [Math]::Round(((@($Timings | Where-Object { $_.phase -eq $phase } | ForEach-Object { [double]$_.seconds }) | Measure-Object -Sum).Sum) / 60, 1) }
    $paused = [Math]::Round(((@($Interventions | ForEach-Object { if ($_ -match 'Resumed after (\d+) min paused') { [int]$Matches[1] } }) | Measure-Object -Sum).Sum), 1)
    $first = @($Timings | ForEach-Object { ([datetime]$_.startedAt).ToUniversalTime() } | Sort-Object | Select-Object -First 1)
    $trials = & $min 'trials'
    return [ordered]@{
        starts           = @($Timings | Where-Object { $_.phase -eq 'setup' }).Count
        firstStartedAt   = $first ? $first[0].ToString('o') : $null
        wallMinutes      = $first ? [Math]::Round(($Now.ToUniversalTime() - $first[0]).TotalMinutes, 1) : $null
        setupMinutes     = & $min 'setup'
        preflightMinutes = & $min 'preflight'
        trialsMinutes    = $trials
        pausedMinutes    = $paused
        minutesPerTrial  = $TrialsDone -gt 0 ? [Math]::Round(([Math]::Max(0, $trials - $paused)) / $TrialsDone, 2) : $null
    }
}
function Get-NotMeasuredCounts {
    <#
      Required checks the harness couldn't measure because of what the agent built (for example an .exe setup no
      standard silent switch installs), per setup, model and check. Reported in the shard manifest so a setup can't
      avoid a check unnoticed (decision 44). Sorted, so the manifest is stable.
    #>
    param([AllowEmptyCollection()][object[]]$Trials = @())
    $counts = @{}
    foreach ($t in $Trials) {
        foreach ($c in @($t.checks)) {
            if (-not ($c.PSObject.Properties['notMeasured'] -and $c.notMeasured)) { continue }
            $k = "$($t.setup)|$($t.model)|$($c.id)"
            $counts[$k] = 1 + ($counts.ContainsKey($k) ? $counts[$k] : 0)
        }
    }
    return @($counts.Keys | Sort-Object | ForEach-Object { $s, $m, $id = $_ -split '\|'; [ordered]@{ setup = $s; model = $m; check = $id; trials = $counts[$_] } })
}
Export-ModuleMember -Function Get-NotMeasuredCounts, Get-PhaseSummary, Get-StableHash, Get-Sha256Text, Get-TrialFileName, Get-RowKey, New-RunPlan, Get-HostedShardKind, Get-LaneProfile, Get-CheckCategory, ConvertTo-TrialV2,
Get-HarnessErrorReason, Get-RetryDecision, Test-RunHealth, Test-RunCompleteness

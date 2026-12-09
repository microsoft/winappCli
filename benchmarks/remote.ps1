#Requires -Version 7.4
<#
.SYNOPSIS
    Start, check, stop and collect benchmark runs on the boxes from your own machine, through the shared control
    folder (OneDrive by default). Each box picks up a command within about a minute. See benchmarks\RUNBOOK.md.
.EXAMPLE
    pwsh benchmarks\remote.ps1 start -Release v0.8.0          # every box runs its share: box-N runs shard N/4
.EXAMPLE
    pwsh benchmarks\remote.ps1 status
.EXAMPLE
    pwsh benchmarks\remote.ps1 start -Dev -Label smoke -Box box-1 -Scenario calc -Model claude-sonnet-5.5 -Trials 1
.EXAMPLE
    pwsh benchmarks\remote.ps1 start -Dev -Label pilot -Box box-1 -Product v0.8.0 -NoNoise   # test a published tag, no noise runs
.EXAMPLE
    pwsh benchmarks\remote.ps1 collect -Release v0.8.0
.EXAMPLE
    pwsh benchmarks\remote.ps1 validate -Box box-1 -Suite tasks -Label hidden -Task winui-hidden-button -Variant overlay
.EXAMPLE
    pwsh benchmarks\remote.ps1 validate -Box box-4 -Suite apps -Label g5 -Only installer-good,g5-name-only
.EXAMPLE
    pwsh benchmarks\remote.ps1 tasks -Box box-1 -Label w1-sonnet -Task find-api-secret-store -Setup barebones,cli-only -Model claude-sonnet-5.5 -Trials 3 -MaxCredits 200
.EXAMPLE
    pwsh benchmarks\remote.ps1 export -Box box-1 -Dev -Label pilot -Shard 1   # a run shard's result files (attempts too) to reports\
.EXAMPLE
    pwsh benchmarks\remote.ps1 validate -Box box-1 -Suite tasks -Label batch2 -Bundle batch2.bundle -Ref <full sha>   # a commit not pushed yet
.EXAMPLE
    pwsh benchmarks\remote.ps1 replay -Box box-4 -Ref 75d44454b -Label hosted-apps -Cores 0,4   # no-credit UI-check replay, in a separate worktree
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory, Position = 0)][ValidateSet('start', 'status', 'stop', 'collect', 'validate', 'tasks', 'signin', 'diag', 'export', 'replay')][string]$Action,
    [string]$Release,
    [switch]$Dev,
    [string]$Label,
    # Which boxes; default every box that has checked in.
    [string[]]$Box,
    # The harness commit the boxes check out first. Default: this checkout's commit, which must be pushed.
    [string]$Ref,
    # validate, tasks: run -Ref from this git bundle in <control folder>\bundles\ instead of from origin (for commits not pushed yet).
    [string]$Bundle,
    [string[]]$Scenario, [string[]]$Model, [string[]]$Setup, [string[]]$Track, [int]$Trials,
    # start, dev runs only: the published winapp tag to test (run.ps1 -Product), and skip the noise runs (run.ps1 -NoNoise).
    [string]$Product, [switch]$NoNoise,
    # export: which shard of the run on -Box to export (default 1); -IncludeLogs adds agent and judge logs (session-logs-dir,
    # events.jsonl) for an internal investigation. reports\ is private.
    [int]$Shard = 1, [switch]$IncludeLogs,
    # replay: one replay per -Cores value (0 is no limit), -Repeat times each (default 3); -Winapp is a folder on the box.
    [string[]]$Cores,
    [int]$Boxes = 4,
    # validate: which checker validation to run on each -Box, without an agent or credits. The report lands in
    # <control folder>\reports\<box>-validate-<label>.md.
    [ValidateSet('tasks', 'apps')][string]$Suite,
    [string[]]$Task, [string]$Variant, [string[]]$Only, [string]$Winapp, [int]$Repeat, [int]$DelaySeconds,
    # tasks: agent runs of benchmarks\tasks\run.ps1 (headroom calibration) on each -Box, with -Task, -Setup (tasks setups,
    # for example barebones,cli-only), -Model, -Trials and -MaxCredits all required. The report lands in
    # <control folder>\reports\<box>-validate-<label>.md with measured credits and pass counts.
    [double]$MaxCredits,
    # tasks: continue the newest earlier job with the same -Label on that box instead of starting over; trials it
    # already recorded are kept and not paid for again. -MaxCredits still counts the credits already spent.
    [switch]$Resume,
    # With -Resume: the exact run folder on the box to continue (for example validate-wave1b-20261207-214340), when a
    # later job with the same label exists.
    [string]$ResumeRun,
    # The work (OneDrive for Business) folder; $env:OneDrive can point to a personal OneDrive.
    [string]$ControlDir = ($env:OneDriveCommercial ? (Join-Path $env:OneDriveCommercial 'winapp-benchmark') : $null),
    [int]$WaitSeconds = 150
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not $ControlDir -or -not (Test-Path $ControlDir)) { throw "Control folder not found ($ControlDir). Pass -ControlDir: the same folder setup-runner.ps1 used on the boxes." }
$known = @(Get-ChildItem (Join-Path $ControlDir 'boxes') -Directory -ErrorAction SilentlyContinue | ForEach-Object Name | Sort-Object)
# `pwsh -File remote.ps1 -Box box-1,box-2` passes one string, not a list; split comma lists so both forms work.
function Split-List([string[]]$Value) { @($Value | ForEach-Object { $_ -split ',' } | ForEach-Object Trim | Where-Object { $_ }) }
foreach ($n in 'Box', 'Task', 'Setup', 'Model', 'Scenario', 'Track', 'Only', 'Cores') { $v = Get-Variable $n -ValueOnly; if ($v) { Set-Variable $n (Split-List $v) } }
$unknownBox = @($Box | Where-Object { $_ -notin $known })
if ($Box -and $unknownBox -and $Action -ne 'status') { throw "No box named $($unknownBox -join ', ') has checked in to $ControlDir. Known: $($known -join ', ')" }
$targets = @($Box ? $Box : $known)
if (-not $targets) { throw "No box has checked in to $ControlDir yet. Run setup-runner.ps1 on each box first." }

function Read-Json([string]$p) { (Test-Path $p) ? (Get-Content -Raw $p | ConvertFrom-Json) : $null }
# ConvertFrom-Json already turns "...Z" into a UTC DateTime; casting (not [datetime]::Parse of its text) keeps it UTC.
function Get-Age($iso) { if (-not $iso) { return $null } [int]((Get-Date).ToUniversalTime() - ([datetime]$iso).ToUniversalTime()).TotalMinutes }

function Assert-BoxFeature([string[]]$Boxes, [string]$Feature) {
    # A box runs the control script of its last checked-out commit. An older copy silently ignores options it doesn't know
    # (an old box treated -Resume as a fresh run), so refuse until the box has been moved to a commit that has the feature.
    foreach ($b in $Boxes) {
        $hb = Read-Json (Join-Path $ControlDir "boxes\$b\heartbeat.json")
        $has = $hb -and $hb.PSObject.Properties['features'] -and (@($hb.features) -contains $Feature)
        if (-not $has) { throw "$b runs control code too old for $Feature (at $($hb.commit)). Update it first, when it's idle: remote.ps1 validate -Box $b -Suite tasks -Label update-code -Task no-such-task -Ref <commit>." }
    }
}

function Send-Command([string]$Name, [string]$What, $CommandArgs) {
    $id = [guid]::NewGuid().ToString('n')
    $dir = Join-Path $ControlDir "boxes\$Name"
    New-Item -ItemType Directory -Force $dir | Out-Null
    [ordered]@{ id = $id; action = $What; args = $CommandArgs; at = (Get-Date).ToUniversalTime().ToString('o') } | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $dir 'command.json') -Encoding utf8NoBOM
    return $id
}

function Wait-Acks([hashtable]$Ids) {
    $deadline = (Get-Date).AddSeconds($WaitSeconds)
    $pending = @($Ids.Keys)
    while ($pending -and (Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 5
        foreach ($b in @($pending)) {
            $ack = Read-Json (Join-Path $ControlDir "boxes\$b\ack.json")
            if ($ack -and $ack.id -eq $Ids[$b]) { Write-Host ("{0,-8} {1} {2}" -f $b, ($ack.ok ? 'OK  ' : 'FAIL'), $ack.message) -ForegroundColor ($ack.ok ? 'Green' : 'Red'); $pending = @($pending | Where-Object { $_ -ne $b }) }
        }
    }
    foreach ($b in $pending) { Write-Host ("{0,-8} no answer after {1} s. The box may be off, asleep or signed out, or OneDrive hasn't synced yet. Run 'remote.ps1 status' in a few minutes, or open the box." -f $b, $WaitSeconds) -ForegroundColor Yellow }
}

if ($Bundle) {
    # A bundle in the private control folder carries commits that must not be pushed yet; the box can't resolve a short SHA in it.
    if ($Action -notin 'validate', 'tasks') { throw '-Bundle works only with validate and tasks.' }
    if ($Bundle -notmatch '^[\w.-]+\.bundle$') { throw "-Bundle must be a file name like batch2.bundle, not '$Bundle'." }
    if (-not (Test-Path -LiteralPath (Join-Path $ControlDir "bundles\$Bundle"))) { throw "No bundle $Bundle in $(Join-Path $ControlDir 'bundles')." }
    if ($Ref -notmatch '^[0-9a-f]{40}$') { throw 'With -Bundle, pass -Ref as the full 40-character commit SHA.' }
    Assert-BoxFeature $targets 'bundle'
}
elseif ($Ref -and $Ref -notmatch '^[0-9a-f]{40}$') {
    # Boxes run `git fetch origin <ref>`, which can't fetch an abbreviated SHA, so send the full one.
    $full = & git -C $PSScriptRoot rev-parse --verify --quiet "$Ref^{commit}" 2>$null
    if ($LASTEXITCODE -or -not $full) { throw "-Ref $Ref isn't a commit in this checkout. Fetch it first." }
    $Ref = "$full".Trim()
}

switch ($Action) {
    'start' {
        if (-not $Release -and -not $Dev) { throw 'Pass -Release <tag> for a release run or -Dev -Label <name> for a development run.' }
        if ($Product -and $Release) { throw 'Drop -Product: a release run tests its own tag.' }
        if ($Product -and $Product -notmatch '^v\d+\.\d+\.\d+$') { throw "-Product $Product isn't a release tag like v0.8.0." }
        if (-not $Ref) {
            if (@(& git -C $PSScriptRoot status --porcelain --untracked-files=no).Count) { throw 'This checkout has uncommitted changes; the boxes can only run a pushed commit. Commit and push, or pass -Ref.' }
            $Ref = (& git -C $PSScriptRoot rev-parse HEAD).Trim()
        }
        if ($Release -and $targets.Count -ne $Boxes) { throw "A release run needs all $Boxes boxes; only $($targets.Count) checked in ($($targets -join ', '))." }
        # An older box would silently drop these and test the wrong CLI and plugins.
        if ($Product -or $NoNoise) { Assert-BoxFeature $targets 'product-pin' }
        $ids = @{}
        foreach ($b in $targets) {
            if ($b -notmatch '^box-(\d+)$') { throw "Box '$b' isn't named box-N, so its shard can't be chosen." }
            $n = [int]$Matches[1]
            $a = [ordered]@{ shard = "$n/$($Release ? $Boxes : $targets.Count)" }
            if (-not $Release) { $a.shard = "$([array]::IndexOf($targets, $b) + 1)/$($targets.Count)" }
            $a.ref = $Ref
            if ($Release) { $a.release = $Release } else { $a.label = $Label ? $Label : 'remote' }
            foreach ($k in 'Scenario', 'Model', 'Setup', 'Track') { $v = Get-Variable $k -ValueOnly; if ($v) { $a[$k.ToLower()] = @($v) } }
            if ($Trials) { $a.trials = $Trials }
            if ($Product) { $a.product = $Product }
            if ($NoNoise) { $a.nonoise = $true }
            $ids[$b] = Send-Command $b 'start' $a
        }
        Wait-Acks $ids
    }
    'validate' {
        if (-not $Suite -or -not $Label) { throw 'Pass -Suite tasks|apps and -Label <name>.' }
        if (-not $Box) { throw 'Pass -Box: validation runs on the boxes you name.' }
        if (-not $Ref) {
            if (@(& git -C $PSScriptRoot status --porcelain --untracked-files=no).Count) { throw 'This checkout has uncommitted changes; the boxes can only run a pushed commit. Commit and push, or pass -Ref.' }
            $Ref = (& git -C $PSScriptRoot rev-parse HEAD).Trim()
        }
        $a = [ordered]@{ suite = $Suite; label = $Label; ref = $Ref }
        if ($Bundle) { $a.bundle = $Bundle }
        foreach ($k in 'Task', 'Only') { $v = Get-Variable $k -ValueOnly; if ($v) { $a[$k.ToLower()] = @($v) } }
        foreach ($k in 'Variant', 'Winapp', 'Repeat', 'DelaySeconds') { $v = Get-Variable $k -ValueOnly; if ($v) { $a[$k.ToLower()] = $v } }
        $ids = @{}; foreach ($b in $targets) { $ids[$b] = Send-Command $b 'validate' $a }; Wait-Acks $ids
    }
    'tasks' {
        if (-not $Box -or -not $Label -or -not $Task -or -not $Setup -or -not $Model -or -not $Trials -or -not $MaxCredits) { throw 'Agent runs spend credits, so pass all of -Box, -Label, -Task, -Setup, -Model, -Trials and -MaxCredits.' }
        if (-not $Ref) {
            if (@(& git -C $PSScriptRoot status --porcelain --untracked-files=no).Count) { throw 'This checkout has uncommitted changes; the boxes can only run a pushed commit. Commit and push, or pass -Ref.' }
            $Ref = (& git -C $PSScriptRoot rev-parse HEAD).Trim()
        }
        $a = [ordered]@{ label = $Label; ref = $Ref; task = @($Task); configuration = @($Setup); model = @($Model); iterations = $Trials; maxcredits = $MaxCredits }
        if ($Winapp) { $a.winapp = $Winapp }
        if ($Bundle) { $a.bundle = $Bundle }
        if ($DelaySeconds) { $a.delayseconds = $DelaySeconds }
        if ($Resume) { Assert-BoxFeature $targets 'resume'; $a.resume = $true; if ($ResumeRun) { Assert-BoxFeature $targets 'resume-run'; $a.resumerun = $ResumeRun } }
        $ids = @{}; foreach ($b in $targets) { $ids[$b] = Send-Command $b 'tasks' $a }; Wait-Acks $ids
    }
    'stop' { $ids = @{}; foreach ($b in $targets) { $ids[$b] = Send-Command $b 'stop' @{} }; Wait-Acks $ids }
    'signin' {
        # Read-only: whether each box's Azure CLI sign-in still works (for skipping the nightly stop), with details in
        # boxes\<box>\signin.json. Safe while a run is going.
        Assert-BoxFeature $targets 'signin-check'
        $ids = @{}; foreach ($b in $targets) { $ids[$b] = Send-Command $b 'signin' @{} }; Wait-Acks $ids
    }
    'diag' {
        # Read-only: boot time, pending restart, recent updates, shutdown events, Remote Desktop state and session, in
        # boxes\<box>\diag.json. Safe while a run is going.
        Assert-BoxFeature $targets 'diag'
        $ids = @{}; foreach ($b in $targets) { $ids[$b] = Send-Command $b 'diag' @{} }; Wait-Acks $ids
    }
    'replay' {
        # A no-credit UI-check replay (benchmarks\actions\replay-ui-checks.ps1 at -Ref) on one box. The box runs it from a
        # separate worktree and leaves its own checkout alone; the report lands in reports\<box>-replay-<label>.md.
        if (@($Box).Count -ne 1) { throw 'Pass exactly one -Box: a replay needs one box''s desktop.' }
        if (-not $Ref) { throw 'Pass -Ref: the pushed commit that has benchmarks\actions\replay-ui-checks.ps1.' }
        if (-not $Label -or $Label -notmatch '^[A-Za-z0-9][\w.-]*$') { throw 'Pass -Label: a letter or digit first, then letters, digits, ''.'', ''-'' and ''_''.' }
        $coreList = @($Cores ? $Cores : @('0'))
        if (@($coreList | Where-Object { $_ -notmatch '^\d{1,2}$' -or [int]$_ -gt 64 })) { throw "-Cores must be whole numbers from 0 to 64, not '$($coreList -join ',')'." }
        $n = $Repeat ? $Repeat : 3
        if ($n -lt 1 -or $n -gt 10) { throw '-Repeat must be from 1 to 10.' }
        Assert-BoxFeature $targets 'replay'
        $a = [ordered]@{ label = $Label; ref = $Ref; cores = @($coreList | ForEach-Object { [int]$_ }); repeat = $n }
        if ($Winapp) { $a.winapp = $Winapp }
        $ids = @{}; foreach ($b in $targets) { $ids[$b] = Send-Command $b 'replay' $a }; Wait-Acks $ids
    }
    'export' {
        # A run shard's result files, including each attempt's results.json, zipped on the box into reports\. No agent
        # transcripts. Reads only; refused while the box is busy.
        if (@($Box).Count -ne 1) { throw 'Pass exactly one -Box: export reads one box''s run folder.' }
        if ($Release) {
            if ($Release -notmatch '^v\d+\.\d+\.\d+$') { throw "-Release must be a release tag like v0.8.0, not '$Release'." }
            $runId = $Release
        }
        elseif ($Dev -and $Label) {
            if ($Label -notmatch '^[a-z0-9][a-z0-9-]*$') { throw '-Label must be lowercase letters, digits and hyphens, like smoke-1.' }
            $runId = "dev-$Label"
        }
        else { throw 'Pass -Release <tag>, or -Dev -Label <name>.' }
        if ($Shard -lt 1) { throw '-Shard must be 1 or more.' }
        Assert-BoxFeature $targets 'export'
        $exportArgs = [ordered]@{ runId = $runId; shard = $Shard }; if ($IncludeLogs) { $exportArgs.includelogs = $true }
        $ids = @{}; foreach ($b in $targets) { $ids[$b] = Send-Command $b 'export' $exportArgs }; Wait-Acks $ids
    }
    'status' {
        foreach ($b in $targets) {
            $hb = Read-Json (Join-Path $ControlDir "boxes\$b\heartbeat.json")
            $st = Read-Json (Join-Path $ControlDir "boxes\$b\status.json")
            $hbAge = $hb ? (Get-Age $hb.at) : $null
            $line = "{0,-8} " -f $b
            if ($null -eq $hbAge) { $line += 'never checked in' }
            elseif ($hbAge -gt 10) { $line += "no heartbeat for $hbAge min: the box may be stopped, asleep or signed out" }
            elseif (-not $st -or -not $hb.running) { $line += "idle (heartbeat $hbAge min ago, at $($hb.commit))" }
            else { $line += "{0} {1} shard {2}: {3}/{4} done, {5} harness errors, {6} retried. {7} (updated {8} min ago)" -f $st.phase, $st.runId, $st.shard, $st.done, $st.planned, $st.harnessErrors, $st.retried, $st.message, (Get-Age $st.updatedAt) }
            Write-Host $line -ForegroundColor (($null -eq $hbAge -or $hbAge -gt 10 -or ($st -and $st.phase -in 'stopped', 'paused')) ? 'Yellow' : 'Gray')
        }
        $alerts = @(Get-ChildItem (Join-Path $ControlDir 'boxes') -Recurse -Filter 'alert-*.txt' -ErrorAction SilentlyContinue)
        foreach ($a in $alerts) { Write-Host "Alert from $($a.Directory.Name): $(Get-Content -Raw $a.FullName)" -ForegroundColor Red }
    }
    'collect' {
        if (-not $Release -and -not ($Dev -and $Label)) { throw 'Pass -Release <tag>, or -Dev -Label <name>.' }
        $collectArgs = @('-NoProfile', '-File', (Join-Path $PSScriptRoot 'collect.ps1'), '-From', (Join-Path $ControlDir 'outbox'), '-Out', (Join-Path ([Environment]::GetFolderPath('UserProfile')) 'winapp-bench-collected'))
        $collectArgs += $Release ? @('-Release', $Release) : @('-Dev', '-Label', $Label)
        & (Get-Process -Id $PID).Path @collectArgs
        exit $LASTEXITCODE
    }
}

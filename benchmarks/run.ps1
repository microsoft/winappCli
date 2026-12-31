#Requires -Version 7.4
<#
.SYNOPSIS
    Runs one box's share of a benchmark run: writes the plan, checks the box, runs every planned trial in order,
    retries only named harness errors, validates the result and writes a zip. See benchmarks\RUNBOOK.md.
.DESCRIPTION
    Release run (publishable): tests the CLI and plugins of a published release tag, with this clean checkout's harness,
    the full plan and every check:
        pwsh benchmarks\run.ps1 -Release v0.8.0 -Shard 2/4
    Development run (stays local, any subset, checks only warn):
        pwsh benchmarks\run.ps1 -Dev -Label smoke -Scenario calc -Model claude-sonnet-5.5 -Trials 1
    Resume after a crash, restart or stop (the box's sign-in task does this automatically):
        pwsh benchmarks\run.ps1 -Resume
    Check the box (including the Dev Box schedule and model access) without running a trial:
        pwsh benchmarks\run.ps1 -Dev -Label smoke-1 -Scenario calc -Trials 1 -NoNoise -Shard 1/4 -PreflightOnly
    Show the plan without running anything:
        pwsh benchmarks\run.ps1 -Release v0.8.0 -Shard 2/4 -PlanOnly
#>
[CmdletBinding(DefaultParameterSetName = 'Dev')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Release')][string]$Release,
    # Release only: a no-credit rehearsal of the release. Every step runs as in the release (CLI download, plugins, pins,
    # checks, packaging), but each trial comes from the harness's stand-in runner, not an agent, and the run is named
    # <release>-standin, so its results can never be mixed into or published as the release.
    [Parameter(ParameterSetName = 'Release')][switch]$StandIn,
    # Release only: the plan hash the workflow's plan job computed. A shard whose plan differs stops before any trial.
    [Parameter(ParameterSetName = 'Release')][string]$PlanHash,
    [Parameter(Mandatory, ParameterSetName = 'Dev')][switch]$Dev,
    [Parameter(ParameterSetName = 'Dev')][string]$Label = 'local',
    [Parameter(Mandatory, ParameterSetName = 'Resume')][switch]$Resume,
    [Parameter(ParameterSetName = 'Release')][Parameter(ParameterSetName = 'Dev')][string]$Shard = '1/1',
    # Dev runs only: test a published release (its CLI zip and its plugins) instead of this checkout, for calibration.
    [Parameter(ParameterSetName = 'Dev')][string]$Product,
    [Parameter(ParameterSetName = 'Dev')][string[]]$Track,
    [Parameter(ParameterSetName = 'Dev')][string[]]$Scenario,
    [Parameter(ParameterSetName = 'Dev')][string[]]$Model,
    [Parameter(ParameterSetName = 'Dev')][string[]]$Setup,
    [Parameter(ParameterSetName = 'Dev')][int]$Trials,
    [Parameter(ParameterSetName = 'Dev')][switch]$NoNoise,
    [Parameter(ParameterSetName = 'Dev')][switch]$SkipPreflight,
    # Test hook: a script that receives -Row and -AttemptDir and writes a schema 1 trial file; replaces the real runners.
    [Parameter(ParameterSetName = 'Dev')][string]$Runner,
    [switch]$PlanOnly,
    # Run every box check (desktop, Dev Box schedule, models, versions, .NET) and stop before the first trial. No credits beyond one tiny request per model.
    [switch]$PreflightOnly,
    [string]$BenchHome = ($env:WINAPP_BENCH_HOME ? $env:WINAPP_BENCH_HOME : 'C:\winapp-bench')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
# An unexpected error must not leave the box reporting 'running' forever: record it as stopped, then fail.
trap { if (Get-Command Write-Status -ErrorAction SilentlyContinue) { try { Write-Status 'stopped' "run.ps1 failed: $($_.Exception.Message)" $null } catch { } }; break }
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Import-Module (Join-Path $PSScriptRoot 'runner\lib\RunPlan.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'runner\lib\BoxProbe.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'runner\lib\TrackRunners.psm1') -Force
# Trials start from a fresh sign-in's environment, never the starting shell's (an agent shell carries its own git,
# GitHub tokens and Copilot feature flags).
$script:phaseMark = Get-Date
$inheritedRemoved = @(Reset-RunEnvironment)
$devBoxModule = Join-Path $PSScriptRoot 'runner\lib\DevBox.psm1'
$haveDevBox = Test-Path $devBoxModule
if ($haveDevBox) { Import-Module $devBoxModule -Force }

New-Item -ItemType Directory -Force $BenchHome | Out-Null
$activePath = Join-Path $BenchHome 'active-run.json'

# --- Resume: restart the run recorded in active-run.json with the same arguments ---------------------------
if ($Resume) {
    if (-not (Test-Path $activePath)) { Write-Host 'No run to resume.'; exit 0 }
    $active = Get-Content -Raw $activePath | ConvertFrom-Json -AsHashtable
    if (Test-Path (Join-Path $active.runDir 'finished.json')) { Write-Host "Run $($active.runId) shard $($active.shard) already finished."; exit 0 }
    $stoppedPath = Join-Path $active.runDir 'stopped.json'
    if (Test-Path $stoppedPath) {
        # A stop is a decision (unhealthy run, a person's request); only a person starts it again, with the same command.
        Write-Host "Run $($active.runId) shard $($active.shard) was stopped: $((Get-Content -Raw $stoppedPath | ConvertFrom-Json).reason)"
        Write-Host 'Not resuming automatically. After fixing the cause, start the same run.ps1 command again (or remote.ps1 start).'
        exit 0
    }
    $again = $active.arguments
    Write-Host "Resuming $($active.runId) shard $($active.shard)."
    & $PSCommandPath @again
    exit $LASTEXITCODE
}

function Write-Line([string]$Text, [string]$Color = 'Gray') { Write-Host "[$((Get-Date).ToString('HH:mm:ss'))] $Text" -ForegroundColor $Color }

$mode = $PSCmdlet.ParameterSetName -eq 'Release' ? 'release' : 'dev'
# What writes each trial: the real track runners, -Runner (a dev test hook that also skips the slow setup), or in a
# stand-in rehearsal the harness's stand-in runner, after the same setup and checks as a release.
$trialRunner = $Runner ? $Runner : ($StandIn ? (Join-Path $PSScriptRoot 'runner\tests\fake-runner.ps1') : $null)
# `pwsh -File` passes "a,b" as one string; accept both forms.
foreach ($n in 'Track', 'Scenario', 'Model', 'Setup') { if ($PSBoundParameters.ContainsKey($n)) { $PSBoundParameters[$n] = @($PSBoundParameters[$n] | ForEach-Object { $_ -split ',' } | ForEach-Object Trim | Where-Object { $_ }) } }
$config = Get-Content -Raw (Join-Path $PSScriptRoot 'runner\run-config.json') | ConvertFrom-Json
$categories = Get-Content -Raw (Join-Path $PSScriptRoot 'runner\check-categories.json') | ConvertFrom-Json
$runnerProfile = Get-Content -Raw (Join-Path $PSScriptRoot 'runner-profile.json') | ConvertFrom-Json
if ($Shard -notmatch '^(\d+)/(\d+)$') { throw "-Shard must look like 2/4 (this box's number / number of boxes), not '$Shard'." }
$shardNo = [int]$Matches[1]; $shardCount = [int]$Matches[2]
if ($shardNo -lt 1 -or $shardNo -gt $shardCount) { throw "-Shard ${Shard}: the box number must be between 1 and $shardCount." }
# The harness is this checkout. The product under test (CLI and plugins) is the release tag in a release run, and this
# checkout in a dev run.
$harnessCommit = (& git -C $repo rev-parse HEAD).Trim()
$commit = $harnessCommit
$problems = [System.Collections.Generic.List[string]]::new()
$warnings = [System.Collections.Generic.List[string]]::new()
$allWarnings = [System.Collections.Generic.List[string]]::new()
if ($inheritedRemoved) { $warnings.Add("Ignored $($inheritedRemoved.Count) variable(s) the starting shell carried ($(($inheritedRemoved | Select-Object -First 8) -join ', ')$($inheritedRemoved.Count -gt 8 ? ', ...' : '')); trials use a fresh sign-in's environment.") }
$refuse = { param($m) if ($mode -eq 'release') { $problems.Add($m) } else { $warnings.Add($m) } }
function Exit-IfRefused {
    foreach ($w in $warnings) { Write-Line "Warning: $w" Yellow; $allWarnings.Add($w) }
    $warnings.Clear()
    if (-not $problems.Count) { return }
    Write-Line 'This run cannot start as a release run:' Red
    foreach ($p in $problems) { Write-Host "  - $p" -ForegroundColor Red }
    Write-Host 'Fix these and start again, or run with -Dev for a development run that stays local.'
    exit 3
}

# The lane: a box set up by setup-runner.ps1, or a GitHub-hosted runner prepared by actions\prepare-runner.ps1 (its lane
# id starts with actions-). A release on hosted runners has its own plan (one runner per shard) and machine profile.
$boxPath = Join-Path $BenchHome 'box.json'
$box = (Test-Path $boxPath) ? (Get-Content -Raw $boxPath | ConvertFrom-Json) : $null
$hosted = [bool]($box -and "$($box.box)" -like 'actions-*')
$lane = $hosted ? 'hosted' : 'boxes'
$laneProfile = Get-LaneProfile -RunnerProfile $runnerProfile -Lane $lane


# --- Release rules: a published tag, tested with an unchanged harness ----------------------------------------
if ($mode -eq 'release') {
    if ($Release -notmatch '^v\d+\.\d+\.\d+$') { throw "-Release must be a release tag like v0.8.0, not '$Release'." }
    $tagCommit = (& git -C $repo rev-parse --verify --quiet "refs/tags/$Release^{commit}" 2>$null)
    if (-not $tagCommit) { $problems.Add("Tag $Release doesn't exist in this checkout. Run: git fetch --tags.") }
    else { $commit = $tagCommit.Trim() }
    if (-not $hosted -and $shardCount -ne $config.shards) { $problems.Add("A release run uses $($config.shards) boxes; -Shard must be N/$($config.shards).") }
    if ($StandIn -and -not $hosted) { $problems.Add('-StandIn rehearses a release on GitHub-hosted runners (benchmark.yml); on a box, use a dev run with -Runner.') }
    $runId = $StandIn ? "$Release-standin" : $Release
    $releaseName = $runId
} else {
    if ($Label -notmatch '^[a-z0-9][a-z0-9-]*$') { throw "-Label must be lowercase letters, digits and hyphens, like smoke-1." }
    $runId = "dev-$Label"
    $releaseName = 'dev'
    if ($Product) {
        if ($Product -notmatch '^v\d+\.\d+\.\d+$') { throw "-Product must be a release tag like v0.8.0, not '$Product'." }
        $tagCommit = (& git -C $repo rev-parse --verify --quiet "refs/tags/$Product^{commit}" 2>$null)
        if (-not $tagCommit) { throw "Tag $Product doesn't exist in this checkout. Run: git fetch --tags." }
        $commit = $tagCommit.Trim()
    }
}
$dirty = @(& git -C $repo status --porcelain --untracked-files=no)
if ($dirty) { & $refuse "The checkout has uncommitted changes ($($dirty.Count) file(s)); a release run must use a committed harness that every box shares." }
Exit-IfRefused

# --- Plan ----------------------------------------------------------------------------------------------------
$planArgs = @{ Config = $config; RunId = $runId; Release = $releaseName; Mode = $mode; Commit = $commit; HarnessCommit = $harnessCommit; Shards = $shardCount }
if ($mode -eq 'release' -and $hosted) { $planArgs.Remove('Shards'); $planArgs.Lane = 'hosted'; if ($StandIn) { $planArgs.StandIn = $true } }
if ($mode -eq 'dev') {
    foreach ($k in 'Track', 'Scenario', 'Model', 'Setup') { if ($PSBoundParameters.ContainsKey($k)) { $planArgs[$k] = $PSBoundParameters[$k] } }
    if ($Trials) { $planArgs.Trials = $Trials }
    if ($NoNoise) { $planArgs.NoNoise = $true }
}
$plan = New-RunPlan @planArgs
if ($mode -eq 'release' -and $hosted -and $shardCount -ne $plan.shards) {
    $problems.Add("A release on GitHub-hosted runners has $($plan.shards) shards (one runner each); -Shard must be N/$($plan.shards).")
    Exit-IfRefused
}
if ($PlanHash -and $PlanHash -ne $plan.planHash) {
    # Every job of one workflow run must run the plan its plan job computed; a different harness or tag here means
    # this shard's trials could never be combined with the others.
    $problems.Add("This shard's plan is $($plan.planHash), but the run's plan job computed $PlanHash. Every shard of one run must use the same plan; start a new run.")
    Exit-IfRefused
}
$mine = @($plan.rows | Where-Object { $_.shard -eq $shardNo } | Sort-Object order)
if ($plan.Contains('shardKinds') -and $plan.shardKinds[$shardNo - 1] -ne 'packed' -and $mine.Count -ne 1) {
    throw "Shard $shardNo is a $($plan.shardKinds[$shardNo - 1]) shard, so it must hold exactly one trial, not $($mine.Count)."
}
$runDir = Join-Path $BenchHome "runs\$runId\shard-$shardNo"
$planPath = Join-Path $runDir 'plan.json'
if (Test-Path $planPath) {
    $saved = Get-Content -Raw $planPath | ConvertFrom-Json
    if ($saved.planHash -ne $plan.planHash) {
        $why = @(
            ($saved.commit -ne $plan.commit) ? "tested commit $("$($saved.commit)".Substring(0, [Math]::Min(9, "$($saved.commit)".Length))) -> $($plan.commit.Substring(0, 9))" : $null
            ($saved.PSObject.Properties['harnessCommit'] -and $saved.harnessCommit -ne $plan.harnessCommit) ? "benchmark scripts $("$($saved.harnessCommit)".Substring(0, 9)) -> $($plan.harnessCommit.Substring(0, 9))" : $null
        ) | Where-Object { $_ }
        $why = $why ? ($why -join ', ') : 'the trials or options'
        $finished = @(Get-ChildItem (Join-Path $runDir 'trials') -Recurse -Filter *.json -File -ErrorAction SilentlyContinue)
        if ($finished.Count -or $mode -eq 'release') {
            # Trials from two plans (or two commits) can never be one run.
            throw "This box already ran $($finished.Count) trial(s) of $runId shard $shardNo with a different plan ($why changed). Use a new -Label for a dev run, or move $runDir away first; one run never mixes plans or commits."
        }
        # Nothing was measured under the old plan (it stopped before its first trial), so start this plan fresh.
        $old = "$runDir.superseded-$((Get-Date).ToUniversalTime().ToString('yyyyMMddTHHmmssZ'))"
        Move-Item $runDir $old
        Write-Host "The earlier plan for $runId shard $shardNo ran no trials and $why changed; starting a new plan. The old folder is $old." -ForegroundColor Yellow
    }
}
$hours = [Math]::Round((($mine | ForEach-Object { $_.expectedMinutes } | Measure-Object -Sum).Sum) / 60, 1)
Write-Line "Run $runId ($mode), shard $shardNo of ${shardCount}: $($mine.Count) of $($plan.rows.Count) planned trials, about $hours agent-hours. Plan $($plan.planHash.Substring(7, 12))." White
if ($PlanOnly) {
    $mine | Group-Object { "$($_.track) / $($_.model)" } | ForEach-Object { Write-Host ("  {0,-45} {1,4} trials" -f $_.Name, $_.Count) }
    exit 0
}
New-Item -ItemType Directory -Force $runDir, (Join-Path $runDir 'trials'), (Join-Path $runDir 'attempts'), (Join-Path $runDir 'logs') | Out-Null
if (-not (Test-Path $planPath)) { $plan | ConvertTo-Json -Depth 8 | Set-Content $planPath -Encoding utf8NoBOM }
$interventions = Join-Path $runDir 'interventions.log'
$timingsPath = Join-Path $runDir 'timings.json'
function Add-PhaseTime([string]$Phase) {
    # Each start of this shard adds one record per phase, so real durations build up run by run (see RUNBOOK.md).
    $now = Get-Date
    $all = @((Test-Path $timingsPath) ? @(Get-Content -Raw $timingsPath | ConvertFrom-Json) : @())
    $all += [ordered]@{ phase = $Phase; startedAt = $script:phaseMark.ToUniversalTime().ToString('o'); seconds = [Math]::Round(($now - $script:phaseMark).TotalSeconds, 1) }
    ConvertTo-Json -InputObject $all -Depth 4 | Set-Content $timingsPath -Encoding utf8NoBOM
    $script:phaseMark = $now
}function Add-Intervention([string]$Text) { Add-Content $interventions "$((Get-Date).ToUniversalTime().ToString('o'))  $Text"; Write-Line $Text Yellow }
if (Test-Path (Join-Path $runDir 'stopped.json')) { Add-Intervention "Resumed after a stop: $((Get-Content -Raw (Join-Path $runDir 'stopped.json') | ConvertFrom-Json).reason)"; Remove-Item (Join-Path $runDir 'stopped.json') }


# --- The box -------------------------------------------------------------------------------------------------
if (-not $box) { & $refuse 'This box was never set up. Run benchmarks\setup-runner.ps1 once (see RUNBOOK.md).' }
$details = if ($haveDevBox) { Get-MachineDetails } else {
    $cs = Get-CimInstance Win32_ComputerSystem; $cv = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    [pscustomobject]@{ cpu = (Get-CimInstance Win32_Processor | Select-Object -First 1).Name; cores = [int]$cs.NumberOfLogicalProcessors; memoryGb = [Math]::Round($cs.TotalPhysicalMemory / 1GB, 1)
        osBuild = "$($cv.CurrentBuild).$($cv.UBR)"; arch = $env:PROCESSOR_ARCHITECTURE.ToLower() -replace 'amd64', 'x64'; region = $null; image = $null; imageVersion = $null
        hyperV = try { $f = Get-CimInstance Win32_OptionalFeature -Filter "Name='Microsoft-Hyper-V-All'" -ErrorAction Stop; if (-not $f) { 'Absent' } else { @{ 1 = 'Enabled'; 2 = 'Disabled'; 3 = 'Absent' }[[int]$f.InstallState] } } catch { $null } }
}
if ($hosted) {
    # A hosted runner's image is the GitHub runner image prepare-runner.ps1 recorded (ImageOS, ImageVersion), not the
    # Azure image underneath it.
    $hostedImage = $box.PSObject.Properties['hostedImage']?.Value
    $details | Add-Member -Force image ($hostedImage ? $hostedImage.os : $null)
    $details | Add-Member -Force imageVersion ($hostedImage ? $hostedImage.version : $null)
}
$profileCheck = if ($haveDevBox) { Compare-RunnerProfile -Profile $laneProfile -Machine $details } else { [pscustomobject]@{ matches = $false; mismatches = @('DevBox.psm1 is missing, so the box could not be compared with runner-profile.json.') } }
if ($hosted -and $laneProfile.windowsBuildNumber -and "$($details.osBuild)".Split('.')[0] -ne "$($laneProfile.windowsBuildNumber)") {
    $profileCheck = [pscustomobject]@{ matches = $false; mismatches = @(@($profileCheck.mismatches) + "This runner runs Windows build $($details.osBuild); release runs on hosted runners need build $($laneProfile.windowsBuildNumber).") }
}
foreach ($m in @($profileCheck.mismatches)) { & $refuse $m }
# A hand-written note in box.json (for example "Hyper-V on since the vmlab test") is shown, not enforced: the live
# Hyper-V state is compared with pins.hyperV above.
$boxNotes = @(if ($box -and $box.PSObject.Properties['hyperV'] -and $box.hyperV) { "box.json notes: $($box.hyperV)" })
foreach ($n in $boxNotes) { $warnings.Add($n) }
$machine = [ordered]@{
    box = $box ? $box.box : 'unconfigured'; shard = $shardNo; cpu = $details.cpu; cores = $details.cores; memoryGb = $details.memoryGb; osBuild = $details.osBuild
    region = $details.region; vmSize = $details.PSObject.Properties['vmSize']?.Value; image = $details.image; imageVersion = $details.imageVersion; setupHash = $box ? $box.setupHash : $null
    hyperV = $details.PSObject.Properties['hyperV']?.Value
    profile = [ordered]@{ matches = [bool]$profileCheck.matches; mismatches = @($profileCheck.mismatches) }
}
if ($boxNotes) { $machine.notes = @($boxNotes) }
# On a hosted runner: what its image has that isn't pinned, and the box-only checks that have nothing to check on a runner that exists for one job. Recorded with every trial.
$laneNotes = @(if ($hosted) {
        $hi = $box.PSObject.Properties['hostedImage']?.Value
        if ($hi) { "Runner image $($hi.os) $($hi.version): Visual Studio $($hi.PSObject.Properties['visualStudio']?.Value), node $($hi.PSObject.Properties['node']?.Value), git $($hi.PSObject.Properties['git']?.Value) (recorded, not pinned)." }
        'Hosted runner: no setup drift check (prepare-runner.ps1 set up this runner for this job only).'
        'Hosted runner: no Dev Box stop schedule (GitHub limits each job to 6 hours instead).'
        if ($mode -eq 'release') { 'Hosted runner: the 5% retry rule applies to the whole run, not to a shard of a few trials; collect counts retries.' }
    })
if ($laneNotes) { $machine.notes = @(@($machine.Contains('notes') ? $machine.notes : @()) + $laneNotes) }

# Refuse before the slow steps (building the CLI, installing packages) when the rules already fail.
Exit-IfRefused

# --- .NET: the benchmark's own install with exactly the pinned SDKs, for every build and trial -----------------------
$sdkPins = @($runnerProfile.pins.PSObject.Properties['dotnetSdks']?.Value | Where-Object { $_ })
$benchDotnet = $haveDevBox ? (Get-BenchDotnet -StateDir $BenchHome) : $null
if ($benchDotnet -and $benchDotnet.sdks.Count) {
    Use-BenchDotnet -Root $benchDotnet.root
    if ((($benchDotnet.sdks | Sort-Object) -join ', ') -ne (($sdkPins | Sort-Object) -join ', ')) {
        & $refuse "The benchmark's .NET has SDKs $($benchDotnet.sdks -join ', '); runner-profile.json pins $($sdkPins -join ', '). Rerun setup-runner.ps1."
    }
    $machine.dotnetRuntimes = @($benchDotnet.runtimes)
    $machine.dotnetCoreRuntimes = @($benchDotnet.coreRuntimes)
    $runtimeGap = Get-DotnetRuntimeMismatch -Desktop $benchDotnet.runtimes -Core $benchDotnet.coreRuntimes -Root $benchDotnet.root -Pins @($runnerProfile.pins.PSObject.Properties['dotnetRuntimes']?.Value)
    if ($runtimeGap) { & $refuse $runtimeGap }
} elseif (-not $Runner) {
    & $refuse "The benchmark's .NET install ($BenchHome\dotnet) is missing, so trials would use whatever SDKs the machine has. Rerun setup-runner.ps1 as administrator."
}

# --- The product under test: the winapp CLI and the plugins -----------------------------------------------------
# Release: the CLI exactly as published on the release page, and the plugins from the tag. Dev: both from this checkout.
$arch = 'x64'
$productRoot = $repo
$productTag = ($mode -eq 'release') ? $Release : $Product
if ($productTag) {
    $Release = $productTag
    $productRoot = Join-Path $BenchHome "product\$Release"
    if (-not (Test-Path (Join-Path $productRoot '.git'))) {
        Write-Line "Checking out the plugins of $Release..."
        & git -C $repo worktree add --detach --force $productRoot $commit 2>&1 | Out-File (Join-Path $runDir 'logs\product-checkout.log')
        if ($LASTEXITCODE) { throw "Could not check out $Release into $productRoot; see $runDir\logs\product-checkout.log." }
    }
    if ((& git -C $productRoot rev-parse HEAD).Trim() -ne $commit -or @(& git -C $productRoot status --porcelain).Count) {
        $problems.Add("$productRoot is not an unchanged checkout of $Release. Delete it and start again.")
    }
    $winappDir = Join-Path $BenchHome "product\$Release-cli-$arch"
    $winappExe = Join-Path $winappDir 'winapp.exe'
    if (-not $Runner -and -not (Test-Path $winappExe)) {
        Write-Line "Downloading the published winapp CLI $Release..."
        $zip = Join-Path $BenchHome "product\winappcli-$Release-$arch.zip"
        Invoke-WebRequest "https://github.com/microsoft/winappCli/releases/download/$Release/winappcli-$arch.zip" -OutFile $zip
        Expand-Archive $zip $winappDir -Force
        if (-not (Test-Path $winappExe)) { throw "The $Release release zip has no winapp.exe." }
    }
} else {
    $winappDir = Join-Path $repo "artifacts\cli\win-$arch"
    $winappExe = Join-Path $winappDir 'winapp.exe'
    $builtFor = Join-Path $winappDir 'built-from.txt'
    if (-not $Runner -and (-not (Test-Path $winappExe) -or -not (Test-Path $builtFor) -or (Get-Content $builtFor) -ne $commit)) {
        Write-Line "Building the winapp CLI from $($commit.Substring(0, 9))..."
        & dotnet publish (Join-Path $repo 'src\winapp-CLI\WinApp.Cli') -c Release -r "win-$arch" --self-contained -o $winappDir -v quiet -nologo | Out-File (Join-Path $runDir 'logs\cli-build.log')
        if ($LASTEXITCODE) { throw "Building the winapp CLI failed; see $runDir\logs\cli-build.log." }
        Set-Content $builtFor $commit
    }
}
$pluginDirs = @{ winapp = (Join-Path $productRoot 'plugins\winapp'); winui = (Join-Path $productRoot 'plugins\winui\agent-plugin') }
$apps = Join-Path $repo 'benchmarks\apps'
if (-not $Runner -and -not (Test-Path (Join-Path $apps 'node_modules\.package-lock.json'))) {
    Write-Line 'Installing the apps harness packages (npm ci)...'
    Push-Location $apps; try { & npm ci --allow-remote=all --no-audit --no-fund | Out-File (Join-Path $runDir 'logs\npm-ci.log') } finally { Pop-Location }
    if ($LASTEXITCODE) { throw "npm ci failed; see $runDir\logs\npm-ci.log." }
}
$copilotVersion = Get-PinnedCopilotVersion -RepoRoot $repo
$copilotExe = Join-Path $apps "node_modules\@github\copilot-win32-$arch\copilot.exe"
# The pinned copilot.exe hands off to the newest Copilot CLI downloaded under %LOCALAPPDATA%\copilot\pkg (for example a
# winget-installed 1.0.115) unless auto-update is off. A newer CLI speaks a newer protocol than the pinned SDK, so every
# trial would fail; and the trial would not run the version the fingerprint records. Off for this process and every child.
$env:COPILOT_AUTO_UPDATE = 'false'
# These pick another installed CLI even with auto-update off (agent windows set them), so they never reach a trial.
foreach ($v in 'COPILOT_CLI_VERSION', 'COPILOT_CLI_DIST_DIR', 'COPILOT_PKG_CACHE_HOME', 'COPILOT_CACHE_HOME') { [Environment]::SetEnvironmentVariable($v, $null) }
if (-not $Runner -and (Test-Path $copilotExe)) {
    $repair = {
        Push-Location $apps; try { & npm ci --allow-remote=all --no-audit --no-fund | Out-File (Join-Path $runDir 'logs\npm-ci.log') } finally { Pop-Location }
        if ($LASTEXITCODE) { throw "npm ci failed; see $runDir\logs\npm-ci.log." }
    }
    $cli = Test-PinnedCopilot -Exe $copilotExe -Version $copilotVersion -Repair $repair
    if ($cli.Repaired) { $warnings.Add("Reinstalled the apps harness packages: copilot.exe reported '$($cli.BinaryBefore)', not $copilotVersion.") }
    if (-not $cli.Ok) {
        # Every trial would be a harness error, so this stops dev runs too.
        Write-Line "The pinned Copilot CLI is $copilotVersion, but it runs as: $($cli.Running) (binary: $($cli.Binary)). Trials would fail; not starting." Red
        Write-Line "Diagnose with: $copilotExe --binary-version; Get-ChildItem `$env:LOCALAPPDATA\copilot\pkg; Get-ItemProperty HKCU:\Environment" Red
        exit 3
    }
}# Corporate policies that limit an unattended run (idle screen lock, update pause). Recorded in every trial; never changed.
$managedPolicy = $haveDevBox ? (Get-ManagedPolicyLimits) : $null
foreach ($line in @($managedPolicy ? @(
            ($managedPolicy.idleLockMinutes ? "The screen locks after $($managedPolicy.idleLockMinutes) idle minutes (managed policy). A run pauses while it is locked and continues after someone signs in." : $null),
            ($managedPolicy.updatePauseBlocked ? 'A policy blocks pausing Windows Update, so an update may restart the box mid-run; the run resumes after sign-in.' : $null)) : @()) | Where-Object { $_ }) { $warnings.Add($line) }
$fingerprint = if ($Runner) {
    $fp = [ordered]@{ hash = $null; winappCommit = $commit; winappVersion = 'test'; plugins = [ordered]@{ winapp = $commit; winui = $commit }; skillsHash = (Get-SkillsHash -RepoRoot $productRoot)
        copilotCli = $copilotVersion; harness = $harnessCommit; os = $details.osBuild; dotnetSdk = $null; msbuild = $null; windowsAppSdk = $null; windowsSandbox = (Get-WindowsSandboxVersion); windowsSdkBuildTools = (Get-BuildToolsVersion) }
    $fp.hash = Get-Sha256Text (($fp.GetEnumerator() | Where-Object Key -ne 'hash' | ForEach-Object { "$($_.Key)=$($_.Value | ConvertTo-Json -Compress)" }) -join "`n"); $fp
} else { Get-Fingerprint -RepoRoot $repo -ProductRoot $productRoot -ProductCommit $commit -WinappExe $winappExe -ManagedPolicy $managedPolicy }
if ($productTag -and $fingerprint.winappVersion -notmatch "^$([regex]::Escape($Release.TrimStart('v')))(\+|$)") {
    & $refuse "winapp reports version $($fingerprint.winappVersion), not $Release; the CLI must be the one published for that release."
}
foreach ($pin in @('copilotCli', 'windowsSandbox', 'windowsSdkBuildTools')) {
    $want = $laneProfile.pins.$pin
    if ($want -and $fingerprint.$pin -ne $want) { & $refuse "$pin is $($fingerprint.$pin ?? 'not installed'); runner-profile.json pins $want. Rerun setup-runner.ps1, which says how to fix it." }
}

Add-PhaseTime 'setup'
# --- Preflight -----------------------------------------------------------------------------------------------
$expectedFinish = (Get-Date).AddMinutes(1.3 * (($mine | ForEach-Object { $_.expectedMinutes } | Measure-Object -Sum).Sum))
if (-not $SkipPreflight) {
    Write-Line 'Preflight...'
    $desk = Test-DesktopRenders
    if (-not $desk.Renders) { & $refuse "The desktop isn't usable ($($desk.State)): $($desk.Reason)" }
    $free = Get-FreeDiskGb -Path $BenchHome
    $needGb = $laneProfile.PSObject.Properties['minFreeDiskGb']?.Value ?? 50
    if ($free -lt $needGb) { & $refuse "Only $free GB free on the run drive; a shard needs at least $needGb GB." }
    $left = @(Get-LeftoverBenchmarkProcesses)
    if ($left) { & $refuse "Benchmark processes from an earlier run are still running: $($left -join ', ')." }
    $setupCheck = Join-Path $PSScriptRoot 'setup-runner.ps1'
    if ($box -and -not $hosted -and (Test-Path $setupCheck)) {
        & (Get-Process -Id $PID).Path -NoProfile -File $setupCheck -Box $box.box -Check *> (Join-Path $runDir 'logs\setup-check.log')
        if ($LASTEXITCODE) { & $refuse "The box drifted from its setup (sleep, lock or scheduled tasks); see $runDir\logs\setup-check.log, then rerun setup-runner.ps1." }
    }
    if ($haveDevBox -and $box -and -not $hosted) {
        $identity = Get-DevBoxIdentity
        if ($identity) {
            # The keeper skips each night's stop as it comes within 26 hours, so preflight proves that works now: the
            # next stop (within 20 hours) must be skipped. Later nights are handled while the run goes.
            $horizon = @($expectedFinish, (Get-Date).AddHours(20)) | Sort-Object | Select-Object -First 1
            [void](Invoke-DevBoxKeep -Identity $identity -Until $horizon.AddHours(2))
            $fit = Test-RunFitsSchedule -Identity $identity -ExpectedFinish $horizon
            if (-not $fit.fits) { & $refuse $fit.message }
        } else { & $refuse "Can't read this Dev Box's stop schedule, so a scheduled stop could cut the run off. Run: az login, then setup-runner.ps1 -Check." }
    }
    if (-not (Test-Path $copilotExe)) { & $refuse "The pinned Copilot CLI ($copilotVersion) isn't installed under benchmarks\apps\node_modules. Run npm ci in benchmarks\apps." }
    elseif ($StandIn) {
        $warnings.Add('Stand-in rehearsal: no agent runs, so model access was not checked (a release run checks every model before its first trial).')
    }
    else {
        $judges = @($mine | ForEach-Object { $config.judge.byAgentModel.PSObject.Properties[$_.model]?.Value ?? $config.judge.default } | Select-Object -Unique)
        $needed = @(@($mine | ForEach-Object model) + $judges | Select-Object -Unique)
        foreach ($a in Test-ModelAnswers -CopilotExe $copilotExe -Model $needed) { if (-not $a.Ok) { & $refuse "Model $($a.Model) didn't answer a one-word request ($($a.Detail)). Check sign-in (copilot /login) and model access." } }
    }
    # The skill-loading harness starts its own Copilot CLI. Start it once the way a trial does, up to the version check, so a
    # broken start stops the shard here, in a stand-in rehearsal too, rather than failing every trial of the track.
    $agentsRow = $mine | Where-Object { $config.tracks.($_.track).runner -eq 'agents' } | Select-Object -First 1
    if ($agentsRow -and (Test-Path $copilotExe)) {
        $checkDir = Join-Path $runDir 'logs\agents-check'; New-Item -ItemType Directory -Force $checkDir | Out-Null
        $c = Invoke-AgentsTrial -Row ([pscustomobject]$agentsRow) -AttemptDir $checkDir -RepoRoot $repo -CopilotVersion $copilotVersion -CopilotExe $copilotExe -WinappDir $winappDir -PluginDirs $pluginDirs -Release $releaseName -CheckOnly
        if ($c.ExitCode -ne 0 -or $c.TimedOut) { & $refuse "The skill-loading harness couldn't start Copilot CLI $copilotVersion (exit $($c.ExitCode)); see $checkDir\runner.err.log." }
    }
}
Exit-IfRefused
Add-PhaseTime 'preflight'
if ($PreflightOnly) {
    Write-Line "Preflight passed for $runId shard $shardNo$($SkipPreflight ? ' (checks skipped)' : ''). Nothing ran; start the same command without -PreflightOnly to run it." Green
    exit 0
}
$preflightRecord = [ordered]@{ at = (Get-Date).ToUniversalTime().ToString('o'); managedPolicy = $managedPolicy; mode = $mode; lane = $lane; standIn = [bool]$StandIn; skipped = [bool]$SkipPreflight; laneNotes = @($laneNotes); warnings = @($allWarnings); fingerprint = $fingerprint; machine = $machine }
$firstPreflight = Join-Path $runDir 'preflight.json'
if (Test-Path $firstPreflight) {
    # Resuming: the versions must be the ones the run started with. A restart is when an update most likely landed.
    $was = (Get-Content -Raw $firstPreflight | ConvertFrom-Json).fingerprint
    if ($was.hash -ne $fingerprint.hash) {
        $changed = @($fingerprint.Keys | Where-Object { $_ -ne 'hash' -and (($was.$_ | ConvertTo-Json -Compress) -ne ($fingerprint[$_] | ConvertTo-Json -Compress)) })
        $why = "Versions changed since this run started ($($changed -join ', ')). One run must use one set of versions; start a new run."
        if ($mode -eq 'release') {
            [ordered]@{ at = (Get-Date).ToUniversalTime().ToString('o'); reason = $why } | ConvertTo-Json | Set-Content (Join-Path $runDir 'stopped.json') -Encoding utf8NoBOM
            Write-Line "Stopped: $why" Red
            exit 6
        }
        Add-Intervention "Dev run continues with changed versions: $why"
    }
    $preflightRecord | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $runDir "preflight-$((Get-Date).ToUniversalTime().ToString('yyyyMMddTHHmmssZ')).json") -Encoding utf8NoBOM
} else { $preflightRecord | ConvertTo-Json -Depth 8 | Set-Content $firstPreflight -Encoding utf8NoBOM }

# Record how to resume now that the run has passed its checks, so a crash or restart picks it up again.
$resumeArgs = @{}; foreach ($k in $PSBoundParameters.Keys) { if ($k -notin 'PlanOnly', 'PreflightOnly') { $resumeArgs[$k] = $PSBoundParameters[$k] } }
foreach ($k in @($resumeArgs.Keys)) { if ($resumeArgs[$k] -is [switch]) { $resumeArgs[$k] = [bool]$resumeArgs[$k] } }
[ordered]@{ runId = $runId; shard = $shardNo; runDir = $runDir; pid = $PID; startedAt = (Get-Date).ToUniversalTime().ToString('o'); arguments = $resumeArgs } |
    ConvertTo-Json -Depth 5 | Set-Content $activePath -Encoding utf8NoBOM


# --- Status for remote checks --------------------------------------------------------------------------------
$statePath = Join-Path $runDir 'state.json'
$state = (Test-Path $statePath) ? (Get-Content -Raw $statePath | ConvertFrom-Json -AsHashtable) : @{ rows = @{} }
function Save-State { $state | ConvertTo-Json -Depth 6 | Set-Content $statePath -Encoding utf8NoBOM }
function Write-Status([string]$Phase, [string]$Message, $Row) {
    $done = @($state.rows.Values | Where-Object { $_.final }).Count
    $s = [ordered]@{
        runId = $runId; shard = $shardNo; box = $machine.box; mode = $mode; phase = $Phase; message = $Message
        done = $done; planned = $mine.Count; harnessErrors = @($state.rows.Values | Where-Object { $_.final -and $_.outcome -eq 'harness-error' }).Count
        retried = @($state.rows.Values | Where-Object { $_.attempts -gt 1 }).Count
        idleLockMinutes = $managedPolicy ? $managedPolicy.idleLockMinutes : $null
        current = $Row ? "$($Row.track) $($Row.scenario) $($Row.setup) $($Row.model) #$($Row.trial)" : $null
        updatedAt = (Get-Date).ToUniversalTime().ToString('o')
    }
    $json = $s | ConvertTo-Json -Depth 4
    Set-Content (Join-Path $runDir 'status.json') $json -Encoding utf8NoBOM
    if ($box -and $box.PSObject.Properties['controlDir'] -and $box.controlDir -and (Test-Path $box.controlDir)) {
        $dir = Join-Path $box.controlDir "boxes\$($machine.box)"; New-Item -ItemType Directory -Force $dir | Out-Null
        Set-Content (Join-Path $dir 'status.json') $json -Encoding utf8NoBOM
    }
}

$alertDir = Join-Path $BenchHome 'alerts'
$alertPath = Join-Path $alertDir "paused-$runId-shard-$shardNo.txt"
function Wait-ForDesktop {
    # Trials need a desktop that draws. Pause, don't fail, while it doesn't: a minimized or connected Remote
    # Desktop window in a release run, a locked screen, a disconnected session that hasn't moved to the console.
    param($Row)
    $pausedAt = $null
    while ($true) {
        # Checked before every attempt (retries included) and while paused, so a stop request never starts another trial.
        if (Test-Path (Join-Path $runDir 'stop-request.json')) { Remove-Item (Join-Path $runDir 'stop-request.json'); Stop-Run 'Stopped on request. Start the same run.ps1 command again to continue.' 5 }
        if ($SkipPreflight) { return }
        $d = Test-DesktopRenders
        $remoteInRelease = $mode -eq 'release' -and $d.Session -eq 'remote'
        if ($d.Renders -and -not $remoteInRelease) {
            if ($pausedAt) { Add-Intervention "Resumed after $([int]((Get-Date) - $pausedAt).TotalMinutes) min paused."; Remove-Item $alertPath -ErrorAction SilentlyContinue }
            return
        }
        $why = if ($remoteInRelease) { 'A Remote Desktop window is connected. Close it (don''t sign out) so the session moves to the console; the run continues by itself.' }
            else {
                switch ($d.State) {
                    'locked' { "The screen is locked$($managedPolicy -and $managedPolicy.idleLockMinutes ? " (this box locks after $($managedPolicy.idleLockMinutes) idle minutes by policy)" : ''). Open the box and sign in; the run continues by itself." }
                    'covered' { "$($d.Reason) Minimize or close that window on the box; the run continues by itself." }
                    'not-drawing' { "The screen isn't drawing: $($d.Reason) Close the Remote Desktop window (don't sign out), or open the box; the run continues by itself." }
                    default { $d.Reason }
                }
            }
        if (-not $pausedAt) {
            $pausedAt = Get-Date; Add-Intervention "Paused before row $($Row.row): $why"
            New-Item -ItemType Directory -Force $alertDir | Out-Null
            Set-Content $alertPath "$((Get-Date).ToUniversalTime().ToString('o')) $runId shard $shardNo is paused: $why" -Encoding utf8NoBOM
        }
        Write-Status 'paused' $why $Row
        Start-Sleep -Seconds 30
    }
}

function Stop-Run([string]$Reason, [int]$Code) {
    Add-Intervention "Stopped: $Reason"
    [ordered]@{ at = (Get-Date).ToUniversalTime().ToString('o'); reason = $Reason } | ConvertTo-Json | Set-Content (Join-Path $runDir 'stopped.json') -Encoding utf8NoBOM
    Write-Status 'stopped' $Reason $null
    Write-Line "Stopped: $Reason" Red
    exit $Code
}

# --- Trials --------------------------------------------------------------------------------------------------
# Skill scenarios run in Windows Sandbox on a box. A GitHub-hosted runner (prepare-runner.ps1 names its lane actions-...) has no
# Sandbox and runs one trial per runner, so the runner itself is the clean machine.
$tasksIsolation = ($box -and "$($box.box)" -like 'actions-*') ? 'Runner' : 'Sandbox'
$retryPolicy = $config.retry
$consecutive = 0
$unhealthyWarned = $false
# The 5% rule counts retries since this start, so a person can resume a run that stopped for being unhealthy.
$retriedAtStart = @($state.rows.Values | Where-Object { $_.attempts -gt 1 }).Count
# A restart (for example by Windows Update) between starts of this run is recorded with its reason.
$boot = Get-LastBoot
if ($state.ContainsKey('lastBoot') -and $state.lastBoot -ne $boot.At) { Add-Intervention "The box restarted at $($boot.At)$($boot.Reason ? ": $($boot.Reason)" : ' (no reason recorded)'). The run resumed after sign-in." }
$state.lastBoot = $boot.At
Save-State
Write-Status 'running' 'Starting.' $null
foreach ($row in $mine) {
    $key = "$($row.row)"
    if (-not $state.rows.ContainsKey($key)) { $state.rows[$key] = @{ attempts = 0; reasons = @(); final = $false; outcome = $null } }
    $rs = $state.rows[$key]
    if ($rs.final) { continue }
    $killedOut = $false
    if ($rs.attempts -gt @($rs.reasons).Count) {
        # The last attempt never finished: the runner, the box or this script stopped in the middle of it.
        $consecutive++
        if ($rs.attempts -gt $retryPolicy.maxRetriesPerTrial) {
            # Same cap as any harness error: after 1 + maxRetries attempts the trial ends as a harness error.
            $killedOut = $true
            Add-Intervention "Row $($row.row) attempt $($rs.attempts) was interrupted; that was its last allowed attempt, so it ends as a harness error."
        } else {
            $rs.reasons = @($rs.reasons) + 'runner-killed'
            Add-Intervention "Row $($row.row) attempt $($rs.attempts) was interrupted; running it again."
        }
    }
    if (Test-Path (Join-Path $runDir 'stop-request.json')) { Remove-Item (Join-Path $runDir 'stop-request.json'); Stop-Run 'Stopped on request. Start the same run.ps1 command again to continue.' 5 }

    while (-not $rs.final) {
        if ($killedOut) {
            $v1 = @{ scenario = $row.scenario; model = $row.model; trial = $row.trial; arm = $row.setup; set = 'tuning'; startedAt = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
                outcome = 'harness-error'; passed = $false; error = "runner killed: the trial was interrupted on all $($rs.attempts) attempts"; improvements = @{ met = 0; total = 0 }; checks = @()
                usage = @{ tokens = @{ input = 0; output = 0; cacheRead = 0 }; nanoAiu = $null; wallClockMs = 0 } }
            $v2 = ConvertTo-TrialV2 -Trial $v1 -Plan $plan -Row $row -Attempt $rs.attempts -RetryReasons @($rs.reasons) -Fingerprint $fingerprint -Machine $machine -Categories $categories `
                -ScenarioVersion (Get-ScenarioVersion -RepoRoot $repo -Track $row.track -Scenario $row.scenario) -ModelReported $null -JudgePromptHash $null -JudgeNanoAiu $null
            $dest = Join-Path $runDir "trials\$(Get-TrialFileName $row)"
            New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
            $v2 | ConvertTo-Json -Depth 20 | Set-Content $dest -Encoding utf8NoBOM
            $rs.final = $true; $rs.outcome = 'harness-error'
            Save-State
            $health = Test-RunHealth -Planned $mine.Count -RetriedTrials 0 -ConsecutiveHarnessErrors $consecutive -Policy $retryPolicy
            if ($health.Stop) { Stop-Run $health.Reason 4 }
            break
        }
        Wait-ForDesktop $row
        if (-not $Runner) {
            $now = Get-Fingerprint -RepoRoot $repo -ProductRoot $productRoot -ProductCommit $commit -WinappExe $winappExe -ManagedPolicy ($haveDevBox ? (Get-ManagedPolicyLimits) : $null)
            if ($now.hash -ne $fingerprint.hash) {
                $changed = @($fingerprint.Keys | Where-Object { $_ -ne 'hash' -and (($fingerprint[$_] | ConvertTo-Json -Compress) -ne ($now[$_] | ConvertTo-Json -Compress)) })
                Stop-Run "Versions changed during the run ($($changed -join ', ')). One run must use one set of versions; start a new run." 6
            }
        }
        $rs.attempts++
        $attemptDir = Join-Path $runDir "attempts\row-$($row.row)-$($rs.attempts)"
        if (Test-Path $attemptDir) { Remove-Item $attemptDir -Recurse -Force }
        New-Item -ItemType Directory -Force $attemptDir | Out-Null
        Save-State
        Write-Status 'running' "Row $($row.row), attempt $($rs.attempts)." $row
        Write-Line "Row $($row.row) [$($row.order)/$($mine.Count)] $($row.track) $($row.scenario) $($row.setup) $($row.model) #$($row.trial)$($row.copy -gt 1 ? " (noise copy $($row.copy))" : '') attempt $($rs.attempts)"
        $judge = $config.judge.byAgentModel.PSObject.Properties[$row.model]?.Value ?? $config.judge.default
        $sampler = Start-DesktopSampler -OutPath (Join-Path $attemptDir 'desktop-samples.json')
        $result = if ($trialRunner) {
            & $trialRunner -Row ([pscustomobject]$row) -AttemptDir $attemptDir -Attempt $rs.attempts
        } elseif ($config.tracks.($row.track).runner -eq 'apps') {
            Invoke-AppsTrial -Row ([pscustomobject]$row) -AttemptDir $attemptDir -RepoRoot $repo -Release $releaseName -Commit $commit -JudgeModel $judge -WinappDir $winappDir
        } elseif ($config.tracks.($row.track).runner -eq 'agents') {
            Invoke-AgentsTrial -Row ([pscustomobject]$row) -AttemptDir $attemptDir -RepoRoot $repo -CopilotVersion $copilotVersion -CopilotExe $copilotExe -WinappDir $winappDir -PluginDirs $pluginDirs -Release $releaseName
        } else {
            Invoke-TasksTrial -Row ([pscustomobject]$row) -AttemptDir $attemptDir -RepoRoot $repo -CopilotVersion $copilotVersion -WinappDir $winappDir -PluginDirs $pluginDirs -Release $releaseName -Isolation $tasksIsolation
        }
        $desk = Stop-DesktopSampler -Job $sampler -OutPath (Join-Path $attemptDir 'desktop-samples.json')
        if ($desk.lockedSamples) { Add-Intervention "Row $($row.row): the Windows lock screen showed in $($desk.lockedSamples) of $($desk.samples) samples during the trial (longest idle $($desk.maxIdleSeconds) s)." }
        $v1 = if ($result -and $result.TrialPath -and (Test-Path $result.TrialPath)) { Get-Content -Raw $result.TrialPath | ConvertFrom-Json -AsHashtable } else { $null }
        if ($v1 -and $result.PSObject.Properties['App'] -and $result.App -and -not $v1.Contains('app')) { $v1['app'] = $result.App }
        if (-not $v1) {
            # The runner exited without a trial file (crash, worker exit, kill): a harness error, never a result.
            $failReason = ($result -and $result.PSObject.Properties['FailReason']) ? $result.FailReason : $null
            $why = if (${result}?.TimedOut) { 'runner killed after its time limit' }
                # The service refused the model: not a worker crash, and retrying at once can't help. Not retried.
                elseif ($failReason -match '(?i)model is not supported|model "[^"]+" is not available') { "model unavailable: $failReason" }
                elseif ($failReason) { "no trial file (runner exited $(${result}?.ExitCode)): $failReason" }
                else { "no trial file (runner exited $(${result}?.ExitCode))" }
            $spent = ($result -and $result.PSObject.Properties['NanoAiu']) ? $result.NanoAiu : $null
            $v1 = @{ scenario = $row.scenario; model = $row.model; trial = $row.trial; arm = $row.setup; set = 'tuning'; startedAt = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
                outcome = 'harness-error'; passed = $false; error = $why; improvements = @{ met = 0; total = 0 }; checks = @()
                usage = @{ tokens = @{ input = 0; output = 0; cacheRead = 0 }; nanoAiu = $spent; wallClockMs = 0 } }
        }
        $judgeHash = $row.track -eq 'app-builds' ? (Get-FileTreeHash -Path (Join-Path $apps 'common\validate-winui.prompt.md') -Root $repo) : $null
        # The judge's credits, only for an apps trial that wrote its trial file (an interrupted trial has none).
        $judgeAiu = ($result -and $result.TrialPath -and $result.PSObject.Properties['JudgeNanoAiu']) ? $result.JudgeNanoAiu : $null
        $v2 = ConvertTo-TrialV2 -Trial $v1 -Plan $plan -Row $row -Attempt $rs.attempts -RetryReasons @($rs.reasons) -Fingerprint $fingerprint -Machine $machine -Categories $categories `
            -ScenarioVersion (Get-ScenarioVersion -RepoRoot $repo -Track $row.track -Scenario $row.scenario) -ModelReported $null -JudgePromptHash $judgeHash -JudgeNanoAiu $judgeAiu
        $v2 | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $attemptDir 'trial.v2.json') -Encoding utf8NoBOM

        # A skill scenario on a hosted runner has already changed that runner (one run per runner), so it is never retried
        # there: its harness error is final, and rerunning the job gets a fresh runner.
        $maxRetries = ($tasksIsolation -eq 'Runner' -and $config.tracks.($row.track).runner -in @($config.hosted.oneTrialPerRunner)) ? 0 : $retryPolicy.maxRetriesPerTrial
        $decision = Get-RetryDecision -Outcome $v2.outcome -ErrorText ($v2.Contains('error') ? $v2.error : $null) -Attempt $rs.attempts -MaxRetries $maxRetries
        # A desktop that stopped drawing mid-trial (the idle lock, a Remote Desktop window closing) is the box, not a broken
        # harness: the next attempt waits for the desktop, so it doesn't count toward the 'in a row' stop. It still uses up retries.
        $lockedDesktop = $v2.outcome -eq 'harness-error' -and (Get-HarnessErrorReason -Outcome $v2.outcome -ErrorText ($v2.Contains('error') ? $v2.error : $null)) -eq 'locked-desktop'
        if ($lockedDesktop) { } elseif ($v2.outcome -eq 'harness-error') { $consecutive++ } else { $consecutive = 0 }
        if ($decision.Retry) {
            $rs.reasons = @($rs.reasons) + $decision.Reason
            Add-Intervention "Row $($row.row) attempt $($rs.attempts): harness error ($($decision.Reason)); retrying."
        } else {
            $dest = Join-Path $runDir "trials\$(Get-TrialFileName $row)"
            New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
            Copy-Item (Join-Path $attemptDir 'trial.v2.json') $dest -Force
            $rs.final = $true; $rs.outcome = $v2.outcome
            Write-Line "  $($v2.outcome)$($v2.passed ? ', passed' : '')" ($v2.outcome -eq 'valid' ? 'Green' : 'Yellow')
        }
        Save-State
        $health = Test-RunHealth -Planned $mine.Count -RetriedTrials ($hosted ? 0 : (@($state.rows.Values | Where-Object { $_.attempts -gt 1 }).Count - $retriedAtStart)) -ConsecutiveHarnessErrors $consecutive -Policy $retryPolicy
        if ($health.Stop -and ($mode -eq 'release' -or $consecutive -ge $retryPolicy.stopAfterConsecutiveHarnessErrors)) { Stop-Run $health.Reason 4 }
        if ($health.Stop -and -not $unhealthyWarned) { $unhealthyWarned = $true; Add-Intervention "Dev run would stop in release mode: $($health.Reason)" }
    }
}

Add-PhaseTime 'trials'
# --- Validate this shard and package it ----------------------------------------------------------------------
$trialFiles = @(Get-ChildItem (Join-Path $runDir 'trials') -Recurse -Filter *.json -File)
$trialsRead = @($trialFiles | ForEach-Object { Get-Content -Raw $_.FullName | ConvertFrom-Json })
$shardPlan = [ordered]@{}; foreach ($k in $plan.Keys) { $shardPlan[$k] = $plan[$k] }; $shardPlan.rows = $mine
$verdict = Test-RunCompleteness -Plan $shardPlan -Trials $trialsRead -Policy $config.completeness -ShardOnly:($shardCount -gt 1)
# How often the desktop was locked during trials, and the longest idle stretch: shows whether the managed idle lock bites.
$deskSamples = @(Get-ChildItem (Join-Path $runDir 'attempts') -Recurse -Filter desktop-samples.json -File -ErrorAction SilentlyContinue | ForEach-Object { @(Get-Content -Raw $_.FullName | ConvertFrom-Json) })
$deskIdle = @($deskSamples | ForEach-Object { $_.idleSeconds } | Where-Object { $null -ne $_ })
$desktop = [ordered]@{ samples = $deskSamples.Count; lockedSamples = @($deskSamples | Where-Object locked).Count; maxIdleSeconds = ($deskIdle ? ($deskIdle | Measure-Object -Maximum).Maximum : $null); idleLockMinutes = ($managedPolicy ? $managedPolicy.idleLockMinutes : $null); restarts = @(Get-Content $interventions -ErrorAction SilentlyContinue | Where-Object { $_ -match 'The box restarted' }).Count }
$timing = Get-PhaseSummary -Timings @((Test-Path $timingsPath) ? @(Get-Content -Raw $timingsPath | ConvertFrom-Json) : @()) -Interventions @(Get-Content $interventions -ErrorAction SilentlyContinue) -TrialsDone $trialsRead.Count
$manifest = [ordered]@{ timing = $timing; desktop = $desktop; notMeasured = @(Get-NotMeasuredCounts -Trials $trialsRead); runId = $runId; release = $releaseName; mode = $mode; lane = $lane; shard = $shardNo; shards = $shardCount; box = $machine.box; finishedAt = (Get-Date).ToUniversalTime().ToString('o') } + $verdict
$manifest | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $runDir 'shard-manifest.json') -Encoding utf8NoBOM
& (Get-Process -Id $PID).Path -NoProfile -File (Join-Path $PSScriptRoot 'validate-results.ps1') -Path (Join-Path $runDir 'trials') *> (Join-Path $runDir 'logs\validate.log')
$schemaOk = $LASTEXITCODE -eq 0
$outDir = Join-Path $BenchHome 'out'; New-Item -ItemType Directory -Force $outDir | Out-Null
$zip = Join-Path $outDir "$runId-shard-$shardNo-of-$shardCount.zip"
$stage = Join-Path $runDir 'package'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null
Copy-Item (Join-Path $runDir 'trials') $stage -Recurse
foreach ($f in 'plan.json', 'shard-manifest.json', 'preflight.json', 'interventions.log', 'timings.json') { if (Test-Path (Join-Path $runDir $f)) { Copy-Item (Join-Path $runDir $f) $stage } }
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -Force
if ($box -and $box.PSObject.Properties['controlDir'] -and $box.controlDir -and (Test-Path $box.controlDir)) {
    $outbox = Join-Path $box.controlDir 'outbox'; New-Item -ItemType Directory -Force $outbox | Out-Null
    Copy-Item $zip $outbox -Force
}
[ordered]@{ at = (Get-Date).ToUniversalTime().ToString('o'); zip = $zip; verdict = $verdict.verdict } | ConvertTo-Json | Set-Content (Join-Path $runDir 'finished.json') -Encoding utf8NoBOM
# Nothing is running any more, so the watchdog and the sign-in task must not try to resume it.
if ((Test-Path $activePath) -and (Get-Content -Raw $activePath | ConvertFrom-Json).runDir -eq $runDir) { Remove-Item $activePath }
Write-Status 'done' "Finished: $($verdict.verdict). Zip: $zip" $null
Write-Line "Shard $shardNo of $shardCount finished: $($verdict.planned) planned, $($verdict.valid) valid, $($verdict.agentFailures) agent failures, $($verdict.harnessErrors) harness errors, $($verdict.missing) missing." White
if (-not $schemaOk) { Write-Line "Some trial files failed schema checks; see $runDir\logs\validate.log." Red }
foreach ($p in $verdict.problems) { Write-Host "  - $p" -ForegroundColor Yellow }
Write-Line "Zip: $zip" White
exit (($verdict.verdict -eq 'complete' -and $schemaOk) ? 0 : 1)

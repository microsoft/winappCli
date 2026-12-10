#Requires -Version 7.4
<#
  Runs exactly one planned trial with the track's own runner, in its own attempt folder, and returns the trial
  file it wrote (schema 1) or $null. run.ps1 stamps the result into schema 2. A test can replace both runners
  with -Runner on run.ps1.
#>
Set-StrictMode -Version Latest

function ConvertTo-CommandLine {
    # Windows command-line quoting (the rules CommandLineToArgvW reads back), for paths with spaces or quotes.
    param([string[]]$Arguments)
    ($Arguments | ForEach-Object {
            if ($_ -and $_ -notmatch '[\s"]') { $_ }
            else { '"' + ([regex]::Replace($_, '(\\*)"', '$1$1\"') -replace '(\\+)$', '$1$1') + '"' }
        }) -join ' '
}

function Invoke-LoggedCommand {
    # Runs a program with its output in log files. Output goes straight to files (no PowerShell callbacks: those run
    # on threads without a runspace and crash the host).
    param([string]$File, [string[]]$Arguments, [string]$WorkingDirectory, [hashtable]$Environment, [string]$LogPath, [int]$TimeoutMinutes)
    $saved = @{}
    foreach ($k in $Environment.Keys) { $saved[$k] = [Environment]::GetEnvironmentVariable($k); [Environment]::SetEnvironmentVariable($k, $Environment[$k]) }
    try {
        $p = Start-Process -FilePath $File -ArgumentList (ConvertTo-CommandLine $Arguments) -WorkingDirectory $WorkingDirectory -NoNewWindow -PassThru `
            -RedirectStandardOutput $LogPath -RedirectStandardError ([System.IO.Path]::ChangeExtension($LogPath, '.err.log'))
        $null = $p.Handle   # keeps the exit code readable after the process ends
    } finally {
        foreach ($k in $saved.Keys) { [Environment]::SetEnvironmentVariable($k, $saved[$k]) }
    }
    if (-not $p.WaitForExit($TimeoutMinutes * 60000)) {
        # A trial that outlives its limit has hung somewhere in our tooling.
        $p.Kill($true); $p.WaitForExit()
        return [pscustomobject]@{ ExitCode = -1; TimedOut = $true }
    }
    $p.WaitForExit()
    return [pscustomobject]@{ ExitCode = $p.ExitCode; TimedOut = $false }
}

function Invoke-AppsTrial {
    param(
        [Parameter(Mandatory)]$Row, [Parameter(Mandatory)][string]$AttemptDir, [Parameter(Mandatory)][string]$RepoRoot,
        [Parameter(Mandatory)][string]$Release, [Parameter(Mandatory)][string]$Commit, [Parameter(Mandatory)][string]$JudgeModel,
        [Parameter(Mandatory)][string]$WinappDir, [int]$MaxBuildMinutes = 60
    )
    $apps = Join-Path $RepoRoot 'benchmarks\apps'
    $task = [ordered]@{ name = $Row.scenario; scenario = $Row.scenario; agent = $Row.setup; model = $Row.model; maxBuildMinutes = $MaxBuildMinutes; iteration = $Row.trial; totalIterations = 1 }
    # The skills setup loads the plugins from this exact commit, never from a moving branch.
    if ($Row.setup -eq 'cli-plus-skills') { $task.upstreamRef = $Commit }
    $meta = Join-Path $AttemptDir 'run-meta.json'
    [ordered]@{ version = 2; timestamp = (Get-Date).ToUniversalTime().ToString('o'); concurrency = 1; tasks = @($task) } | ConvertTo-Json -Depth 5 | Set-Content $meta -Encoding utf8NoBOM
    $envs = @{
        BENCH_RESULTS_DIR = $AttemptDir
        BENCH_RELEASE     = $Release
        # The commit the plugins under test come from (the tag in a release, this checkout in dev), the same value as the
        # fingerprint's plugins.winapp. The apps harness checks the plugins against it, not against the harness checkout.
        BENCH_PRODUCT_COMMIT = $Commit
        BENCH_JUDGE_MODEL = $JudgeModel
        PATH              = "$WinappDir;$env:PATH"
    }
    $node = (Get-Command node -ErrorAction Stop).Source
    $r = Invoke-LoggedCommand -File $node -Arguments @('--expose-gc', '--import', 'tsx', 'src/headless.ts', '--run-meta', $meta) -WorkingDirectory $apps -Environment $envs -LogPath (Join-Path $AttemptDir 'runner.log') -TimeoutMinutes ($MaxBuildMinutes + 60)
    # Only the file the harness writes, next to its results.json. The agent's own workspace (app\) is inside this
    # folder too, so a trial-result.json the agent planted there must never be read.
    $file = Get-ChildItem $AttemptDir -Recurse -Filter trial-result.json -File -ErrorAction SilentlyContinue | Where-Object {
        $rel = [System.IO.Path]::GetRelativePath($AttemptDir, $_.DirectoryName)
        ($rel -split '[\\/]').Count -eq 2 -and $rel -notmatch '(^|[\\/])(app|runs|\.attempts)([\\/]|$)' -and (Test-Path (Join-Path $_.DirectoryName 'results.json'))
    } | Select-Object -First 1
    $trialPath = $file ? $file.FullName : $null
    $failure = $trialPath ? $null : (Get-AppsSessionFailure -AttemptDir $AttemptDir)
    return [pscustomobject]@{ TrialPath = $trialPath; ExitCode = $r.ExitCode; TimedOut = $r.TimedOut; App = (Get-AppsTrialApp -TrialPath $trialPath); JudgeNanoAiu = (Get-AppsJudgeNanoAiu -TrialPath $trialPath)
        FailReason = ${failure}?.Reason; NanoAiu = ${failure}?.NanoAiu }
}

function Get-AppsSessionFailure {
    <#
      When the apps harness wrote no trial file: its own reason (results.json fail_reason, for example "sdk_session_failed:
      … 400 The requested model is not supported") and the credits the agent session used before it stopped, summed from
      the session's assistant.usage events, so a failed attempt's spend is still counted.
    #>
    param([Parameter(Mandatory)][string]$AttemptDir)
    $results = Get-ChildItem $AttemptDir -Recurse -Filter results.json -File -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '[\\/](app|\.attempts)[\\/]' } | Select-Object -First 1
    if (-not $results) { return $null }
    $reason = try { (Get-Content -Raw -LiteralPath $results.FullName | ConvertFrom-Json).fail_reason } catch { $null }
    $nano = 0.0
    $events = Join-Path $results.DirectoryName 'session-logs-dir\build-events.jsonl'
    if (Test-Path -LiteralPath $events) {
        foreach ($line in Select-String -LiteralPath $events -SimpleMatch '"type":"assistant.usage"') {
            try { $n = ($line.Line | ConvertFrom-Json -AsHashtable).data['copilotUsage']?['totalNanoAiu']; if ($n) { $nano += [double]$n } } catch { }
        }
    }
    [pscustomobject]@{ Reason = $reason; NanoAiu = ($nano -gt 0 ? [long]$nano : $null) }
}

function Get-AppsResults([string]$TrialPath) {
    # The apps harness's results.json next to the trial file, as a hashtable; $null when missing or unreadable.
    if (-not $TrialPath) { return $null }
    $results = Join-Path (Split-Path $TrialPath) 'results.json'
    if (-not (Test-Path -LiteralPath $results)) { return $null }
    try { $r = Get-Content -Raw -LiteralPath $results | ConvertFrom-Json -AsHashtable } catch { return $null }
    return ($r -is [System.Collections.IDictionary]) ? $r : $null
}

function Get-AppsJudgeNanoAiu {
    # Credits the judge used (judge_usage.nanoAiu in results.json); $null when there was no judge or it isn't recorded.
    param([string]$TrialPath)
    $r = Get-AppsResults $TrialPath
    if (-not $r -or $r['judge_usage'] -isnot [System.Collections.IDictionary]) { return $null }
    $v = $r['judge_usage']['nanoAiu']
    return ($null -eq $v) ? $null : [long]$v
}

function Get-AppsTrialApp {
    # How the agent built the app (targetFramework, selfContained, packaged), from the results.json next to the trial file;
    # $null when it isn't recorded.
    param([string]$TrialPath)
    $r = Get-AppsResults $TrialPath
    if ($r -and $r['app'] -is [System.Collections.IDictionary]) {
        $app = [ordered]@{}; foreach ($k in 'targetFramework', 'selfContained', 'packaged') { if ($r['app'].Contains($k)) { $app[$k] = $r['app'][$k] } }
        return $app
    }
    return $null
}

function Invoke-TasksTrial {
    param(
        [Parameter(Mandatory)]$Row, [Parameter(Mandatory)][string]$AttemptDir, [Parameter(Mandatory)][string]$RepoRoot,
        [Parameter(Mandatory)][string]$CopilotVersion, [int]$TimeoutMinutes = 90,
        # The CLI and plugins under test (a release run tests the published release, not this checkout).
        [string]$WinappDir, [hashtable]$PluginDirs,
        # The release under test, or 'dev'. A release trial tells the tasks harness through BENCH_RELEASE, as the apps
        # harness is told, so its release-only rules (such as the Sandbox build pin) refuse instead of warning.
        [string]$Release,
        # Runner on a throwaway GitHub-hosted runner (no Windows Sandbox there); see tasks\run.ps1 -Isolation.
        [ValidateSet('Sandbox', 'Runner')][string]$Isolation = 'Sandbox'
    )
    $pwsh = (Get-Process -Id $PID).Path
    $script = Join-Path $RepoRoot 'benchmarks\tasks\run.ps1'
    $out = Join-Path $AttemptDir 'tasks'
    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $script, '-Task', $Row.scenario, '-Configuration', $Row.setup, '-Model', $Row.model,
        '-Iterations', '1', '-OutDir', $out, '-CopilotVersion', $CopilotVersion)
    if ($WinappDir) { $argList += @('-Winapp', $WinappDir) }
    if ($PluginDirs) { $argList += @('-WinAppPlugin', $PluginDirs.winapp, '-WinUIPlugin', $PluginDirs.winui) }
    if ($Isolation -ne 'Sandbox') { $argList += @('-Isolation', $Isolation) }
    $r = Invoke-LoggedCommand -File $pwsh -Arguments $argList -WorkingDirectory $RepoRoot -Environment (($Release -and $Release -ne 'dev') ? @{ BENCH_RELEASE = $Release } : @{}) -LogPath (Join-Path $AttemptDir 'runner.log') -TimeoutMinutes $TimeoutMinutes
    $file = Get-ChildItem (Join-Path $out 'trials') -Filter *.json -File -ErrorAction SilentlyContinue | Select-Object -First 1
    return [pscustomobject]@{ TrialPath = ${file}?.FullName; ExitCode = $r.ExitCode; TimedOut = $r.TimedOut }
}

function ConvertFrom-AgentsRun {
    <#
      Turns one benchmarks\agents runs.jsonl record into the trial a track runner writes (schema 1 shape, which
      ConvertTo-TrialV2 stamps). passed is the routing result only: a primary capability loaded and nothing forbidden
      did. The answer grade is not recorded, so it can't be blended into the routing rate. pass, partial and fail are
      measured; n/a is measured but not counted as passed and its check is marked notMeasured; timeout is the agent's
      result (timed-out); anything else is a harness error.
    #>
    param([Parameter(Mandatory)]$Record, [Parameter(Mandatory)]$Row)
    $status = "$($Record.status)"
    $outcome = switch ($status) { { $_ -in 'pass', 'partial', 'fail', 'n/a' } { 'valid' } 'timeout' { 'timed-out' } default { 'harness-error' } }
    $tokens = $Record.PSObject.Properties['tokens']?.Value
    $credits = $Record.PSObject.Properties['aiCredits']?.Value
    $trial = [ordered]@{
        scenario = $Row.scenario; model = $Row.model; trial = $Row.trial; arm = $Row.setup
        set = ("$($Record.PSObject.Properties['set']?.Value)" -eq 'heldout') ? 'held-out' : 'tuning'
        startedAt = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
        outcome = $outcome; passed = $status -eq 'pass'; improvements = [ordered]@{ met = 0; total = 0 }
        checks = @()
        usage = [ordered]@{
            tokens = [ordered]@{ input = [int64]($tokens ? $tokens.input : 0); output = [int64]($tokens ? $tokens.output : 0); cacheRead = [int64]($tokens ? $tokens.cacheRead : 0) }
            nanoAiu = ($null -ne $credits) ? [int64]([double]$credits * 1e9) : $null
            premiumRequests = $Record.PSObject.Properties['premiumRequests']?.Value
            wallClockMs = [int64]($Record.PSObject.Properties['durationMs']?.Value ?? 0)
        }
    }
    if ($outcome -eq 'harness-error') { $trial.error = "agents run $status`: $($Record.PSObject.Properties['reason']?.Value)" }
    else {
        $detail = "status=$status; cohort=$($Record.PSObject.Properties['cohort']?.Value); loaded=$(@($Record.PSObject.Properties['skillsLoaded']?.Value) -join ',')"
        $check = [ordered]@{ id = 'routing'; kind = 'required'; passed = $status -eq 'pass'; source = 'harness'; detail = $detail }
        if ($status -eq 'n/a') { $check.notMeasured = $true }
        $trial.checks = @($check)
    }
    return $trial
}

function Invoke-AgentsTrial {
    <#
      One skill-loading trial: benchmarks\agents\run.ps1 for one base prompt, the both configuration (both plugins
      installed), one iteration. Writes trial-result.json from the run's runs.jsonl record. -CheckOnly starts it the same way
      but stops after Copilot CLI is resolved and version-checked, before any agent session (no credits).
    #>
    param(
        [Parameter(Mandatory)]$Row, [Parameter(Mandatory)][string]$AttemptDir, [Parameter(Mandatory)][string]$RepoRoot,
        [Parameter(Mandatory)][string]$CopilotVersion, [int]$TimeoutMinutes = 30,
        [string]$WinappDir, [hashtable]$PluginDirs, [string]$Release,
        # The pinned copilot.exe every track runs; without it the agents harness would look up 'copilot' on PATH.
        [string]$CopilotExe, [switch]$CheckOnly
    )
    $agents = Join-Path $RepoRoot 'benchmarks\agents'
    $set = (Test-Path -LiteralPath (Join-Path $agents "scenarios\heldout\$($Row.scenario)")) ? 'heldout' : 'dev'
    $out = Join-Path $AttemptDir 'agents'
    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $agents 'run.ps1'), '-Set', $set, '-Scenario', $Row.scenario, '-Variant', 'base',
        '-Configuration', 'both', '-Model', $Row.model, '-Iterations', '1', '-OutDir', $out, '-CopilotVersion', $CopilotVersion)
    if ($PluginDirs) { $argList += @('-WinAppPlugin', $PluginDirs.winapp, '-WinUIPlugin', $PluginDirs.winui) }
    if ($CopilotExe) { $argList += @('-CopilotExe', $CopilotExe) }
    if ($CheckOnly) { $argList += '-CheckCopilot'; $TimeoutMinutes = 5 }
    $envs = ($Release -and $Release -ne 'dev') ? @{ BENCH_RELEASE = $Release } : @{}
    if ($WinappDir) { $envs.PATH = "$WinappDir;$env:PATH" }
    $r = Invoke-LoggedCommand -File (Get-Process -Id $PID).Path -Arguments $argList -WorkingDirectory $RepoRoot -Environment $envs -LogPath (Join-Path $AttemptDir 'runner.log') -TimeoutMinutes $TimeoutMinutes
    if ($CheckOnly) { return [pscustomobject]@{ TrialPath = $null; ExitCode = $r.ExitCode; TimedOut = $r.TimedOut } }
    $runs = Join-Path $out 'runs.jsonl'
    $line = (Test-Path -LiteralPath $runs) ? @(Get-Content -LiteralPath $runs | Where-Object { $_.Trim() })[-1] : $null
    $trialPath = $null
    if ($line) {
        $trialPath = Join-Path $AttemptDir 'trial-result.json'
        ConvertFrom-AgentsRun -Record ($line | ConvertFrom-Json) -Row $Row | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $trialPath -Encoding utf8NoBOM
    }
    return [pscustomobject]@{ TrialPath = $trialPath; ExitCode = $r.ExitCode; TimedOut = $r.TimedOut }
}

Export-ModuleMember -Function ConvertTo-CommandLine, Invoke-LoggedCommand, Invoke-AppsTrial, Get-AppsSessionFailure, Get-AppsTrialApp, Get-AppsJudgeNanoAiu, Invoke-TasksTrial, ConvertFrom-AgentsRun, Invoke-AgentsTrial

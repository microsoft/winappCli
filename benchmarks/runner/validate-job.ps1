#Requires -Version 7.4
<#
  Runs one checker validation on a box, started by control-poll.ps1 for `remote.ps1 validate`. It runs in the box's
  signed-in desktop session (validation launches apps and Windows Sandbox), writes its log on the box, and copies a
  short report to the shared control folder, so nobody has to paste an instruction into the box.

  -Suite tasks: benchmarks\tasks\run.ps1 -Validate [-Task ...] [-Variant ...], once per -Repeat.
  -Suite apps:  npm run validate-checks in benchmarks\apps [--only ...].
  -Suite tasks-run: agent runs (headroom calibration) with benchmarks\tasks\run.ps1. These spend credits, so the
                    tasks, setups, models, trials and a credit cap must all be given; nothing defaults.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('tasks', 'apps', 'tasks-run')][string]$Suite,
    [Parameter(Mandatory)][string]$Label,
    [Parameter(Mandatory)][string]$Repo,
    [Parameter(Mandatory)][string]$RunDir,
    [Parameter(Mandatory)][string]$ReportDir,
    [Parameter(Mandatory)][string]$Box,
    [string[]]$Task,
    [string]$Variant,
    [string[]]$Only,
    [string]$Winapp,
    [int]$Repeat = 1,
    [int]$DelaySeconds = 0,
    [string[]]$Configuration,
    [string[]]$Model,
    [int]$Iterations,
    [double]$MaxCredits
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
# Lists arrive from the control task as one comma-joined string each; split them so counts and messages are right.
$Task = @($Task -split ',' | Where-Object { $_ }); $Configuration = @($Configuration -split ',' | Where-Object { $_ }); $Model = @($Model -split ',' | Where-Object { $_ })
if ($Suite -eq 'tasks-run' -and (-not $Configuration -or -not $Model -or -not $Iterations -or -not $MaxCredits -or -not $Task)) {
    throw 'An agent run needs -Task, -Configuration, -Model, -Iterations and -MaxCredits; none of them default.'
}

New-Item -ItemType Directory -Force $RunDir, $ReportDir | Out-Null
$log = Join-Path $RunDir 'validate.log'
$pwsh = (Get-Process -Id $PID).Path
$started = Get-Date
function Write-Status([string]$Phase, [string]$Message) {
    # Best effort: the control task copies status.json every minute, so a write can briefly find it locked. A status
    # update must never end the job, so retry a few times and then give up quietly.
    $json = [ordered]@{ phase = $Phase; runId = "validate-$Label"; shard = 'validate'; done = 0; planned = 0; harnessErrors = 0; retried = 0
        message = $Message; updatedAt = (Get-Date).ToUniversalTime().ToString('o') } | ConvertTo-Json
    for ($try = 1; $try -le 5; $try++) {
        try { [IO.File]::WriteAllText((Join-Path $RunDir 'status.json'), $json); return } catch { Start-Sleep -Milliseconds 200 }
    }
}

# A per-user npm cache or prefix on a drive this box doesn't have (box 4 had Q:) makes npm fail before it starts.
# Clear them for this process only; nothing persistent changes.
$cleared = @()
foreach ($name in 'NPM_CONFIG_CACHE', 'NPM_CONFIG_PREFIX') {
    $v = [Environment]::GetEnvironmentVariable($name)
    if ($v -and $v -match '^([A-Za-z]:)' -and -not (Test-Path "$($Matches[1])\")) { Remove-Item "Env:$name"; $cleared += "$name=$v" }
}

$results = [System.Collections.Generic.List[object]]::new()
try {
    # Build with the benchmark's pinned .NET, as run.ps1 does (tasks\run.ps1 selects it by itself).
    Import-Module (Join-Path $Repo 'benchmarks\runner\lib\DevBox.psm1') -Function Get-BenchDotnet, Use-BenchDotnet -Force
    $benchDotnet = Get-BenchDotnet -StateDir ($env:WINAPP_BENCH_HOME ? $env:WINAPP_BENCH_HOME : 'C:\winapp-bench')
    if ($benchDotnet.sdks) { Use-BenchDotnet -Root $benchDotnet.root }
    if ($DelaySeconds -gt 0) { Write-Status 'waiting' "Waiting $DelaySeconds s before the first case"; Start-Sleep -Seconds $DelaySeconds }
    for ($i = 1; $i -le [Math]::Max(1, $Repeat); $i++) {
        $out = Join-Path $RunDir "run-$i"
        if ($Suite -eq 'tasks-run') {
            # One output folder for every repeat, so run.ps1 resumes instead of starting over.
            $out = Join-Path $RunDir 'runs'
            $a = @('-NoProfile', '-File', (Join-Path $Repo 'benchmarks\tasks\run.ps1'), '-OutDir', $out, '-Task', ($Task -join ','),
                '-Configuration', ($Configuration -join ','), '-Model', ($Model -join ','), '-Iterations', "$Iterations", '-MaxCredits', "$MaxCredits")
            if ($Winapp) { $a += @('-Winapp', $Winapp) }
            $plan = "agent runs: $($Task.Count) tasks x $($Configuration -join '+') x $($Model -join '+') x $Iterations"
            Write-Status 'running' $plan
            # Stream run.ps1's output so status.json shows live progress: "[n/N] <run>" starts a trial, "-> <result>, x credits" ends it.
            $progress = @{ total = 0; started = 0; done = 0; credits = 0.0; last = '' }
            $lines = @(& $pwsh @a 2>&1 | ForEach-Object {
                    $line = "$_"
                    if ($line -match '^\[(\d+)/(\d+)\]') { $progress.started = [int]$Matches[1]; $progress.total = [int]$Matches[2] }
                    elseif ($line -match '^\s*->\s*(\w+)') {
                        $progress.done++; $progress.last = $Matches[1]
                        if ($line -match '([\d.]+) credits') { $progress.credits += [double]$Matches[1] }
                        Write-Status 'running' ("$plan | $($progress.done) of $($progress.total) trials done, {0:0.#} credits, last: $($progress.last)" -f $progress.credits)
                    }
                    $line
                })
        }
        elseif ($Suite -eq 'tasks') {
            $a = @('-NoProfile', '-File', (Join-Path $Repo 'benchmarks\tasks\run.ps1'), '-Validate', '-OutDir', $out)
            if ($Task) { $a += @('-Task', ($Task -join ',')) }
            if ($Variant) { $a += @('-Variant', $Variant) }
            if ($Winapp) { $a += @('-Winapp', $Winapp) }
            Write-Status 'running' "tasks validation $i of $Repeat"
            $lines = @(& $pwsh @a 2>&1 | ForEach-Object { "$_" })
        }
        else {
            $dir = $Winapp ? $Winapp : (Join-Path $Repo "artifacts\cli\win-$($env:PROCESSOR_ARCHITECTURE -eq 'ARM64' ? 'arm64' : 'x64')")
            $a = @('run', 'validate-checks', '--', '--winapp-dir', $dir, '--out', $out)
            if ($Only) { $a += @('--only', ($Only -join ',')) }
            Write-Status 'running' "apps validation $i of $Repeat"
            Push-Location (Join-Path $Repo 'benchmarks\apps')
            try { $lines = @(& npm.cmd @a 2>&1 | ForEach-Object { "$_" }) } finally { Pop-Location }
        }
        $code = $LASTEXITCODE
        Add-Content $log ("=== run $i ($Suite) exit $code`n" + ($lines -join "`n"))
        $last = @($lines | Where-Object { $_.Trim() }) | Select-Object -Last 1
        $results.Add([ordered]@{ run = $i; exit = $code; lastLine = $last; out = $out; tail = @($lines | Select-Object -Last 25) })
    }
}
catch {
    $results.Add([ordered]@{ run = $results.Count + 1; exit = -1; lastLine = "job failed: $($_.Exception.Message)"; out = $null; tail = @("$_") })
}

$ok = $results.Count -gt 0 -and -not @($results | Where-Object { $_.exit -ne 0 }).Count
$commit = (& git -C $Repo rev-parse HEAD 2>$null)
$report = [System.Text.StringBuilder]::new()
[void]$report.AppendLine("# Validation $Label on ${Box}: $($ok ? 'PASSED' : 'FAILED')")
[void]$report.AppendLine()
[void]$report.AppendLine("Suite $Suite at commit $commit. Started $($started.ToString('o')), took $([int]((Get-Date) - $started).TotalMinutes) min.")
[void]$report.AppendLine("Run folder on the box: $(Split-Path $RunDir -Leaf)")
# The OS build can change mid-wave (Windows feature updates restart the box), so every report names it.
$osBuild = try { $cv = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'; "$($cv.DisplayVersion) (build $($cv.CurrentBuild).$($cv.UBR))" } catch { 'unknown' }
[void]$report.AppendLine("Windows on the box: $osBuild")
if ($Task) { [void]$report.AppendLine("Tasks: $($Task -join ', ')$(if ($Variant) { "; variant $Variant" })") }
if ($Only) { [void]$report.AppendLine("Cases: $($Only -join ', ')") }
if ($cleared) { [void]$report.AppendLine("Cleared for this process only (drive missing): $($cleared -join '; ')") }
if ($Suite -eq 'tasks-run') {
    $runsPath = Join-Path $RunDir 'runs\runs.jsonl'
    $recs = (Test-Path $runsPath) ? @(Get-Content $runsPath | Where-Object { $_ } | ForEach-Object { $_ | ConvertFrom-Json }) : @()
    # A record that ended early can lack fields; read them without tripping strict mode.
    function Get-Field($r, [string]$n) { $r.PSObject.Properties[$n]?.Value }
    $credits = [Math]::Round((@($recs | ForEach-Object { Get-Field $_ 'aiCredits' } | Where-Object { $null -ne $_ } | ForEach-Object { [double]$_ }) | Measure-Object -Sum).Sum, 1)
    [void]$report.AppendLine("Runs recorded: $($recs.Count); measured credits: $credits (cap $MaxCredits). Setups: $($Configuration -join ', '); models: $($Model -join ', '); trials: $Iterations.")
    foreach ($g in @($recs | Group-Object { "$(Get-Field $_ 'configuration') | $(Get-Field $_ 'model')" } | Sort-Object Name)) {
        $pass = @($g.Group | Where-Object { (Get-Field $_ 'taskStatus') -eq 'pass' }).Count
        [void]$report.AppendLine("- $($g.Name): $pass of $($g.Count) passed")
    }
}
foreach ($r in $results) {
    [void]$report.AppendLine()
    [void]$report.AppendLine("## Run $($r.run): exit $($r.exit)")
    [void]$report.AppendLine()
    [void]$report.AppendLine('```text')
    foreach ($l in $r.tail) { [void]$report.AppendLine($l) }
    [void]$report.AppendLine('```')
}
# A report from a different job with the same label is never overwritten: this job gets the next free suffix
# (-2, -3, ...). Resuming the same job (same run folder) updates its own report.
$name = "$Box-validate-$Label"; $n = 1
while ((Test-Path (Join-Path $ReportDir "$name.md")) -and -not ((Get-Content -Raw (Join-Path $ReportDir "$name.md")) -match [regex]::Escape("Run folder on the box: $(Split-Path $RunDir -Leaf)"))) {
    $n++; $name = "$Box-validate-$Label-$n"
}
Set-Content (Join-Path $ReportDir "$name.md") $report.ToString() -Encoding utf8NoBOM
# Full per-case records travel with the report, so the results can be checked without opening the box. The agent's
# session events (events.jsonl) come too, for investigating a result, and so does each app fixture's results.json,
# validation-run.log and launch-output.txt, to explain a wrong checker result. Built apps and packages (anything under
# app\, bin\, obj\ or node_modules\) stay on the box to keep the zip small. The control folder is private and these zips
# are never published. run.ps1 already scrubs the Copilot token from each trial's files; anything still shaped like a
# GitHub token is redacted again here before it leaves the box. A checker's screenshot evidence (a .png in the same folder
# as its check.json, up to 2 MB) comes too; no other images do.
foreach ($r in $results) {
    if (-not $r.out -or -not (Test-Path $r.out)) { continue }
    $files = @(Get-ChildItem $r.out -Recurse -File -Include 'runs.jsonl', 'check.json', 'events.jsonl', 'validation-report.md', 'validation-report.json', 'results.json', 'validation-run.log', 'launch-output.txt', '*.png' -ErrorAction SilentlyContinue |
        Where-Object { $_.Extension -ne '.png' -or ((Test-Path -LiteralPath (Join-Path $_.DirectoryName 'check.json')) -and $_.Length -le 2MB) } |
        Where-Object { -not (@([System.IO.Path]::GetRelativePath($r.out, $_.FullName) -split '[\\/]' | Select-Object -SkipLast 1) | Where-Object { $_ -in 'app', 'bin', 'obj', 'node_modules' }) })
    if (-not $files) { continue }
    $stage = Join-Path $RunDir "stage-$($r.run)"
    Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
    foreach ($f in $files) {
        $dest = Join-Path $stage ([System.IO.Path]::GetRelativePath($r.out, $f.FullName))
        New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
        if ($f.Name -eq 'events.jsonl') {
            $text = [System.IO.File]::ReadAllText($f.FullName) -replace '\b(gh[opsur]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,})', '***'
            [System.IO.File]::WriteAllText($dest, $text)
        }
        else { Copy-Item $f.FullName $dest }
    }
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath (Join-Path $ReportDir "$name-run$($r.run).zip") -Force
}
Write-Status ($ok ? 'finished' : 'failed') (@($results | ForEach-Object { "run $($_.run): $($_.lastLine)" }) -join ' | ')
[ordered]@{ at = (Get-Date).ToUniversalTime().ToString('o'); ok = $ok; label = $Label } | ConvertTo-Json | Set-Content (Join-Path $RunDir 'finished.json') -Encoding utf8NoBOM
exit ($ok ? 0 : 1)

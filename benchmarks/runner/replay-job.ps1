#Requires -Version 7.4
<#
  Runs one no-credit UI-check replay on a box, started by control-poll.ps1 for `remote.ps1 replay`. control-poll has
  already put the requested origin commit in a separate worktree (-Worktree); this script runs that commit's
  benchmarks\actions\replay-ui-checks.ps1 in the box's desktop session, copies its results to the shared control
  folder, and always removes the worktree. The box's own checkout (-Repo) is never checked out or changed.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Label,
    [Parameter(Mandatory)][string]$Ref,
    [Parameter(Mandatory)][string]$Repo,
    [Parameter(Mandatory)][string]$Worktree,
    [Parameter(Mandatory)][string]$BenchHome,
    [Parameter(Mandatory)][string]$RunDir,
    [Parameter(Mandatory)][string]$ReportDir,
    [Parameter(Mandatory)][string]$Box,
    [string]$Cores = '0',
    [int]$Repeat = 3,
    [string]$Winapp,
    [int]$TimeoutMinutes = 90
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# The label names one folder under replay\; '.' or '..' would make the cleanup below delete BenchHome itself.
if ($Label -notmatch '^[A-Za-z0-9][\w.-]*$') { throw "Label '$Label' must start with a letter or digit and use only letters, digits, '.', '-' and '_'." }
$out = Join-Path $BenchHome "replay\$Label"
if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out -Recurse -Force }
New-Item -ItemType Directory -Force $out, $RunDir, $ReportDir | Out-Null
$log = Join-Path $out 'replay.log'
$started = Get-Date
function Write-Status([string]$Phase, [string]$Message) {
    # Best effort, as in validate-job.ps1: the control task copies status.json every minute and can briefly lock it.
    $json = [ordered]@{ phase = $Phase; runId = "replay-$Label"; shard = 'replay'; done = 0; planned = 0; harnessErrors = 0; retried = 0
        message = $Message; updatedAt = (Get-Date).ToUniversalTime().ToString('o') } | ConvertTo-Json
    for ($try = 1; $try -le 5; $try++) {
        try { [IO.File]::WriteAllText((Join-Path $RunDir 'status.json'), $json); return } catch { Start-Sleep -Milliseconds 200 }
    }
}
function Quote([string]$s) { "'" + $s.Replace("'", "''") + "'" }

$exitCode = $null; $timedOut = $false; $failure = $null
try {
    Import-Module (Join-Path $PSScriptRoot 'lib\DevBox.psm1') -Function Get-BenchDotnet, Use-BenchDotnet -Force
    $benchDotnet = Get-BenchDotnet -StateDir $BenchHome
    if ($benchDotnet.sdks) { Use-BenchDotnet -Root $benchDotnet.root }
    # -Command, not -File: the script's -Cores is an int list, which -File would pass as one string.
    $coreList = @($Cores -split ',' | Where-Object { $_ -ne '' } | ForEach-Object { [int]$_ })
    $command = "& $(Quote (Join-Path $Worktree 'benchmarks\actions\replay-ui-checks.ps1')) -Out $(Quote $out) -Label $(Quote $Box) -Cores $($coreList -join ',') -Repeat $Repeat"
    if ($benchDotnet.sdks) { $command += " -DotnetDir $(Quote $benchDotnet.root)" }
    if ($Winapp) { $command += " -WinappDir $(Quote $Winapp)" }
    Write-Status 'running' "replay $Label at $($Ref.Substring(0, 9)): cores $($coreList -join ','), $Repeat repeats"
    $errLog = Join-Path $RunDir 'replay.stderr.log'
    $p = Start-Process -FilePath (Get-Process -Id $PID).Path -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-Command', $command) `
        -WorkingDirectory $Worktree -NoNewWindow -PassThru -RedirectStandardOutput $log -RedirectStandardError $errLog
    $null = $p.Handle
    if ($p.WaitForExit($TimeoutMinutes * 60 * 1000)) { $exitCode = $p.ExitCode }
    else { $timedOut = $true; $p.Kill($true); $p.WaitForExit(30000) | Out-Null }
    if ((Test-Path $errLog) -and (Get-Item $errLog).Length) { Add-Content $log (Get-Content -Raw $errLog) }
}
catch { $failure = $_.Exception.Message }
finally {
    # Always: the worktree goes, whatever happened above.
    & git -C $Repo worktree remove --force $Worktree 2>&1 | Out-Null
    if (Test-Path -LiteralPath $Worktree) { Remove-Item -LiteralPath $Worktree -Recurse -Force -ErrorAction SilentlyContinue }
    & git -C $Repo worktree prune 2>&1 | Out-Null
}

$removed = -not (Test-Path -LiteralPath $Worktree)
$before = (Test-Path (Join-Path $RunDir 'checkout-before.json')) ? (Get-Content -Raw (Join-Path $RunDir 'checkout-before.json') | ConvertFrom-Json) : $null
$headNow = "$(& git -C $Repo rev-parse HEAD 2>$null)".Trim()
$statusNow = @(& git -C $Repo status --porcelain 2>$null)
$headSame = $before -and $before.head -eq $headNow
$statusSame = $before -and ((@($before.status) -join "`n") -eq ($statusNow -join "`n"))

$dest = Join-Path $ReportDir "$Box-replay-$Label"
New-Item -ItemType Directory -Force $dest | Out-Null
foreach ($n in 'replay.jsonl', 'replay.md', 'replay.log') { if (Test-Path (Join-Path $out $n)) { Copy-Item (Join-Path $out $n) $dest -Force } }

$ok = -not $failure -and -not $timedOut -and $exitCode -eq 0
$tail = (Test-Path $log) ? @(Get-Content $log -Tail 40) : @()
$minutes = [Math]::Round(((Get-Date) - $started).TotalMinutes, 1)
$why = if ($failure) { "could not start: $failure" } elseif ($timedOut) { "stopped after $TimeoutMinutes minutes (process tree killed)" } else { "exit $exitCode" }
$report = @(
    "# Replay $Label on ${Box}: $($ok ? 'PASSED' : 'FAILED')"
    ''
    "- Result: $why"
    "- Ref: $Ref"
    "- Duration: $minutes min"
    "- Results: reports\$Box-replay-$Label\ (replay.jsonl, replay.md, replay.log)"
    "- Replay worktree removed: $($removed ? 'yes' : "no, $Worktree is still there")"
    "- Box checkout HEAD unchanged: $($headSame ? "yes ($headNow)" : "NO (before $($before ? $before.head : 'unknown'), now $headNow)")"
    "- Box checkout git status unchanged: $($statusSame ? 'yes' : 'NO')"
    ''
    '## Last 40 lines of output'
    ''
    '```text'
    $tail
    '```'
) -join "`n"
Set-Content (Join-Path $ReportDir "$Box-replay-$Label.md") $report -Encoding utf8NoBOM
Write-Status ($ok ? 'finished' : 'failed') "replay $Label $($ok ? 'passed' : 'failed'): $why"
[ordered]@{ at = (Get-Date).ToUniversalTime().ToString('o'); ok = $ok; label = $Label } | ConvertTo-Json | Set-Content (Join-Path $RunDir 'finished.json') -Encoding utf8NoBOM
exit ($ok ? 0 : 1)

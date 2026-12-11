#Requires -Version 7.4
<#
  Restarts a benchmark run whose run.ps1 process died. Scheduled task WinappBench-Watchdog runs this every
  5 minutes in the signed-in user's desktop session. It reads C:\winapp-bench\active-run.json (written by run.ps1);
  if that run's process is gone and nobody stopped the run (no stopped.json), it starts run.ps1 -Resume and notes
  it in the run's interventions.log. Every run it also writes C:\winapp-bench\heartbeat.json.
#>
[CmdletBinding()]
param([string]$StateDir = 'C:\winapp-bench')
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
# Read before dot-sourcing below, which replaces $MyInvocation in this scope.
$script:WatchdogDotSourced = $MyInvocation.InvocationName -eq '.'
Import-Module (Join-Path $PSScriptRoot 'lib\DevBox.psm1') -Force
. (Join-Path $PSScriptRoot 'console-on-disconnect.ps1') -StateDir $StateDir

$script:RestartMarker = 'watchdog restarted run.ps1 after the process exited'
$script:MaxRestartsPerHour = 3
$script:RestartCooldown = [TimeSpan]::FromMinutes(10)

function Test-RunProcessAlive {
    <#
      Is run.ps1 still running? A process with the saved pid that started well after the run's startedAt is a
      different program that reused the pid. A process we may not inspect counts as alive, so the watchdog never
      starts a second copy of the run.
    #>
    param($Run, [scriptblock]$GetProcess = { param([int]$Id) Get-Process -Id $Id -ErrorAction SilentlyContinue })
    if ($null -eq $Run.pid) { return $false }
    $proc = & $GetProcess $Run.pid
    if (-not $proc) { return $false }
    if ($proc.ProcessName -notin @('pwsh', 'powershell')) { return $false }
    try {
        if ($Run.startedAt -and $proc.StartTime.ToUniversalTime() -gt $Run.startedAt.AddMinutes(2)) { return $false }
    } catch { return $true }
    return $true
}

function Get-RecentRestarts {
    param([string]$RunDir)
    $log = Join-Path $RunDir 'interventions.log'
    if (-not (Test-Path -LiteralPath $log)) { return @() }
    $styles = [System.Globalization.DateTimeStyles]::AssumeUniversal -bor [System.Globalization.DateTimeStyles]::AdjustToUniversal
    @(Get-Content -LiteralPath $log | Where-Object { $_ -like "*$script:RestartMarker*" } | ForEach-Object {
            $stamp = ($_ -split ' ', 2)[0]
            $t = [datetime]::MinValue
            if ([datetime]::TryParse($stamp, [System.Globalization.CultureInfo]::InvariantCulture, $styles, [ref]$t)) { $t }
        })
}

function Get-WatchdogDecision {
    <#
      What to do this round: none, wait, restart, or give-up (run.ps1 keeps dying; a person must look).
    #>
    param($Run, [bool]$ProcessAlive, [datetime[]]$RecentRestarts = @(), [datetime]$Now = [datetime]::UtcNow)
    if (-not $Run) { return [pscustomobject]@{ action = 'none'; reason = 'No run is active.' } }
    if ($Run.stopped) { return [pscustomobject]@{ action = 'none'; reason = 'The run was stopped on purpose (stopped.json).' } }
    if ($Run.PSObject.Properties['finished'] -and $Run.finished) { return [pscustomobject]@{ action = 'none'; reason = 'The run finished (finished.json).' } }
    # Validation and calibration jobs started by remote.ps1 aren't resumable; their report says how they ended.
    if ($Run.PSObject.Properties['runId'] -and "$($Run.runId)" -like 'validate-*') { return [pscustomobject]@{ action = 'none'; reason = "$($Run.runId) is a remote.ps1 job; it is never restarted." } }
    if ($ProcessAlive) { return [pscustomobject]@{ action = 'none'; reason = "run.ps1 is running (pid $($Run.pid))." } }
    $last = @($RecentRestarts | Sort-Object -Descending) | Select-Object -First 1
    if ($last -and ($Now - $last) -lt $script:RestartCooldown) {
        return [pscustomobject]@{ action = 'wait'; reason = "Restarted run.ps1 at $(Format-Utc $last); waiting for it to start." }
    }
    $lastHour = @($RecentRestarts | Where-Object { $_ -gt $Now.AddHours(-1) })
    if ($lastHour.Count -ge $script:MaxRestartsPerHour) {
        return [pscustomobject]@{ action = 'give-up'; reason = "run.ps1 exited $($lastHour.Count) times in the last hour; not restarting it again." }
    }
    return [pscustomobject]@{ action = 'restart'; reason = "run.ps1 (pid $($Run.pid)) is not running and the run was not stopped." }
}

function Get-DesktopState {
    # 'unlocked' when this session's input desktop is the normal one; 'locked' on the lock or sign-in screen.
    if (-not ('WinappBench.Desktop' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
namespace WinappBench {
public static class Desktop {
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformationW(IntPtr obj, int index, StringBuilder info, int length, out int needed);
    public static string InputDesktopName() {
        IntPtr h = OpenInputDesktop(0, false, 0x0001);
        if (h == IntPtr.Zero) return null;
        try {
            var sb = new StringBuilder(256); int needed;
            return GetUserObjectInformationW(h, 2, sb, sb.Capacity * 2, out needed) ? sb.ToString() : null;
        } finally { CloseDesktop(h); }
    }
}
}
'@
    }
    $name = [WinappBench.Desktop]::InputDesktopName()
    if ($name -eq 'Default') { return 'unlocked' }
    if ($null -eq $name -or $name -eq 'Winlogon') { return 'locked' }
    return $name.ToLowerInvariant()
}

function Write-Heartbeat {
    param([string]$StateDir, $Decision, [datetime]$Now = [datetime]::UtcNow)
    $sessionId = (Get-Process -Id $PID).SessionId
    $session = $null; $desktop = 'unknown'
    try { $session = @(Get-Sessions) | Where-Object { $_.id -eq $sessionId } | Select-Object -First 1 } catch { $session = $null }
    try { $desktop = Get-DesktopState } catch { $desktop = 'unknown' }
    [ordered]@{
        time         = $Now.ToString('yyyy-MM-ddTHH:mm:ssZ')
        sessionId    = $sessionId
        sessionState = if ($session) { $session.state } else { $null }
        onConsole    = [bool]($session -and $session.name -eq 'Console')
        desktop      = $desktop
        watchdog     = $Decision.action
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $StateDir 'heartbeat.json') -Encoding utf8
}

function Start-ResumeRun {
    # Through the WinappBench-Resume task, so run.ps1 does not belong to this short-lived task's process tree.
    param([string]$Repo)
    try {
        Start-ScheduledTask -TaskPath '\WinappBench\' -TaskName 'WinappBench-Resume'
        return 'task WinappBench-Resume'
    } catch {
        $pwsh = Join-Path $PSHOME 'pwsh.exe'
        $runPs1 = Join-Path $Repo 'benchmarks\run.ps1'
        $style = ($env:WINAPP_BENCH_HIDE_WINDOWS -or $env:WINAPP_BENCH_TEST_ISOLATED) ? 'Hidden' : 'Normal'
        Start-Process -FilePath $pwsh -WorkingDirectory $Repo -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$runPs1`"", '-Resume') -WindowStyle $style | Out-Null
        return 'new pwsh process'
    }
}

function Invoke-Watchdog {
    param(
        [string]$StateDir = 'C:\winapp-bench',
        [datetime]$Now = [datetime]::UtcNow,
        [scriptblock]$GetProcess = { param([int]$Id) Get-Process -Id $Id -ErrorAction SilentlyContinue },
        [scriptblock]$StartRun = { param([string]$Repo) Start-ResumeRun -Repo $Repo },
        [switch]$NoHeartbeat
    )
    $run = Get-ActiveRun -StateDir $StateDir
    $alive = $false; $restarts = @()
    if ($run -and -not $run.stopped) {
        $alive = Test-RunProcessAlive -Run $run -GetProcess $GetProcess
        $restarts = @(Get-RecentRestarts -RunDir $run.runDir)
    }
    $decision = Get-WatchdogDecision -Run $run -ProcessAlive $alive -RecentRestarts $restarts -Now $Now
    $stamp = $Now.ToString('yyyy-MM-ddTHH:mm:ssZ')
    switch ($decision.action) {
        'restart' {
            $repo = $null
            $boxPath = Join-Path $StateDir 'box.json'
            if (Test-Path -LiteralPath $boxPath) { $repo = (Get-Content -LiteralPath $boxPath -Raw | ConvertFrom-Json).repo }
            if (-not $repo) { $repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path }
            $how = & $StartRun $repo
            Add-Content -LiteralPath (Join-Path $run.runDir 'interventions.log') -Encoding utf8 `
                -Value "$stamp $script:RestartMarker (pid $($run.pid); started via $how)"
        }
        'give-up' {
            $alerts = Join-Path $StateDir 'alerts'
            if (-not (Test-Path -LiteralPath $alerts)) { New-Item -ItemType Directory -Path $alerts -Force | Out-Null }
            $last = @($restarts | Sort-Object -Descending) | Select-Object -First 1
            $already = Get-ChildItem -LiteralPath $alerts -Filter 'watchdog-*.txt' -File -ErrorAction SilentlyContinue |
                Where-Object { -not $last -or $_.LastWriteTimeUtc -gt $last }
            if (-not $already) {
                @("Time: $stamp", "Problem: $($decision.reason)",
                    "Next step: Read the logs in $($run.runDir), fix the cause, then run: pwsh benchmarks\run.ps1 -Resume") |
                    Set-Content -LiteralPath (Join-Path $alerts "watchdog-$($Now.ToString('yyyyMMddTHHmmssZ')).txt") -Encoding utf8
                Add-Content -LiteralPath (Join-Path $run.runDir 'interventions.log') -Encoding utf8 -Value "$stamp watchdog: $($decision.reason)"
            }
        }
    }
    if (-not $NoHeartbeat) { Write-Heartbeat -StateDir $StateDir -Decision $decision -Now $Now }
    return $decision
}

if (-not $script:WatchdogDotSourced) {
    if (-not (Test-Path -LiteralPath $StateDir)) { exit 0 }
    $null = Invoke-Watchdog -StateDir $StateDir
}

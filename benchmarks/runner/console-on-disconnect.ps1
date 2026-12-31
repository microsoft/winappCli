#Requires -Version 7.4
<#
  Keeps the benchmark desktop alive when Remote Desktop disconnects. Scheduled task
  WinappBench-ConsoleOnDisconnect runs this as SYSTEM on every Remote Desktop disconnect. It moves the benchmark
  user's disconnected session to the console (tscon <id> /dest:console), where it stays unlocked and keeps
  rendering, so UI Automation trials keep working. A session that is still connected is never moved.
  setup-runner.ps1 passes the benchmark user in the task's arguments (-BenchUser), which only administrators can change. The
  script never reads the user from a file the user can write, since it runs as SYSTEM.
  Log: %ProgramFiles%\WinappBench\logs\console-handoff.log (only administrators can change it).
#>
[CmdletBinding()]
param(
    [string]$BenchUser,
    [string]$LogDir = (Join-Path $env:ProgramFiles 'WinappBench\logs'),
    [int]$SettleSeconds = 3
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:WtsStateNames = @('Active', 'Conn', 'ConnQ', 'Shadow', 'Disc', 'Idle', 'Listen', 'Reset', 'Down', 'Init')

function ConvertFrom-QuerySession {
    <#
      Parses `query session` output. Column 0 holds '>' for the current session; a disconnected session has no
      session name, so its first token is the user name. Lines without a numeric id (the header) are skipped.
    #>
    param([AllowEmptyString()][string[]]$Text)
    foreach ($line in $Text) {
        if ([string]::IsNullOrWhiteSpace($line) -or $line.Length -lt 2) { continue }
        $body = $line.Substring(1)
        $hasName = -not [char]::IsWhiteSpace($body[0])
        $tokens = @(-split $body)
        $idIndex = -1
        for ($i = 0; $i -lt $tokens.Count; $i++) { if ($tokens[$i] -match '^\d+$') { $idIndex = $i; break } }
        if ($idIndex -lt 0 -or $idIndex + 1 -ge $tokens.Count) { continue }
        $before = @($tokens | Select-Object -First $idIndex)
        $name = $null; $user = $null
        if ($hasName) {
            $name = $before | Select-Object -First 1
            if ($before.Count -gt 1) { $user = $before[1] }
        } elseif ($before.Count -gt 0) { $user = $before[0] }
        [pscustomobject]@{ id = [int]$tokens[$idIndex]; name = $name; user = $user; domain = $null; state = $tokens[$idIndex + 1] }
    }
}

function Get-WtsSessions {
    if (-not ('WinappBench.Wts' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
namespace WinappBench {
public static class Wts {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WTS_SESSION_INFO { public int SessionId; public IntPtr WinStationName; public int State; }
    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSEnumerateSessionsW(IntPtr server, int reserved, int version, out IntPtr info, out int count);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQuerySessionInformationW(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytes);
    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);
    private static string Query(int id, int infoClass) {
        IntPtr buffer; int bytes;
        if (!WTSQuerySessionInformationW(IntPtr.Zero, id, infoClass, out buffer, out bytes)) return null;
        try { return Marshal.PtrToStringUni(buffer); } finally { WTSFreeMemory(buffer); }
    }
    // Returns id, name, user, domain, state (WTS_CONNECTSTATE_CLASS) for each session.
    public static object[][] List() {
        IntPtr info; int count;
        if (!WTSEnumerateSessionsW(IntPtr.Zero, 0, 1, out info, out count)) throw new System.ComponentModel.Win32Exception();
        var result = new List<object[]>();
        try {
            int size = Marshal.SizeOf(typeof(WTS_SESSION_INFO));
            for (int i = 0; i < count; i++) {
                var s = Marshal.PtrToStructure<WTS_SESSION_INFO>(info + i * size);
                result.Add(new object[] { s.SessionId, Marshal.PtrToStringUni(s.WinStationName), Query(s.SessionId, 5), Query(s.SessionId, 7), s.State });
            }
        } finally { WTSFreeMemory(info); }
        return result.ToArray();
    }
}
}
'@
    }
    foreach ($s in [WinappBench.Wts]::List()) {
        $stateIndex = [int]$s[4]
        [pscustomobject]@{
            id     = [int]$s[0]
            name   = if ($s[1]) { [string]$s[1] } else { $null }
            user   = if ($s[2]) { [string]$s[2] } else { $null }
            domain = if ($s[3]) { [string]$s[3] } else { $null }
            state  = if ($stateIndex -ge 0 -and $stateIndex -lt $script:WtsStateNames.Count) { $script:WtsStateNames[$stateIndex] } else { "$stateIndex" }
        }
    }
}

function Get-Sessions {
    # WTS API first (exact names, not localized); `query session` text if that fails.
    try { return @(Get-WtsSessions) }
    catch { return @(ConvertFrom-QuerySession -Text @(& "$env:SystemRoot\System32\query.exe" session 2>$null)) }
}

function Test-SessionUser {
    <#
      Does a session belong to the benchmark user ("DOMAIN\user" from box.json)? `query session` cuts user names
      at 20 characters, so a 20-character name also matches a longer user name that starts with it.
    #>
    param($Session, [Parameter(Mandatory)][string]$User)
    if (-not $Session.user) { return $false }
    $parts = $User -split '\\', 2
    $wantUser = $parts[-1]
    $wantDomain = if ($parts.Count -eq 2) { $parts[0] } else { $null }
    if ($Session.domain -and $wantDomain -and $Session.domain -ne $wantDomain) { return $false }
    if ($Session.user -eq $wantUser) { return $true }
    return $Session.user.Length -ge 20 -and $wantUser.StartsWith($Session.user, [StringComparison]::OrdinalIgnoreCase)
}

function Select-SessionToMove {
    <#
      Picks the one session to move to the console, or none. Only a disconnected session of the benchmark user is
      moved, and only when that user has no connected session and exactly one disconnected session.
    #>
    param([object[]]$Sessions, [Parameter(Mandatory)][string]$User)
    $mine = @($Sessions | Where-Object { $_.id -ne 0 -and (Test-SessionUser -Session $_ -User $User) })
    if ($mine.Count -eq 0) { return [pscustomobject]@{ session = $null; reason = "no session belongs to $User" } }
    $connected = @($mine | Where-Object { $_.state -ne 'Disc' })
    if ($connected.Count -gt 0) {
        return [pscustomobject]@{ session = $null; reason = "session $($connected[0].id) is still $($connected[0].state); nothing to move" }
    }
    $disc = @($mine | Where-Object { $_.state -eq 'Disc' })
    if ($disc.Count -gt 1) {
        return [pscustomobject]@{ session = $null; reason = "$($disc.Count) disconnected sessions ($(($disc.id) -join ', ')); not guessing which one" }
    }
    return [pscustomobject]@{ session = $disc[0]; reason = "session $($disc[0].id) is disconnected" }
}

function Write-HandoffLog {
    # setup-runner.ps1 creates the folder. It is never created here: a folder made by this script would get the
    # parent's permissions, which may let the user replace it.
    param([string]$LogDir, [string]$Message)
    if (-not (Test-Path -LiteralPath $LogDir -PathType Container)) { return }
    Add-Content -LiteralPath (Join-Path $LogDir 'console-handoff.log') -Encoding utf8 `
        -Value ('{0} {1}' -f [datetime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ'), $Message)
}

function Invoke-ConsoleHandoff {
    param(
        [string]$User,
        [string]$LogDir = (Join-Path $env:ProgramFiles 'WinappBench\logs'),
        [int]$SettleSeconds = 3,
        [scriptblock]$GetSessions = { Get-Sessions },
        [scriptblock]$Tscon = { param([int]$Id) & "$env:SystemRoot\System32\tscon.exe" $Id /dest:console 2>&1 | Out-Null; $LASTEXITCODE }
    )
    if (-not $User) { Write-HandoffLog $LogDir 'session=- action=none reason=the task has no -BenchUser argument; run setup-runner.ps1 again'; return 'none' }

    # Give Windows a moment to settle the session state after the disconnect event.
    if ($SettleSeconds -gt 0) { Start-Sleep -Seconds $SettleSeconds }
    $pick = Select-SessionToMove -Sessions @(& $GetSessions) -User $User
    if (-not $pick.session) { Write-HandoffLog $LogDir "session=- action=none reason=$($pick.reason)"; return 'none' }

    # Check again right before moving: the person may have reconnected in the meantime.
    $id = $pick.session.id
    $now = @(& $GetSessions) | Where-Object { $_.id -eq $id } | Select-Object -First 1
    if (-not $now -or $now.state -ne 'Disc') {
        Write-HandoffLog $LogDir "session=$id action=none reason=reconnected or gone before tscon"
        return 'none'
    }
    $code = & $Tscon $id
    Write-HandoffLog $LogDir "session=$id action=tscon exit=$code"
    return "moved:$id"
}

if ($MyInvocation.InvocationName -ne '.') {
    try { $null = Invoke-ConsoleHandoff -User $BenchUser -LogDir $LogDir -SettleSeconds $SettleSeconds }
    catch { Write-HandoffLog $LogDir "session=- action=error reason=$($_.Exception.Message)"; exit 1 }
}

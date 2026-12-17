#Requires -Version 7.4
<#
  Read-only probes of the box a run uses: version fingerprint, scenario versions, the interactive desktop,
  disk and leftover processes. run.ps1 uses them for preflight and before every trial. Each probe that runs a
  program takes an -Invoker scriptblock so tests can replace it.
#>
Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot 'RunPlan.psm1')

$script:DefaultInvoker = { param([string]$File, [string[]]$Arguments) $out = & $File @Arguments 2>$null; [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = @($out) } }

function Get-FileTreeHash {
    # SHA-256 over every file's relative path and content, in a fixed order. Same files, same hash, on any box.
    param([Parameter(Mandatory)][string[]]$Path, [Parameter(Mandatory)][string]$Root)
    $lines = foreach ($p in $Path) {
        if (-not (Test-Path -LiteralPath $p)) { continue }
        Get-ChildItem -LiteralPath $p -Recurse -File -Force | Where-Object { $_.FullName -notmatch '[\\/](node_modules|bin|obj|\.vs)[\\/]' } | ForEach-Object {
            $rel = [System.IO.Path]::GetRelativePath($Root, $_.FullName).Replace('\', '/')
            $bytes = [System.IO.File]::ReadAllBytes($_.FullName)
            # Text files are hashed with LF line endings, so a checkout with CRLF gives the same hash.
            if ($bytes -notcontains 0) { $bytes = [System.Text.Encoding]::UTF8.GetBytes((([System.Text.Encoding]::UTF8.GetString($bytes)) -replace "`r`n", "`n")) }
            "$rel $([Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($bytes)))"
        }
    }
    return Get-Sha256Text (($lines | Sort-Object { $_ } -CaseSensitive) -join "`n")
}

function Get-ScenarioVersion {
    param([Parameter(Mandatory)][string]$RepoRoot, [Parameter(Mandatory)][string]$Track, [Parameter(Mandatory)][string]$Scenario)
    $bench = Join-Path $RepoRoot 'benchmarks'
    $paths = @(switch ($Track) {
        'app-builds' { @((Join-Path $bench "apps\scenarios\$Scenario"), (Join-Path $bench 'apps\common')) }
        'skill-scenarios' { @((Join-Path $bench "tasks\tasks\$Scenario")) }
        # A routing prompt (dev or heldout) and the capability map that scores it.
        'skill-loading' {
            $dev = Join-Path $bench "agents\scenarios\$Scenario"
            @(((Test-Path -LiteralPath $dev) ? $dev : (Join-Path $bench "agents\scenarios\heldout\$Scenario")), (Join-Path $bench 'agents\capabilities.json'))
        }
        default { throw "Unknown track $Track" }
    })
    if (-not (Test-Path -LiteralPath $paths[0])) { throw "Scenario folder not found: $($paths[0])" }
    return Get-FileTreeHash -Path $paths -Root $RepoRoot
}

function Get-SkillsHash {
    # Hash of every skill name and description the agent can see, so a description change shows up even
    # when the commit is the same.
    param([Parameter(Mandatory)][string]$RepoRoot)
    $lines = foreach ($dir in 'plugins\winapp\skills', 'plugins\winui\agent-plugin\skills') {
        foreach ($f in Get-ChildItem (Join-Path $RepoRoot $dir) -Recurse -Filter SKILL.md -ErrorAction SilentlyContinue) {
            $text = (Get-Content -Raw $f.FullName) -replace "`r`n", "`n"
            if ($text -match '(?s)^---\n(.*?)\n---') {
                $front = $Matches[1]
                $name = if ($front -match '(?m)^name:\s*(.+)$') { $Matches[1].Trim() } else { $f.Directory.Name }
                $desc = if ($front -match '(?m)^description:\s*(.+)$') { $Matches[1].Trim() } else { '' }
                "$name`t$desc"
            }
        }
    }
    return Get-Sha256Text (($lines | Sort-Object -CaseSensitive) -join "`n")
}

function Get-PinnedCopilotVersion {
    # The Copilot CLI version both tracks use: the one benchmarks\apps\package-lock.json pins.
    param([Parameter(Mandatory)][string]$RepoRoot)
    $lock = Get-Content -Raw (Join-Path $RepoRoot 'benchmarks\apps\package-lock.json') | ConvertFrom-Json -AsHashtable
    return $lock['packages']['node_modules/@github/copilot']['version']
}

function Get-WindowsSandboxVersion {
    # The Microsoft Store Windows Sandbox app, which provides wsb. $null when it isn't installed for this user.
    $p = Get-AppxPackage -Name 'MicrosoftWindows.WindowsSandbox' -ErrorAction SilentlyContinue | Sort-Object Version -Descending | Select-Object -First 1
    return $p ? [string]$p.Version : $null
}

function Get-BuildToolsVersion {
    # The newest Microsoft.Windows.SDK.BuildTools in the NuGet cache: the one winapp and the tasks harness use.
    $root = $env:NUGET_PACKAGES ? $env:NUGET_PACKAGES : (Join-Path $env:USERPROFILE '.nuget\packages')
    $dirs = @(Get-ChildItem (Join-Path $root 'microsoft.windows.sdk.buildtools') -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '^\d+(\.\d+){1,3}$' })
    if (-not $dirs) { return $null }
    return ($dirs | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1).Name
}

function Get-Fingerprint {
    <#
      Every version a trial depends on, and a hash over them. run.ps1 computes it at preflight and again before
      each trial; if the hash changes, the run stops, because one run must use one set of versions.
    #>
    param(
        # The harness checkout.
        [Parameter(Mandatory)][string]$RepoRoot,
        # Where the plugins under test come from, and their commit (the release tag in a release run).
        [string]$ProductRoot = $RepoRoot,
        [string]$ProductCommit,
        [Parameter(Mandatory)][string]$WinappExe,
        # Corporate policies that limit an unattended run (idle lock, update pause); recorded, never changed.
        $ManagedPolicy,
        [scriptblock]$Invoker = $script:DefaultInvoker
    )
    $first = { param($r) if ($r.ExitCode -eq 0 -and $r.Output) { "$(@($r.Output | Where-Object { "$_".Trim() })[-1])".Trim() } else { $null } }
    $commit = & $first (& $Invoker 'git' @('-C', $RepoRoot, 'rev-parse', 'HEAD'))
    $product = $ProductCommit ? $ProductCommit : $commit
    $msbuild = $null
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path $vswhere) { $msbuild = & $first (& $Invoker $vswhere @('-latest', '-products', '*', '-requires', 'Microsoft.Component.MSBuild', '-property', 'catalog_productDisplayVersion')) }
    $cv = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' -ErrorAction SilentlyContinue
    $fp = [ordered]@{
        hash          = $null
        winappCommit  = $product
        winappVersion = & $first (& $Invoker $WinappExe @('--version'))
        plugins       = [ordered]@{ winapp = $product; winui = $product }
        skillsHash    = Get-SkillsHash -RepoRoot $ProductRoot
        copilotCli    = Get-PinnedCopilotVersion -RepoRoot $RepoRoot
        harness       = $commit
        os            = $cv ? "10.0.$($cv.CurrentBuild).$($cv.UBR)" : $null
        dotnetSdk     = & $first (& $Invoker 'dotnet' @('--version'))
        # Every SDK the trial's dotnet could pick (agents' `dotnet new` takes the newest), not only the default.
        dotnetSdks    = @((& $Invoker 'dotnet' @('--list-sdks')).Output | ForEach-Object { if ("$_" -match '^(\d+\.\d+\.\d+\S*)') { $Matches[1] } })
        msbuild       = $msbuild
        # Apps choose their Windows App SDK version when the agent creates them, so it is recorded per app,
        # not pinned per run.
        windowsAppSdk = $null
        windowsSandbox = Get-WindowsSandboxVersion
        windowsSdkBuildTools = Get-BuildToolsVersion
    }
    if ($ManagedPolicy) { $fp.managedPolicy = [ordered]@{ idleLockMinutes = $ManagedPolicy.idleLockMinutes; updatePauseBlocked = [bool]$ManagedPolicy.updatePauseBlocked } }
    $copy = [ordered]@{}; foreach ($k in $fp.Keys) { if ($k -ne 'hash') { $copy[$k] = $fp[$k] } }
    $fp.hash = Get-Sha256Text ($copy | ConvertTo-Json -Depth 5 -Compress)
    return $fp
}

$script:NativeLoaded = $false
function Initialize-Native {
    if ($script:NativeLoaded) { return }
    Add-Type -ErrorAction Stop -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class WinappBenchNative {
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("kernel32.dll")] public static extern bool ProcessIdToSessionId(uint pid, out uint session);
    [DllImport("wtsapi32.dll", SetLastError = true)] public static extern bool WTSQuerySessionInformation(IntPtr server, uint session, int infoClass, out IntPtr buffer, out uint bytes);
    [DllImport("wtsapi32.dll")] public static extern void WTSFreeMemory(IntPtr memory);
    [DllImport("kernel32.dll")] public static extern uint WTSGetActiveConsoleSessionId();
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X; public int Y; }
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    public static bool MakeTopmost(IntPtr h) { return SetWindowPos(h, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0040); }
    public static IntPtr RootWindowAt(int x, int y) { var p = new POINT(); p.X = x; p.Y = y; var w = WindowFromPoint(p); return w == IntPtr.Zero ? w : GetAncestor(w, 2); }
    [StructLayout(LayoutKind.Sequential)] public struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")] public static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
    public static long IdleMilliseconds() { var i = new LASTINPUTINFO(); i.cbSize = (uint)Marshal.SizeOf(i); if (!GetLastInputInfo(ref i)) return -1; return (long)(uint)(Environment.TickCount - (int)i.dwTime); }
    public static int ClientProtocol(uint session) {
        IntPtr buf; uint bytes;
        if (!WTSQuerySessionInformation(IntPtr.Zero, session, 16, out buf, out bytes)) return -1;
        try { return Marshal.ReadInt16(buf); } finally { WTSFreeMemory(buf); }
    }
    public static int ConnectState(uint session) {
        IntPtr buf; uint bytes;
        if (!WTSQuerySessionInformation(IntPtr.Zero, session, 8, out buf, out bytes)) return -1;
        try { return Marshal.ReadInt32(buf); } finally { WTSFreeMemory(buf); }
    }
}
'@
    $script:NativeLoaded = $true
}

function Get-SessionState {
    # Where this process's desktop is shown: console (on the box itself), remote (a Remote Desktop window), or
    # disconnected (nobody is attached, so nothing renders).
    Initialize-Native
    [uint32]$sid = 0
    [void][WinappBenchNative]::ProcessIdToSessionId([uint32]$PID, [ref]$sid)
    $console = [WinappBenchNative]::WTSGetActiveConsoleSessionId()
    $state = [WinappBenchNative]::ConnectState($sid)   # 0 active, 1 connected, 4 disconnected
    $kind = if ($state -eq 4) { 'disconnected' } elseif ($sid -eq $console) { 'console' } elseif ([WinappBenchNative]::ClientProtocol($sid) -eq 2) { 'remote' } else { 'unknown' }
    return [pscustomobject]@{ SessionId = $sid; Kind = $kind; ConnectState = $state }
}

function Test-SessionLocked {
    # True when the Windows lock screen is up in this session: LogonUI.exe runs in a session only while it is locked
    # (or at sign-in). A screen that is merely dark or covered is not locked.
    [uint32]$sid = 0; Initialize-Native; [void][WinappBenchNative]::ProcessIdToSessionId([uint32]$PID, [ref]$sid)
    return [bool](Get-Process LogonUI -ErrorAction SilentlyContinue | Where-Object SessionId -eq $sid)
}

function Resolve-DesktopState {
    <#
      Turns what the probe saw into one state and a plain reason, so the run can say what is actually wrong:
      draws, locked (the Windows lock screen), covered (another window sits on the test window), disconnected
      (no one is attached), or not-drawing (anything else, for example a minimized Remote Desktop window).
    #>
    param([string]$Session, [bool]$Locked, [bool]$NoForeground, [string]$CoveredBy, [bool]$PixelMatches, [string]$Seen)
    $out = { param($state, $reason) [pscustomobject]@{ State = $state; Renders = $state -eq 'draws'; Session = $Session; Reason = $reason; CoveredBy = $CoveredBy } }
    if ($Session -eq 'disconnected') { return & $out 'disconnected' 'The session is disconnected, so nothing is drawn.' }
    if ($Locked) { return & $out 'locked' 'The Windows lock screen is showing.' }
    if ($NoForeground) { return & $out 'not-drawing' 'No window has the foreground (a secure desktop, such as a permission prompt, may be showing).' }
    if ($PixelMatches) { return & $out 'draws' $null }
    if ($CoveredBy) { return & $out 'covered' "Another window ($CoveredBy) covers the test window." }
    return & $out 'not-drawing' "The screen showed $Seen instead of the test window (a minimized Remote Desktop window, or one on another virtual desktop?)."
}

function Test-DesktopRenders {
    <#
      True only when the desktop really draws: shows a small window of a random color for a moment and reads the
      color back from the screen where that window actually is. Reports which of these it is when it fails:
      locked, covered by another window, disconnected, or not drawing.
    #>
    param([scriptblock]$Session = { Get-SessionState })
    $s = & $Session
    if ($s.Kind -eq 'disconnected') { return Resolve-DesktopState -Session $s.Kind }
    Initialize-Native
    $locked = Test-SessionLocked
    $noForeground = [WinappBenchNative]::GetForegroundWindow() -eq [IntPtr]::Zero
    if ($locked -or $noForeground) { return Resolve-DesktopState -Session $s.Kind -Locked $locked -NoForeground $noForeground }
    Add-Type -AssemblyName System.Windows.Forms, System.Drawing
    $rand = [System.Random]::new()
    $want = [System.Drawing.Color]::FromArgb(255, $rand.Next(30, 225), $rand.Next(30, 225), $rand.Next(30, 225))
    $form = [System.Windows.Forms.Form]::new()
    try {
        $form.FormBorderStyle = 'None'; $form.ShowInTaskbar = $false; $form.TopMost = $true; $form.StartPosition = 'Manual'
        $form.BackColor = $want; $form.Size = [System.Drawing.Size]::new(40, 40); $form.Location = [System.Drawing.Point]::new(10, 10)
        $form.Show(); $form.Activate()
        # Form.TopMost doesn't always take (seen on a Dev Box and a desktop: any maximized window covered the test window),
        # so set it directly. A window that still covers it is then really always on top.
        [void][WinappBenchNative]::MakeTopmost($form.Handle)
        $deadline = [DateTime]::UtcNow.AddSeconds(3); $got = $null; $coveredBy = $null
        while ([DateTime]::UtcNow -lt $deadline) {
            [System.Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 100
            # The form's own position, in the same coordinates the screen copy uses (DPI scaling can move it).
            $b = $form.Bounds; $x = $b.X + [int]($b.Width / 2); $y = $b.Y + [int]($b.Height / 2)
            $top = [WinappBenchNative]::RootWindowAt($x, $y)
            $coveredBy = $null
            if ($top -ne [IntPtr]::Zero -and $top -ne $form.Handle) {
                [uint32]$owner = 0; [void][WinappBenchNative]::GetWindowThreadProcessId($top, [ref]$owner)
                $coveredBy = (Get-Process -Id $owner -ErrorAction SilentlyContinue).ProcessName ?? "process $owner"
            }
            $bmp = [System.Drawing.Bitmap]::new(1, 1)
            try {
                $g = [System.Drawing.Graphics]::FromImage($bmp)
                try { $g.CopyFromScreen($x, $y, 0, 0, [System.Drawing.Size]::new(1, 1)); $got = $bmp.GetPixel(0, 0) } catch { $got = $null } finally { $g.Dispose() }
            } finally { $bmp.Dispose() }
            if ($got -and [Math]::Abs($got.R - $want.R) -le 8 -and [Math]::Abs($got.G - $want.G) -le 8 -and [Math]::Abs($got.B - $want.B) -le 8) {
                return Resolve-DesktopState -Session $s.Kind -PixelMatches $true
            }
        }
        $seen = $got ? "($($got.R),$($got.G),$($got.B))" : 'nothing'
        return Resolve-DesktopState -Session $s.Kind -CoveredBy $coveredBy -Seen $seen
    } finally { $form.Close(); $form.Dispose() }
}
function Get-InsiderState {
    <#
      Read-only: whether this machine is enrolled in the Windows Insider program, with every raw registry value the
      verdict uses ($null when missing), so a person can check it. -ReadValue (path, name) replaces the registry read in tests.
    #>
    param([scriptblock]$ReadValue = { param($Path, $Name) try { (Get-ItemProperty -LiteralPath $Path -Name $Name -ErrorAction Stop).$Name } catch { $null } })
    $read = { param($Path, [string[]]$Names) $o = [ordered]@{}; foreach ($n in $Names) { $o[$n] = & $ReadValue $Path $n }; $o }
    $applicability = & $read 'HKLM:\SOFTWARE\Microsoft\WindowsSelfHost\Applicability' 'BranchName', 'Ring', 'ContentType', 'EnablePreviewBuilds'
    $selection = & $read 'HKLM:\SOFTWARE\Microsoft\WindowsSelfHost\UI\Selection' 'UIBranch', 'UIRing'
    $policy = & $read 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate' 'ManagePreviewBuilds', 'ManagePreviewBuildsPolicyValue'
    $build = & $read 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' 'BuildBranch', 'BuildLabEx', 'DisplayVersion', 'CurrentBuild', 'UBR'
    $enrolled = ("$($applicability.EnablePreviewBuilds)" -eq '1') -or -not [string]::IsNullOrWhiteSpace("$($applicability.BranchName)") -or
        -not [string]::IsNullOrWhiteSpace("$($selection.UIBranch)") -or ("$($policy.ManagePreviewBuildsPolicyValue)" -eq '2')
    return [ordered]@{ enrolled = [bool]$enrolled; applicability = $applicability; selection = $selection; policy = $policy; build = $build }
}

function Get-FreeDiskGb {
    param([string]$Path = $env:SystemDrive)
    $drive = [System.IO.DriveInfo]::new([System.IO.Path]::GetPathRoot((Resolve-Path $Path).Path))
    return [Math]::Round($drive.AvailableFreeSpace / 1GB, 1)
}

function Get-LeftoverBenchmarkProcesses {
    # Benchmark processes from an earlier run that would compete with this one: headless app runs and sandboxes.
    param([int[]]$Except = @($PID))
    @(Get-CimInstance Win32_Process -ErrorAction SilentlyContinue | Where-Object {
            $_.ProcessId -notin $Except -and (
                ($_.Name -eq 'node.exe' -and $_.CommandLine -match 'headless\.ts') -or
                ($_.Name -match '^(WindowsSandbox|WindowsSandboxRemoteSession)\.exe$') -or
                ($_.Name -eq 'pwsh.exe' -and $_.CommandLine -match 'benchmarks[\\/]+tasks[\\/]+run\.ps1'))
        } | ForEach-Object { "$($_.Name) (pid $($_.ProcessId))" })
}

function Test-ModelAnswers {
    # One tiny request per model, with the pinned Copilot CLI, to prove sign-in and model access before credits are spent.
    param([Parameter(Mandatory)][string]$CopilotExe, [Parameter(Mandatory)][string[]]$Model, [scriptblock]$Invoker = $script:DefaultInvoker)
    foreach ($m in $Model) {
        $r = & $Invoker $CopilotExe @('-p', 'Reply with the single word OK.', '--model', $m, '--no-color')
        $text = ($r.Output -join "`n")
        [pscustomobject]@{ Model = $m; Ok = ($r.ExitCode -eq 0 -and $text -match '\bOK\b'); Detail = ($r.ExitCode -eq 0 ? $null : "exit $($r.ExitCode): $($text.Substring(0, [Math]::Min(200, $text.Length)))") }
    }
}

function Get-IdleSeconds {
    # Seconds since the last keyboard or mouse input in this session, real or sent by a program (what the idle lock counts).
    Initialize-Native
    $ms = [WinappBenchNative]::IdleMilliseconds()
    return ($ms -lt 0) ? $null : [int]($ms / 1000)
}

function Get-LastBoot {
    # When Windows last started, and who asked for the restart before it (event 1074), for example Windows Update.
    $boot = (Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime()
    $why = $null
    try {
        $e = Get-WinEvent -FilterHashtable @{ LogName = 'System'; Id = 1074; StartTime = $boot.ToLocalTime().AddHours(-2); EndTime = $boot.ToLocalTime() } -MaxEvents 1 -ErrorAction Stop
        $why = ($e.Message -split "`r?`n" | Where-Object { $_.Trim() } | Select-Object -First 2) -join ' '
    } catch { $why = $null }
    return [pscustomobject]@{ At = $boot.ToString('o'); Reason = $why }
}

function Start-DesktopSampler {
    # Samples, every 30 seconds while a trial runs: idle seconds, and whether the desktop is locked (no foreground
    # window). Shows whether the harness's own UI automation keeps the idle lock away. Stop it with Stop-DesktopSampler.
    param([Parameter(Mandatory)][string]$OutPath, [int]$IntervalSeconds = 30)
    $module = Join-Path $PSScriptRoot 'BoxProbe.psm1'
    $stop = "$OutPath.stop"
    Remove-Item $stop -ErrorAction SilentlyContinue
    Start-ThreadJob -ArgumentList $module, $OutPath, $stop, $IntervalSeconds -ScriptBlock {
        param($module, $out, $stop, $interval)
        Import-Module $module
        $samples = [System.Collections.Generic.List[object]]::new()
        while (-not (Test-Path $stop)) {
            $s = Get-SessionState
            $locked = Test-SessionLocked; $noForeground = [WinappBenchNative]::GetForegroundWindow() -eq [IntPtr]::Zero
            $samples.Add([ordered]@{ at = (Get-Date).ToUniversalTime().ToString('o'); idleSeconds = (Get-IdleSeconds); locked = $locked; noForeground = $noForeground; session = $s.Kind })
            $samples | ConvertTo-Json -Depth 3 -AsArray | Set-Content $out -Encoding utf8NoBOM
            for ($i = 0; $i -lt $interval -and -not (Test-Path $stop); $i++) { Start-Sleep -Seconds 1 }
        }
    }
}

function Stop-DesktopSampler {
    # Returns a summary: samples taken, the longest idle time, and how many samples saw a locked desktop.
    param([Parameter(Mandatory)]$Job, [Parameter(Mandatory)][string]$OutPath)
    Set-Content "$OutPath.stop" '' ; $null = Wait-Job $Job -Timeout 10; Remove-Job $Job -Force -ErrorAction SilentlyContinue
    Remove-Item "$OutPath.stop" -ErrorAction SilentlyContinue
    $s = (Test-Path $OutPath) ? @(Get-Content -Raw $OutPath | ConvertFrom-Json) : @()
    $idle = @($s | ForEach-Object { $_.idleSeconds } | Where-Object { $null -ne $_ })
    return [pscustomobject]@{ samples = $s.Count; maxIdleSeconds = ($idle ? ($idle | Measure-Object -Maximum).Maximum : $null); lockedSamples = @($s | Where-Object { $_.PSObject.Properties['locked'] -and $_.locked }).Count }
}
function Reset-RunEnvironment {
    <#
      Starts a run from the environment a fresh sign-in gets (the machine and user variables in the registry), not
      whatever the starting shell carried. An agent's shell carries its own git (GIT_EXEC_PATH, credential helpers),
      GitHub tokens and Copilot feature flags; trials must never inherit those. Returns the names it removed.
    #>
    param([string[]]$Keep = @('WINAPP_BENCH_*', 'FAKE_RUNNER_*', 'SOAK_*', 'BENCH_*'))
    $standard = @('ALLUSERSPROFILE', 'APPDATA', 'CommonProgramFiles', 'CommonProgramFiles(x86)', 'CommonProgramW6432', 'CommonProgramFiles(Arm)', 'ProgramFiles(Arm)', 'COMPUTERNAME', 'ComSpec',
        'HOMEDRIVE', 'HOMEPATH', 'LOCALAPPDATA', 'LOGONSERVER', 'NUMBER_OF_PROCESSORS', 'OS', 'PATHEXT', 'PROCESSOR_ARCHITECTURE',
        'PROCESSOR_IDENTIFIER', 'PROCESSOR_LEVEL', 'PROCESSOR_REVISION', 'ProgramData', 'ProgramFiles', 'ProgramFiles(x86)', 'ProgramW6432',
        'PSModulePath', 'PUBLIC', 'SESSIONNAME', 'SystemDrive', 'SystemRoot', 'TEMP', 'TMP', 'USERDNSDOMAIN', 'USERDOMAIN',
        'USERDOMAIN_ROAMINGPROFILE', 'USERNAME', 'USERPROFILE', 'windir', 'OneDrive', 'OneDriveCommercial', 'OneDriveConsumer',
        'DriverData', 'PSExecutionPolicyPreference', 'POWERSHELL_DISTRIBUTION_CHANNEL', 'POWERSHELL_TELEMETRY_OPTOUT', 'PATH')
    $registry = @{}
    foreach ($scope in 'Machine', 'User') {
        foreach ($e in [Environment]::GetEnvironmentVariables($scope).GetEnumerator()) { $registry[[string]$e.Key] = [Environment]::ExpandEnvironmentVariables([string]$e.Value) }
    }
    $removed = [System.Collections.Generic.List[string]]::new()
    foreach ($e in @([Environment]::GetEnvironmentVariables('Process').GetEnumerator())) {
        $name = [string]$e.Key
        if ($registry.ContainsKey($name) -or $name -in $standard) { continue }
        if (@($Keep | Where-Object { $name -like $_ })) { continue }
        [Environment]::SetEnvironmentVariable($name, $null); $removed.Add($name)
    }
    # Variables the registry defines go back to their registry values (an agent may have changed them).
    foreach ($name in @($registry.Keys)) { if ($name -ne 'PATH' -and $name -ne 'Path') { [Environment]::SetEnvironmentVariable($name, $registry[$name]) } }
    $machinePath = [Environment]::ExpandEnvironmentVariables([string][Environment]::GetEnvironmentVariable('Path', 'Machine'))
    $userPath = [Environment]::ExpandEnvironmentVariables([string][Environment]::GetEnvironmentVariable('Path', 'User'))
    $env:PATH = (@($machinePath -split ';') + @($userPath -split ';') + @($PSHOME) | Where-Object { $_ } | Select-Object -Unique) -join ';'
    return @($removed | Sort-Object)
}
function Test-PinnedCopilot {
    <#
      Whether the harness's copilot.exe runs as the pinned version. node_modules is installed once and reused, so the
      binary itself is checked; if it isn't the pinned build (something replaced it), Repair reinstalls and it is
      checked again. Running is what it reports with auto-update off, which is what trials get.
    #>
    param([Parameter(Mandatory)][string]$Exe, [Parameter(Mandatory)][string]$Version, [scriptblock]$Repair)
    $pin = "\b$([regex]::Escape($Version))\b"
    $read = { param($a) ((& $Exe $a 2>&1 | Out-String) -replace '\s+', ' ').Trim() }
    $binary = & $read '--binary-version'; $before = $binary; $repaired = $false
    if ($binary -notmatch $pin -and $Repair) { & $Repair; $repaired = $true; $binary = & $read '--binary-version' }
    $running = & $read '--version'
    return [pscustomobject]@{ Ok = ($binary -match $pin -and $running -match $pin); Binary = $binary; BinaryBefore = $before; Running = $running; Repaired = $repaired }
}
Export-ModuleMember -Function Get-InsiderState, Test-SessionLocked, Resolve-DesktopState, Test-PinnedCopilot, Reset-RunEnvironment, Get-IdleSeconds, Get-LastBoot, Start-DesktopSampler, Stop-DesktopSampler, Get-FileTreeHash, Get-ScenarioVersion, Get-SkillsHash, Get-PinnedCopilotVersion, Get-WindowsSandboxVersion, Get-BuildToolsVersion, Get-Fingerprint, Get-SessionState, Test-DesktopRenders,
Get-FreeDiskGb, Get-LeftoverBenchmarkProcesses, Test-ModelAnswers

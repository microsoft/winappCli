#Requires -Version 7.4
<#
  Runs every minute on each box, in the signed-in desktop session (scheduled task WinappBench-Control, registered
  by setup-runner.ps1). Reads commands that remote.ps1 left in the shared control folder, starts or stops runs in
  this desktop session (a remote shell has no desktop, so trials can't run from one), and copies status back.

  Control folder layout (OneDrive by default):
    boxes\<box>\command.json   written by remote.ps1: { id, action: start|stop|status|validate|tasks|export|replay|..., args }
    boxes\<box>\ack.json       written here: { id, at, ok, message }
    boxes\<box>\status.json    written by run.ps1 while a run is going
    boxes\<box>\heartbeat.json written here every minute
    outbox\*.zip               shard zips written by run.ps1
    reports\<box>-validate-*   checker validation reports written by validate-job.ps1
    reports\<box>-export-*     a run shard's result files, written by the export command
#>
[CmdletBinding()]
param([string]$BenchHome = ($env:WINAPP_BENCH_HOME ? $env:WINAPP_BENCH_HOME : 'C:\winapp-bench'))
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$boxPath = Join-Path $BenchHome 'box.json'
if (-not (Test-Path $boxPath)) { return }
$box = Get-Content -Raw $boxPath | ConvertFrom-Json
if (-not $box.controlDir -or -not (Test-Path $box.controlDir)) { return }
$repo = $box.repo
$dir = Join-Path $box.controlDir "boxes\$($box.box)"
New-Item -ItemType Directory -Force $dir | Out-Null
$logPath = Join-Path $BenchHome 'logs\control.log'
New-Item -ItemType Directory -Force (Split-Path $logPath) | Out-Null
function Write-Log([string]$t) { Add-Content $logPath "$((Get-Date).ToUniversalTime().ToString('o'))  $t" }

function Get-ActiveRun {
    $p = Join-Path $BenchHome 'active-run.json'
    if (-not (Test-Path $p)) { return $null }
    $a = Get-Content -Raw $p | ConvertFrom-Json
    $running = [bool](Get-Process -Id $a.pid -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -match 'pwsh' })
    $finished = Test-Path (Join-Path $a.runDir 'finished.json')
    $stopped = Test-Path (Join-Path $a.runDir 'stopped.json')
    [pscustomobject]@{ Info = $a; Running = $running -and -not $finished -and -not $stopped; Finished = $finished }
}

function Get-LeftoverWork {
    # Benchmark work that is alive on this box right now, whatever active-run.json says: a run.ps1 (apps or tasks), a
    # validation job or a Windows Sandbox. A job's wrapper can end while its run.ps1 keeps going, and two runs on one box
    # would share the Sandbox and the CPU. Names only; returns an empty list when the box is free.
    $found = [System.Collections.Generic.List[string]]::new()
    # Tests set WINAPP_BENCH_TEST_ISOLATED so the real machine's processes and Sandboxes are never counted (or stopped).
    if ($env:WINAPP_BENCH_TEST_ISOLATED) { if ($env:WINAPP_BENCH_FAKE_LEFTOVER) { $found.Add($env:WINAPP_BENCH_FAKE_LEFTOVER) }; return , $found.ToArray() }
    $pattern = '(?i)benchmarks[\\/](tasks[\\/])?run\.ps1|validate-job\.ps1|validate-checks|replay-job\.ps1|replay-ui-checks\.ps1'
    foreach ($p in @(Get-CimInstance Win32_Process -Filter "Name='pwsh.exe' OR Name='powershell.exe' OR Name='node.exe'" -ErrorAction SilentlyContinue)) {
        if ($p.ProcessId -ne $PID -and $p.CommandLine -match $pattern) { $found.Add("$($Matches[0]) (pid $($p.ProcessId))") }
    }
    $wsb = Get-Command wsb -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($wsb) {
        try { $ids = @((& $wsb.Source list --raw 2>$null | ConvertFrom-Json).WindowsSandboxEnvironments | ForEach-Object Id); if ($ids) { $found.Add("Windows Sandbox $($ids -join ', ')") } } catch { }
    }
    # Tests stand in for a leftover process this way.
    if ($env:WINAPP_BENCH_FAKE_LEFTOVER) { $found.Add($env:WINAPP_BENCH_FAKE_LEFTOVER) }
    return , $found.ToArray()
}

function Stop-BenchWork {
    # Ends every benchmark job process on this box (validation jobs and run.ps1) and every Windows Sandbox. Returns what
    # it ended. Tests replace the actual stopping through WINAPP_BENCH_FAKE_LEFTOVER (nothing real to stop).
    $ended = [System.Collections.Generic.List[string]]::new()
    if ($env:WINAPP_BENCH_FAKE_LEFTOVER) { $ended.Add($env:WINAPP_BENCH_FAKE_LEFTOVER); Remove-Item Env:WINAPP_BENCH_FAKE_LEFTOVER; return , $ended.ToArray() }
    if ($env:WINAPP_BENCH_TEST_ISOLATED) { return , $ended.ToArray() }
    $pattern = '(?i)benchmarks[\\/](tasks[\\/])?run\.ps1|validate-job\.ps1|validate-checks|replay-job\.ps1|replay-ui-checks\.ps1'
    foreach ($p in @(Get-CimInstance Win32_Process -Filter "Name='pwsh.exe' OR Name='powershell.exe' OR Name='node.exe'" -ErrorAction SilentlyContinue)) {
        if ($p.ProcessId -ne $PID -and $p.CommandLine -match $pattern) {
            try { Stop-Process -Id $p.ProcessId -Force -ErrorAction Stop; $ended.Add("$($Matches[0]) (pid $($p.ProcessId))") } catch { }
        }
    }
    $wsb = Get-Command wsb -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($wsb) {
        foreach ($id in @(try { (& $wsb.Source list --raw 2>$null | ConvertFrom-Json).WindowsSandboxEnvironments | ForEach-Object Id } catch { })) {
            & $wsb.Source stop --id $id 2>&1 | Out-Null; $ended.Add("Windows Sandbox $id")
        }
    }
    return , $ended.ToArray()
}

# What this control script can do, so remote.ps1 can refuse an action a box's older copy would misread.
$Features = @('validate', 'tasks', 'resume', 'resume-run', 'busy-check', 'stop-jobs', 'signin-check', 'diag', 'hyperv-diag', 'product-pin', 'export', 'replay', 'bundle')

function Get-BoxDiagnostics {
    # Read-only facts for "why did a box go quiet": boot time, pending restart, recent updates and installs, shutdown
    # events, Remote Desktop state, Hyper-V state and which Windows session this control task runs in. Each part fails on its own.
    $since = (Get-Date).AddHours(-24)
    $try = { param([scriptblock]$s) try { & $s } catch { "could not read: $($_.Exception.Message)" } }
    $events = { param([string]$Log, $Filter, [int]$Max = 40)
        @(Get-WinEvent -FilterHashtable (@{ LogName = $Log; StartTime = $since } + $Filter) -MaxEvents $Max -ErrorAction Stop |
            ForEach-Object { [ordered]@{ at = $_.TimeCreated.ToUniversalTime().ToString('o'); id = $_.Id; provider = $_.ProviderName; message = ("$($_.Message)" -replace '\s+', ' ') -replace '^(.{300}).+', '$1…' } }) }
    Add-Type -Namespace WinappBench -Name Wts -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint WTSGetActiveConsoleSessionId();' -ErrorAction SilentlyContinue
    $rebootKeys = [ordered]@{
        componentServicing = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending'
        windowsUpdate      = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired'
    }
    [ordered]@{
        box = $box.box; at = (Get-Date).ToUniversalTime().ToString('o')
        lastBoot = & $try { (Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime().ToString('o') }
        rebootPending = & $try {
            $r = [ordered]@{}; foreach ($k in $rebootKeys.Keys) { $r[$k] = Test-Path $rebootKeys[$k] }
            $r.pendingFileRenames = [bool](Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager' -Name PendingFileRenameOperations -ErrorAction SilentlyContinue)
            $r }
        hyperV = & $try { [ordered]@{
            feature = & $try { $f = Get-CimInstance Win32_OptionalFeature -Filter "Name='Microsoft-Hyper-V-All'" -ErrorAction Stop
                if (-not $f) { 'Absent' } else { switch ([int]$f.InstallState) { 1 { 'Enabled' } 2 { 'Disabled' } 3 { 'Absent' } default { "Unknown ($($f.InstallState))" } } } }
            vmms = & $try { $s = Get-Service vmms -ErrorAction SilentlyContinue; $s ? "$($s.Status)" : 'missing' }
            defaultSwitch = [bool](Get-NetAdapter -Name 'vEthernet (Default Switch)' -ErrorAction SilentlyContinue)
            restartPending = [ordered]@{ componentServicing = Test-Path $rebootKeys.componentServicing; windowsUpdate = Test-Path $rebootKeys.windowsUpdate } } }
        windowsSandbox = & $try {
            $wsb = Get-Command wsb -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
            $r = [ordered]@{ wsbFound = [bool]$wsb; package = (Get-AppxPackage MicrosoftWindows.WindowsSandbox -ErrorAction SilentlyContinue | Select-Object -First 1)?.Version; listExitCode = $null; listOutput = $null }
            if ($wsb) {
                # A 30-second limit, so a stuck Sandbox service can't stall the control task.
                $psi = [System.Diagnostics.ProcessStartInfo]::new($wsb.Source, 'list --raw'); $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true; $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
                $proc = [System.Diagnostics.Process]::Start($psi); $out = $proc.StandardOutput.ReadToEndAsync(); $err = $proc.StandardError.ReadToEndAsync()
                if ($proc.WaitForExit(30000)) { $r.listExitCode = $proc.ExitCode; $text = "$($out.Result)$($err.Result)".Trim(); $r.listOutput = $text.Substring(0, [Math]::Min(200, $text.Length)) }
                else { $proc.Kill(); $r.listOutput = 'wsb list --raw did not finish within 30 seconds.' }
            }
            $r }
        shutdownEvents = & $try { & $events 'System' @{ Id = 1074, 1076, 6005, 6006, 6008, 41 } }
        windowsUpdate = & $try { & $events 'System' @{ ProviderName = 'Microsoft-Windows-WindowsUpdateClient' } }
        updateHistory = & $try {
            $s = (New-Object -ComObject Microsoft.Update.Session).CreateUpdateSearcher(); $n = $s.GetTotalHistoryCount()
            @($s.QueryHistory(0, [Math]::Min($n, 30)) | Where-Object { $_.Date -ge $since.ToUniversalTime() } | ForEach-Object { [ordered]@{ at = $_.Date.ToString('o'); result = $_.ResultCode; title = $_.Title } }) }
        intune = & $try { & $events 'Microsoft-Windows-DeviceManagement-Enterprise-Diagnostics-Provider/Admin' @{} 30 }
        installs = & $try { & $events 'Application' @{ ProviderName = 'MsiInstaller'; Id = 1033, 1034, 11707, 11724 } }
        remoteDesktop = & $try { [ordered]@{
            termService = "$((Get-Service TermService -ErrorAction Stop).Status)"
            listening3389 = [bool]@(Get-NetTCPConnection -LocalPort 3389 -State Listen -ErrorAction SilentlyContinue).Count
            fDenyTSConnections = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server' -Name fDenyTSConnections -ErrorAction Stop).fDenyTSConnections } }
        insider = & $try {
            # Read-only Windows Insider enrollment, with the raw registry values behind the verdict.
            Import-Module (Join-Path $PSScriptRoot 'lib\BoxProbe.psm1') -Function Get-InsiderState -Force
            Get-InsiderState }
        benchDotnet = & $try {
            # The benchmark's own .NET (SDKs and Windows desktop runtimes), from this box's state folder.
            Import-Module (Join-Path $PSScriptRoot 'lib\DevBox.psm1') -Function Get-BenchDotnet -Force
            $b = Get-BenchDotnet -StateDir $BenchHome
            [ordered]@{ root = $b.root; sdks = @($b.sdks); runtimes = @($b.runtimes); coreRuntimes = @($b.coreRuntimes) } }
        winappProducts = & $try { @(Get-ChildItem (Join-Path $BenchHome 'product') -Directory -ErrorAction Stop | ForEach-Object { $exe = Join-Path $_.FullName 'winapp.exe'; [ordered]@{ folder = $_.Name; winappExe = Test-Path $exe; version = (Test-Path $exe) ? (Get-Item $exe).VersionInfo.ProductVersion : $null } }) }
        session = & $try { [ordered]@{
            thisSessionId = (Get-Process -Id $PID).SessionId
            consoleSessionId = [WinappBench.Wts]::WTSGetActiveConsoleSessionId()
            sessions = @(& query.exe session 2>&1 | ForEach-Object { "$_".TrimEnd() }) } }
    }
}

function Get-AzSignInReport {
    # Why the keeper can't skip the nightly stop, without touching the desktop or printing a token: whether az can still get
    # a Dev Center token (and the Microsoft sign-in error code when it can't), when the box last signed in to az, and the
    # keeper's recent log, which lists each scheduled stop it skipped.
    $azDir = Join-Path $env:USERPROFILE '.azure'
    $files = foreach ($n in 'azureProfile.json', 'msal_token_cache.bin', 'msal_token_cache.json') {
        $f = Join-Path $azDir $n; if (Test-Path $f) { [ordered]@{ file = $n; lastWrite = (Get-Item $f).LastWriteTimeUtc.ToString('o') } }
    }
    $token = [ordered]@{ ok = $false; expiresOn = $null; errorCodes = @(); errorLines = @() }
    if (Get-Command az -ErrorAction SilentlyContinue) {
        $out = @(& az account get-access-token --resource 'https://devcenter.azure.com' --query expiresOn -o tsv 2>&1 | ForEach-Object { "$_" })
        if ($LASTEXITCODE -eq 0) { $token.ok = $true; $token.expiresOn = ($out | Select-Object -Last 1) }
        else {
            $token.errorCodes = @($out | Select-String -Pattern 'AADSTS\d+' -AllMatches | ForEach-Object { $_.Matches.Value } | Select-Object -Unique)
            $token.errorLines = @($out | Where-Object { $_ -match 'AADSTS|ERROR|expired|sign-in|Conditional' } | ForEach-Object { $_ -replace '\beyJ[\w-]+\.[\w-]+\.[\w-]+', '<redacted>' } | Select-Object -First 6)
        }
    } else { $token.errorLines = @('az is not installed') }
    # Every scheduled Dev Box action (stop or hibernate) the service has for this box, as the keeper sees it.
    $actions = $null
    if ($token.ok) {
        try {
            Import-Module (Join-Path $repo 'benchmarks\runner\lib\DevBox.psm1') -Force
            $d = $box.devBox
            $identity = [pscustomobject]@{ name = $d.name; project = $d.project; endpoint = $d.endpoint; devCenter = $d.devCenter }
            $actions = @(Get-DevBoxActions -Identity $identity | ForEach-Object { [ordered]@{ name = $_.name; type = $_.actionType; source = $_.sourceType; scheduled = $_.scheduledTime; runsAt = $_.effectiveTime } })
        } catch { $actions = "could not read: $($_.Exception.Message -replace '\beyJ[\w-]+\.[\w-]+\.[\w-]+', '<redacted>')" }
    }
    $keeperLog = Join-Path $BenchHome 'logs\keeper.log'
    [ordered]@{
        box = $box.box; at = (Get-Date).ToUniversalTime().ToString('o'); devCenterToken = $token; azFiles = @($files); scheduledActions = $actions
        keeperLog = (Test-Path $keeperLog) ? @(Get-Content $keeperLog -Tail 60) : @()
    }
}

function Send-Ack([string]$Id, [bool]$Ok, [string]$Message) {
    [ordered]@{ id = $Id; at = (Get-Date).ToUniversalTime().ToString('o'); ok = $Ok; message = $Message } | ConvertTo-Json | Set-Content (Join-Path $dir 'ack.json') -Encoding utf8NoBOM
    Write-Log "ack $Id ok=$Ok $Message"
}

# --- Heartbeat: proves the box is up and this session is alive, even between runs --------------------------
$active = Get-ActiveRun
$leftover = Get-LeftoverWork
# Where this user's Copilot CLI sign-in comes from (for example credential-manager or GH_TOKEN), for runs that pass it into
# Windows Sandbox; $null when there is none. Only the source name is written, never the token.
$signInSource = $null; $signInWhyNot = $null
try {
    Import-Module (Join-Path $repo 'benchmarks\tasks\lib\TaskBench.psm1') -Function Get-CopilotSignIn, Get-CopilotSignInDiagnosis, Get-CredentialTargets, Read-GenericCredential -Force
    $signInSource = (Get-CopilotSignIn).Source
    if (-not $signInSource -and (Get-Command Get-CopilotSignInDiagnosis -ErrorAction SilentlyContinue)) { $signInWhyNot = Get-CopilotSignInDiagnosis }
} catch { }
[ordered]@{
    box = $box.box; at = (Get-Date).ToUniversalTime().ToString('o'); commit = (& git -C $repo rev-parse --short HEAD 2>$null)
    run = $active ? $active.Info.runId : $null; shard = $active ? $active.Info.shard : $null; running = [bool](($active -and $active.Running) -or $leftover.Count); busyWith = $leftover; features = $Features
    copilotSignIn = [bool]$signInSource; copilotSignInSource = $signInSource; copilotSignInDiagnosis = $signInWhyNot
    osBuild = $(try { $cv = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'; "$($cv.DisplayVersion) (build $($cv.CurrentBuild).$($cv.UBR))" } catch { $null })
} | ConvertTo-Json | Set-Content (Join-Path $dir 'heartbeat.json') -Encoding utf8NoBOM
if ($active -and (Test-Path (Join-Path $active.Info.runDir 'status.json'))) { Copy-Item (Join-Path $active.Info.runDir 'status.json') (Join-Path $dir 'status.json') -Force }
# Alerts the keeper and watchdog write on the box (for example an expired Azure sign-in), so remote.ps1 status shows them.
# An alert that cleared on the box (for example a pause that ended) is removed here too.
foreach ($copy in Get-ChildItem $dir -Filter 'alert-*.txt' -File -ErrorAction SilentlyContinue) {
    if (-not (Test-Path (Join-Path $BenchHome "alerts\$($copy.Name.Substring(6))"))) { Remove-Item $copy.FullName }
}
foreach ($a in Get-ChildItem (Join-Path $BenchHome 'alerts') -Filter *.txt -File -ErrorAction SilentlyContinue) {
    Copy-Item $a.FullName (Join-Path $dir "alert-$($a.Name)") -Force
}

# --- One new command at a time ---------------------------------------------------------------------------------
$cmdPath = Join-Path $dir 'command.json'
if (-not (Test-Path $cmdPath)) { return }
$cmd = Get-Content -Raw $cmdPath | ConvertFrom-Json
$ackPath = Join-Path $dir 'ack.json'
if ((Test-Path $ackPath) -and (Get-Content -Raw $ackPath | ConvertFrom-Json).id -eq $cmd.id) { return }

# Start-Process doesn't quote its arguments, so a path with spaces (the work OneDrive folder is
# "OneDrive - Microsoft") would split into several. Quote each argument that needs it.
function Join-CommandLine([string[]]$Arguments) {
    ($Arguments | ForEach-Object { ($_ -match '[\s"]' -or $_ -eq '') ? ('"' + ($_ -replace '(\\*)"', '$1$1\"' -replace '(\\+)$', '$1$1') + '"') : $_ }) -join ' '
}

# Job windows are visible on a box, where a person may watch them. Tests (and any machine that isn't a benchmark box)
# set WINAPP_BENCH_HIDE_WINDOWS or WINAPP_BENCH_TEST_ISOLATED, so no window opens and takes the focus.
$jobWindow = ($env:WINAPP_BENCH_HIDE_WINDOWS -or $env:WINAPP_BENCH_TEST_ISOLATED) ? 'Hidden' : 'Normal'

function Sync-Ref($Id, $CmdArgs) {
    # Every box runs the same harness commit, the one remote.ps1 was started from.
    $bundle = ($CmdArgs.PSObject.Properties['bundle'] -and $CmdArgs.bundle) ? "$($CmdArgs.bundle)" : $null
    if ($bundle) {
        # A commit that isn't pushed yet, from a git bundle in the private control folder. Checked even when the box is
        # already at that commit, so a wrong name or a missing file is always reported.
        if ($bundle -notmatch '^[\w.-]+\.bundle$') { Send-Ack $Id $false "Bundle name '$bundle' isn't a file name like batch2.bundle."; return $false }
        if ("$($CmdArgs.ref)" -notmatch '^[0-9a-f]{40}$') { Send-Ack $Id $false "With a bundle, the ref must be a full commit SHA, not '$($CmdArgs.ref)'."; return $false }
        $bundlePath = Join-Path $box.controlDir "bundles\$bundle"
        if (-not (Test-Path -LiteralPath $bundlePath -PathType Leaf)) { Send-Ack $Id $false "No bundle $bundle in the control folder."; return $false }
    }
    $at = (& git -C $repo rev-parse HEAD 2>$null)
    if (-not ($CmdArgs.PSObject.Properties['ref'] -and $CmdArgs.ref -and $CmdArgs.ref -ne $at)) { return $true }
    if (@(& git -C $repo status --porcelain --untracked-files=no).Count) { Send-Ack $Id $false 'The box''s checkout has uncommitted changes; open the box and clean it.'; return $false }
    if ($bundle) {
        $name = $bundle; $sha = "$($CmdArgs.ref)"; $path = $bundlePath
        $verify = & git -C $repo bundle verify $path 2>&1
        if ($LASTEXITCODE) { Send-Ack $Id $false "Bundle $name doesn't verify: $(($verify | Select-Object -Last 1))"; return $false }
        $tip = @(& git -C $repo ls-remote $path 2>$null | ForEach-Object { $s, $r = "$_" -split '\s+', 2; if ($s -eq $sha) { $r } }) | Select-Object -First 1
        if (-not $tip) { Send-Ack $Id $false "$sha isn't a branch tip in $name."; return $false }
        & git -C $repo fetch --quiet $path $tip 2>&1 | Out-Null
        if ($LASTEXITCODE -or "$(& git -C $repo rev-parse FETCH_HEAD 2>$null)".Trim() -ne $sha) { Send-Ack $Id $false "Couldn't fetch $sha from $name."; return $false }
        & git -C $repo checkout --quiet --detach FETCH_HEAD 2>&1 | Out-Null
        if ($LASTEXITCODE) { Send-Ack $Id $false "Couldn't check out $sha from $name on this box."; return $false }
        return $true
    }
    & git -C $repo fetch --tags --quiet origin $CmdArgs.ref 2>&1 | Out-Null
    # A failed fetch leaves the previous FETCH_HEAD behind; checking that out would run the wrong commit.
    if ($LASTEXITCODE -or ("$($CmdArgs.ref)" -match '^[0-9a-f]{40}$' -and "$(& git -C $repo rev-parse FETCH_HEAD 2>$null)".Trim() -ne "$($CmdArgs.ref)")) { Send-Ack $Id $false "Couldn't fetch $($CmdArgs.ref) from origin on this box. Is it pushed?"; return $false }
    & git -C $repo checkout --quiet --detach FETCH_HEAD 2>&1 | Out-Null
    if ($LASTEXITCODE) { Send-Ack $Id $false "Couldn't check out $($CmdArgs.ref) on this box. Is it pushed?"; return $false }
    return $true
}

switch ($cmd.action) {
    'status' { Send-Ack $cmd.id $true 'Status refreshed.' }
    'diag' {
        # Read-only and desktop-free, so it is safe while a run is going.
        Get-BoxDiagnostics | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $dir 'diag.json') -Encoding utf8NoBOM
        Send-Ack $cmd.id $true 'Diagnostics written to diag.json.'
    }
    'signin' {
        # Read-only and desktop-free, so it is safe while a run is going.
        $report = Get-AzSignInReport
        $report | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $dir 'signin.json') -Encoding utf8NoBOM
        $t = $report.devCenterToken
        Send-Ack $cmd.id $true ($t.ok ? "Azure CLI signed in (token until $($t.expiresOn))." : "Azure CLI can't get a token: $(($t.errorCodes + $t.errorLines | Select-Object -First 2) -join ' ')")
    }
    'stop' {
        if ((-not $active -or -not $active.Running) -and -not $leftover.Count) { Send-Ack $cmd.id $true 'No run is going.'; break }
        if ($active -and "$($active.Info.runId)" -notlike 'validate-*' -and "$($active.Info.runId)" -notlike 'replay-*' -and $active.Running) {
            [ordered]@{ at = (Get-Date).ToUniversalTime().ToString('o'); by = 'remote.ps1' } | ConvertTo-Json | Set-Content (Join-Path $active.Info.runDir 'stop-request.json') -Encoding utf8NoBOM
            Send-Ack $cmd.id $true "Stop requested; $($active.Info.runId) shard $($active.Info.shard) stops after the current trial."
            break
        }
        # A remote.ps1 job (validation or agent runs) has no stop-between-trials hook: end it and the Sandbox it uses. The
        # trial in progress is lost; every finished trial stays recorded in runs.jsonl, so -Resume continues from there.
        $ended = Stop-BenchWork
        if ($active) { [ordered]@{ at = (Get-Date).ToUniversalTime().ToString('o'); reason = 'stopped by remote.ps1' } | ConvertTo-Json | Set-Content (Join-Path $active.Info.runDir 'stopped.json') -Encoding utf8NoBOM }
        Send-Ack $cmd.id $true "Stopped: $($ended -join '; ')."
    }
    'start' {
        if ($active -and $active.Running) { Send-Ack $cmd.id $false "Busy: $($active.Info.runId) shard $($active.Info.shard) is running."; break }
        if ($leftover.Count) { Send-Ack $cmd.id $false "Busy: still running from an earlier job: $($leftover -join '; '). Try again when it ends."; break }
        $a = $cmd.args
        # A release run tests the tag's published CLI and plugins with that harness; run.ps1 fetches them itself.
        if (-not (Sync-Ref $cmd.id $a)) { break }
        # Sync-Ref skips the fetch when the box is already at the commit, so a tag published since is fetched here.
        $tag = ($a.PSObject.Properties['release'] -and $a.release) ? "$($a.release)" : (($a.PSObject.Properties['product'] -and $a.product) ? "$($a.product)" : $null)
        if ($tag -match '^v\d+\.\d+\.\d+$' -and -not (& git -C $repo rev-parse --verify --quiet "refs/tags/$tag^{commit}" 2>$null)) {
            & git -C $repo fetch --quiet origin "refs/tags/${tag}:refs/tags/$tag" 2>&1 | Out-Null
            if ($LASTEXITCODE) { Send-Ack $cmd.id $false "Couldn't fetch tag $tag from origin on this box. Is it published?"; break }
        }
        $runArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $repo 'benchmarks\run.ps1'))
        if ($a.PSObject.Properties['release'] -and $a.release) { $runArgs += @('-Release', $a.release) } else { $runArgs += @('-Dev', '-Label', $a.label) }
        $runArgs += @('-Shard', $a.shard)
        foreach ($k in 'Track', 'Scenario', 'Model', 'Setup') { $v = $a.PSObject.Properties[$k.ToLower()]?.Value; if ($v) { $runArgs += @("-$k", ($v -join ',')) } }
        if ($a.PSObject.Properties['trials'] -and $a.trials) { $runArgs += @('-Trials', "$($a.trials)") }
        if (-not ($a.PSObject.Properties['release'] -and $a.release)) {
            if ($a.PSObject.Properties['product'] -and $a.product) { $runArgs += @('-Product', "$($a.product)") }
            if ($a.PSObject.Properties['nonoise'] -and $a.nonoise) { $runArgs += '-NoNoise' }
        }
        # A visible window in this desktop session: trials launch apps here, and a person on the box can watch.
        $p = Start-Process -FilePath (Get-Process -Id $PID).Path -ArgumentList (Join-CommandLine $runArgs) -WorkingDirectory $repo -WindowStyle $jobWindow -PassThru
        Send-Ack $cmd.id $true "Started run.ps1 (pid $($p.Id)) with: $($runArgs[4..($runArgs.Count - 1)] -join ' ')"
    }
    # 'tasks' runs agents (headroom calibration); validate-job.ps1 refuses it unless tasks, setups, models, trials and a
    # credit cap are all given.
    { $_ -in 'validate', 'tasks' } {
        if ($active -and $active.Running) { Send-Ack $cmd.id $false "Busy: $($active.Info.runId) shard $($active.Info.shard) is running."; break }
        if ($leftover.Count) { Send-Ack $cmd.id $false "Busy: still running from an earlier job: $($leftover -join '; '). Try again when it ends."; break }
        $a = $cmd.args
        if (-not (Sync-Ref $cmd.id $a)) { break }
        $label = ($a.label -replace '[^\w.-]', '-')
        if ($cmd.action -eq 'tasks') { $a | Add-Member -Force suite 'tasks-run' }
        $runDir = Join-Path $BenchHome "runs\validate-$label-$((Get-Date).ToString('yyyyMMdd-HHmmss'))"
        if ($cmd.action -eq 'tasks' -and $a.PSObject.Properties['resume'] -and $a.resume) {
            # Continue an earlier job with this label: the named run folder (resumerun), else the newest one. tasks run.ps1
            # skips the trials its runs.jsonl already has.
            $named = ($a.PSObject.Properties['resumerun'] -and $a.resumerun) ? "$($a.resumerun)" : $null
            if ($named -and ($named -notlike "validate-$label-*" -or $named -match '[\\/]')) { Send-Ack $cmd.id $false "Run folder '$named' isn't a validate-$label-* folder."; break }
            $prev = Get-ChildItem (Join-Path $BenchHome 'runs') -Directory -Filter ($named ? $named : "validate-$label-*") -ErrorAction SilentlyContinue |
                Where-Object { Test-Path (Join-Path $_.FullName 'runs\runs.jsonl') } | Sort-Object Name -Descending | Select-Object -First 1
            if ($named -and -not $prev) { Send-Ack $cmd.id $false "No run folder $named with recorded runs on this box."; break }
            if ($prev) { $runDir = $prev.FullName; Remove-Item (Join-Path $runDir 'finished.json'), (Join-Path $runDir 'stopped.json') -ErrorAction SilentlyContinue }
        }
        $jobArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $repo 'benchmarks\runner\validate-job.ps1'),
            '-Suite', $a.suite, '-Label', $label, '-Repo', $repo, '-RunDir', $runDir, '-ReportDir', (Join-Path $box.controlDir 'reports'), '-Box', $box.box)
        foreach ($k in 'Task', 'Only', 'Configuration', 'Model') { $v = $a.PSObject.Properties[$k.ToLower()]?.Value; if ($v) { $jobArgs += @("-$k", ($v -join ',')) } }
        foreach ($k in 'Variant', 'Winapp', 'Repeat', 'DelaySeconds', 'Iterations', 'MaxCredits') { $v = $a.PSObject.Properties[$k.ToLower()]?.Value; if ($v) { $jobArgs += @("-$k", "$v") } }
        New-Item -ItemType Directory -Force $runDir | Out-Null
        # A visible window in this desktop session: validation launches apps and Windows Sandbox here.
        $p = Start-Process -FilePath (Get-Process -Id $PID).Path -ArgumentList (Join-CommandLine $jobArgs) -WorkingDirectory $repo -WindowStyle $jobWindow -PassThru
        [ordered]@{ runId = "validate-$label"; shard = 'validate'; runDir = $runDir; pid = $p.Id } | ConvertTo-Json | Set-Content (Join-Path $BenchHome 'active-run.json') -Encoding utf8NoBOM
        Send-Ack $cmd.id $true "Started validation $label (pid $($p.Id)); the report goes to reports\$($box.box)-validate-$label.md"
    }
    'export' {
        # Zips one run shard's result files, including each attempt's results.json, into reports\. No agent transcripts.
        if ($active -and $active.Running) { Send-Ack $cmd.id $false "Busy: $($active.Info.runId) shard $($active.Info.shard) is running."; break }
        if ($leftover.Count) { Send-Ack $cmd.id $false "Busy: still running from an earlier job: $($leftover -join '; '). Try again when it ends."; break }
        $runId = "$($cmd.args.runId)"; $shardNo = [int]$cmd.args.shard
        if (-not $runId -or $runId -match '[\\/]|\.\.') { Send-Ack $cmd.id $false "Run id '$runId' isn't a run folder name."; break }
        $shardDir = Join-Path $BenchHome "runs\$runId\shard-$shardNo"
        if (-not (Test-Path $shardDir)) { Send-Ack $cmd.id $false "No run folder runs\$runId\shard-$shardNo on this box."; break }
        $zipPath = Join-Path $BenchHome "out\$runId-shard-$shardNo-export.zip"
        try {
            # export-results.ps1 takes result files and top-level *.log (interventions.log); add the shard's run records.
            $includeLogs = [bool]($cmd.args.PSObject.Properties['includelogs'] -and $cmd.args.includelogs)
            & (Join-Path $repo 'benchmarks\export-results.ps1') -Path $shardDir -Out $zipPath -IncludeLogs:$includeLogs 6>$null | Out-Null
            Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
            $zip = [IO.Compression.ZipFile]::Open($zipPath, [IO.Compression.ZipArchiveMode]::Update)
            try {
                foreach ($n in 'shard-manifest.json', 'plan.json', 'interventions.log') {
                    $f = Join-Path $shardDir $n
                    if ((Test-Path $f) -and -not $zip.GetEntry($n)) { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $f, $n, [IO.Compression.CompressionLevel]::Optimal) }
                }
                $count = $zip.Entries.Count
            } finally { $zip.Dispose() }
            $name = "$($box.box)-export-$runId-shard-$shardNo.zip"
            New-Item -ItemType Directory -Force (Join-Path $box.controlDir 'reports') | Out-Null
            Copy-Item $zipPath (Join-Path $box.controlDir "reports\$name") -Force
            Send-Ack $cmd.id $true "Exported $count files to reports\$name ($([Math]::Round((Get-Item $zipPath).Length / 1KB, 1)) KB)."
        } catch { Send-Ack $cmd.id $false "Export failed: $($_.Exception.Message)" }
    }
    'replay' {
        # A no-credit UI-check replay (benchmarks\actions\replay-ui-checks.ps1) from an origin commit, in a separate worktree
        # under BenchHome. The box's own checkout is never checked out or changed; replay-job.ps1 removes the worktree.
        if ($active -and $active.Running) { Send-Ack $cmd.id $false "Busy: $($active.Info.runId) shard $($active.Info.shard) is running."; break }
        if ($leftover.Count) { Send-Ack $cmd.id $false "Busy: still running from an earlier job: $($leftover -join '; '). Try again when it ends."; break }
        $a = $cmd.args
        $label = "$($a.label)"; $ref = "$($a.ref)"
        $cores = @($a.PSObject.Properties['cores'] ? $a.cores : @(0)) | ForEach-Object { "$_" }
        $repeat = $a.PSObject.Properties['repeat'] -and $a.repeat ? "$($a.repeat)" : '3'
        $winapp = $a.PSObject.Properties['winapp'] -and $a.winapp ? "$($a.winapp)" : $null
        $bad = if ($label -notmatch '^[A-Za-z0-9][\w.-]*$') { "Label '$label' must start with a letter or digit and use only letters, digits, '.', '-' and '_'." }
            elseif ($ref -notmatch '^[0-9a-f]{40}$') { "Ref '$ref' isn't a full commit SHA." }
            elseif (-not $cores -or @($cores | Where-Object { $_ -notmatch '^\d{1,2}$' -or [int]$_ -gt 64 })) { "Cores '$($cores -join ',')' must be whole numbers from 0 to 64." }
            elseif ($repeat -notmatch '^\d{1,2}$' -or [int]$repeat -lt 1 -or [int]$repeat -gt 10) { "Repeat '$repeat' must be from 1 to 10." }
            elseif ($winapp) {
                $benchRoot = [IO.Path]::GetFullPath($BenchHome).TrimEnd('\') + '\'
                $full = [IO.Path]::GetFullPath($winapp)
                if ($winapp -match '\.\.' -or -not $full.StartsWith($benchRoot, [StringComparison]::OrdinalIgnoreCase) -or -not (Test-Path -LiteralPath $full -PathType Container)) { "Winapp '$winapp' must be an existing folder under $BenchHome." }
            }
        if ($bad) { Send-Ack $cmd.id $false $bad; break }
        $worktree = Join-Path $BenchHome 'replay-src'
        $removeWorktree = {
            & git -C $repo worktree remove --force $worktree 2>&1 | Out-Null
            if (Test-Path -LiteralPath $worktree) { Remove-Item -LiteralPath $worktree -Recurse -Force -ErrorAction SilentlyContinue }
            & git -C $repo worktree prune 2>&1 | Out-Null
        }
        $runDir = Join-Path $BenchHome "runs\replay-$label-$((Get-Date).ToString('yyyyMMdd-HHmmss'))"
        New-Item -ItemType Directory -Force $runDir | Out-Null
        # What the main checkout looks like now; the job's report says whether it still looks the same afterwards.
        [ordered]@{ head = "$(& git -C $repo rev-parse HEAD 2>$null)".Trim(); status = @(& git -C $repo status --porcelain 2>$null) } | ConvertTo-Json | Set-Content (Join-Path $runDir 'checkout-before.json') -Encoding utf8NoBOM
        & $removeWorktree
        & git -C $repo fetch --quiet origin $ref 2>&1 | Out-Null
        if ($LASTEXITCODE) { Send-Ack $cmd.id $false "Couldn't fetch $ref from origin on this box. Is it pushed?"; break }
        & git -C $repo worktree add --quiet --detach $worktree FETCH_HEAD 2>&1 | Out-Null
        if ($LASTEXITCODE) { & $removeWorktree; Send-Ack $cmd.id $false "Couldn't create the replay worktree for $ref."; break }
        if (-not (Test-Path -LiteralPath (Join-Path $worktree 'benchmarks\actions\replay-ui-checks.ps1'))) {
            & $removeWorktree; Send-Ack $cmd.id $false "$ref has no benchmarks\actions\replay-ui-checks.ps1."; break
        }
        $jobArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $repo 'benchmarks\runner\replay-job.ps1'),
            '-Label', $label, '-Ref', $ref, '-Repo', $repo, '-Worktree', $worktree, '-BenchHome', $BenchHome, '-RunDir', $runDir,
            '-ReportDir', (Join-Path $box.controlDir 'reports'), '-Box', $box.box, '-Cores', ($cores -join ','), '-Repeat', $repeat)
        if ($winapp) { $jobArgs += @('-Winapp', $winapp) }
        # A visible window in this desktop session: the replay sends keystrokes to each app.
        $p = Start-Process -FilePath (Get-Process -Id $PID).Path -ArgumentList (Join-CommandLine $jobArgs) -WorkingDirectory $repo -WindowStyle $jobWindow -PassThru
        [ordered]@{ runId = "replay-$label"; shard = 'replay'; runDir = $runDir; pid = $p.Id } | ConvertTo-Json | Set-Content (Join-Path $BenchHome 'active-run.json') -Encoding utf8NoBOM
        Send-Ack $cmd.id $true "Started replay $label (pid $($p.Id)) at $($ref.Substring(0, 9)); the report goes to reports\$($box.box)-replay-$label.md"
    }
    default { Send-Ack $cmd.id $false "Unknown action '$($cmd.action)'." }
}

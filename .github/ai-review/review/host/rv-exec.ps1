# Actions lane: the runner's vm_exec. Runs a PowerShell script for one side on the runner's visible desktop, with the
# isolation chosen at setup (C:\rv\isolation.txt, admin-only):
#   users     as that side's local STANDARD user (rvbefore / rvafter), with a FRESH environment built from that user's
#             profile (CreateProcessWithLogonW, no environment block). The default; see .github/ai-review/SECURITY.md.
#   cleanenv  as the runner account itself, with an environment built from the registry (machine + user variables and
#             profile paths), never copied from this process. Stops accidents, NOT a malicious PR.
#   lowil     as the runner account with a restricted token: Administrators deny-only, no privileges, Low integrity, and
#             the same built environment, with profile folders redirected to low-writable ones under the side's home.
# In every mode nothing from the caller's environment, such as COPILOT_GITHUB_TOKEN, reaches the child.
#   rv-exec.ps1 -Side before -Script 'winapp --version'               waits (default 600 s), prints output, exits with its code
#   rv-exec.ps1 -Side after -File C:\rv\side\after\work\t.ps1
#   rv-exec.ps1 -Side after -Script '...' -NoWait                     prints "job <id>"; later: rv-exec.ps1 -Side after -Job <id>
# GUI apps and terminals started from the script (Start-Process) appear on the desktop as that user.
param([ValidateSet('before', 'after')][string]$Side = 'before', [string]$Script, [string]$File, [string]$Job,
  [int]$TimeoutSec = 600, [switch]$NoWait, [string]$Root = 'C:\rv')
$ErrorActionPreference = 'Stop'
$home2 = "$Root\side\$Side"
$io = "$home2\io"

if ($Job) {
  $d = Join-Path $io $Job
  if (-not (Test-Path $d)) { throw "no job $Job on side $Side" }
  $deadline = (Get-Date).AddSeconds($TimeoutSec)
  while (-not (Test-Path "$d\exit.txt") -and (Get-Date) -lt $deadline) { Start-Sleep 2 }
  if (Test-Path "$d\out.txt") { Get-Content "$d\out.txt" }
  if (-not (Test-Path "$d\exit.txt")) { "running: true (job $Job still running after $TimeoutSec s; call again with -Job $Job)"; exit 0 }
  exit [int](Get-Content "$d\exit.txt" -Raw).Trim()
}
if (-not $Script -and -not $File) { throw 'pass -Script or -File' }
$iso = if (Test-Path "$Root\isolation.txt") { (Get-Content "$Root\isolation.txt" -Raw).Trim() } else { 'users' }
if ($iso -eq 'users') {
  $u = (Get-Content "$Root\admin\users.json" -Raw | ConvertFrom-Json).$Side
  if (-not $u) { throw "side $Side is not set up" }
} elseif (-not (Test-Path "$home2\work")) { throw "side $Side is not set up" }

$id = '{0:HHmmss}-{1}' -f (Get-Date), ([guid]::NewGuid().ToString('N').Substring(0, 6))
$d = Join-Path $io $id; New-Item -ItemType Directory -Force $d | Out-Null
$body = if ($File) { Get-Content $File -Raw } else { $Script }
Set-Content "$d\script.ps1" $body -Encoding UTF8
@"
`$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
`$env:WINAPP_CLI_TELEMETRY_OPTOUT = '1'; `$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; `$env:DOTNET_NOLOGO = '1'
Set-Location '$home2\work'
`$code = 0
try {
  & '$d\script.ps1' *>&1 | ForEach-Object { "`$_" } | Out-File '$d\out.txt' -Encoding utf8 -Width 400
  if (-not `$?) { `$code = 1 }
  if (`$LASTEXITCODE) { `$code = `$LASTEXITCODE }
} catch { "`$_" | Out-File '$d\out.txt' -Append -Encoding utf8; `$code = 1 }
Set-Content '$d\exit.txt' `$code
exit `$code
"@ | Set-Content "$d\run.ps1" -Encoding UTF8

$ps = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
$psArgs = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$d\run.ps1`""
if ($iso -eq 'users') {
  $psi = [Diagnostics.ProcessStartInfo]::new($ps)
  $psi.Arguments = $psArgs
  $psi.UserName = $u.user
  $psi.Domain = $env:COMPUTERNAME
  $psi.Password = ConvertTo-SecureString $u.password -AsPlainText -Force
  $psi.LoadUserProfile = $true
  $psi.UseShellExecute = $false
  $psi.CreateNoWindow = $true
  $psi.WorkingDirectory = "$home2\work"
  # Deliberately never touch $psi.Environment: .NET then passes no environment block, and Windows builds one from the
  # side user's profile. Touching it would copy this process's environment, secrets included.
  $m = [Threading.Mutex]::new($false, 'Global\rv-exec-start')   # one logon at a time
  try { [void]$m.WaitOne(120000) } catch [Threading.AbandonedMutexException] {}
  try { $p = [Diagnostics.Process]::Start($psi) } finally { $m.ReleaseMutex() }
} else {
  # Built, not inherited: machine and user variables from the registry, plus the profile paths Windows would add.
  $envv = [ordered]@{}
  foreach ($scope in 'Machine', 'User') { $k = [Environment]::GetEnvironmentVariables($scope); foreach ($n in $k.Keys) { $envv[$n] = [Environment]::ExpandEnvironmentVariables([string]$k[$n]) } }
  $envv['Path'] = [Environment]::ExpandEnvironmentVariables([Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User'))
  foreach ($n in 'SystemRoot', 'windir', 'SystemDrive', 'ProgramData', 'ProgramFiles', 'ProgramFiles(x86)', 'ProgramW6432', 'CommonProgramFiles', 'CommonProgramFiles(x86)', 'CommonProgramW6432', 'ALLUSERSPROFILE', 'PUBLIC', 'COMPUTERNAME', 'USERNAME', 'USERDOMAIN', 'USERPROFILE', 'HOMEDRIVE', 'HOMEPATH', 'APPDATA', 'LOCALAPPDATA', 'PROCESSOR_ARCHITECTURE', 'NUMBER_OF_PROCESSORS', 'OS', 'PATHEXT', 'ComSpec') {
    $v = [Environment]::GetEnvironmentVariable($n); if ($v) { $envv[$n] = $v }
  }
  $envv['TEMP'] = $envv['TMP'] = "$env:LOCALAPPDATA\Temp"
  if ($iso -eq 'lowil') {
    # A Low-integrity process can't write to the normal profile (no-write-up), so it gets low-labeled folders of its
    # own. The MSIX alias folder stays on PATH (reading and executing is allowed).
    $pf = "$home2\profile"
    $envv['Path'] = "$env:LOCALAPPDATA\Microsoft\WindowsApps;" + $envv['Path']
    $envv['USERPROFILE'] = $pf; $envv['APPDATA'] = "$pf\AppData\Roaming"; $envv['LOCALAPPDATA'] = "$pf\AppData\Local"
    $envv['TEMP'] = $envv['TMP'] = "$pf\AppData\Local\Temp"; $envv['NUGET_PACKAGES'] = "$pf\.nuget\packages"; $envv['DOTNET_CLI_HOME'] = $pf
    $envv['HOMEDRIVE'] = $pf.Substring(0, 2); $envv['HOMEPATH'] = $pf.Substring(2)
  }
  foreach ($n in @($envv.Keys)) { if ($n -match 'TOKEN|SECRET|^GITHUB_|^ACTIONS_|^RUNNER_|^RV_') { $envv.Remove($n) } }
  if ($iso -eq 'cleanenv') {
    $psi = [Diagnostics.ProcessStartInfo]::new($ps, $psArgs)
    $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true; $psi.WorkingDirectory = "$home2\work"
    $psi.Environment.Clear()   # then only the built variables
    foreach ($n in $envv.Keys) { $psi.Environment[$n] = $envv[$n] }
    $p = [Diagnostics.Process]::Start($psi)
  } else {
    if (-not ('Rv.Low' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'rv-native.cs') }
    $block = (($envv.Keys | ForEach-Object { "$_=$($envv[$_])" }) -join "`0") + "`0"
    # Through cmd so anything PowerShell prints before run.ps1 starts (a startup failure) lands in boot.txt.
    $lowPid = [Rv.Low]::Start("`"$env:SystemRoot\System32\cmd.exe`" /d /c `"`"$ps`" $psArgs > `"$d\boot.txt`" 2>&1`"", "$home2\work", $block)
    $p = Get-Process -Id $lowPid -ErrorAction SilentlyContinue   # null if it already finished
  }
}
if ($NoWait) { "job $id (pid $(if ($p) { $p.Id } else { $lowPid })) started ($iso); call rv-exec.ps1 -Side $Side -Job $id to wait for it"; exit 0 }
$done = if ($p) { $p.WaitForExit($TimeoutSec * 1000) } else { $true }
if (-not $done) {
  # Stop the script's process tree (by PID, children first).
  function Stop-Tree([int]$id) { Get-CimInstance Win32_Process -Filter "ParentProcessId=$id" | ForEach-Object { Stop-Tree $_.ProcessId }; Stop-Process -Id $id -Force -ErrorAction SilentlyContinue }
  Stop-Tree $p.Id
  if (Test-Path "$d\out.txt") { Get-Content "$d\out.txt" }
  "timed out after $TimeoutSec s (job $id); the script's process tree was stopped. Use -NoWait for long jobs."
  exit 124
}
for ($i = 0; $i -lt 20 -and -not (Test-Path "$d\exit.txt"); $i++) { Start-Sleep -Milliseconds 250 }
if (Test-Path "$d\out.txt") { Get-Content "$d\out.txt" }
$code = if (Test-Path "$d\exit.txt") { [int](Get-Content "$d\exit.txt" -Raw).Trim() } elseif ($p) { $p.ExitCode } else { 1 }
exit $code

#Requires -Version 7.4
<#
.SYNOPSIS
  Prepares a Dev Box to run the WinUI agent benchmark unattended for days.
.DESCRIPTION
  Run once per box from an elevated PowerShell 7 inside the box's Remote Desktop session. Every step is safe to
  run again, and each prints one line:
    OK       already set
    CHANGED  set now
    FAILED   could not set; the summary says what a person must do
    WARN     a managed policy (Intune or Group Policy) controls this; setup leaves it as it is and says what it means for runs
    SKIPPED  not run (for example with -SkipAutologon)
    DRIFT    (-Check only) not set yet; run again without -Check to fix it
  -Check changes nothing, needs no elevation and never prompts. It compares the box with what setup recorded in
  C:\winapp-bench\box.json and exits 0 when they match, 1 when anything drifted. run.ps1 runs it before every run.
.EXAMPLE
  pwsh -File benchmarks\setup-runner.ps1 -Box box-1
.EXAMPLE
  pwsh -File benchmarks\setup-runner.ps1 -Box box-1 -Check
#>
[CmdletBinding()]
param(
    # Lane id recorded in every trial this box runs.
    [Parameter(Mandatory)][ValidateSet('box-1', 'box-2', 'box-3', 'box-4')][string]$Box,
    # Shared folder the box polls for remote commands. Required when OneDrive for Business is not set up.
    # Default: the work (OneDrive for Business) folder. $env:OneDrive can point to a personal OneDrive.
    [string]$ControlDir = $(if ($env:OneDriveCommercial) { Join-Path $env:OneDriveCommercial 'winapp-benchmark' } else { $null }),
    [switch]$Check,
    # Remove what setup added: scheduled tasks, automatic sign-in (the stored password), and restore lock settings.
    [switch]$Undo,
    [switch]$SkipAutologon,
    # Ask for the sign-in password again even when automatic sign-in is already set up (after a password change).
    [switch]$UpdatePassword,
    # Winlogon user name for automatic sign-in. Default: AzureAD\<user@domain> for Entra ID accounts, else DOMAIN\user.
    [string]$AutologonUser,
    [string]$StateDir = 'C:\winapp-bench'
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$script:SetupDotSourced = $MyInvocation.InvocationName -eq '.'
# -Check compares with what setup recorded in box.json unless these are passed again.
$script:BoundAtStart = @{} + $PSBoundParameters
Import-Module (Join-Path $PSScriptRoot 'runner\lib\DevBox.psm1') -Force

$script:SetupScriptPath = Join-Path $PSScriptRoot 'setup-runner.ps1'
$script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$script:TaskPath = '\WinappBench\'
$script:Pwsh = Join-Path $PSHOME 'pwsh.exe'
$script:CurrentUser = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$script:CurrentUserSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$script:WinlogonPath = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon'
$script:WuUx = 'HKLM:\SOFTWARE\Microsoft\WindowsUpdate\UX\Settings'
$script:WuPolicy = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate'
$script:WuMdm = 'HKLM:\SOFTWARE\Microsoft\PolicyManager\current\device\Update'
$script:Steps = [System.Collections.Generic.List[object]]::new()
$script:NeedsRestart = $false
$script:IsElevated = $false
$script:SavedBox = $null
$script:Autologon = $null
$script:ControlDirToUse = $ControlDir

#region Step reporting

function Write-Step {
    param(
        [Parameter(Mandatory)][ValidateSet('OK', 'CHANGED', 'FAILED', 'SKIPPED', 'DRIFT', 'WARN')][string]$Status,
        [Parameter(Mandatory)][string]$What,
        [string]$Next,
        [string]$Note
    )
    $script:Steps.Add([pscustomobject]@{ Status = $Status; What = $What; Next = $Next })
    $color = @{ OK = 'Green'; CHANGED = 'Cyan'; FAILED = 'Red'; SKIPPED = 'DarkGray'; DRIFT = 'Yellow'; WARN = 'DarkYellow' }[$Status]
    Write-Host "$($Status): $What" -ForegroundColor $color
    if ($Note) { Write-Host "    $Note" }
}

function Invoke-Step {
    <#
      One idempotent step. Test says whether the setting is already right. Blocker returns a reason when a managed policy
      controls the setting: then it is reported as WARN and never changed. With -Check, a wrong setting is reported as DRIFT
      and nothing changes.
    #>
    param(
        [Parameter(Mandatory)][string]$What,
        [Parameter(Mandatory)][scriptblock]$Test,
        [scriptblock]$Apply,
        [scriptblock]$Blocker,
        [string]$Next = 'Rerun setup-runner.ps1 and read the error above.',
        [string]$Note
    )
    try {
        if (& $Test) { Write-Step OK $What; return }
        $why = if ($Blocker) { & $Blocker }
        if ($why) { Write-Step WARN "$What (managed by policy: $why)" -Next $Next; return }
        if ($Check -or -not $Apply) { Write-Step DRIFT $What -Next "Run setup-runner.ps1 -Box $Box without -Check. ($Next)"; return }
        $null = & $Apply
        if (& $Test) { Write-Step CHANGED $What -Note $Note; return }
        $why = if ($Blocker) { & $Blocker }
        Write-Step FAILED $(if ($why) { "$What ($why)" } else { "$What (still not set after changing it)" }) -Next $Next
    } catch {
        Write-Step FAILED "$What ($($_.Exception.Message))" -Next $Next
    }
}

function Write-Summary {
    Write-Host ''
    Write-Host 'Summary'
    $script:Steps | Format-Table @{ l = 'Status'; e = { $_.Status } }, @{ l = 'Step'; e = { $_.What } } -AutoSize -Wrap | Out-Host
    $problems = @($script:Steps | Where-Object { $_.Status -in 'FAILED', 'DRIFT' })
    $limits = @($script:Steps | Where-Object { $_.Status -eq 'WARN' })
    if ($limits) {
        Write-Host 'Managed policy limits (left as they are; runs work around them as described):' -ForegroundColor DarkYellow
        foreach ($w in $limits) { Write-Host "  - $($w.What)`n    $($w.Next)" }
    }
    if ($script:NeedsRestart) {
        Write-Host 'Restart the Dev Box once so the changes marked "after a restart" take effect (Windows Sandbox, Remote Desktop GPU priority), sign in again over Remote Desktop, then rerun setup-runner.ps1.' -ForegroundColor Yellow
    }
    if ($problems.Count -eq 0) { Write-Host 'All steps passed.' -ForegroundColor Green; return 0 }
    Write-Host 'Next steps for a person:' -ForegroundColor Yellow
    $i = 1
    foreach ($p in $problems) { Write-Host "  $i. $($p.What)`n     $($p.Next)"; $i++ }
    return $problems.Count
}

#endregion

#region Registry

function Get-RegValue {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Name)
    $item = Get-ItemProperty -LiteralPath $Path -Name $Name -ErrorAction SilentlyContinue
    if ($null -eq $item) { return $null }
    return $item.$Name
}

function Set-RegValue {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)]$Value,
        [ValidateSet('String', 'DWord')][string]$Type = 'DWord')
    if (-not (Test-Path -LiteralPath $Path)) { New-Item -Path $Path -Force | Out-Null }
    New-ItemProperty -LiteralPath $Path -Name $Name -Value $Value -PropertyType $Type -Force | Out-Null
}

function Get-EffectiveRegValue {
    # A policy value, when present, wins over the user or machine preference.
    param([string]$Path, [string]$Name, [object[]]$Policies = @())
    foreach ($p in $Policies) {
        $v = Get-RegValue -Path $p.Path -Name $p.Name
        if ($null -ne $v) { return [pscustomobject]@{ Value = $v; Source = "$($p.Path)\$($p.Name)" } }
    }
    return [pscustomobject]@{ Value = (Get-RegValue -Path $Path -Name $Name); Source = "$Path\$Name" }
}

function Invoke-RegistrySetting {
    param(
        [Parameter(Mandatory)][string]$What, [Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)]$Value, [ValidateSet('String', 'DWord')][string]$Type = 'DWord',
        [object[]]$Policies = @(), [string]$Note
    )
    $wanted = "$Value"
    Invoke-Step -What $What -Note $Note `
        -Test { "$((Get-EffectiveRegValue -Path $Path -Name $Name -Policies $Policies).Value)" -eq $wanted } `
        -Apply { Set-RegValue -Path $Path -Name $Name -Value $Value -Type $Type } `
        -Blocker {
            $e = Get-EffectiveRegValue -Path $Path -Name $Name -Policies $Policies
            if ($e.Source -ne "$Path\$Name") { "a policy sets it to $($e.Value) at $($e.Source)" }
        } `
        -Next 'A managed policy sets this, so setup leaves it as it is. RUNBOOK.md has a request to send to your Dev Box admin.'
}

#endregion

#region b. Power

$script:PowerSettings = @(
    @{ What = 'Sleep: never (plugged in)'; Sub = 'SUB_SLEEP'; Setting = 'STANDBYIDLE' }
    @{ What = 'Hibernate after: never (plugged in)'; Sub = 'SUB_SLEEP'; Setting = 'HIBERNATEIDLE' }
    @{ What = 'Hybrid sleep: off (plugged in)'; Sub = 'SUB_SLEEP'; Setting = 'HYBRIDSLEEP' }
    @{ What = 'Turn off display: never (plugged in)'; Sub = 'SUB_VIDEO'; Setting = 'VIDEOIDLE' }
    @{ What = 'Turn off hard disk: never (plugged in)'; Sub = 'SUB_DISK'; Setting = 'DISKIDLE' }
)

function Get-PowerAcValue {
    # `powercfg /query` ends each setting with the AC then the DC value as 0x........; any range lines come first.
    # Reading the second-to-last hex value works in every display language.
    param([AllowEmptyString()][string[]]$QueryOutput)
    $hex = @([regex]::Matches(($QueryOutput -join "`n"), '0x[0-9a-fA-F]{8}') | ForEach-Object { $_.Value })
    if ($hex.Count -lt 2) { return $null }
    return [Convert]::ToInt64($hex[-2].Substring(2), 16)
}

function Invoke-Powercfg {
    param([string[]]$Arguments)
    $out = & powercfg.exe @Arguments 2>&1
    if ($LASTEXITCODE -ne 0) { throw "powercfg $($Arguments -join ' ') failed: $(($out | Out-String).Trim())" }
    return $out
}

function Invoke-PowerSteps {
    foreach ($s in $script:PowerSettings) {
        try { $null = Invoke-Powercfg -Arguments @('/query', 'SCHEME_CURRENT', $s.Sub, $s.Setting) }
        catch { Write-Step SKIPPED "$($s.What) (this setting doesn't exist on this machine)"; continue }
        Invoke-Step -What $s.What `
            -Test { (Get-PowerAcValue (Invoke-Powercfg -Arguments @('/query', 'SCHEME_CURRENT', $s.Sub, $s.Setting))) -eq 0 } `
            -Apply {
                $null = Invoke-Powercfg -Arguments @('/setacvalueindex', 'SCHEME_CURRENT', $s.Sub, $s.Setting, '0')
                $null = Invoke-Powercfg -Arguments @('/setactive', 'SCHEME_CURRENT')
            } `
            -Next 'A power policy may manage this. Check with: powercfg /query SCHEME_CURRENT'
    }
}

#endregion

#region c. No lock

function Invoke-NoLockSteps {
    # Screen locks are corporate security controls: setup only reads them, never turns them off. A lock pauses a run
    # until a person signs in again (run.ps1 checks before every trial); RUNBOOK.md has the request for the admin.
    $desktop = 'HKCU:\Control Panel\Desktop'
    Invoke-RegistrySetting -What 'Foreground lock timeout: 0 (launched apps may take focus)' -Path $desktop -Name 'ForegroundLockTimeout' -Value 0 -Type DWord
    $limits = Get-ManagedPolicyLimits
    if ($limits.idleLockMinutes) {
        Write-Step WARN "The screen locks after $($limits.idleLockMinutes) idle minutes (managed by policy: $($limits.idleLockSource))" `
            -Next 'Setup leaves this as it is. A run pauses while the screen is locked and continues after you sign in. To run unattended, send your Dev Box admin the request in RUNBOOK.md.'
    } else { Write-Step OK 'No idle screen lock set by policy' }
}
#endregion

#region Scheduled tasks

function Get-CimValue {
    param($Instance, [string]$Name)
    if ($null -eq $Instance -or $Instance -isnot [Microsoft.Management.Infrastructure.CimInstance]) { return $null }
    $p = $Instance.CimInstanceProperties | Where-Object { $_.Name -eq $Name } | Select-Object -First 1
    if ($p) { return $p.Value }
    return $null
}

function New-BenchTaskAction {
    <#
      pwsh -NoProfile -ExecutionPolicy Bypass -File <script>. Tasks in the desktop session start through
      `conhost --headless`, so no console window flashes up and takes focus from the app a trial is driving.
    #>
    param([Parameter(Mandatory)][string]$Script, [string[]]$Arguments = @(), [switch]$Headless)
    $pwshArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$Script`"") + $Arguments
    if ($Headless) {
        $conhost = Join-Path $env:SystemRoot 'System32\conhost.exe'
        return New-ScheduledTaskAction -Execute $conhost -Argument ((@('--headless', "`"$script:Pwsh`"") + $pwshArgs) -join ' ') -WorkingDirectory $script:RepoRoot
    }
    return New-ScheduledTaskAction -Execute $script:Pwsh -Argument ($pwshArgs -join ' ') -WorkingDirectory $script:RepoRoot
}

function New-UserBenchTask {
    # Runs as the signed-in user, only while signed in ("Run only when user is logged on"), so it has the desktop.
    param(
        [Parameter(Mandatory)][string]$Script, [string[]]$Arguments = @(), [string]$Description = 'winapp benchmark task',
        [int]$RepeatMinutes, [int]$DelayMinutes, [TimeSpan]$TimeLimit = [TimeSpan]::FromMinutes(10),
        [string]$User = $script:CurrentUser
    )
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User $User
    if ($DelayMinutes) { $trigger.Delay = 'PT{0}M' -f $DelayMinutes }
    $triggers = @($trigger)
    if ($RepeatMinutes) {
        # A logon trigger can't take -RepetitionInterval; borrow the repetition of a one-time trigger (no end = forever).
        $repeat = New-ScheduledTaskTrigger -Once -At ((Get-Date).AddMinutes(1)) -RepetitionInterval (New-TimeSpan -Minutes $RepeatMinutes)
        $trigger.Repetition = $repeat.Repetition
        # A logon trigger fires only at the next sign-in. Setup runs inside a session that is already signed in (and
        # unlocking the screen isn't a sign-in), so without this the task wouldn't start until the box restarts. The
        # task runs only while the user is signed in, so this trigger never runs it without a desktop.
        $triggers += $repeat
    }
    $principal = New-ScheduledTaskPrincipal -UserId $User -LogonType Interactive -RunLevel Limited
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -ExecutionTimeLimit $TimeLimit
    $task = New-ScheduledTask -Action (New-BenchTaskAction -Script $Script -Arguments $Arguments -Headless) -Trigger $triggers `
        -Principal $principal -Settings $settings -Description $Description
    # The user may read and start the task without elevation: -Check runs unelevated, and the watchdog starts Resume.
    $task.SecurityDescriptor = "D:(A;;FA;;;SY)(A;;FA;;;BA)(A;;GRGX;;;$script:CurrentUserSid)"
    return $task
}

# The SYSTEM task runs a copy of console-on-disconnect.ps1 that only administrators can change. The checkout is writable
# by the user (and by the agents trials run as that user), so SYSTEM must never run a script from it. For the same
# reason it gets the user from its own arguments and logs to a folder only administrators can change, never C:\winapp-bench.
$script:HandoffScript = Join-Path $env:ProgramFiles 'WinappBench\console-on-disconnect.ps1'
$script:HandoffLogDir = Join-Path $env:ProgramFiles 'WinappBench\logs'
$script:AdminSids = @('S-1-5-18', 'S-1-5-32-544', 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464') # SYSTEM, Administrators, TrustedInstaller

function Test-AdminOnlyWrite {
    # True when only SYSTEM, Administrators or TrustedInstaller own the path or may change it.
    param([Parameter(Mandatory)][string]$Path)
    $acl = Get-Acl -LiteralPath $Path
    if ($acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -notin $script:AdminSids) { return $false }
    $write = 0x50000000 -bor [int][Security.AccessControl.FileSystemRights]'WriteData, AppendData, WriteExtendedAttributes, WriteAttributes, Delete, DeleteSubdirectoriesAndFiles, ChangePermissions, TakeOwnership' # plus GENERIC_ALL and GENERIC_WRITE
    foreach ($rule in $acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
        if ($rule.AccessControlType -ne 'Allow' -or ($rule.PropagationFlags -band [Security.AccessControl.PropagationFlags]::InheritOnly)) { continue }
        if (([int]$rule.FileSystemRights -band $write) -and $rule.IdentityReference.Value -notin $script:AdminSids) { return $false }
    }
    return $true
}

function Test-UnderProgramFiles {
    param([Parameter(Mandatory)][string]$Path)
    return [IO.Path]::GetFullPath($Path).StartsWith($env:ProgramFiles.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)
}

function Invoke-HandoffScriptStep {
    $src = Join-Path $script:RepoRoot 'benchmarks\runner\console-on-disconnect.ps1'
    Invoke-Step -What "Console handoff script copied to $script:HandoffScript (only administrators can change it)" `
        -Test { (Test-Path -LiteralPath $script:HandoffScript) -and (Get-FileHash -LiteralPath $script:HandoffScript).Hash -eq (Get-FileHash -LiteralPath $src).Hash } `
        -Apply { New-Item -ItemType Directory -Force (Split-Path $script:HandoffScript) | Out-Null; Copy-Item -LiteralPath $src -Destination $script:HandoffScript -Force } `
        -Next "Rerun setup-runner.ps1 -Box $Box as administrator."
    Invoke-Step -What "Console handoff log folder $script:HandoffLogDir (only administrators can change it)" `
        -Test { (Test-Path -LiteralPath $script:HandoffLogDir -PathType Container) -and (Test-AdminOnlyWrite $script:HandoffLogDir) } `
        -Apply {
            New-Item -ItemType Directory -Force $script:HandoffLogDir | Out-Null
            $acl = [Security.AccessControl.DirectorySecurity]::new()
            $acl.SetAccessRuleProtection($true, $false)
            $acl.SetOwner([Security.Principal.SecurityIdentifier]'S-1-5-32-544')
            $inherit = [Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
            foreach ($sid in 'S-1-5-18', 'S-1-5-32-544') { $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]$sid, 'FullControl', $inherit, 'None', 'Allow')) }
            $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]'S-1-5-32-545', 'ReadAndExecute', $inherit, 'None', 'Allow'))
            Set-Acl -LiteralPath $script:HandoffLogDir -AclObject $acl
        } `
        -Next "Rerun setup-runner.ps1 -Box $Box as administrator."
}

function Invoke-HandoffTaskStep {
    # SYSTEM runs pwsh.exe from $PSHOME. Outside Program Files the user could replace it and run code as SYSTEM.
    if (-not (Test-UnderProgramFiles $script:Pwsh)) {
        Write-Step FAILED "Task WinappBench-ConsoleOnDisconnect: SYSTEM would run $script:Pwsh, which isn't under $env:ProgramFiles, so the user could replace it" `
            -Next 'Install PowerShell 7 for all users (winget install --id Microsoft.PowerShell --scope machine) and rerun setup-runner.ps1 from that pwsh.exe.'
        return
    }
    Invoke-TaskStep -Name 'WinappBench-ConsoleOnDisconnect' -What 'on Remote Desktop disconnect, move the session to the console (SYSTEM)' -Task (New-ConsoleHandoffTask)
}

function New-ConsoleHandoffTask {
    param([string]$User = $script:CurrentUser)
    $class = Get-CimClass -Namespace 'Root/Microsoft/Windows/TaskScheduler' -ClassName 'MSFT_TaskSessionStateChangeTrigger'
    $trigger = New-CimInstance -CimClass $class -ClientOnly
    $trigger.StateChange = 4 # TASK_REMOTE_DISCONNECT, for any user
    $trigger.Enabled = $true
    $principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 5)
    $task = New-ScheduledTask -Action (New-BenchTaskAction -Script $script:HandoffScript -Arguments @('-BenchUser', "`"$User`"", '-LogDir', "`"$script:HandoffLogDir`"")) `
        -Trigger $trigger -Principal $principal -Settings $settings `
        -Description 'winapp benchmark: when Remote Desktop disconnects, move the benchmark session to the console so it stays unlocked.'
    # Readable by the user, so -Check can see it without elevation.
    $task.SecurityDescriptor = "D:(A;;FA;;;SY)(A;;FA;;;BA)(A;;GR;;;$script:CurrentUserSid)"
    return $task
}

function Get-TaskFingerprint {
    # The parts of a task that matter, as text, so a registered task can be compared with the wanted one.
    param([Parameter(Mandatory)]$Task)
    $tail = { param($u) if ($u) { ("$u" -split '\\')[-1].ToLowerInvariant() } }
    $lines = @()
    $lines += @($Task.Actions | ForEach-Object { 'action|{0}|{1}|{2}' -f $_.Execute, $_.Arguments, $_.WorkingDirectory })
    $lines += @($Task.Triggers | ForEach-Object {
            $rep = Get-CimValue $_ 'Repetition'
            'trigger|{0}|delay={1}|state={2}|user={3}|repeat={4}' -f $_.CimClass.CimClassName, (Get-CimValue $_ 'Delay'),
            (Get-CimValue $_ 'StateChange'), (& $tail (Get-CimValue $_ 'UserId')), (Get-CimValue $rep 'Interval')
        })
    $lines += 'principal|{0}|{1}|{2}' -f (Get-CimValue $Task.Principal 'LogonType'), (Get-CimValue $Task.Principal 'RunLevel'), (& $tail (Get-CimValue $Task.Principal 'UserId'))
    $lines += 'settings|{0}|{1}' -f (Get-CimValue $Task.Settings 'MultipleInstances'), (Get-CimValue $Task.Settings 'ExecutionTimeLimit')
    return ($lines -join "`n").ToLowerInvariant()
}

function Invoke-TaskStep {
    param([Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][string]$What, [Parameter(Mandatory)]$Task)
    Invoke-Step -What "Task $Name`: $What" `
        -Test {
            $existing = Get-ScheduledTask -TaskPath $script:TaskPath -TaskName $Name -ErrorAction SilentlyContinue
            [bool]$existing -and (Get-TaskFingerprint $existing) -eq (Get-TaskFingerprint $Task)
        } `
        -Apply { Register-ScheduledTask -TaskPath $script:TaskPath -TaskName $Name -InputObject $Task -Force | Out-Null } `
        -Next "Open Task Scheduler > Task Scheduler Library > WinappBench and check $Name, then rerun setup-runner.ps1."
}

#endregion

#region e. Automatic sign-in

function Initialize-LsaType {
    if ('WinappBench.Lsa' -as [type]) { return }
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
namespace WinappBench {
public static class Lsa {
    [StructLayout(LayoutKind.Sequential)]
    private struct UNICODE_STRING { public ushort Length; public ushort MaximumLength; public IntPtr Buffer; }
    [StructLayout(LayoutKind.Sequential)]
    private struct OBJECT_ATTRIBUTES { public int Length; public IntPtr RootDirectory; public IntPtr ObjectName; public uint Attributes; public IntPtr SecurityDescriptor; public IntPtr SecurityQualityOfService; }
    [DllImport("advapi32.dll")] private static extern uint LsaOpenPolicy(IntPtr systemName, ref OBJECT_ATTRIBUTES attributes, uint access, out IntPtr handle);
    [DllImport("advapi32.dll")] private static extern uint LsaStorePrivateData(IntPtr handle, ref UNICODE_STRING key, IntPtr data);
    [DllImport("advapi32.dll")] private static extern uint LsaRetrievePrivateData(IntPtr handle, ref UNICODE_STRING key, out IntPtr data);
    [DllImport("advapi32.dll")] private static extern uint LsaClose(IntPtr handle);
    [DllImport("advapi32.dll")] private static extern uint LsaFreeMemory(IntPtr buffer);
    [DllImport("advapi32.dll")] private static extern int LsaNtStatusToWinError(uint status);
    private const uint POLICY_GET_PRIVATE_INFORMATION = 0x4, POLICY_CREATE_SECRET = 0x20, STATUS_OBJECT_NAME_NOT_FOUND = 0xC0000034;

    private static IntPtr Open(uint access) {
        var attributes = new OBJECT_ATTRIBUTES();
        attributes.Length = Marshal.SizeOf(attributes);
        IntPtr handle;
        uint status = LsaOpenPolicy(IntPtr.Zero, ref attributes, access, out handle);
        if (status != 0) throw new Win32Exception(LsaNtStatusToWinError(status));
        return handle;
    }
    // Deletes the secret (LsaStorePrivateData with no data).
    public static void Delete(string keyName) {
        IntPtr handle = Open(POLICY_CREATE_SECRET), keyMemory;
        var key = Key(keyName, out keyMemory);
        try { uint status = LsaStorePrivateData(handle, ref key, IntPtr.Zero); if (status != 0 && status != STATUS_OBJECT_NAME_NOT_FOUND) throw new Win32Exception(LsaNtStatusToWinError(status)); }
        finally { Marshal.FreeHGlobal(keyMemory); LsaClose(handle); }
    }
    private static UNICODE_STRING Key(string name, out IntPtr memory) {
        memory = Marshal.StringToHGlobalUni(name);
        return new UNICODE_STRING { Length = (ushort)(name.Length * 2), MaximumLength = (ushort)((name.Length + 1) * 2), Buffer = memory };
    }
    // Stores charCount UTF-16 characters at secret. The caller owns that memory and zeroes it afterwards.
    public static void Store(string keyName, IntPtr secret, int charCount) {
        IntPtr handle = Open(POLICY_CREATE_SECRET), keyMemory, data = IntPtr.Zero;
        var key = Key(keyName, out keyMemory);
        try {
            var value = new UNICODE_STRING { Length = (ushort)(charCount * 2), MaximumLength = (ushort)(charCount * 2), Buffer = secret };
            data = Marshal.AllocHGlobal(Marshal.SizeOf(value));
            Marshal.StructureToPtr(value, data, false);
            uint status = LsaStorePrivateData(handle, ref key, data);
            if (status != 0) throw new Win32Exception(LsaNtStatusToWinError(status));
        } finally {
            if (data != IntPtr.Zero) Marshal.FreeHGlobal(data);
            Marshal.FreeHGlobal(keyMemory);
            LsaClose(handle);
        }
    }
    // True when a non-empty secret exists. The secret's bytes are zeroed before the memory is freed.
    public static bool Exists(string keyName) {
        IntPtr handle = Open(POLICY_GET_PRIVATE_INFORMATION), keyMemory, data = IntPtr.Zero;
        var key = Key(keyName, out keyMemory);
        try {
            uint status = LsaRetrievePrivateData(handle, ref key, out data);
            if (status == STATUS_OBJECT_NAME_NOT_FOUND) return false;
            if (status != 0) throw new Win32Exception(LsaNtStatusToWinError(status));
            if (data == IntPtr.Zero) return false;
            var value = Marshal.PtrToStructure<UNICODE_STRING>(data);
            if (value.Buffer != IntPtr.Zero) for (int i = 0; i < value.Length; i++) Marshal.WriteByte(value.Buffer, i, 0);
            return value.Length > 0;
        } finally {
            if (data != IntPtr.Zero) LsaFreeMemory(data);
            Marshal.FreeHGlobal(keyMemory);
            LsaClose(handle);
        }
    }
}
}
'@
}

function Test-LsaSecret { param([string]$Name = 'DefaultPassword') Initialize-LsaType; return [WinappBench.Lsa]::Exists($Name) }

function Set-LsaSecretFromSecureString {
    # The password goes from the SecureString to unmanaged memory to LSA; it never becomes a .NET string.
    param([Parameter(Mandatory)][securestring]$Secret, [string]$Name = 'DefaultPassword')
    Initialize-LsaType
    $ptr = [Runtime.InteropServices.Marshal]::SecureStringToGlobalAllocUnicode($Secret)
    try { [WinappBench.Lsa]::Store($Name, $ptr, $Secret.Length) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeGlobalAllocUnicode($ptr) }
}

function Get-CurrentUpn {
    try {
        $upn = & whoami.exe /upn 2>$null
        if ($LASTEXITCODE -eq 0 -and $upn) { return "$upn".Trim() }
    } catch { Write-Verbose "whoami /upn failed: $_" }
    return $null
}

function Resolve-AutologonUser {
    # Returns the Winlogon DefaultUserName and DefaultDomainName for automatic sign-in.
    param([string]$Requested, [string]$Upn, [string]$Domain = $env:USERDOMAIN, [string]$User = $env:USERNAME)
    $name = if ($Requested) { $Requested } elseif ($Domain -eq 'AzureAD' -and $Upn) { "AzureAD\$Upn" } else { "$Domain\$User" }
    $domainPart = if ($name.Contains('\')) { $name.Split('\')[0] } else { '' }
    return [pscustomobject]@{ DefaultUserName = $name; DefaultDomainName = $domainPart }
}

function Resolve-AutologonPlan {
    <#
      The automatic sign-in to set up or check, or $null for none. -Check without -SkipAutologon/-AutologonUser
      checks what setup recorded in box.json, so a box set up with -SkipAutologon still passes.
    #>
    param($Saved)
    $explicit = $script:BoundAtStart.ContainsKey('SkipAutologon') -or $script:BoundAtStart.ContainsKey('AutologonUser')
    if ($Check -and -not $explicit -and $Saved) {
        $a = Get-Prop $Saved 'autologon'
        if (-not $a) { return $null }
        return [pscustomobject]@{ DefaultUserName = "$(Get-Prop $a 'user')"; DefaultDomainName = "$(Get-Prop $a 'domain')" }
    }
    if ($SkipAutologon) { return $null }
    return Resolve-AutologonUser -Requested $AutologonUser -Upn (Get-CurrentUpn)
}

function Invoke-AutologonStep {
    $logon = $script:Autologon
    if (-not $logon) {
        Write-Step SKIPPED 'Automatic sign-in after a restart (not set up: -SkipAutologon); a person must sign in over Remote Desktop after every restart'
        return
    }
    Write-Host "    Automatic sign-in: DefaultUserName=$($logon.DefaultUserName) DefaultDomainName=$($logon.DefaultDomainName)"
    if (-not $Check) {
        Write-Host '    Warning: automatic sign-in may not work for Entra ID accounts that need MFA or Conditional Access. The soak test restarts the box to check it; if it fails, a person must sign in after each restart.' -ForegroundColor Yellow
    }

    Invoke-Step -What 'No plain-text DefaultPassword in the Winlogon registry key' `
        -Test { $null -eq (Get-RegValue -Path $script:WinlogonPath -Name 'DefaultPassword') } `
        -Apply { Remove-ItemProperty -LiteralPath $script:WinlogonPath -Name 'DefaultPassword' }

    $what = 'Sign-in password stored as the LSA secret DefaultPassword'
    if ($Check -and -not $script:IsElevated) {
        # Reading LSA secrets needs elevation; run.ps1 runs -Check unelevated, so only the Winlogon values are checked.
        Write-Step SKIPPED "$what (can't be read without elevation)"
    } else {
        $hasSecret = $false
        try { $hasSecret = Test-LsaSecret } catch { Write-Step FAILED "$what (could not read LSA secrets: $($_.Exception.Message))" -Next 'Run setup from an elevated PowerShell 7.'; return }
        if ($hasSecret -and -not $UpdatePassword) { Write-Step OK $what }
        elseif ($Check) { Write-Step DRIFT $what -Next "Run setup-runner.ps1 -Box $Box without -Check."; return }
        else {
            $secret = Read-Host -AsSecureString -Prompt "Password for $($logon.DefaultUserName) (used only for automatic sign-in; not shown, not saved to disk)"
            if ($secret.Length -eq 0) { Write-Step FAILED "$what (no password entered)" -Next "Rerun setup-runner.ps1 -Box $Box and type the password, or pass -SkipAutologon."; return }
            try {
                Set-LsaSecretFromSecureString -Secret $secret
                if (Test-LsaSecret) { Write-Step CHANGED $what } else { Write-Step FAILED "$what (not readable after storing)" -Next 'Rerun setup-runner.ps1.'; return }
            } catch { Write-Step FAILED "$what ($($_.Exception.Message))" -Next 'Rerun setup-runner.ps1 from an elevated PowerShell 7.'; return }
            finally { $secret.Dispose() }
        }
    }
    Invoke-RegistrySetting -What "Winlogon DefaultUserName = $($logon.DefaultUserName)" -Path $script:WinlogonPath -Name 'DefaultUserName' -Value $logon.DefaultUserName -Type String
    Invoke-RegistrySetting -What "Winlogon DefaultDomainName = $($logon.DefaultDomainName)" -Path $script:WinlogonPath -Name 'DefaultDomainName' -Value $logon.DefaultDomainName -Type String
    Invoke-RegistrySetting -What 'Winlogon AutoAdminLogon = 1' -Path $script:WinlogonPath -Name 'AutoAdminLogon' -Value '1' -Type String
}

#endregion

#region h. Azure CLI and Dev Box

function Install-WingetPackage {
    param([Parameter(Mandatory)][string]$Id, [string]$Version, [switch]$Upgrade)
    if (-not (Get-Command winget -ErrorAction SilentlyContinue)) { throw 'winget is not available on this box.' }
    $verb = if ($Upgrade) { 'upgrade' } else { 'install' }
    $wingetArgs = @($verb, '--id', $Id, '--exact', '--silent', '--accept-package-agreements', '--accept-source-agreements', '--disable-interactivity')
    if ($Version) { $wingetArgs += @('--version', $Version, '--force') }
    & winget @wingetArgs | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "winget $verb $Id$(if ($Version) { " $Version" }) failed (exit $LASTEXITCODE)" }
}

function Update-SessionPath {
    $env:Path = @([Environment]::GetEnvironmentVariable('Path', 'Machine'), [Environment]::GetEnvironmentVariable('Path', 'User')) -join ';'
}

function Get-AzCliVersion {
    try {
        $json = (& az version --output json 2>$null) -join "`n"
        if ($LASTEXITCODE -ne 0) { return $null }
        return [version](Get-Prop ($json | ConvertFrom-Json) 'azure-cli')
    } catch { return $null }
}

function Invoke-AzureCliSteps {
    param($RunnerProfile)
    Invoke-Step -What 'Azure CLI is installed' -Test { [bool](Get-Command az -ErrorAction SilentlyContinue) } `
        -Apply { Install-WingetPackage -Id 'Microsoft.AzureCLI'; Update-SessionPath } `
        -Next 'Install Azure CLI: winget install -e --id Microsoft.AzureCLI, then rerun setup.'
    if (-not (Get-Command az -ErrorAction SilentlyContinue)) { Write-Step SKIPPED 'Dev Box record and schedule (Azure CLI is missing)'; return $null }
    Invoke-Step -What 'Azure CLI is version 2.75 or later' -Test { $v = Get-AzCliVersion; [bool]$v -and $v -ge [version]'2.75.0' } `
        -Apply { Install-WingetPackage -Id 'Microsoft.AzureCLI' -Upgrade; Update-SessionPath } `
        -Next 'Update Azure CLI: winget upgrade -e --id Microsoft.AzureCLI'
    Invoke-Step -What 'Azure CLI devcenter extension is installed' `
        -Test { & az extension show --name devcenter --output none 2>$null; $LASTEXITCODE -eq 0 } `
        -Apply { & az extension add --name devcenter --upgrade --only-show-errors; if ($LASTEXITCODE -ne 0) { throw "az extension add failed (exit $LASTEXITCODE)" } } `
        -Next 'Run: az extension add --name devcenter --upgrade'
    Invoke-Step -What 'Azure CLI resource-graph extension is installed (finds the dev center from the project)' `
        -Test { & az extension show --name resource-graph --output none 2>$null; $LASTEXITCODE -eq 0 } `
        -Apply { & az extension add --name resource-graph --upgrade --only-show-errors; if ($LASTEXITCODE -ne 0) { throw "az extension add failed (exit $LASTEXITCODE)" } } `
        -Next 'Run: az extension add --name resource-graph --upgrade'
    $signInWhat = 'Azure CLI is signed in (keeper.ps1 uses this sign-in to skip Dev Box stops)'
    if (Test-AzSignedIn) { Write-Step OK $signInWhat }
    elseif ($Check) { Write-Step FAILED 'not signed in to Azure CLI' -Next 'Sign in again: open Remote Desktop to this box and run az login.' }
    else {
        Invoke-Step -What $signInWhat -Test { Test-AzSignedIn } `
            -Apply {
                Write-Host '    Sign in to Azure in the window that opens.'
                & az login --only-show-errors --output none
                if ($LASTEXITCODE -ne 0) { throw "az login failed (exit $LASTEXITCODE)" }
            } `
            -Next 'Run: az login'
    }
    # Setup runs elevated, so the Azure CLI files it creates (extensions, the sign-in cache) can end up readable only
    # with elevation; keeper.ps1 and run.ps1 run as the same user without elevation. Give that user full control of
    # their own .azure folder.
    $azDir = Join-Path $env:USERPROFILE '.azure'
    if ($script:IsElevated -and (Test-Path -LiteralPath $azDir)) {
        $what = 'Azure CLI files are usable without elevation (extensions and sign-in cache)'
        if ($Check) { Write-Step SKIPPED "$what (checked by the next non-elevated az call)" }
        else {
            $out = & icacls.exe $azDir /grant "*$($script:CurrentUserSid):(OI)(CI)F" /T /C /Q 2>&1
            if ($LASTEXITCODE -eq 0) { Write-Step CHANGED $what } else { Write-Step FAILED "$what (icacls: $(($out | Out-String).Trim()))" -Next "Run as administrator: icacls `"$azDir`" /grant `"$env:USERNAME`":(OI)(CI)F /T" }
        }
    }
    if (-not (Test-AzSignedIn)) { Write-Step SKIPPED 'Dev Box record and schedule (Azure CLI is not signed in)'; return $null }

    $reason = $null
    $identity = Get-DevBoxIdentity -RunnerProfile $RunnerProfile -StateDir $StateDir -AllowPrompt:(-not $Check) -FailureReason ([ref]$reason) -WarningAction SilentlyContinue
    if (-not $identity) {
        Write-Step FAILED "Find this machine's Dev Box record ($reason)" `
            -Next 'Setup could not find this box''s Dev Box record, so runs can''t skip the nightly scheduled stop. Dev runs still work. Send this line to the benchmark owner; don''t edit runner-profile.json.'
        return $null
    }
    Write-Step OK ('This is Dev Box {0} (project {1}, pool {2}, {3}; found by {4})' -f $identity.name, $identity.project, $identity.pool, $identity.location, $identity.matchedBy) `
        -Note "Hibernate support: $($identity.hibernateSupport). Image: $($identity.image.name) $($identity.image.version)."
    if (-not $Check) { Save-DevBoxIdentityCache -Identity $identity -StateDir $StateDir }

    try { $actions = @(Get-DevBoxActions -Identity $identity) }
    catch {
        Write-Step FAILED "Read the Dev Box stop schedule ($($_.Exception.Message))" `
            -Next 'keeper.ps1 needs this. Set devBox.endpoint in runner-profile.json (Dev Box portal > box > Connect via app shows it), then rerun setup.'
        return $identity
    }
    if ($actions.Count -eq 0) { Write-Step OK 'Dev Box schedule: no stop or hibernate is scheduled' }
    foreach ($a in $actions) {
        if ($a.name -like 'idle-*' -or $a.sourceType -eq 'Idle') {
            Write-Step WARN "The pool hibernates this box after Remote Desktop disconnects ($($a.name), set by the pool admin)" `
                -Next 'keeper.ps1 tries to delay it while a run is going. If the box hibernates anyway, the run stops until you start the box and sign in; it then resumes by itself. RUNBOOK.md has the request for your Dev Box admin.'
            continue
        }
        $verb = switch ($a.actionType) { 'Stop' { 'stops' } 'Hibernate' { 'hibernates' } default { 'acts on' } }
        Write-Step OK ("Dev Box schedule: {0} {1} the box at {2}; keeper.ps1 skips it while a run is active" -f $a.name, $verb, (Format-Utc $a.effectiveTime))
    }
    return $identity
}

function Invoke-ProfileComparison {
    param($RunnerProfile, $Identity)
    $machine = Get-MachineDetails -Identity $Identity -StateDir $StateDir -RunnerProfile $RunnerProfile -NoCacheWrite:$Check
    Write-Host ('    This box: {0}, {1}, {2} logical processors, {3} GB, Windows {4}, region {5}, image {6} {7}' -f
        $machine.arch, $machine.cpu, $machine.cores, $machine.memoryGb, $machine.osBuild, $machine.region, $machine.image, $machine.imageVersion)
    $cmp = Compare-RunnerProfile -RunnerProfile $RunnerProfile -Machine $machine
    if ($cmp.matches) { Write-Step OK 'This box matches runner-profile.json' }
    elseif ($Check) {
        # run.ps1 applies its own rule (release refuses, dev warns), so a mismatch alone doesn't fail -Check.
        Write-Step SKIPPED "This box does not match runner-profile.json (run.ps1 decides): $($cmp.mismatches -join ' ')"
    }
    else {
        Write-Step FAILED "This box does not match runner-profile.json: $($cmp.mismatches -join ' ')" `
            -Next 'Release runs will refuse this box. Use a box from the pool runner-profile.json names, or use this one for dev runs only.'
    }
    foreach ($n in $cmp.notes) { Write-Host "    Note: $n" }
}

#endregion

#region i2. Windows Sandbox

# Skill scenarios and the installer check run in Windows Sandbox through its CLI, wsb (Windows 11 24H2+).
function Get-SandboxFeatureState {
    try { return [string](Get-WindowsOptionalFeature -Online -FeatureName 'Containers-DisposableClientVM' -ErrorAction Stop).State } catch { }
    # Get-WindowsOptionalFeature needs elevation; run.ps1's -Check runs unelevated, so read the state from CIM instead.
    try {
        $f = Get-CimInstance Win32_OptionalFeature -Filter "Name='Containers-DisposableClientVM'" -ErrorAction Stop
        return $f ? (@{ 1 = 'Enabled'; 2 = 'Disabled'; 3 = 'Absent' }[[int]$f.InstallState] ?? 'Unknown') : 'Absent'
    } catch { return 'Unknown' }
}

function Test-WsbAvailable {
    if (Get-Command wsb -CommandType Application -ErrorAction SilentlyContinue) { return $true }
    # The Store version of Windows Sandbox adds wsb as an app execution alias in the user's WindowsApps folder.
    return (Test-Path -LiteralPath (Join-Path $env:SystemRoot 'System32\wsb.exe')) -or (Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'Microsoft\WindowsApps\wsb.exe'))
}

function Get-SandboxRecord {
    $path = Join-Path $StateDir 'sandbox.json'
    if (-not (Test-Path -LiteralPath $path)) { return $null }
    try { return Get-Content -LiteralPath $path -Raw | ConvertFrom-Json } catch { return $null }
}

function Save-SandboxRecord([string]$How) {
    # How Windows Sandbox got turned on, for the checkpoint report: by this script, or before it ever ran (by hand or by the image).
    if ($Check -or -not (Test-Path -LiteralPath $StateDir)) { return }
    [ordered]@{ how = $How; recordedAt = (Get-Date).ToUniversalTime().ToString('o') } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $StateDir 'sandbox.json') -Encoding utf8NoBOM
}

function Get-SandboxHowText {
    $r = Get-SandboxRecord
    if (-not $r) { return 'already on before setup ran' }
    if ($r.how -eq 'setup-runner') { return "turned on by setup-runner.ps1 at $($r.recordedAt)" }
    return 'already on before setup ran (by hand or by the Dev Box image)'
}

function Get-SandboxAppVersion {
    $p = Get-AppxPackage -Name 'MicrosoftWindows.WindowsSandbox' -ErrorAction SilentlyContinue | Sort-Object Version -Descending | Select-Object -First 1
    return $p ? [string]$p.Version : $null
}

function Invoke-SandboxVersionStep {
    # The Store updates Windows Sandbox by itself; a release run needs the version runner-profile.json pins.
    param($RunnerProfile, [scriptblock]$GetVersion = { Get-SandboxAppVersion })
    $pin = Get-Prop (Get-Prop $RunnerProfile 'pins') 'windowsSandbox'
    if (-not $pin) { return }
    $found = & $GetVersion
    if ($found -eq $pin) { Write-Step OK "Windows Sandbox app $pin (pinned)"; return }
    Write-Step FAILED "Windows Sandbox app $pin (pinned; found $(if ($found) { $found } else { 'not installed' }))" `
        -Next 'Release runs refuse this box until the versions match. If the Store updated Windows Sandbox on every box, update pins.windowsSandbox in runner-profile.json in a pull request; dev runs only warn.'
}

function Invoke-SandboxStep {
    param([scriptblock]$GetState = { Get-SandboxFeatureState }, [scriptblock]$HasWsb = { Test-WsbAvailable },
        [scriptblock]$Enable = { Enable-WindowsOptionalFeature -Online -FeatureName 'Containers-DisposableClientVM' -All -NoRestart -ErrorAction Stop | Out-Null })
    $what = 'Windows Sandbox is enabled and its CLI (wsb) works (skill scenarios and the installer check run in it)'
    $state = & $GetState
    if ($state -eq 'Enabled' -and (& $HasWsb)) {
        if (-not (Get-SandboxRecord)) { Save-SandboxRecord 'before-setup' }
        Write-Step OK "$what; $(Get-SandboxHowText)"; return
    }
    if ($state -eq 'EnablePending') { Write-Step DRIFT $what -Next 'Windows Sandbox was turned on, but Windows needs a restart. Restart the box, sign in over Remote Desktop, and rerun setup-runner.ps1.'; $script:NeedsRestart = $true; return }
    if ($state -eq 'Enabled') { Write-Step FAILED "$what (the feature is on, but wsb isn't found)" -Next 'wsb comes with the Microsoft Store version of Windows Sandbox. Open Windows Sandbox from Start once and close it, then in Microsoft Store > Library choose Get updates (it can fail at first and succeed on its own later). Turn on wsb in Settings > Apps > Advanced app settings > App execution aliases. Then open a NEW PowerShell window, check that wsb list --raw works, and rerun setup-runner.ps1 from there.'; return }
    if ($Check -or -not $script:IsElevated) { Write-Step DRIFT $what -Next "Run setup-runner.ps1 -Box $Box in an administrator window; it turns Windows Sandbox on."; return }
    try { & $Enable } catch { Write-Step FAILED "$what ($($_.Exception.Message))" -Next 'Ask your Dev Box admin whether Windows Sandbox (nested virtualization) is allowed on this box.'; return }
    Save-SandboxRecord 'setup-runner'
    $after = & $GetState
    if ($after -eq 'Enabled' -and (& $HasWsb)) { Write-Step CHANGED $what; return }
    if ($after -in 'EnablePending', 'Enabled') { Write-Step CHANGED $what -Note 'Takes effect after a restart.'; $script:NeedsRestart = $true; return }
    Write-Step FAILED "$what (still $after after turning it on)" -Next 'Ask your Dev Box admin whether Windows Sandbox (nested virtualization) is allowed on this box.'
}

#endregion

#region j. Windows Update

function Get-UpdatePauseBlocker {
    foreach ($path in @($script:WuPolicy, $script:WuMdm)) {
        $v = Get-RegValue -Path $path -Name 'SetDisablePauseUXAccess'
        if ($null -ne $v -and [int]$v -eq 1) { return "$path\SetDisablePauseUXAccess" }
    }
    return $null
}

function Get-UpdatePauseExpiry {
    $v = Get-RegValue -Path $script:WuUx -Name 'PauseUpdatesExpiryTime'
    if (-not $v) { return $null }
    try { return ConvertTo-UtcDate $v } catch { return $null }
}

function Set-UpdatePause {
    param([datetime]$Now = [datetime]::UtcNow, [int]$Days = 35)
    $start = $Now.ToString('yyyy-MM-ddTHH:mm:ssZ')
    $end = $Now.AddDays($Days).ToString('yyyy-MM-ddTHH:mm:ssZ')
    foreach ($n in 'PauseFeatureUpdatesStartTime', 'PauseQualityUpdatesStartTime', 'PauseUpdatesStartTime') { Set-RegValue -Path $script:WuUx -Name $n -Value $start -Type String }
    foreach ($n in 'PauseFeatureUpdatesEndTime', 'PauseQualityUpdatesEndTime', 'PauseUpdatesExpiryTime') { Set-RegValue -Path $script:WuUx -Name $n -Value $end -Type String }
}

function Invoke-WindowsUpdateSteps {
    $policy = { param($n) @(@{ Path = $script:WuPolicy; Name = $n }, @{ Path = $script:WuMdm; Name = $n }) }
    Invoke-RegistrySetting -What 'Windows Update: active hours adjust automatically: off' -Path $script:WuUx -Name 'SmartActiveHoursState' -Value 0 -Type DWord
    Invoke-RegistrySetting -What 'Windows Update: active hours start at 06:00' -Path $script:WuUx -Name 'ActiveHoursStart' -Value 6 -Type DWord -Policies (& $policy 'ActiveHoursStart')
    Invoke-RegistrySetting -What 'Windows Update: active hours end at 00:00 (18 hours, the maximum)' -Path $script:WuUx -Name 'ActiveHoursEnd' -Value 0 -Type DWord -Policies (& $policy 'ActiveHoursEnd')
    $what = 'Windows Update: feature and quality updates paused for at least 7 more days'
    # Update policy is a corporate security control: when a policy manages updates, setup never pauses them.
    $managed = Get-UpdatePauseBlocker
    if (-not $managed -and (Test-Path -LiteralPath $script:WuMdm) -and @((Get-Item -LiteralPath $script:WuMdm).Property).Count -gt 0) { $managed = "$script:WuMdm (Intune)" }
    if ($managed) {
        Write-Step WARN "Windows Update is managed by policy ($managed); setup doesn't pause it" `
            -Next 'An update may restart the box during a run. The run then waits for you to sign in and resumes by itself; the restart is recorded in interventions.log. RUNBOOK.md has the request for your Dev Box admin.'
        return
    }
    Invoke-Step -What $what -Test { $e = Get-UpdatePauseExpiry; [bool]$e -and $e -gt [datetime]::UtcNow.AddDays(7) } -Apply { Set-UpdatePause } `
        -Next 'Pause updates in Settings > Windows Update > Pause updates.' -Note 'Paused for 35 days; rerun setup to extend it.'
}
#endregion

#region k. Pinned tools

function Get-CommandVersion {
    param([Parameter(Mandatory)][string]$Command, [string[]]$Arguments = @('--version'))
    if (-not (Get-Command $Command -ErrorAction SilentlyContinue)) { return }
    $out = (& $Command @Arguments 2>$null) -join "`n"
    $m = [regex]::Match($out, '\d+(\.\d+)+')
    if ($m.Success) { $m.Value }
}

function Get-DotnetSdkVersion {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { return }
    foreach ($line in @(& dotnet --list-sdks 2>$null)) { if ($line -match '^(\d+\.\d+\.\d+\S*)') { $Matches[1] } }
}

$script:ToolCatalog = [ordered]@{
    node       = @{ Label = 'Node.js'; WingetId = 'OpenJS.NodeJS'; Get = { Get-CommandVersion -Command 'node' } }
    pwsh       = @{ Label = 'PowerShell 7'; WingetId = 'Microsoft.PowerShell'; Get = { Get-CommandVersion -Command $script:Pwsh } }
    git        = @{ Label = 'Git'; WingetId = 'Git.Git'; Get = { Get-CommandVersion -Command 'git' } }
}

function Resolve-ToolPin {
    # A pin is a version string, or { version, wingetId } to install from a different winget package.
    param($Value)
    if ($null -eq $Value) { return $null }
    if ($Value -is [string]) {
        if ([string]::IsNullOrWhiteSpace($Value)) { return $null }
        return [pscustomobject]@{ version = $Value.Trim(); wingetId = $null }
    }
    $version = Get-Prop $Value 'version'
    if (-not $version) { return $null }
    return [pscustomobject]@{ version = "$version"; wingetId = Get-Prop $Value 'wingetId' }
}

function Test-VersionPin {
    # Installed matches when its first parts equal every part of the pin: pin 22.11 matches 22.11.0.
    param([AllowEmptyCollection()][string[]]$Installed, [Parameter(Mandatory)][string]$Pin)
    $want = $Pin.TrimStart('v', 'V').Split('.')
    foreach ($v in $Installed) {
        $have = $v.TrimStart('v', 'V').Split('.')
        if ($have.Count -lt $want.Count) { continue }
        $ok = $true
        for ($i = 0; $i -lt $want.Count; $i++) { if ($have[$i] -ne $want[$i]) { $ok = $false; break } }
        if ($ok) { return $true }
    }
    return $false
}

function Get-ToolWingetId {
    param([string]$Key, $Pin)
    if ($Pin -and $Pin.wingetId) { return $Pin.wingetId }
    if ($Key -eq 'dotnetSdk' -and $Pin) { return 'Microsoft.DotNet.SDK.' + $Pin.version.Split('.')[0] }
    return $script:ToolCatalog[$Key].WingetId
}

function Get-BuildToolsVersions {
    $root = $env:NUGET_PACKAGES ? $env:NUGET_PACKAGES : (Join-Path $env:USERPROFILE '.nuget\packages')
    @(Get-ChildItem (Join-Path $root 'microsoft.windows.sdk.buildtools') -Directory -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -match '^\d+(\.\d+){1,3}$' } | Sort-Object { [version]$_.Name } -Descending | ForEach-Object Name)
}

function Install-BuildToolsPackage([string]$Version) {
    # A throwaway project that only downloads the package, so NuGet puts it in the cache the normal way.
    $dir = Join-Path $env:TEMP "winapp-bench-buildtools-$PID"
    New-Item -ItemType Directory -Force $dir | Out-Null
    try {
        "<Project Sdk=`"Microsoft.NET.Sdk`"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageDownload Include=`"Microsoft.Windows.SDK.BuildTools`" Version=`"[$Version]`" /></ItemGroup></Project>" |
            Set-Content (Join-Path $dir 'fetch.csproj') -Encoding utf8NoBOM
        $dotnet = Join-Path $StateDir 'dotnet\dotnet.exe'
        if (-not (Test-Path -LiteralPath $dotnet)) { $dotnet = 'dotnet' }
        & $dotnet restore (Join-Path $dir 'fetch.csproj') --nologo -v q | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "dotnet restore of Microsoft.Windows.SDK.BuildTools $Version failed (exit $LASTEXITCODE)" }
    } finally { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue }
}

function Invoke-BuildToolsStep {
    <#
      The Windows SDK Build Tools (makeappx, signtool, makepri) that winapp and the tasks harness use: the newest version in the
      NuGet cache. Without a pin, winapp downloads whatever is latest the first time a packaging command runs, so boxes drift.
    #>
    param($RunnerProfile, [scriptblock]$GetVersions = { Get-BuildToolsVersions }, [scriptblock]$Install = { param($v) Install-BuildToolsPackage $v })
    $pin = Get-Prop (Get-Prop $RunnerProfile 'pins') 'windowsSdkBuildTools'
    if (-not $pin) { return }
    $what = "Windows SDK Build Tools $pin in the NuGet cache, and no newer version"
    $newer = { @(& $GetVersions | Where-Object { [version]$_ -gt [version]$pin }) }
    $found = @(& $GetVersions)
    if ($found -and $found[0] -eq $pin) { Write-Step OK $what; return }
    if (@(& $newer).Count) {
        Write-Step FAILED "$what (found newer: $((& $newer) -join ', '))" -Next "winapp would use the newer one. Delete those folders under %USERPROFILE%\.nuget\packages\microsoft.windows.sdk.buildtools, or update pins.windowsSdkBuildTools in a pull request, then rerun setup."
        return
    }
    if ($Check) { Write-Step DRIFT $what -Next "Run setup-runner.ps1 -Box $Box without -Check; it downloads them."; return }
    try { & $Install $pin } catch { Write-Step FAILED "$what ($($_.Exception.Message))" -Next 'Check that this box can reach nuget.org, then rerun setup.'; return }
    $after = @(& $GetVersions)
    if ($after -and $after[0] -eq $pin) { Write-Step CHANGED $what } else { Write-Step FAILED "$what (still $(if ($after) { $after[0] } else { 'missing' }) after downloading)" -Next 'Rerun setup and read the error above.' }
}

function Invoke-DotnetStep {
    <#
      The benchmark's own .NET install in <StateDir>\dotnet holds exactly the SDKs runner-profile.json pins (pins.dotnetSdks).
      Agents' `dotnet new` uses the newest of them; at least one must satisfy the repo's global.json, to build the CLI. The machine-wide .NET (whatever the image ships) is left alone; runs
      put this install first for every trial and build.
    #>
    param($RunnerProfile)
    $pins = @(Get-Prop $RunnerProfile 'pins.dotnetSdks' | Where-Object { $_ })
    if (-not $pins) { Write-Step FAILED '.NET SDK for the benchmark (runner-profile.json pins.dotnetSdks is empty)' -Next 'Update the repo checkout on this box.'; return }
    $gj = (Get-Content -Raw (Join-Path $script:RepoRoot 'global.json') | ConvertFrom-Json).sdk
    if (-not @($pins | Where-Object { Test-SdkSatisfiesGlobalJson -Sdk $_ -GlobalJsonSdk $gj })) { Write-Step FAILED "No .NET SDK pin ($($pins -join ', ')) satisfies global.json ($($gj.version), rollForward $($gj.rollForward))" -Next 'Fix pins.dotnetSdks in runner-profile.json.'; return }
    $want = ($pins | Sort-Object) -join ', '
    $what = ".NET SDK $want for the benchmark at $(Join-Path $StateDir 'dotnet') (exactly these; global.json needs $($gj.version), rollForward $($gj.rollForward))"
    Invoke-Step -What $what `
        -Test { (((Get-BenchDotnet -StateDir $StateDir).sdks | Sort-Object) -join ', ') -eq $want } `
        -Apply {
            $root = Join-Path $StateDir 'dotnet'
            # Start clean so nothing but the pinned SDKs is in it.
            if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
            $installer = Get-DotnetInstaller
            foreach ($v in $pins) {
                & $script:Pwsh -NoProfile -ExecutionPolicy Bypass -File $installer -Version $v -InstallDir $root -Architecture x64 -NoPath
                if ($LASTEXITCODE -ne 0) { throw "dotnet-install.ps1 -Version $v failed (exit $LASTEXITCODE)" }
            }
            $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
            $null = & icacls.exe $root /grant "*$($sid):(OI)(CI)RX" /T /C /Q
        } `
        -Next "Rerun setup-runner.ps1 -Box $Box as administrator; it downloads the SDK with dotnet-install.ps1 from https://dot.net."
    $machine = @(Get-DotnetSdkVersion)
    if ($machine) { Write-Host "    The machine-wide .NET has $($machine -join ', '); runs don't use it." }
}

function Get-DotnetInstaller {
    $installer = Join-Path $env:TEMP 'dotnet-install.ps1'
    Invoke-WebRequest 'https://dot.net/v1/dotnet-install.ps1' -OutFile $installer -UseBasicParsing
    return $installer
}

function Install-DotnetRuntime {
    # One runtime into the benchmark's .NET: -Runtime dotnet is Microsoft.NETCore.App, -Runtime windowsdesktop is
    # Microsoft.WindowsDesktop.App. The desktop package doesn't include the base runtime, so an app needs both.
    param([string]$Installer, [ValidateSet('dotnet', 'windowsdesktop')][string]$Runtime, [string]$Version, [string]$Root)
    & $script:Pwsh -NoProfile -ExecutionPolicy Bypass -File $Installer -Runtime $Runtime -Version $Version -InstallDir $Root -Architecture x64 -NoPath
    if ($LASTEXITCODE -ne 0) { throw "dotnet-install.ps1 -Runtime $Runtime -Version $Version failed (exit $LASTEXITCODE)" }
}

function Invoke-DotnetRuntimeStep {
    <#
      The benchmark's .NET also holds, for each version runner-profile.json pins (pins.dotnetRuntimes), both the base
      runtime (Microsoft.NETCore.App) and the Windows desktop runtime (Microsoft.WindowsDesktop.App), so an app built for
      .NET 8, 9 or 10 without a bundled runtime can launch. Runs after Invoke-DotnetStep, which starts clean.
    #>
    param($RunnerProfile)
    $pins = @(Get-Prop $RunnerProfile 'pins.dotnetRuntimes' | Where-Object { $_ })
    if (-not $pins) { return }
    $root = Join-Path $StateDir 'dotnet'
    $gap = { $d = Get-BenchDotnet -StateDir $StateDir; Get-DotnetRuntimeMismatch -Desktop $d.runtimes -Core $d.coreRuntimes -Pins $pins -Root $root }
    Invoke-Step -What ".NET runtimes $(($pins | Sort-Object) -join ', ') (base and desktop) for the benchmark at $root" `
        -Test { -not (& $gap) } `
        -Apply {
            $d = Get-BenchDotnet -StateDir $StateDir
            $installer = Get-DotnetInstaller
            foreach ($v in $pins) {
                if ($v -notin @($d.coreRuntimes)) { Install-DotnetRuntime -Installer $installer -Runtime dotnet -Version $v -Root $root }
                if ($v -notin @($d.runtimes)) { Install-DotnetRuntime -Installer $installer -Runtime windowsdesktop -Version $v -Root $root }
            }
        } `
        -Next "Rerun setup-runner.ps1 -Box $Box as administrator; it downloads the runtimes with dotnet-install.ps1 from https://dot.net."
}

function Invoke-CopilotPinStep {
    # Trials run the harness's own Copilot CLI (benchmarks\apps\package.json), never the box's global one, so the pin is
    # checked there. The global CLI (which box agents may use) is only reported, never replaced.
    param($RunnerProfile)
    $want = Get-Prop (Get-Prop $RunnerProfile 'pins') 'copilotCli'
    $pkg = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'apps\package.json') -Raw | ConvertFrom-Json
    $have = $null
    foreach ($section in 'dependencies', 'devDependencies', 'overrides') { $deps = $pkg.PSObject.Properties[$section]; if ($deps -and $deps.Value.PSObject.Properties['@github/copilot']) { $have = $deps.Value.'@github/copilot' } }
    Invoke-Step -What "Benchmark Copilot CLI pinned at $want (benchmarks\apps\package.json has $have)" `
        -Test { $want -and $have -eq $want } -Apply { } `
        -Next 'runner-profile.json pins.copilotCli and benchmarks\apps\package.json must name the same version; fix them in a pull request.'
    $global = Get-CommandVersion -Command 'copilot'
    if ($global -and $global -ne $want) { Write-Host "    The box's own Copilot CLI is $global; trials don't use it (they run $want with auto-update off)." }
}

function Invoke-PinSteps {
    param($RunnerProfile)
    Invoke-CopilotPinStep -RunnerProfile $RunnerProfile
    $pins = Get-Prop $RunnerProfile 'pins'
    foreach ($key in $script:ToolCatalog.Keys) {
        $tool = $script:ToolCatalog[$key]
        $pin = Resolve-ToolPin (Get-Prop $pins $key)
        $wingetId = Get-ToolWingetId -Key $key -Pin $pin
        $installed = @(& $tool.Get)
        $found = if ($installed.Count) { $installed -join ', ' } else { 'not installed' }
        $what = if ($pin) { "$($tool.Label) $($pin.version) (pinned; found $found)" } else { "$($tool.Label) installed (found $found; not pinned yet)" }
        $installArgs = @{ Id = $wingetId }
        if ($pin) { $installArgs.Version = $pin.version }
        Invoke-Step -What $what `
            -Test { $now = @(& $tool.Get); if ($pin) { Test-VersionPin -Installed $now -Pin $pin.version } else { $now.Count -gt 0 } } `
            -Apply { Install-WingetPackage @installArgs; Update-SessionPath } `
            -Next "Install it: winget install -e --id $wingetId$(if ($pin) { " --version $($pin.version)" })"
    }
}

#endregion

#region State folder, control folder, box.json

function Test-UserCanModify {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][Security.Principal.SecurityIdentifier]$Sid)
    $acl = Get-Acl -LiteralPath $Path
    $modify = [System.Security.AccessControl.FileSystemRights]::Modify
    foreach ($rule in $acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
        if ($rule.IdentityReference -eq $Sid -and $rule.AccessControlType -eq 'Allow' -and ($rule.FileSystemRights -band $modify) -eq $modify) { return $true }
    }
    return $false
}

function Invoke-StateFolderStep {
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User
    Invoke-Step -What "State folder $StateDir (logs, alerts) is writable by $script:CurrentUser" `
        -Test {
            (Test-Path -LiteralPath (Join-Path $StateDir 'logs')) -and (Test-Path -LiteralPath (Join-Path $StateDir 'alerts')) -and
            (Test-UserCanModify -Path $StateDir -Sid $sid)
        } `
        -Apply {
            foreach ($d in @($StateDir, (Join-Path $StateDir 'logs'), (Join-Path $StateDir 'alerts'))) { New-Item -ItemType Directory -Path $d -Force | Out-Null }
            $acl = Get-Acl -LiteralPath $StateDir
            $acl.AddAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new($sid, 'Modify', 'ContainerInherit,ObjectInherit', 'None', 'Allow'))
            Set-Acl -LiteralPath $StateDir -AclObject $acl
        }
}

function New-BoxRecord {
    param($Identity, $RunnerProfile, $Existing, [datetime]$Now = [datetime]::UtcNow)
    $pick = { param($a, $b, $c) foreach ($v in @($a, $b, $c)) { if ($null -ne $v -and "$v" -ne '') { return $v } }; return $null }
    return [ordered]@{
        box        = $Box
        user       = $script:CurrentUser
        devBox     = [ordered]@{
            name      = & $pick (Get-Prop $Identity 'name') (Get-Prop $Existing 'devBox.name') $null
            project   = & $pick (Get-Prop $Identity 'project') (Get-Prop $RunnerProfile 'devBox.project') (Get-Prop $Existing 'devBox.project')
            endpoint  = & $pick (Get-Prop $Identity 'endpoint') (Get-Prop $RunnerProfile 'devBox.endpoint') (Get-Prop $Existing 'devBox.endpoint')
            devCenter = & $pick (Get-Prop $Identity 'devCenter') (Get-Prop $RunnerProfile 'devBox.devCenter') (Get-Prop $Existing 'devBox.devCenter')
        }
        controlDir = $script:ControlDirToUse
        autologon  = if ($script:Autologon) { [ordered]@{ user = $script:Autologon.DefaultUserName; domain = $script:Autologon.DefaultDomainName } } else { $null }
        repo       = $script:RepoRoot
        setupHash  = 'sha256:' + (Get-FileHash -Algorithm SHA256 -LiteralPath $script:SetupScriptPath).Hash.ToLowerInvariant()
        setupAt    = $Now.ToString('yyyy-MM-ddTHH:mm:ssZ')
    }
}

function Get-BoxRecordKey {
    # Everything in box.json except setupAt, for comparing an existing file with the wanted one.
    param($Record)
    return (@('box', 'user', 'devBox.name', 'devBox.project', 'devBox.endpoint', 'devBox.devCenter', 'controlDir', 'autologon.user', 'autologon.domain', 'repo', 'setupHash') |
        ForEach-Object { "$_=$(Get-Prop $Record $_)" }) -join '|'
}

function Invoke-BoxJsonStep {
    param($Identity, $RunnerProfile)
    $path = Join-Path $StateDir 'box.json'
    $existing = $null
    if (Test-Path -LiteralPath $path) { try { $existing = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json } catch { $existing = $null } }
    $record = New-BoxRecord -Identity $Identity -RunnerProfile $RunnerProfile -Existing $existing
    $note = if ($existing -and (Get-Prop $existing 'setupHash') -ne $record.setupHash) { 'setup-runner.ps1 changed since this box was last set up.' }
    Invoke-Step -What "box.json records $Box, $($record.user), Dev Box $($record.devBox.name)" -Note $note `
        -Test {
            $current = if (Test-Path -LiteralPath $path) { Get-Content -LiteralPath $path -Raw | ConvertFrom-Json } else { $null }
            [bool]$current -and (Get-BoxRecordKey $current) -eq (Get-BoxRecordKey ([pscustomobject]$record))
        } `
        -Apply { $record | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $path -Encoding utf8 }
}

#endregion

#region a. Prerequisites

function Test-IsElevated {
    return ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Test-Prerequisites {
    $ok = $true
    if ($script:IsElevated) { Write-Step OK 'Running elevated' }
    elseif ($Check) { Write-Step SKIPPED 'Running elevated (not needed for -Check)' }
    else { Write-Step FAILED 'Running elevated' -Next 'Open PowerShell 7 with "Run as administrator" inside the Remote Desktop session and run setup again.'; $ok = $false }
    $session = (Get-Process -Id $PID).SessionId
    if ($session -ne 0 -and [Environment]::UserInteractive) { Write-Step OK "Interactive desktop session $session ($env:SESSIONNAME)" }
    else { Write-Step FAILED 'Interactive desktop session' -Next 'Run setup inside the box''s Remote Desktop session, not from a remote shell.'; $ok = $false }
    $os = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture
    $proc = [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture
    if ($os -eq 'X64' -and $proc -eq 'X64') { Write-Step OK 'x64 Windows and x64 PowerShell' }
    else { Write-Step FAILED "x64 Windows and x64 PowerShell (found Windows $os, PowerShell $proc)" -Next 'Benchmark boxes must be x64. Use an x64 Dev Box and x64 PowerShell 7.'; $ok = $false }
    return $ok
}

#endregion

function Invoke-LockRestoreSteps {
    # Earlier versions of this script turned three lock settings off. They are security settings, so put each back
    # (the Windows default) if it still holds the value that version wrote. Settings with any other value are left alone.
    $items = @(
        @{ What = 'Machine inactivity lock: back to its default (an earlier setup turned it off)'; Path = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'; Name = 'InactivityTimeoutSecs'; Old = '0'; Restore = $null }
        @{ What = 'Screen saver lock: back on (an earlier setup turned it off)'; Path = 'HKCU:\Control Panel\Desktop'; Name = 'ScreenSaverIsSecure'; Old = '0'; Restore = '1' }
        @{ What = 'Dynamic lock: back to its default (an earlier setup turned it off)'; Path = 'HKCU:\Software\Microsoft\Windows NT\CurrentVersion\Winlogon'; Name = 'EnableGoodbye'; Old = '0'; Restore = $null }
    )
    foreach ($i in $items) {
        if ("$(Get-RegValue -Path $i.Path -Name $i.Name)" -ne $i.Old) { continue }
        if ($Check) { Write-Step DRIFT $i.What -Next "Run setup-runner.ps1 -Box $Box (as administrator) to restore it."; continue }
        try {
            if ($null -eq $i.Restore) { Remove-ItemProperty -LiteralPath $i.Path -Name $i.Name -ErrorAction Stop }
            else { Set-RegValue -Path $i.Path -Name $i.Name -Value $i.Restore -Type String }
            Write-Step CHANGED $i.What
        } catch { Write-Step FAILED "$($i.What) ($($_.Exception.Message))" -Next 'Run setup-runner.ps1 as administrator.' }
    }
}

function Invoke-SetupUndo {
    # Removes what setup added that matters for security or keeps running: the scheduled tasks, automatic sign-in
    # (AutoAdminLogon and the stored password), and restores lock settings an earlier version turned off.
    # Power settings, the Remote Desktop GPU priority and C:\winapp-bench stay; they don't weaken anything.
    $script:Steps.Clear()
    $script:IsElevated = Test-IsElevated
    if (-not $script:IsElevated) { Write-Step FAILED 'Running elevated' -Next 'Open PowerShell 7 with "Run as administrator" and run setup-runner.ps1 -Undo again.'; return [int](Write-Summary) }
    foreach ($t in @(Get-ScheduledTask -TaskPath $script:TaskPath -ErrorAction SilentlyContinue)) {
        try { Unregister-ScheduledTask -TaskPath $script:TaskPath -TaskName $t.TaskName -Confirm:$false -ErrorAction Stop; Write-Step CHANGED "Removed scheduled task $($t.TaskName)" }
        catch { Write-Step FAILED "Remove scheduled task $($t.TaskName) ($($_.Exception.Message))" -Next 'Remove it in Task Scheduler under WinappBench.' }
    }
    try { Set-RegValue -Path $script:WinlogonPath -Name 'AutoAdminLogon' -Value '0' -Type String; Write-Step CHANGED 'Automatic sign-in: off (AutoAdminLogon = 0)' }
    catch { Write-Step FAILED "Automatic sign-in: off ($($_.Exception.Message))" }
    Remove-ItemProperty -LiteralPath $script:WinlogonPath -Name 'DefaultPassword' -ErrorAction SilentlyContinue
    try { Initialize-LsaType; [WinappBench.Lsa]::Delete('DefaultPassword'); Write-Step CHANGED 'Stored sign-in password deleted (LSA secret DefaultPassword)' }
    catch { Write-Step FAILED "Delete the stored sign-in password ($($_.Exception.Message))" -Next 'Run Sysinternals Autologon and choose Disable.' }
    Invoke-LockRestoreSteps
    $active = Join-Path $StateDir 'active-run.json'
    if (Test-Path -LiteralPath $active) { Remove-Item -LiteralPath $active; Write-Step CHANGED 'Forgot the active run, so nothing resumes it' }
    return [int](Write-Summary)
}
function Read-SavedBox {
    $path = Join-Path $StateDir 'box.json'
    if (-not (Test-Path -LiteralPath $path)) { return $null }
    try { return Get-Content -LiteralPath $path -Raw | ConvertFrom-Json } catch { return $null }
}

function Invoke-SetupRunner {
    $script:Steps.Clear()
    $script:NeedsRestart = $false
    $script:IsElevated = Test-IsElevated
    $script:SavedBox = Read-SavedBox
    $script:ControlDirToUse = $ControlDir
    if ($Check -and -not $script:BoundAtStart.ContainsKey('ControlDir') -and (Get-Prop $script:SavedBox 'controlDir')) {
        $script:ControlDirToUse = Get-Prop $script:SavedBox 'controlDir'
    }
    Write-Host "Setting up $Box$(if ($Check) { ' (check only: nothing changes)' })"
    if (-not $script:ControlDirToUse) {
        Write-Step FAILED 'Control folder (-ControlDir is required because OneDrive is not set up for this user)' -Next 'Pass -ControlDir with a folder this box and your PC can both reach.'
        return [int](Write-Summary)
    }
    if (-not (Test-Prerequisites)) { return [int](Write-Summary) }
    try { $runnerProfile = Get-RunnerProfile }
    catch { Write-Step FAILED "Read runner-profile.json ($($_.Exception.Message))" -Next 'Update the repo checkout on this box.'; return [int](Write-Summary) }
    $script:Autologon = Resolve-AutologonPlan -Saved $script:SavedBox

    Invoke-StateFolderStep
    $controlDir = $script:ControlDirToUse
    Invoke-Step -What "Control folder $controlDir exists" -Test { Test-Path -LiteralPath $controlDir } `
        -Apply { New-Item -ItemType Directory -Path $controlDir -Force | Out-Null } -Next 'Sign in to OneDrive on this box, or pass -ControlDir.'

    Invoke-PowerSteps
    Invoke-NoLockSteps
    Invoke-LockRestoreSteps

    Invoke-RegistrySetting -What 'Remote Desktop GPU real-time priority (SetGpuRealtimePriority = 2)' `
        -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations' -Name 'SetGpuRealtimePriority' -Value 2 -Type DWord `
        -Note 'Takes effect after the next restart.'
    if ($script:Steps[-1].Status -eq 'CHANGED') { $script:NeedsRestart = $true }
    Invoke-HandoffScriptStep
    Invoke-HandoffTaskStep

    Invoke-AutologonStep

    $runner = Join-Path $script:RepoRoot 'benchmarks\runner'
    Invoke-TaskStep -Name 'WinappBench-Resume' -What 'run.ps1 -Resume 2 minutes after sign-in' -Task (New-UserBenchTask `
            -Script (Join-Path $script:RepoRoot 'benchmarks\run.ps1') -Arguments @('-Resume') -DelayMinutes 2 -TimeLimit ([TimeSpan]::Zero) `
            -Description 'winapp benchmark: resume the active run after sign-in.')
    Invoke-TaskStep -Name 'WinappBench-Control' -What 'poll the control folder every minute' -Task (New-UserBenchTask `
            -Script (Join-Path $runner 'control-poll.ps1') -RepeatMinutes 1 -TimeLimit ([TimeSpan]::FromMinutes(30)) `
            -Description 'winapp benchmark: run commands left in the shared control folder.')
    Invoke-TaskStep -Name 'WinappBench-Keeper' -What 'skip Dev Box stops every 15 minutes while a run is active' -Task (New-UserBenchTask `
            -Script (Join-Path $runner 'keeper.ps1') -RepeatMinutes 15 -TimeLimit ([TimeSpan]::FromMinutes(10)) `
            -Description 'winapp benchmark: skip the Dev Box stop schedule while a run is active.')
    $identity = Invoke-AzureCliSteps -RunnerProfile $runnerProfile
    Invoke-ProfileComparison -RunnerProfile $runnerProfile -Identity $identity

    Invoke-TaskStep -Name 'WinappBench-Watchdog' -What 'restart run.ps1 if it exits, every 5 minutes' -Task (New-UserBenchTask `
            -Script (Join-Path $runner 'watchdog.ps1') -RepeatMinutes 5 -TimeLimit ([TimeSpan]::FromMinutes(5)) `
            -Description 'winapp benchmark: restart run.ps1 if its process exits; write heartbeat.json.')

    Invoke-SandboxStep
    if ($script:Steps[-1].Status -eq 'OK') { Invoke-SandboxVersionStep -RunnerProfile $runnerProfile }
    Invoke-WindowsUpdateSteps
    Invoke-DotnetStep -RunnerProfile $runnerProfile
    Invoke-DotnetRuntimeStep -RunnerProfile $runnerProfile
    Invoke-BuildToolsStep -RunnerProfile $runnerProfile
    Invoke-PinSteps -RunnerProfile $runnerProfile
    if (Test-Path -LiteralPath $StateDir) { Invoke-BoxJsonStep -Identity $identity -RunnerProfile $runnerProfile }
    else { Write-Step SKIPPED 'box.json (state folder does not exist yet)' }
    return [int](Write-Summary)
}

if (-not $script:SetupDotSourced) {
    try { $problems = ($Undo ? (Invoke-SetupUndo) : (Invoke-SetupRunner)) | Select-Object -Last 1 }
    catch { Write-Host "FAILED: setup-runner.ps1 stopped: $($_.Exception.Message)" -ForegroundColor Red; exit 1 }
    exit $(if ($problems -gt 0) { 1 } else { 0 })
}

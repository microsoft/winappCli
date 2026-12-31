#Requires -Version 7.4
<#
.SYNOPSIS
    The installer check (G4, G5) on a fresh GitHub-hosted runner, standing in for the teammate's clean PC that Windows
    Sandbox plays on a box. Runs installer-trust.ps1 and installer-guest.ps1 unchanged, from the bundle the trial job
    handed over (Invoke-InstallerProbe.ps1 -HandoverDir), and writes their out folder to -Out.
.DESCRIPTION
    First it makes this runner look like a teammate's PC, the way the Sandbox is one:
    - .NET: C:\Program Files\dotnet (and the x86 one) moved away and DOTNET_* variables removed, unless the trial ran
      with installer_check_provides_dotnet (probe.json provideDotnet), as -ProvideDotnet maps .NET into the Sandbox.
    - Windows App Runtime: its framework packages removed, so only what the bundle's frameworks folder offers (what the
      Store gives a teammate) is there. The runtime packages that are part of Windows (".CBS") can't be removed and
      can't satisfy an app's dependency.
    - Visual C++ runtime: the redistributables uninstalled, their files left in System32 and SysWOW64 renamed, and
      their detection keys removed. Windows itself has only the Universal CRT; an app that needs vcruntime140.dll must
      bring it, as on a teammate's PC.
    - Tools: the machine and user PATH reset to Windows' own folders, so no developer tool's folder (some carry
      vcruntime140.dll) is searched, and the guest starts from that environment.
    Refuses to run outside GitHub Actions: it changes the machine and is only for a runner that is thrown away.
.EXAMPLE
    pwsh benchmarks\actions\clean-pc-check.ps1 -Bundle bundle -Out result
#>
param(
    [Parameter(Mandatory)][string]$Bundle,
    [Parameter(Mandatory)][string]$Out,
    [string]$ProbeRoot = 'C:\probe'
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if (-not $env:GITHUB_ACTIONS) { throw 'clean-pc-check.ps1 removes .NET, the Visual C++ runtime and developer tools from this machine. It runs only on a throwaway GitHub-hosted runner.' }
foreach ($d in 'scripts', 'in', 'frameworks', 'winapp') { if (-not (Test-Path (Join-Path $Bundle $d))) { throw "The bundle has no $d folder; it wasn't written by Invoke-InstallerProbe.ps1 -HandoverDir." } }
$probe = Get-Content -Raw (Join-Path $Bundle 'probe.json') | ConvertFrom-Json
New-Item -ItemType Directory -Force $Out | Out-Null
$report = [ordered]@{ runnerImage = "$env:ImageOS $env:ImageVersion"; provideDotnet = [bool]$probe.provideDotnet }

# --- .NET ---------------------------------------------------------------------------------------------------------
$hidden = 'C:\hidden-from-installer-check'
New-Item -ItemType Directory -Force $hidden | Out-Null
$report.dotnetHidden = @()
if (-not $probe.provideDotnet) {
    foreach ($d in "$env:ProgramFiles\dotnet", "${env:ProgramFiles(x86)}\dotnet") {
        if (Test-Path $d) { Move-Item $d (Join-Path $hidden ($d -replace '[:\\ ()]', '_')); $report.dotnetHidden += $d }
    }
    foreach ($scope in 'Machine', 'User') {
        foreach ($n in @([Environment]::GetEnvironmentVariables($scope).Keys | Where-Object { $_ -like 'DOTNET_*' })) { [Environment]::SetEnvironmentVariable($n, $null, $scope) }
    }
}

# --- Windows App Runtime ------------------------------------------------------------------------------------------
# Windows PowerShell's Appx module: the package cmdlets the guest uses too.
$appx = powershell.exe -NoProfile -Command @'
$r = @()
foreach ($p in @(Get-AppxPackage -AllUsers | Where-Object { $_.Name -match '^(Microsoft\.WindowsAppRuntime|MicrosoftCorporationII\.WinAppRuntime|Microsoft\.WinAppRuntime)' -and $_.Name -notmatch '\.CBS' })) {
    try { Remove-AppxPackage -Package $p.PackageFullName -AllUsers -ErrorAction Stop; $r += [pscustomobject]@{ package = $p.PackageFullName; removed = $true } }
    catch { $r += [pscustomobject]@{ package = $p.PackageFullName; removed = $false; error = $_.Exception.Message } }
}
ConvertTo-Json -InputObject @($r) -Compress
'@
$report.windowsAppRuntime = @($appx | Out-String | ConvertFrom-Json)

# --- Visual C++ runtime -------------------------------------------------------------------------------------------
$uninstallKeys = 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*'
$vc = { @(Get-ItemProperty $uninstallKeys -ErrorAction SilentlyContinue | Where-Object { $_.PSObject.Properties['DisplayName'] -and $_.DisplayName -match 'Visual C\+\+' }) }
# The redistributable bundles first, then the packages they leave (Visual Studio holds a reference to them).
foreach ($e in (& $vc) | Where-Object { $_.PSObject.Properties['QuietUninstallString'] -and $_.QuietUninstallString }) { Start-Process cmd.exe -ArgumentList '/c', $e.QuietUninstallString -Wait | Out-Null }
foreach ($e in (& $vc) | Where-Object { $_.PSChildName -match '^\{[0-9A-Fa-f-]+\}$' }) { Start-Process msiexec.exe -ArgumentList '/x', $e.PSChildName, '/qn', '/norestart', 'IGNOREDEPENDENCIES=ALL' -Wait | Out-Null }
$report.vcRuntime = [ordered]@{ productsLeft = @((& $vc) | ForEach-Object DisplayName); renamed = @(); notRenamed = @() }
foreach ($d in "$env:SystemRoot\System32", "$env:SystemRoot\SysWOW64") {
    # The _clr0400 files belong to the .NET Framework, which is part of Windows.
    foreach ($f in @(Get-ChildItem -Path "$d\*" -Include 'vcruntime140*.dll', 'msvcp140*.dll', 'concrt140*.dll', 'vccorlib140*.dll', 'vcomp140*.dll', 'mfc140*.dll' -File -ErrorAction SilentlyContinue | Where-Object Name -NotMatch '_clr0400')) {
        try { Rename-Item $f.FullName "$($f.Name).hidden"; $report.vcRuntime.renamed += $f.FullName } catch { $report.vcRuntime.notRenamed += $f.FullName }
    }
}
foreach ($k in 'HKLM:\SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\VisualStudio\14.0\VC\Runtimes') { Remove-Item $k -Recurse -Force -ErrorAction SilentlyContinue }

# --- Tools out of the way -----------------------------------------------------------------------------------------
$windowsPath = "$env:SystemRoot\system32;$env:SystemRoot;$env:SystemRoot\System32\Wbem;$env:SystemRoot\System32\WindowsPowerShell\v1.0\;$env:SystemRoot\System32\OpenSSH\"
[Environment]::SetEnvironmentVariable('Path', $windowsPath, 'Machine')
[Environment]::SetEnvironmentVariable('Path', "$env:LOCALAPPDATA\Microsoft\WindowsApps", 'User')
# Tells Explorer, which starts the installed app from Start, to read the new environment.
Add-Type -Namespace CleanPc -Name Native -MemberDefinition '[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, UIntPtr wParam, string lParam, uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);'
$ignored = [UIntPtr]::Zero
[void][CleanPc.Native]::SendMessageTimeout([IntPtr]0xffff, 0x1A, [UIntPtr]::Zero, 'Environment', 2, 5000, [ref]$ignored)
$report.path = $windowsPath


# --- The probe, as in the Sandbox -----------------------------------------------------------------------------------
if (Test-Path $ProbeRoot) { Remove-Item $ProbeRoot -Recurse -Force }
New-Item -ItemType Directory -Force (Join-Path $ProbeRoot 'out') | Out-Null
foreach ($d in 'scripts', 'in', 'frameworks', 'winapp') { Copy-Item (Join-Path $Bundle $d) (Join-Path $ProbeRoot $d) -Recurse }
# The guest and the setups it starts get the environment a fresh sign-in has, not this job's (tokens, tool paths).
Import-Module (Join-Path $PSScriptRoot '..\runner\lib\BoxProbe.psm1') -Force
[void](Reset-RunEnvironment -Keep @())
# Reset-RunEnvironment adds PowerShell 7's folder, which a teammate's PC doesn't have.
$env:PATH = "$windowsPath;$env:LOCALAPPDATA\Microsoft\WindowsApps"
# What an app started from this environment can still find, recorded with the result (the fidelity of this clean PC).
$loadScript = @'
Add-Type -Namespace CleanPc -Name K -MemberDefinition '[DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr LoadLibraryW(string name);'
foreach ($d in 'vcruntime140.dll', 'msvcp140.dll') { $d + '=' + ([CleanPc.K]::LoadLibraryW($d) -ne [IntPtr]::Zero) }
'@
# Windows PowerShell's own folder has no Visual C++ runtime, so this finds only what an app on this PC would.
$probeLoad = powershell.exe -NoProfile -EncodedCommand ([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($loadScript))) 2>$null
$report.stillLoadable = @($probeLoad | Where-Object { $_ -match '=True$' } | ForEach-Object { $_ -replace '=True$', '' })
$report.dotnetFound = [bool](Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue | Where-Object Source -NotLike "$hidden*")
$ps = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
$trust = Start-Process $ps -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "$ProbeRoot\scripts\installer-trust.ps1" -NoNewWindow -PassThru
if (-not $trust.WaitForExit(300000)) { $trust.Kill($true); $report.trust = 'timed out' }
# The same limit the guest has in the Sandbox (the harness's 25 minutes, less the Sandbox start).
$guestSeconds = 20 * 60
$guest = Start-Process "$env:SystemRoot\System32\cmd.exe" -ArgumentList '/c', "`"$ps`" -NoProfile -ExecutionPolicy Bypass -File $ProbeRoot\scripts\installer-guest.ps1 > $ProbeRoot\out\guest-console.txt 2>&1" -NoNewWindow -PassThru
$report.guestExit = $null
if ($guest.WaitForExit($guestSeconds * 1000)) { $report.guestExit = $guest.ExitCode } else { $guest.Kill($true); $report.guestTimedOut = $true }

Copy-Item "$ProbeRoot\out\*" $Out -Recurse -Force
$report | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $Out 'clean-pc.json') -Encoding utf8NoBOM
Write-Host "Guest exit $($report.guestExit); result $((Test-Path (Join-Path $Out 'result.json')) ? 'written' : 'missing')."

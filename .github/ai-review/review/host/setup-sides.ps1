# Actions lane: prepares the two "sides" of the live test on a GitHub-hosted Windows runner, the runner's stand-in for
# vmlab's two fresh VMs. Each side is a separate local STANDARD user (rvbefore = main build, rvafter = PR build) with its
# own fresh profile, its own copy of the build, its own MSIX install and, for DevTools/UI PRs, its own sample build.
# Everything from the PR or its builds runs as that user through rv-exec.ps1, never as the runner account, so it can't
# read the runner account's processes (COPILOT_GITHUB_TOKEN), files or workspace. See .github/ai-review/SECURITY.md.
#   -Phase sides   (a step without the secret, synchronous, ~1 min): users, first logon, builds, MSIX install.
#   -Phase sample  (background, started from the reviewer step with the token removed from its environment): builds the
#                  sample app as each side user. A step's background processes don't outlive the step on the runner.
# -BuildNames: the folders under -Builds for the before and after sides (the issue validator uses release, main).
# Writes $OutFile (sides.json), the runner's equivalent of vms.json: status preparing -> ready | partial | failed and
# sample_status none | preparing -> ready | failed. Never throws past the status file.
param([Parameter(Mandatory)][string]$OutFile, [string]$Builds, [string]$Sample, [ValidateSet('sides', 'sample')][string]$Phase = 'sides',
  [string]$Root = 'C:\rv', [string]$Arch = 'x64', [string[]]$BuildNames = @('main', 'pr'), [ValidateSet('users', 'cleanenv', 'lowil')][string]$Isolation = 'users', [switch]$Packaged)
$ErrorActionPreference = 'Stop'
$t0 = Get-Date
$me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$exec = Join-Path $PSScriptRoot 'rv-exec.ps1'
$script:status = 'preparing'; $script:sampleStatus = if ($Sample) { 'preparing' } else { 'none' }; $script:sides = @()
function Write-State($err) {
  [ordered]@{ status = $script:status; sample_status = $script:sampleStatus; minutes = [math]::Round(((Get-Date) - $t0).TotalMinutes, 1)
    updated = (Get-Date).ToString('o'); arch = $Arch; msix_active = (Get-Content "$Root\msix-active.txt" -ErrorAction SilentlyContinue); sides = @($script:sides); error = $err } | ConvertTo-Json -Depth 6 | Set-Content $OutFile -Encoding UTF8
}
function Step($side, $what, [scriptblock]$do) {
  $s = Get-Date; $out = $null; $ok = $true; $global:LASTEXITCODE = 0
  Write-Host ("{0:HH:mm:ss} {1}: {2} ..." -f $s, $side.role, $what)
  try { $out = (& $do 2>&1 | Out-String).Trim(); if ($LASTEXITCODE) { $ok = $false } } catch { $ok = $false; $out = "$_" }
  $flat = $out -replace '\s+', ' '
  $side.steps += [ordered]@{ step = $what; ok = $ok; seconds = [int]((Get-Date) - $s).TotalSeconds; detail = $flat.Substring(0, [Math]::Min(400, $flat.Length)) }
  Write-Host ("{0:HH:mm:ss} {1}: {2} -> ok={3} {4}" -f (Get-Date), $side.role, $what, $ok, $flat.Substring(0, [Math]::Min(200, $flat.Length)))
  Write-State $null
  return $ok
}
function Set-Acl2([string]$path, [string[]]$grants) {
  # Replace the ACL: no inheritance from C:\ (which gives Authenticated Users Modify on new subfolders).
  icacls $path /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' @grants | Out-Null
  if ($LASTEXITCODE) { throw "icacls $path failed" }
}

try {
  if ($Phase -eq 'sides') {
    Write-State $null
    # Shared, read-only for the side users: our guest scripts. Admin-only: the side users' passwords.
    New-Item -ItemType Directory -Force "$Root\admin", "$Root\ev" | Out-Null
    Set-Acl2 $Root @('*S-1-5-32-545:(OI)(CI)RX')
    Set-Acl2 "$Root\admin" @()
    Copy-Item (Join-Path $PSScriptRoot '..\evidence\guest\*') "$Root\ev" -Force
    Copy-Item (Join-Path $PSScriptRoot 'term-run.ps1') "$Root\ev\term-run.ps1" -Force   # the runner's version (conhost fallback)
    Set-Content "$Root\isolation.txt" $Isolation   # read by rv-exec.ps1; only admins can change C:\rv
    # Developer Mode (for MSIX sideloading and `winapp run`), as pr-verify expects.
    reg add HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock /v AllowDevelopmentWithoutDevLicense /t REG_DWORD /d 1 /f | Out-Null

    $users = [ordered]@{}
    foreach ($r in @(@{ role = 'before'; build = $BuildNames[0] }, @{ role = 'after'; build = $BuildNames[1] })) {
      $u = "rv$($r.role)"
      $side = [ordered]@{ role = $r.role; build = $r.build; user = $u; ready = $false; home = "$Root\side\$($r.role)"
        exe = "$Root\side\$($r.role)\build\cli-binaries\win-$Arch\winapp.exe"; exe_version = $null; msix_file = $null
        msix_installed = $false; msix_package = $null; sample = $null; steps = @() }
      $script:sides += $side
      if ($Isolation -ne 'users') {
        # Same-user modes: no extra account. lowil needs low-writable work, io and profile folders.
        New-Item -ItemType Directory -Force "$($side.home)\build", "$($side.home)\work", "$($side.home)\io", "$($side.home)\profile\AppData\Local\Temp", "$($side.home)\profile\AppData\Roaming", "$($side.home)\profile\.nuget\packages" | Out-Null
        Set-Acl2 $side.home @("*${me}:(OI)(CI)M")   # lowil's token has Administrators deny-only, so grant the user itself
        if ($Isolation -eq 'lowil') { foreach ($x in 'work', 'io', 'profile') { icacls "$($side.home)\$x" /setintegritylevel '(OI)(CI)low' | Out-Null } }
        $side.user = "$env:USERNAME ($Isolation)"
      } else {
      $pw = -join ((48..57) + (65..90) + (97..122) | Get-Random -Count 20 | ForEach-Object { [char]$_ }) + '!a9Z'
      [void](Step $side 'create standard user' {
        if (Get-LocalUser $u -ErrorAction SilentlyContinue) { Remove-LocalUser $u }
        New-LocalUser $u -Password (ConvertTo-SecureString $pw -AsPlainText -Force) -PasswordNeverExpires -AccountNeverExpires -Description 'WinApp Reviewer test side' | Out-Null
        Add-LocalGroupMember -Group (Get-LocalGroup -SID 'S-1-5-32-545').Name -Member $u -ErrorAction SilentlyContinue
        # rvsides is denied the workspace, the runner and the hosted-compute agent folders (the workflow's lockdown step).
        if (Get-LocalGroup rvsides -ErrorAction SilentlyContinue) { Add-LocalGroupMember -Group rvsides -Member $u }
        "created $u (Users$(if (Get-LocalGroup rvsides -ErrorAction SilentlyContinue) { ', rvsides' }))"
      })
      $users[$r.role] = @{ user = $u; password = $pw }
      $users | ConvertTo-Json | Set-Content "$Root\admin\users.json" -Encoding UTF8
      $sid = (Get-LocalUser $u).SID.Value
      New-Item -ItemType Directory -Force "$($side.home)\build", "$($side.home)\work", "$($side.home)\io" | Out-Null
      Set-Acl2 $side.home @("*${sid}:(OI)(CI)M")
      # The runner account may read the PR's binaries but never execute them: anything from a build runs as the side user.
      icacls "$($side.home)\build" /deny "*${me}:(OI)(CI)(X)" | Out-Null
      }
      $src = Join-Path $Builds $r.build
      [void](Step $side 'copy build' {
        foreach ($a in 'cli-binaries', 'msix-packages') { if (Test-Path "$src\$a") { Copy-Item "$src\$a" "$($side.home)\build\$a" -Recurse -Force } }
        Get-ChildItem "$($side.home)\build" -Recurse -Filter *.pdb -ErrorAction SilentlyContinue | Remove-Item -Force
        (Get-ChildItem "$($side.home)\build" -Name) -join ','
      })
      # First logon creates the profile; also proves the user can run a process on this desktop.
      if (-not (Step $side $(if ($Isolation -eq 'users') { 'first logon' } else { "first launch ($Isolation)" }) { & $exec -Side $r.role -Script 'whoami; ((whoami /groups) -match "Mandatory Label") -replace "\s+", " "; $env:USERPROFILE' -TimeoutSec 180 -Root $Root })) { continue }
      $side.ready = Step $side 'check portable exe' { if (-not (Test-Path $side.exe)) { throw "missing $($side.exe)" }; (Get-Item $side.exe).VersionInfo.ProductVersion }
      if ($side.ready) { $side.exe_version = $side.steps[-1].detail }
      $msix = Get-ChildItem "$($side.home)\build\msix-packages" -Filter "*_$Arch.msix" -ErrorAction SilentlyContinue | Select-Object -First 1
      if (-not $msix) { $side.steps += [ordered]@{ step = 'msix'; ok = $false; seconds = 0; detail = "no *_$Arch.msix in $src\msix-packages" }; continue }
      $side.msix_file = $msix.FullName
      # Trust the package's signing certificate machine-wide, as the build's install.ps1 does, but with our code: the
      # signature is read from the file, nothing from the package runs as Administrator.
      $okCert = Step $side 'trust msix certificate (admin, our code)' {
        $sig = Get-AuthenticodeSignature $msix.FullName
        if (-not $sig.SignerCertificate) { throw "no signer certificate on $($msix.Name) (status $($sig.Status))" }
        $st = [Security.Cryptography.X509Certificates.X509Store]::new('TrustedPeople', 'LocalMachine'); $st.Open('ReadWrite'); $st.Add($sig.SignerCertificate); $st.Close()
        "$($sig.SignerCertificate.Subject) $($sig.SignerCertificate.Thumbprint)"
      }
      if ($okCert -and (Step $side 'install msix (removing other winapp packages first)' { & (Join-Path $PSScriptRoot 'rv-msix.ps1') -Side $r.role -Root $Root -Arch $Arch })) {
        $side.msix_installed = $true; $side.msix_package = (($side.steps[-1].detail -split 'installed for \S+: ')[-1] -split ' ')[0]
      }
    }
    # Only one side's MSIX can be installed at a time (shared package family): leave BEFORE's in place.
    if (@($script:sides | Where-Object { $_.msix_installed }).Count -eq 2) { [void](Step $script:sides[0] 'make the BEFORE MSIX the installed one' { & (Join-Path $PSScriptRoot 'rv-msix.ps1') -Side before -Root $Root -Arch $Arch }) }
    $script:status = if (@($script:sides | Where-Object { -not $_.ready }).Count -eq 0) { 'ready' } elseif (@($script:sides | Where-Object { $_.ready }).Count) { 'partial' } else { 'failed' }
    Write-State $null
  } else {
    $j = Get-Content $OutFile -Raw | ConvertFrom-Json
    $script:status = $j.status; $script:sides = @($j.sides); $script:sampleStatus = 'preparing'; Write-State $null
    # The sample comes from the PR checkout, so it is PR code: build it as each side user, like the VM lane builds it in each VM.
    $leaf = Split-Path $Sample -Leaf
    foreach ($side in $script:sides | Where-Object { $_.ready }) {
      $dst = "$($side.home)\work\$leaf"
      $side.sample = [ordered]@{ path = $dst; dotnet = 'C:\Program Files\dotnet\dotnet.exe'; built = $false; packaged = [bool]$Packaged }
      Copy-Item $Sample $dst -Recurse -Force
      if ($Isolation -eq 'lowil') { icacls $dst /setintegritylevel '(OI)(CI)low' /T /Q | Out-Null }
      $b = "`$env:DOTNET_CLI_TELEMETRY_OPTOUT = 1; `$env:DOTNET_NOLOGO = 1; Set-Location '$dst'; & 'C:\Program Files\dotnet\dotnet.exe' build -c Debug -p:Platform=$Arch $(if (-not $Packaged) { '-p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true' }) 2>&1 | Select-Object -Last 3; exit `$LASTEXITCODE"
      $side.sample.built = Step $side "build sample ($(if ($Packaged) { 'packaged' } else { 'unpackaged' }), $Isolation)" { & $exec -Side $side.role -Script $b -TimeoutSec 1200 -Root $Root }
    }
    $script:sampleStatus = if (@($script:sides | Where-Object { $_.ready -and -not ($_.sample -and $_.sample.built) }).Count) { 'failed' } else { 'ready' }
    Write-State $null
  }
} catch {
  if ($Phase -eq 'sides') { $script:status = 'failed' }
  if ($Sample) { $script:sampleStatus = 'failed' }
  Write-State "$_"
}

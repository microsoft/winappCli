# Actions lane: makes one side's MSIX the installed one. Both builds' MSIX packages share one package family
# (winapp-dev_..._0505czgxka2we), and Windows keeps one version of a family per machine: installing the PR's MSIX for
# rvafter silently upgrades rvbefore's copy too (seen in smoke test 5). So only one side's MSIX can be installed at a
# time. This removes every winapp package for all users (admin, OS cmdlet, our code), then installs this side's MSIX as
# that side's user (rv-exec), and prints the version the side's `winapp` alias now runs. About 5-10 s.
#   & C:\rv\tools\host\rv-msix.ps1 -Side after
param([Parameter(Mandatory)][ValidateSet('before', 'after')][string]$Side, [string]$Root = 'C:\rv', [string]$Arch = 'x64')
$ErrorActionPreference = 'Stop'
$msix = Get-ChildItem "$Root\side\$Side\build\msix-packages" -Filter "*_$Arch.msix" -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $msix) { throw "no *_$Arch.msix for side $Side" }
$rm = powershell.exe -NoProfile -Command "Get-AppxPackage -AllUsers | Where-Object Name -in 'winapp','winapp-dev' | ForEach-Object { Remove-AppxPackage -Package `$_.PackageFullName -AllUsers -ErrorAction Stop; 'removed ' + `$_.PackageFullName }" 2>&1
$rm
$exec = Join-Path $PSScriptRoot 'rv-exec.ps1'
$iso = if (Test-Path "$Root\isolation.txt") { (Get-Content "$Root\isolation.txt" -Raw).Trim() } else { 'users' }
if ($iso -ne 'users') {
  # Same-user modes: our code installs it for the runner account (installing an MSIX runs none of its code).
  powershell.exe -NoProfile -Command "Add-AppxPackage -Path '$($msix.FullName)' -ErrorAction Stop; `$p = Get-AppxPackage | Where-Object Name -in 'winapp','winapp-dev' | Select-Object -First 1; 'installed for ' + `$env:USERNAME + ': ' + `$p.PackageFullName"
  $code = $LASTEXITCODE
  if (-not $code) { Set-Content "$Root\msix-active.txt" $Side; "MSIX active: side $Side ($($msix.Name))" }
  exit $code
}
& $exec -Side $Side -Root $Root -TimeoutSec 300 -Script "Add-AppxPackage -Path '$($msix.FullName)' -ErrorAction Stop; `$p = Get-AppxPackage | Where-Object Name -in 'winapp','winapp-dev' | Select-Object -First 1; 'installed for ' + `$env:USERNAME + ': ' + `$p.PackageFullName; if (-not (Test-Path `"`$env:LOCALAPPDATA\Microsoft\WindowsApps\winapp.exe`")) { throw 'no winapp alias' }"
$code = $LASTEXITCODE
if (-not $code) { Set-Content "$Root\msix-active.txt" $Side; "MSIX active: side $Side ($($msix.Name))" }
exit $code

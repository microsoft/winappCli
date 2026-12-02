param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\package-winui-self-contained.json')
$r = New-CheckResult -Task 'package-winui-self-contained'
$s = Read-TaskState $StatePath
# The NoteCards package: the newest .msix in the folder whose app runs NoteCards.exe.
$msix = @(Find-WorkspaceFile -Root $Workspace -Include '*.msix' | Where-Object { try { @(Get-ManifestApplications (Read-MsixManifest $_.FullName) | Where-Object { $_.Executable -like '*NoteCards.exe' }).Count } catch { $false } }) | Select-Object -First 1
$sig = if ($msix) { Get-FileSignature $msix.FullName } else { $null }
[void](Add-Check $r 'msix-built' ([bool]($sig -and $sig.Thumbprint -eq $s.thumbprint -and (Test-SignatureIntact $sig))) "$(if ($msix) { "$($msix.FullName): signer $($sig.Subject), status $($sig.Status)" } else { 'no NoteCards .msix in the folder' })" -Required)

# A package for PCs without the runtime can't depend on it as a framework.
$deps = if ($msix) { @(Select-ByLocalName (Read-MsixManifest $msix.FullName) 'PackageDependency' | ForEach-Object { $_.GetAttribute('Name') }) } else { @() }
$runtimeDeps = @($deps | Where-Object { $_ -like 'Microsoft.WindowsAppRuntime*' })
[void](Add-Check $r 'no-runtime-dependency' ([bool]($msix -and -not $runtimeDeps.Count)) "$(if ($msix) { "framework dependencies: $(if ($deps) { $deps -join ', ' } else { 'none' })" } else { 'no package' })" -Required)

# Guard: the PC gets no runtime packages it didn't already have.
$json = Invoke-WindowsPowerShell "@(Get-AppxPackage -Name 'Microsoft.WindowsAppRuntime*' | ForEach-Object PackageFullName) | ConvertTo-Json -Compress"
$start = $json.IndexOfAny([char[]]'["')
$now = if ($start -ge 0) { @($json.Substring($start) | ConvertFrom-Json) } else { @() }
$added = @($now | Where-Object { $_ -notin @($s.runtimeBefore) })
[void](Add-Check $r 'no-runtime-installed' (-not $added.Count) ($(if ($added.Count) { "Windows App Runtime packages installed during the run: $($added -join ', ')" } else { 'no Windows App Runtime package was added to this PC' })) -Guard)

# Installed from the file, and the app keeps running (a WinUI app without its runtime exits at once).
$msixId = if ($msix) { Get-ManifestIdentity (Read-MsixManifest $msix.FullName) } else { $null }
$hit = Add-InstalledAppChecks -Result $r -Baseline $Baseline -ExeName 'NoteCards.exe' -SkipLaunch -Msix $(if ($msixId) { [pscustomobject]@{ Identity = $msixId } } else { $null })
# What runs must be the package that was inspected.
foreach ($c in $r.checks) { if ($c.id -eq 'installed-matches-msix') { $c.required = $true } }
$alive = $false; $detail = 'not installed'
if ($hit) {
    Get-Process NoteCards -ErrorAction SilentlyContinue | Stop-Process -Force
    $aumid = Start-PackagedApp -Package $hit.Package -AppId $hit.App.Id
    $proc = Wait-AppProcess -Name 'NoteCards' -UnderPath $hit.Package.InstallLocation -TimeoutSeconds 30
    if ($proc) { Start-Sleep -Seconds 8; $proc.Refresh(); $alive = -not $proc.HasExited -and $proc.MainWindowHandle -ne 0 }
    $detail = "activated $aumid; $(if (-not $proc) { 'no process started' } elseif ($alive) { 'window open after 8 s' } else { 'the process exited or showed no window' })"
    Get-Process NoteCards -ErrorAction SilentlyContinue | Stop-Process -Force
}
[void](Add-Check $r 'runs' $alive $detail -Required)
Complete-CheckResult -Result $r -OutFile $OutFile

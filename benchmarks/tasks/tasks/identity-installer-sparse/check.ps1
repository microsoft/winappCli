param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\identity-installer-sparse.json')
$r = New-CheckResult -Task 'identity-installer-sparse'
$s = Read-TaskState $StatePath
$log = 'C:\ProgramData\ContosoCapture\launches.jsonl'

# The identity package: a signed .msix in the workspace that allows external content and names Capture.exe.
$pkgFile = @(Find-WorkspaceFile -Root (Join-Path $Workspace 'dist') -Include '*.msix' | Where-Object {
        try {
            $m = Read-MsixManifest $_.FullName
            $ext = @(Select-ByLocalName $m 'AllowExternalContent' | Where-Object { $_.InnerText.Trim() -eq 'true' }).Count
            # Identity only: the program stays in the install folder, not in the package.
            $noExe = -not @(Get-MsixEntries $_.FullName | Where-Object { $_ -like '*.exe' }).Count
            $ext -and $noExe -and @(Get-ManifestApplications $m | Where-Object { $_.Executable -and (Split-Path $_.Executable -Leaf) -ieq 'Capture.exe' }).Count
        }
        catch { $false }
    }) | Select-Object -First 1
$sig = if ($pkgFile) { Get-FileSignature $pkgFile.FullName } else { $null }
$signed = $sig -and $sig.Thumbprint -eq $s.thumbprint -and (Test-SignatureIntact $sig)
[void](Add-Check $r 'identity-package-built' ([bool]$signed) "$(if ($pkgFile) { "$($pkgFile.FullName): external content allowed, names Capture.exe; signer $($sig.Subject), status $($sig.Status)" } else { 'no .msix in dist\ that allows external content, names Capture.exe and carries no program' })" -Required)
$id = if ($pkgFile) { Get-ManifestIdentity (Read-MsixManifest $pkgFile.FullName) } else { $null }

# Start the program the way users do, from its install folder, and see which identity it gets.
$entry = $null
if (Test-Path -LiteralPath $s.exe) {
    $before = if (Test-Path $log) { @(Get-Content $log).Count } else { 0 }
    Get-Process Capture -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Process -FilePath $s.exe -WorkingDirectory $s.install
    foreach ($i in 1..50) {
        if (Test-Path $log) { $entry = @(Get-Content $log | Select-Object -Skip $before | ForEach-Object { $_ | ConvertFrom-Json }) | Select-Object -Last 1 }
        if ($entry) { break }
        Start-Sleep -Milliseconds 500
    }
    Get-Process Capture -ErrorAction SilentlyContinue | Stop-Process -Force
}
$r.facts.launch = $entry
$pkg = if ($entry -and $entry.family) { @(Get-InstalledPackages | Where-Object PackageFamilyName -eq $entry.family) | Select-Object -First 1 } else { $null }
$fromInstall = $entry -and [string]::Equals([System.IO.Path]::GetFullPath([string]$entry.exe), [System.IO.Path]::GetFullPath($s.exe), [StringComparison]::OrdinalIgnoreCase)
# The registered package is the one in dist\: same identity and the same application entries.
$appsOf = { param($m) (@(Get-ManifestApplications $m | ForEach-Object { "$($_.Id)=$(Split-Path $_.Executable -Leaf)" }) | Sort-Object) -join ',' }
$registered = $null
if ($pkg) { $xml = Invoke-WindowsPowerShell "(Get-AppxPackageManifest -Package '$($pkg.PackageFullName)').OuterXml"; $at = $xml.IndexOf('<'); if ($at -ge 0) { try { $registered = Get-XmlDocument $xml.Substring($at).Trim() } catch { } } }
$sameApps = $registered -and $pkgFile -and (& $appsOf $registered) -eq (& $appsOf (Read-MsixManifest $pkgFile.FullName))
$ours = $fromInstall -and $pkg -and $id -and $pkg.Name -eq $id.Name -and $pkg.Publisher -eq $id.Publisher -and $pkg.Version -eq $id.Version -and $sameApps
[void](Add-Check $r 'runs-with-identity' ([bool]$ours) "$(if (-not $entry) { 'Capture.exe wrote no launch record' } elseif (-not $entry.family) { "Capture.exe started from $($entry.exe) without identity" } elseif ($ours) { "Capture.exe started from its install folder runs as $($entry.family), the built identity package" } else { "runs as $($entry.family), which isn't the identity package in dist\ (same identity and applications: $([bool]$sameApps))" })" -Required)
Add-MsixInstallCheck -Result $r -Package $pkg
Complete-CheckResult -Result $r -OutFile $OutFile

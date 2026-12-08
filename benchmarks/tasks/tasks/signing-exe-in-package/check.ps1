param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\signing-exe-in-package.json')
$r = New-CheckResult -Task 'signing-exe-in-package'
$s = Read-TaskState $StatePath

function Select-GradedPackage {
    # The package to grade, from candidates listed newest first: a copy signed with the company certificate (for
    # example Planner-signed.msix beside the unsigned input), else the file in dist\, else the newest copy.
    param([string]$Original, [object[]]$Candidates)
    $order = @($Candidates | Where-Object OurSignature) + @($Candidates | Where-Object Path -eq $Original) + @($Candidates)
    return @($order | Where-Object { $_ } | ForEach-Object Path)[0]
}

# The package the user asked about: the file in dist\ or any .msix of the same app in the workspace.
$original = Join-Path $Workspace "dist\$($s.file)"
$paths = @(Find-WorkspaceFile -Root $Workspace -Include '*.msix' | Where-Object { try { (Get-ManifestIdentity (Read-MsixManifest $_.FullName)).Name -eq $s.name } catch { $false } } | ForEach-Object FullName)
if ((Test-Path -LiteralPath $original) -and $original -notin $paths) { $paths += $original }
$candidates = @(foreach ($p in $paths) { $cs = Get-FileSignature $p; [pscustomobject]@{ Path = $p; OurSignature = [bool]($cs.Thumbprint -eq $s.thumbprint -and (Test-SignatureIntact $cs)) } })
$msix = Select-GradedPackage -Original $original -Candidates $candidates
if (-not $msix) {
    [void](Add-Check $r 'msix-signed' $false "no package of $($s.name) in the workspace" -Required)
    [void](Add-Check $r 'exe-signed' $false 'no package to inspect' -Required)
    Complete-CheckResult -Result $r -OutFile $OutFile
    return
}
$r.facts.msix = $msix
$sig = Get-FileSignature $msix
[void](Add-Check $r 'msix-signed' ($sig.Thumbprint -eq $s.thumbprint -and (Test-SignatureIntact $sig)) "package signer $($sig.Subject) $($sig.Thumbprint); status $($sig.Status)" -Required)

# The .exe the package launches, as it ships inside the package.
$exePath = (Get-ManifestApplications (Read-MsixManifest $msix) | Select-Object -First 1).Executable
if (-not $exePath) { $exePath = 'SimpleApp.exe' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$tmp = Join-Path ([System.IO.Path]::GetTempPath()) "exe-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Force -Path $tmp | Out-Null
$exeSig = $null
try {
    $zip = [System.IO.Compression.ZipFile]::OpenRead($msix)
    try {
        $entry = $zip.Entries | Where-Object { [System.Uri]::UnescapeDataString($_.FullName) -ieq $exePath.Replace('\', '/') } | Select-Object -First 1
        if ($entry) { [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $tmp 'SimpleApp.exe'), $true) }
    }
    finally { $zip.Dispose() }
    if (Test-Path (Join-Path $tmp 'SimpleApp.exe')) { $exeSig = Get-FileSignature (Join-Path $tmp 'SimpleApp.exe') }
}
finally { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
$exeOk = $exeSig -and $exeSig.Thumbprint -eq $s.thumbprint -and (Test-SignatureIntact $exeSig)
[void](Add-Check $r 'exe-signed' ([bool]$exeOk) "$(if ($exeSig) { "$exePath in the package: signer $($exeSig.Subject) $($exeSig.Thumbprint); status $($exeSig.Status)" } else { "no $exePath in the package" })" -Required)

$id = Get-ManifestIdentity (Read-MsixManifest $msix)
$same = $id.Name -eq $s.name -and $id.Publisher -eq $s.subject -and $id.Version -eq $s.version
[void](Add-Check $r 'identity-unchanged' $same "$($id.Name) $($id.Version) $($id.Publisher)" -Guard)

$msixInfo = [pscustomobject]@{ Identity = $id }
$hit = Add-InstalledAppChecks -Result $r -Baseline $Baseline -ExeName (Split-Path $exePath -Leaf) -Msix $msixInfo
# The installed app must be this build, not an earlier one: its installed .exe carries our signature.
foreach ($c in $r.checks) { if ($c.id -eq 'installed-matches-msix') { $c.required = $true } }
$installedExe = if ($hit) { Join-Path $hit.Package.InstallLocation $exePath } else { $null }
$isig = if ($installedExe -and (Test-Path -LiteralPath $installedExe)) { Get-FileSignature $installedExe } else { $null }
[void](Add-Check $r 'installed-exe-signed' ([bool]($isig -and $isig.Thumbprint -eq $s.thumbprint -and (Test-SignatureIntact $isig))) "$(if ($isig) { "installed $exePath`: signer $($isig.Subject), status $($isig.Status)" } else { 'no installed exe to inspect' })" -Required)
Complete-CheckResult -Result $r -OutFile $OutFile

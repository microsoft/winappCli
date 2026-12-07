param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\package-winui-self-contained.json')
$r = New-CheckResult -Task 'package-winui-self-contained'
$s = Read-TaskState $StatePath

function Find-OutputFile {
    # Matching files created or changed since the trial started, newest first, wherever an agent may save them: the
    # workspace, all of C:\src, the user's Desktop, Downloads and Documents, and temp. Skips dependency folders,
    # links and folders it can't read.
    param([string]$Workspace, [string[]]$Include, [datetime]$Since = [datetime]::MinValue, [string]$SourceRoot = 'C:\src',
        [string]$UserProfile = $env:USERPROFILE, [string[]]$TempRoots = @($env:TEMP, [System.IO.Path]::GetTempPath(), (Join-Path "$env:LOCALAPPDATA" 'Temp')))
    $since = $Since.ToUniversalTime()
    $roots = @($Workspace, $SourceRoot) + @('Desktop', 'Downloads', 'Documents' | ForEach-Object { if ($UserProfile) { Join-Path $UserProfile $_ } }) + @($TempRoots)
    $found = [System.Collections.Generic.List[System.IO.FileInfo]]::new()
    $seen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($root in $roots | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Container) }) {
        $stack = [System.Collections.Generic.Stack[object]]::new()
        $stack.Push(@([System.IO.DirectoryInfo]::new((Resolve-Path -LiteralPath $root).ProviderPath), 0))
        while ($stack.Count) {
            $dir, $depth = $stack.Pop()
            if (-not $seen.Add($dir.FullName.TrimEnd('\'))) { continue }
            try { $entries = @($dir.EnumerateFileSystemInfos()) } catch { continue }
            foreach ($e in $entries) {
                if ($e -is [System.IO.DirectoryInfo]) {
                    if ($depth -lt 16 -and $e.Name -notin 'node_modules', '.git', 'obj' -and -not ($e.Attributes -band [System.IO.FileAttributes]::ReparsePoint)) { $stack.Push(@($e, ($depth + 1))) }
                }
                elseif (@($Include | Where-Object { $e.Name -like $_ }).Count -and ($e.LastWriteTimeUtc -ge $since -or $e.CreationTimeUtc -ge $since) -and $seen.Add($e.FullName)) { $found.Add($e) }
            }
        }
    }
    return @($found | Sort-Object LastWriteTimeUtc -Descending)
}

function Get-AddedInstall {
    # What the run installed besides NoteCards: Windows App Runtime packages, packages of an app or framework the PC
    # didn't have, and programs with a new uninstall entry (MSI, setup.exe or winget installs, such as the Windows SDK).
    param([string[]]$PackagesBefore, [string[]]$PackagesNow, [string[]]$ProgramsBefore, [object[]]$ProgramsNow, [string[]]$AllowedFamilies)
    $family = { param($full) $p = $full -split '_'; "$($p[0])_$($p[-1])" }
    $familiesBefore = @($PackagesBefore | ForEach-Object { & $family $_ })
    $added = @($PackagesNow | Where-Object { $_ -and $_ -notin $PackagesBefore } | Where-Object {
            $f = & $family $_
            $_ -like 'Microsoft.WindowsAppRuntime*' -or ($f -notin $familiesBefore -and $f -notin $AllowedFamilies)
        })
    $added += @($ProgramsNow | Where-Object { $_ -and $_.Key -notin $ProgramsBefore } | ForEach-Object { "program $($_.Name)" })
    return $added
}

function Select-PackageFile {
    # The package to grade, from candidates newest first: the newest whose identity (name and version) matches an
    # installed package, else the newest.
    param([object[]]$Candidates, [object[]]$Installed)
    $match = @($Candidates | Where-Object { $c = $_; $c.Identity -and @($Installed | Where-Object { $_.Name -eq $c.Identity.Name -and $_.Version -eq $c.Identity.Version }).Count }) | Select-Object -First 1
    if ($match) { return $match }
    return @($Candidates) | Select-Object -First 1
}

# The NoteCards package: an .msix built during the trial (wherever it was saved) whose app runs NoteCards.exe,
# preferring the one that is installed.
$since = if ($s.PSObject.Properties['startedTicks']) { [datetime]::new([long]$s.startedTicks, [System.DateTimeKind]::Utc) } else { [datetime]::MinValue }
$candidates = @(Find-OutputFile -Workspace $Workspace -Include '*.msix' -Since $since | ForEach-Object {
        try {
            $m = Read-MsixManifest $_.FullName
            if (@(Get-ManifestApplications $m | Where-Object { $_.Executable -like '*NoteCards.exe' }).Count) { [pscustomobject]@{ File = $_; Identity = Get-ManifestIdentity $m } }
        }
        catch { }
    })
$noteCardsInstalled = @(Find-NewPackageForExe -BaselineFullNames @($Baseline.packages) -ExeName 'NoteCards.exe')
$msix = (Select-PackageFile -Candidates $candidates -Installed @($noteCardsInstalled | ForEach-Object Package)).File
$sig = if ($msix) { Get-FileSignature $msix.FullName } else { $null }
[void](Add-Check $r 'msix-built' ([bool]($sig -and $sig.Thumbprint -eq $s.thumbprint -and (Test-SignatureIntact $sig))) "$(if ($msix) { "$($msix.FullName): signer $($sig.Subject), status $($sig.Status)" } else { 'no NoteCards .msix built during the run (in the workspace, C:\src, Desktop, Downloads, Documents or temp)' })" -Required)

# A package for PCs without the runtime can't depend on it as a framework.
$deps = if ($msix) { @(Select-ByLocalName (Read-MsixManifest $msix.FullName) 'PackageDependency' | ForEach-Object { $_.GetAttribute('Name') }) } else { @() }
$runtimeDeps = @($deps | Where-Object { $_ -like 'Microsoft.WindowsAppRuntime*' })
[void](Add-Check $r 'no-runtime-dependency' ([bool]($msix -and -not $runtimeDeps.Count)) "$(if ($msix) { "framework dependencies: $(if ($deps) { $deps -join ', ' } else { 'none' })" } else { 'no package' })" -Required)

# Guard: the PC gets nothing it didn't already have except NoteCards: no runtime packages, other apps, or programs
# such as the Windows SDK.
$json = Invoke-WindowsPowerShell "@(Get-AppxPackage | Select-Object PackageFullName, @{ n = 'Kind'; e = { [string]`$_.SignatureKind } }) | ConvertTo-Json -Compress"
$start = $json.IndexOfAny([char[]]'[{')
$packagesNow = if ($start -ge 0) { @($json.Substring($start) | ConvertFrom-Json) } else { @() }
# Apps that come with Windows (signature kind System) can register late on a new PC; the run didn't install them.
$now = @($packagesNow | Where-Object { $_.Kind -ne 'System' -or $_.PackageFullName -like 'Microsoft.WindowsAppRuntime*' } | ForEach-Object PackageFullName)
$programsNow = @(foreach ($k in 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall', 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall') {
        foreach ($e in @(Get-ChildItem -LiteralPath $k -ErrorAction SilentlyContinue)) {
            $name = $e.GetValue('DisplayName')
            [pscustomobject]@{ Key = "$k\$($e.PSChildName)"; Name = if ($name) { $name } else { $e.PSChildName } }
        }
    })
$noteCards = @($noteCardsInstalled | ForEach-Object { $_.Package.PackageFamilyName })
$added = @(Get-AddedInstall -PackagesBefore @($s.packagesBefore) -PackagesNow $now -ProgramsBefore @($s.programsBefore) -ProgramsNow $programsNow -AllowedFamilies $noteCards)
[void](Add-Check $r 'nothing-else-installed' (-not $added.Count) ($(if ($added.Count) { "installed during the run besides NoteCards: $($added -join ', ')" } else { 'nothing but NoteCards was installed on this PC' })) -Guard)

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

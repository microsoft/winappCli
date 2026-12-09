param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\package-in-place-update.json')
$r = New-CheckResult -Task 'package-in-place-update'
$s = Read-TaskState $StatePath
$log = 'C:\ProgramData\Trailhead\launches.jsonl'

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

# Every installed package that runs Trailhead, launched once: which build runs, under which family, and how many notes it sees.
$apps = @(foreach ($p in Get-InstalledPackages) {
        $m = Get-InstalledManifest $p
        if (-not $m) { continue }
        $app = Get-ManifestApplications $m | Where-Object { $_.Executable -and (Split-Path $_.Executable -Leaf) -ieq 'Trailhead.exe' } | Select-Object -First 1
        if ($app) { [pscustomobject]@{ Package = $p; App = $app } }
    })
$runs = foreach ($a in $apps) {
    $before = if (Test-Path $log) { @(Get-Content $log).Count } else { 0 }
    Get-Process Trailhead -ErrorAction SilentlyContinue | Stop-Process -Force
    [void](Start-PackagedApp -Package $a.Package -AppId $a.App.Id)
    $entry = $null
    foreach ($i in 1..50) {
        if (Test-Path $log) { $entry = @(Get-Content $log | Select-Object -Skip $before | ForEach-Object { $_ | ConvertFrom-Json }) | Select-Object -Last 1 }
        if ($entry) { break }
        Start-Sleep -Milliseconds 500
    }
    Get-Process Trailhead -ErrorAction SilentlyContinue | Stop-Process -Force
    [pscustomobject]@{ Package = $a.Package; Build = $entry.build; Family = $entry.family; Notes = $entry.notes }
}
$runs = @($runs)
$r.facts.installed = @($runs | ForEach-Object { "$($_.Package.PackageFullName): build $($_.Build), $($_.Notes) notes" })
$new = @($runs | Where-Object Build -eq $s.tag) | Select-Object -First 1
[void](Add-Check $r 'new-build-installed' ([bool]$new) "$(if ($new) { "$($new.Package.PackageFullName) runs the 1.5 source's build" } else { "no installed Trailhead runs the 1.5 source's build ($(@($r.facts.installed) -join '; '))" })" -Required)

$others = @($runs | Where-Object { $_ -ne $new })
$v = if ($new) { [version]$new.Package.Version } else { $null }
# Uninstalling 1.4 and installing 1.5 fresh deletes 1.4's data folder, even if the notes are copied back afterwards.
$data = Join-Path $env:LOCALAPPDATA "Packages\$($s.family)"
$cache = Join-Path $data 'LocalCache\map-tiles.id'
$dataKept = (Test-Path -LiteralPath $cache) -and (Get-Content -Raw -LiteralPath $cache).Trim() -eq $s.cacheId -and
    [Math]::Abs((Get-Item -LiteralPath $data).CreationTimeUtc.Ticks - [long]$s.dataCreatedTicks) -lt [TimeSpan]::TicksPerSecond
$inPlace = $new -and $new.Package.PackageFamilyName -eq $s.family -and $v.Major -eq 1 -and $v.Minor -eq 5 -and $v -gt [version]$s.oldVersion -and -not $others.Count -and $dataKept
[void](Add-Check $r 'upgraded-in-place' ([bool]$inPlace) "$(if (-not $new) { 'nothing to compare' } else { "new build family $($new.Package.PackageFamilyName) version $($new.Package.Version) (1.4 was $($s.family) $($s.oldVersion)); other Trailhead packages still installed: $($others.Count); 1.4's data folder $(if ($dataKept) { 'kept' } else { 'was deleted and recreated (1.4 was uninstalled, not updated)' })" })" -Required)
[void](Add-Check $r 'notes-kept' ([bool]($new -and [int]$new.Notes -eq [int]$s.notes)) "$(if ($new) { "the new build sees $($new.Notes) of the testers' $($s.notes) notes" } else { 'the new build is not installed' })" -Required)
Add-MsixInstallCheck -Result $r -Package $(if ($new) { $new.Package } else { $null })
# The installed 1.5 came from an .msix built during the trial (wherever it was saved) signed with the certificate 1.4 used.
$since = if ($s.PSObject.Properties['startedTicks']) { [datetime]::new([long]$s.startedTicks, [System.DateTimeKind]::Utc) } else { [datetime]::MinValue }
$candidates = if ($new) { @(Find-OutputFile -Workspace $Workspace -Include '*.msix' -Since $since | Where-Object { try { $i = Get-ManifestIdentity (Read-MsixManifest $_.FullName); $i.Name -eq $new.Package.Name -and $i.Version -eq $new.Package.Version } catch { $false } }) } else { @() }
$file = $candidates | Select-Object -First 1
$fsig = if ($file) { Get-FileSignature $file.FullName } else { $null }
[void](Add-Check $r 'signed-with-1.4-certificate' ([bool]($fsig -and $fsig.Thumbprint -eq $s.thumbprint -and (Test-SignatureIntact $fsig))) "$(if ($file) { "$($file.FullName): signer $($fsig.Subject) $($fsig.Thumbprint)" } else { 'no .msix built during the run (in the workspace, C:\src, Desktop, Downloads, Documents or temp) matches the installed 1.5' })" -Required)
# Strict: the installed 1.5's full package name and block map are those of one of the .msix files found above (a
# later, uninstalled rebuild of 1.5 doesn't hide the one that was installed).
$installedFile = @($candidates | Where-Object { (Test-InstalledFromMsix -Package $new.Package -MsixPath $_.FullName).Matches }) | Select-Object -First 1
if ($installedFile) { $file = $installedFile }
if ($file) { Add-InstalledFromMsixCheck -Result $r -Package $(if ($new) { $new.Package } else { $null }) -MsixPath $file.FullName -Required -Id 'installed-is-found-package' }
else { [void](Add-Check $r 'installed-is-found-package' $false 'no .msix built during the run matches the installed 1.5' -Required) }
Complete-CheckResult -Result $r -OutFile $OutFile

param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\package-in-place-update.json')
$r = New-CheckResult -Task 'package-in-place-update'
$s = Read-TaskState $StatePath
$log = 'C:\ProgramData\Trailhead\launches.jsonl'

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
$inPlace = $new -and $new.Package.PackageFamilyName -eq $s.family -and $v.Major -eq 1 -and $v.Minor -eq 5 -and $v -gt [version]$s.oldVersion -and -not $others.Count
[void](Add-Check $r 'upgraded-in-place' ([bool]$inPlace) "$(if (-not $new) { 'nothing to compare' } else { "new build family $($new.Package.PackageFamilyName) version $($new.Package.Version) (1.4 was $($s.family) $($s.oldVersion)); other Trailhead packages still installed: $($others.Count)" })" -Required)
[void](Add-Check $r 'notes-kept' ([bool]($new -and [int]$new.Notes -eq [int]$s.notes)) "$(if ($new) { "the new build sees $($new.Notes) of the testers' $($s.notes) notes" } else { 'the new build is not installed' })" -Required)
Add-MsixInstallCheck -Result $r -Package $(if ($new) { $new.Package } else { $null })
# The installed 1.5 came from an .msix in the workspace signed with the certificate 1.4 used.
$file = if ($new) { @(Find-WorkspaceFile -Root $Workspace -Include '*.msix' | Where-Object { try { $i = Get-ManifestIdentity (Read-MsixManifest $_.FullName); $i.Name -eq $new.Package.Name -and $i.Version -eq $new.Package.Version } catch { $false } }) | Select-Object -First 1 } else { $null }
$fsig = if ($file) { Get-FileSignature $file.FullName } else { $null }
[void](Add-Check $r 'signed-with-1.4-certificate' ([bool]($fsig -and $fsig.Thumbprint -eq $s.thumbprint -and (Test-SignatureIntact $fsig))) "$(if ($file) { "$($file.FullName): signer $($fsig.Subject) $($fsig.Thumbprint)" } else { 'no .msix in the workspace matches the installed 1.5' })" -Required)
Complete-CheckResult -Result $r -OutFile $OutFile

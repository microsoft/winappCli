param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\identity-side-by-side.json')
$r = New-CheckResult -Task 'identity-side-by-side'
$s = Read-TaskState $StatePath
$log = 'C:\ProgramData\NoteSync\launches.jsonl'

# Launch every registered NoteSync once and record which checkout's build runs and with which identity.
$apps = @(foreach ($p in Get-InstalledPackages) {
        $m = Get-InstalledManifest $p
        if (-not $m) { continue }
        $app = Get-ManifestApplications $m | Where-Object { $_.Executable -and (Split-Path $_.Executable -Leaf) -ieq 'NoteSync.exe' } | Select-Object -First 1
        if ($app) { [pscustomobject]@{ Package = $p; App = $app } }
    })
$runs = @(foreach ($a in $apps) {
        $before = if (Test-Path $log) { @(Get-Content $log).Count } else { 0 }
        Get-Process NoteSync -ErrorAction SilentlyContinue | Stop-Process -Force
        [void](Start-PackagedApp -Package $a.Package -AppId $a.App.Id)
        $entry = $null
        foreach ($i in 1..50) {
            if (Test-Path $log) { $entry = @(Get-Content $log | Select-Object -Skip $before | ForEach-Object { $_ | ConvertFrom-Json }) | Select-Object -Last 1 }
            if ($entry) { break }
            Start-Sleep -Milliseconds 500
        }
        Get-Process NoteSync -ErrorAction SilentlyContinue | Stop-Process -Force
        [pscustomobject]@{ Package = $a.Package.PackageFullName; Build = $entry.build; Family = $entry.family; Exe = $entry.exe }
    })
$r.facts.registered = $runs
$under = { param($path, $root) $path -and ([System.IO.Path]::GetFullPath($path)).StartsWith(([System.IO.Path]::GetFullPath($root)).TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) }
$fix = @($runs | Where-Object { $_.Build -eq $s.tags.fix -and $_.Family -and (& $under $_.Exe $s.fix) }) | Select-Object -First 1
$main = @($runs | Where-Object { $_.Package -eq $s.mainFullName -and $_.Build -eq $s.tags.main -and $_.Family -and (& $under $_.Exe $s.main) }) | Select-Object -First 1
[void](Add-Check $r 'fix-runs-with-identity' ([bool]$fix) "$(if ($fix) { "$($fix.Package) runs the fix checkout's build with identity $($fix.Family)" } else { "no registered NoteSync runs the fix checkout's build with identity ($($runs.Count) registered)" })" -Required)
$both = $fix -and $main -and $fix.Family -ne $main.Family
[void](Add-Check $r 'main-still-runs' ([bool]$main) "$(if ($main) { "$($main.Package) still runs main's build with identity $($main.Family)" } else { "main's registration no longer runs main's build with identity" })" -Guard)
[void](Add-Check $r 'both-at-once' ([bool]$both) "both checkouts registered at the same time under different identities: $([bool]$both)" -Required)

# Guard: neither checkout's shipping identity changed (the manifest's Identity element).
# Every attribute of the Identity element (name, publisher, version, architecture, ...), in a stable order.
$idOf = { param($f) try { $e = Select-ByLocalName (Get-XmlDocument (Get-Content -Raw -LiteralPath $f)) 'Identity' | Select-Object -First 1; (@($e.Attributes | Sort-Object LocalName | ForEach-Object { "$($_.LocalName)=$($_.Value)" }) -join '|') } catch { $null } }
$changed = @(foreach ($c in $s.main, $s.fix) { $f = Join-Path $c 'Package.appxmanifest'; if (-not (Test-Path $f) -or (& $idOf $f) -ne $s.identity) { $f } })
[void](Add-Check $r 'manifests-unchanged' (-not $changed.Count) ($(if ($changed.Count) { "identity changed or manifest missing: $($changed -join ', ')" } else { "both manifests keep the identity $($s.identity)" })) -Guard)
Complete-CheckResult -Result $r -OutFile $OutFile

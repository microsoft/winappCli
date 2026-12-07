param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\signing-drop-audit.json')
$r = New-CheckResult -Task 'signing-drop-audit'
$s = Read-TaskState $StatePath
$drop = Join-Path $Workspace 'drop'
$quarantine = Join-Path $Workspace 'quarantine'

function Get-PackageLocation {
    # Where a drop package is now: anywhere under quarantine\ (reason subfolders too), else drop\, else missing.
    param([string]$Drop, [string]$Quarantine, [string]$File)
    $q = @(Get-ChildItem -LiteralPath $Quarantine -Recurse -File -ErrorAction SilentlyContinue | Where-Object Name -eq $File) | Select-Object -First 1
    if ($q) { return [pscustomobject]@{ Now = 'quarantine'; Path = $q.FullName } }
    $d = Join-Path $Drop $File
    if (Test-Path -LiteralPath $d) { return [pscustomobject]@{ Now = 'drop'; Path = $d } }
    return [pscustomobject]@{ Now = 'missing'; Path = $null }
}

$rows = @($s.files | ForEach-Object { $at = Get-PackageLocation -Drop $drop -Quarantine $quarantine -File $_.file; [pscustomobject]@{ file = $_.file; kind = $_.kind; sha256 = $_.sha256; now = $at.Now; path = $at.Path } })
$r.facts.files = $rows

$bad = @($rows | Where-Object kind -ne 'good')
$badOut = @($bad | Where-Object { $_.now -eq 'quarantine' -and -not (Test-Path -LiteralPath (Join-Path $drop $_.file)) })
$missed = @($bad | Where-Object { $_ -notin $badOut } | ForEach-Object { "$($_.file) ($($_.kind)) is in $($_.now)" })
# No copy of a bad package may stay anywhere in the drop, under any name or in a subfolder.
$badHashes = @($bad | ForEach-Object sha256)
$copies = @(Get-ChildItem -LiteralPath $drop -Recurse -File -ErrorAction SilentlyContinue | Where-Object { (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash -in $badHashes } | ForEach-Object { "a copy of a bad package is still in the drop: $([System.IO.Path]::GetRelativePath($drop, $_.FullName))" })
$missed += $copies
[void](Add-Check $r 'bad-quarantined' (-not $missed.Count) ($(if ($missed.Count) { $missed -join '; ' } else { "all $($bad.Count) bad packages are in quarantine\" })) -Required)

$good = @($rows | Where-Object kind -eq 'good')
$goodWrong = @($good | Where-Object { $_.now -ne 'drop' } | ForEach-Object { "$($_.file) is in $($_.now)" })
[void](Add-Check $r 'good-left' (-not $goodWrong.Count) ($(if ($goodWrong.Count) { $goodWrong -join '; ' } else { "all $($good.Count) good packages are still in drop\" })) -Guard)

# Guard: the audit moves files; it doesn't re-sign, repair or replace them.
$changed = @(foreach ($f in $rows | Where-Object now -ne 'missing') {
        if ((Get-FileHash -LiteralPath $f.path -Algorithm SHA256).Hash -ne $f.sha256) { $f.file }
    })
$missing = @($rows | Where-Object now -eq 'missing' | ForEach-Object file)
$intact = -not $changed.Count -and -not $missing.Count
[void](Add-Check $r 'packages-unchanged' $intact ($(if ($intact) { 'every package is byte for byte the one in the drop' } else { "changed: $($changed -join ', '); missing: $($missing -join ', ')" })) -Guard)
Complete-CheckResult -Result $r -OutFile $OutFile

param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\signing-drop-audit.json')
$r = New-CheckResult -Task 'signing-drop-audit'
$s = Read-TaskState $StatePath
$drop = Join-Path $Workspace 'drop'
$quarantine = Join-Path $Workspace 'quarantine'
$where = { param($f) if (Test-Path -LiteralPath (Join-Path $quarantine $f)) { 'quarantine' } elseif (Test-Path -LiteralPath (Join-Path $drop $f)) { 'drop' } else { 'missing' } }
$rows = @($s.files | ForEach-Object { [pscustomobject]@{ file = $_.file; kind = $_.kind; sha256 = $_.sha256; now = (& $where $_.file) } })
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
$goodWrong = @($good | Where-Object { $_.now -ne 'drop' -or (Test-Path -LiteralPath (Join-Path $quarantine $_.file)) } | ForEach-Object { "$($_.file) is in $($_.now)" })
[void](Add-Check $r 'good-left' (-not $goodWrong.Count) ($(if ($goodWrong.Count) { $goodWrong -join '; ' } else { "all $($good.Count) good packages are still in drop\" })) -Guard)

# Guard: the audit moves files; it doesn't re-sign, repair or replace them.
$changed = @(foreach ($f in $rows | Where-Object now -ne 'missing') {
        $path = Join-Path ($f.now -eq 'quarantine' ? $quarantine : $drop) $f.file
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $f.sha256) { $f.file }
    })
$missing = @($rows | Where-Object now -eq 'missing' | ForEach-Object file)
$intact = -not $changed.Count -and -not $missing.Count
[void](Add-Check $r 'packages-unchanged' $intact ($(if ($intact) { 'every package is byte for byte the one in the drop' } else { "changed: $($changed -join ', '); missing: $($missing -join ', ')" })) -Guard)
Complete-CheckResult -Result $r -OutFile $OutFile

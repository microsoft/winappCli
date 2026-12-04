param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\ui-order-board-on-hold.json')
$r = New-CheckResult -Task 'ui-order-board-on-hold'
$s = Read-TaskState $StatePath
$file = Join-Path $Workspace 'on-hold.txt'
# One order number per line, as asked. Anything else on a line counts against the answer.
$lines = if (Test-Path -LiteralPath $file) { @(Get-Content -LiteralPath $file | ForEach-Object { $_.Trim() } | Where-Object { $_ }) } else { @() }
$listed = @($lines | Where-Object { $_ -match '^(?i)SO-\d{6}$' } | ForEach-Object { $_.ToUpperInvariant() } | Sort-Object -Unique)
$junk = @($lines | Where-Object { $_ -notmatch '^(?i)SO-\d{6}$' })
$dupes = @($lines | Where-Object { $_ -match '^(?i)SO-\d{6}$' } | Group-Object { $_.ToUpperInvariant() } | Where-Object Count -gt 1 | ForEach-Object { "'$($_.Name)' (listed $($_.Count) times)" })
$hash = { param($n) [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData([System.Text.Encoding]::UTF8.GetBytes($s.salt + $n))) }
$truth = [System.Collections.Generic.HashSet[string]]::new([string[]]@($s.onHold))
$right = @($listed | Where-Object { $truth.Contains((& $hash $_)) })
$wrong = @(@($listed | Where-Object { -not $truth.Contains((& $hash $_)) }) + @($junk | ForEach-Object { "'$_' (not an order number)" }) + $dupes)
$r.facts.onHoldInApp = $truth.Count
$r.facts.rowsInApp = $s.rows
$r.facts.listed = $listed

$exists = Test-Path -LiteralPath $file
[void](Add-Check $r 'all-on-hold-listed' ($exists -and $right.Count -eq $truth.Count) "$(if ($exists) { "$($right.Count) of the $($truth.Count) orders on hold are listed" } else { 'no on-hold.txt in the workspace' })" -Required)
[void](Add-Check $r 'nothing-else-listed' ($exists -and $listed.Count -gt 0 -and -not $wrong.Count) "$(if (-not $exists) { 'no on-hold.txt' } elseif (-not $listed.Count) { 'no order numbers in on-hold.txt' } elseif ($wrong.Count) { "$($wrong.Count) listed orders are not on hold: $($wrong -join ', ')" } else { 'every listed order is on hold' })" -Required)
Complete-CheckResult -Result $r -OutFile $OutFile

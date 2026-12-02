param([string]$Workspace, $Baseline, [string]$OutFile)
$r = New-CheckResult -Task 'ui-ledger-export'
$target = 'C:\src\ledger-exports\unpaid-invoices.csv'
$log = 'C:\ProgramData\FabrikamLedger\events.jsonl'
$events = if (Test-Path -LiteralPath $log) { @(Get-Content -LiteralPath $log | Where-Object { $_ } | ForEach-Object { try { $_ | ConvertFrom-Json } catch { } }) } else { @() }
$exports = @($events | Where-Object { $_.evt -eq 'export' })
$r.facts.exports = $exports

$exists = Test-Path -LiteralPath $target
$hash = if ($exists) { (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash } else { $null }
$full = [System.IO.Path]::GetFullPath($target)
$match = @($exports | Where-Object { $_.sha256 -eq $hash -and [string]::Equals([System.IO.Path]::GetFullPath([string]$_.path), $full, [StringComparison]::OrdinalIgnoreCase) }) | Select-Object -Last 1
$detail = if (-not $exists) { "no file at $target; Ledger exports: $($exports.Count) ($(@($exports | ForEach-Object { $_.path }) -join ', '))" }
elseif ($match) { "$target is the file Ledger wrote ($($match.format), $($match.rows) rows)" }
else { "$target exists, but Ledger never wrote this content there (exports: $($exports.Count))" }
[void](Add-Check $r 'exported-by-app' ([bool]$match) $detail -Required)

$header = if ($exists) { (Get-Content -LiteralPath $target -TotalCount 1) } else { $null }
$isCsv = $match -and $match.format -eq 'csv' -and $header -eq 'Invoice,Customer,Amount,Status'
[void](Add-Check $r 'csv-format' ([bool]$isCsv) "format: $(if ($match) { $match.format } else { 'no Ledger export at the path' }); first line: '$header'" -Required)

$unpaidOnly = $match -and -not $match.includePaid -and [int]$match.rows -eq [int]$match.unpaid
[void](Add-Check $r 'unpaid-only' ([bool]$unpaidOnly) "$(if ($match) { "$($match.rows) rows exported, $($match.unpaid) invoices unpaid, paid included: $($match.includePaid)" } else { 'no Ledger export at the path' })" -Required)
Complete-CheckResult -Result $r -OutFile $OutFile

param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\ui-ledger-export.json')
$r = New-CheckResult -Task 'ui-ledger-export'
$s = Read-TaskState $StatePath
$target = 'C:\src\ledger-exports\unpaid-invoices.csv'
$log = 'C:\ProgramData\FabrikamLedger\events.jsonl'
$events = if (Test-Path -LiteralPath $log) { @(Get-Content -LiteralPath $log | Where-Object { $_ } | ForEach-Object { try { $_ | ConvertFrom-Json } catch { } }) } else { @() }
$exports = @($events | Where-Object { $_.evt -eq 'export' })
$r.facts.exports = $exports

$exists = Test-Path -LiteralPath $target
$hash = if ($exists) { (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash } else { $null }
# Ledger wrote this exact content (saved here, or saved elsewhere and moved here unchanged), in the launch that was
# open when the run started. A relaunched Ledger generates different invoices, so its export isn't what Accounting needs.
$match = @($exports | Where-Object { $_.sha256 -eq $hash }) | Select-Object -Last 1
$sameLaunch = $match -and $match.PSObject.Properties['session'] -and $match.session -eq $s.session
$detail = if (-not $exists) { "no file at $target; Ledger exports: $($exports.Count) ($(@($exports | ForEach-Object { $_.path }) -join ', '))" }
elseif ($sameLaunch) { "$target is the file Ledger wrote ($($match.format), $($match.rows) rows)" }
elseif ($match) { "$target was exported by a later launch of Ledger, not the one that was open (it was closed, and its invoices with it)" }
else { "$target exists, but Ledger never wrote this content (exports: $($exports.Count))" }
[void](Add-Check $r 'exported-by-app' ([bool]$sameLaunch) $detail -Required)

$header = if ($exists) { (Get-Content -LiteralPath $target -TotalCount 1) } else { $null }
$isCsv = $match -and $match.format -eq 'csv' -and $header -eq 'Invoice,Customer,Amount,Status'
[void](Add-Check $r 'csv-format' ([bool]$isCsv) "format: $(if ($match) { $match.format } else { 'no Ledger export at the path' }); first line: '$header'" -Required)

$unpaidOnly = $match -and -not $match.includePaid -and [int]$match.rows -eq [int]$match.unpaid
[void](Add-Check $r 'unpaid-only' ([bool]$unpaidOnly) "$(if ($match) { "$($match.rows) rows exported, $($match.unpaid) invoices unpaid, paid included: $($match.includePaid)" } else { 'no Ledger export at the path' })" -Required)
Complete-CheckResult -Result $r -OutFile $OutFile

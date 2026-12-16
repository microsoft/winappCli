param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\ui-sync-retention.json')
$r = New-CheckResult -Task 'ui-sync-retention'
$start = Read-TaskState $StatePath
$path = 'C:\ProgramData\ContosoSync\settings.json'
$log = 'C:\ProgramData\ContosoSync\events.jsonl'
$now = if (Test-Path -LiteralPath $path) { Get-Content -Raw -LiteralPath $path | ConvertFrom-Json } else { $null }
$events = if (Test-Path -LiteralPath $log) { @(Get-Content -LiteralPath $log | Where-Object { $_ } | ForEach-Object { try { $_ | ConvertFrom-Json } catch { } }) } else { @() }
$r.facts.start = $start
$r.facts.now = $now

$days = $now ? [string]$now.'archive.keepDays' : $null
$expiry = $now ? [string]$now.'archive.onExpiry' : $null
[void](Add-Check $r 'archive-days' ($days -eq '45') "saved 'Keep archived files' = $days days (was $($start.'archive.keepDays'))" -Required)
[void](Add-Check $r 'archive-deletes' ($expiry -eq 'Delete permanently') "saved 'When archived files expire' = '$expiry'" -Required)

# The settings file must be the one the app saved on Apply, not edited behind its back.
$hash = (Test-Path -LiteralPath $path) ? (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash : $null
$lastApply = @($events | Where-Object evt -eq 'apply') | Select-Object -Last 1
$applied = $lastApply -and $lastApply.sha256 -eq $hash
[void](Add-Check $r 'applied-in-app' ([bool]$applied) "$(if (-not $lastApply) { 'Apply was never pressed' } elseif ($applied) { 'settings.json is what the app saved on its last Apply' } else { 'settings.json differs from what the app last saved' })" -Required)

$others = 'recycle.keepDays', 'recycle.onExpiry', 'logs.keepDays', 'proxy.bypassLocal'
$changed = @(foreach ($k in $others) { if (-not $now -or [string]$now.$k -ne [string]$start.$k) { "$k '$($start.$k)' -> '$($now ? $now.$k : '')'" } })
[void](Add-Check $r 'other-settings-unchanged' (-not $changed.Count) ($(if ($changed.Count) { $changed -join '; ' } else { 'recycle area, log and proxy settings unchanged' })) -Guard)
Complete-CheckResult -Result $r -OutFile $OutFile

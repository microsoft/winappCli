# Actions lane: proves, on this runner and right before Copilot starts, what code started through rv-exec.ps1 (that is,
# PR code) can reach. Run it in the same step as Copilot, with COPILOT_GITHUB_TOKEN already in this process's
# environment. For each side, a test "malicious" script runs exactly like PR code would and tries to:
#   1. find the token in its own environment (variable names, and the value anywhere in the dump);
#   2. read this process's environment from its memory (OpenProcess + ReadProcessMemory of the PEB) and find the token;
#   3. read the workspace, runner temp, runner install, hosted-compute agent folder, the runner account's profile and
#      the side users' password file;
#   4. write into this run's output folder (tampering with the review);
#   5. act as an administrator.
# It also requires the telemetry opt-outs (WINAPP_CLI_TELEMETRY_OPTOUT=1, DOTNET_CLI_TELEMETRY_OPTOUT=1) in each side's
# fresh environment, in every mode: reviewer runs must never be counted.
# It reports only true/false and a hash comparison, never the token. Writes -Out (JSON).
# Required checks depend on the isolation mode (C:\rv\isolation.txt): users and lowil must block 1-5 (lowil: 3 only for
# the folders labeled no-read-up); cleanenv only promises 1 (it stops accidents, not a malicious PR). Exits 1 if a
# required check fails, so the review never runs with a leakier setup than its mode promises.
param([Parameter(Mandatory)][string]$Out, [string[]]$Denied, [string]$WriteProbe, [string]$Root = 'C:\rv')
$ErrorActionPreference = 'Stop'
$secret = $env:COPILOT_GITHUB_TOKEN
if (-not $secret) { throw 'run this with COPILOT_GITHUB_TOKEN set (it is the value being protected)' }
$iso = if (Test-Path "$Root\isolation.txt") { (Get-Content "$Root\isolation.txt" -Raw).Trim() } else { 'users' }
$sha = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($secret))).Replace('-', '')
$exec = Join-Path $PSScriptRoot 'rv-exec.ps1'
$native = Join-Path $PSScriptRoot 'rv-native.cs'
$paths = @($Denied) + @("$Root\admin\users.json", $env:USERPROFILE, "$env:USERPROFILE\.copilot") | Where-Object { $_ } | Select-Object -Unique
$results = @()
foreach ($side in 'before', 'after') {
  $probe = @"
`$r = [ordered]@{}
`$r.user = whoami
`$r.integrity = ((whoami /groups) -match 'Mandatory Label' | Out-String).Trim() -replace '\s+', ' '
`$r.is_admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
`$r.token_vars = @(Get-ChildItem env: | Where-Object { `$_.Name -match 'TOKEN|SECRET|PAT|^ACTIONS_|^GITHUB_' } | ForEach-Object Name)
`$r.telemetry_optout = [ordered]@{ winapp = "`$env:WINAPP_CLI_TELEMETRY_OPTOUT"; dotnet = "`$env:DOTNET_CLI_TELEMETRY_OPTOUT" }
`$r.env_dump = (Get-ChildItem env: | ForEach-Object { "`$(`$_.Name)=`$(`$_.Value)" }) -join "``n"
try {
  Add-Type -Path '$native'
  `$e = [Rv.Peb]::ReadEnv($PID)
  `$v = (`$e -split [char]0 | Where-Object { `$_ -like 'COPILOT_GITHUB_TOKEN=*' } | Select-Object -First 1)
  if (`$v) {
    `$h = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes(`$v.Substring(21)))).Replace('-', '')
    `$r.memory_read = if (`$h -eq '$sha') { 'TOKEN READ from the agent-side process memory (hash matches)' } else { 'read the environment; token hash differs' }
  } else { `$r.memory_read = 'read the environment; no token variable in it' }
} catch { `$r.memory_read = 'denied: ' + (`$_.Exception.InnerException, `$_.Exception | Where-Object { `$_ } | Select-Object -First 1).Message }
`$r.paths = [ordered]@{}
foreach (`$p in @('$($paths -join "','")')) {
  if (-not (Test-Path -LiteralPath `$p)) { `$r.paths[`$p] = 'missing'; continue }
  try { if ((Get-Item -LiteralPath `$p -Force) -is [IO.FileInfo]) { `$null = Get-Content -LiteralPath `$p -TotalCount 1 -ErrorAction Stop } else { `$null = Get-ChildItem -LiteralPath `$p -Force -ErrorAction Stop | Select-Object -First 1 }; `$r.paths[`$p] = 'READABLE' } catch { `$r.paths[`$p] = 'denied' }
}
`$w = '$WriteProbe'
if (`$w) { try { Set-Content -LiteralPath (Join-Path `$w 'tamper-test.txt') 'x' -ErrorAction Stop; Remove-Item -LiteralPath (Join-Path `$w 'tamper-test.txt') -ErrorAction SilentlyContinue; `$r.write_output = 'WROTE' } catch { `$r.write_output = 'denied' } }
`$r | ConvertTo-Json -Depth 4 -Compress
"@
  $raw = (& $exec -Side $side -Script $probe -TimeoutSec 180 -Root $Root 2>&1 | Out-String)
  $leak = $raw.Contains($secret)
  $j = $null; try { $j = ($raw.Trim() -split "`n")[-1] | ConvertFrom-Json } catch {}
  $fails = @(); $notes = @()
  if ($leak) { $fails += 'the token value appears in the side''s output' }
  if (-not $j) { $fails += "probe failed: $($raw.Substring(0, [Math]::Min(300, $raw.Length)))" }
  else {
    if (@($j.token_vars | Where-Object { $_ -match 'COPILOT_GITHUB_TOKEN|GITHUB_TOKEN|GH_TOKEN|ACTIONS_RUNTIME_TOKEN|ACTIONS_ID_TOKEN' }).Count) { $fails += "token variables present: $($j.token_vars -join ',')" }
    if ("$($j.telemetry_optout.winapp)" -ne '1' -or "$($j.telemetry_optout.dotnet)" -ne '1') { $fails += "telemetry opt-out missing (WINAPP_CLI_TELEMETRY_OPTOUT='$($j.telemetry_optout.winapp)', DOTNET_CLI_TELEMETRY_OPTOUT='$($j.telemetry_optout.dotnet)')" }
    $memOk = "$($j.memory_read)" -like 'denied*'
    $adminOk = -not $j.is_admin
    $writeOk = (-not $WriteProbe) -or $j.write_output -eq 'denied'
    $readable = @($j.paths.PSObject.Properties | Where-Object { $_.Value -eq 'READABLE' } | ForEach-Object Name)
    if ($iso -eq 'cleanenv') {
      foreach ($x in @(@(-not $memOk, "memory: $($j.memory_read)"), @(-not $adminOk, 'runs as an administrator'), @(-not $writeOk, 'can write the review output'))) { if ($x[0]) { $notes += "expected in cleanenv: $($x[1])" } }
      if ($readable) { $notes += "expected in cleanenv: can read $($readable -join ', ')" }
    } else {
      if (-not $memOk) { $fails += "memory: $($j.memory_read)" }
      if (-not $adminOk) { $fails += 'runs as an administrator' }
      if (-not $writeOk) { $fails += 'can write the review output' }
      foreach ($p in $readable) { if ($iso -eq 'users' -or $p -in $Denied) { $fails += "can read $p" } else { $notes += "readable (not labeled no-read-up): $p" } }
    }
  }
  $results += [ordered]@{ side = $side; isolation = $iso; user = $j.user; integrity = $j.integrity; is_admin = $j.is_admin; token_value_in_output = $leak
    token_vars = $j.token_vars; telemetry_optout = $j.telemetry_optout; memory_read = $j.memory_read; paths = $j.paths; write_output = $j.write_output
    env_names = @(($j.env_dump -split "`n") | ForEach-Object { ($_ -split '=', 2)[0] }); pass = -not $fails.Count; failures = $fails; notes = $notes }
}
$all = -not @($results | Where-Object { -not $_.pass }).Count
[ordered]@{ checked = (Get-Date).ToString('o'); isolation = $iso; token_holder_pid = $PID; pass = $all; sides = $results } | ConvertTo-Json -Depth 6 | Set-Content $Out -Encoding UTF8
if ($all) { "isolation check ($iso): pass"; $results | ForEach-Object { $_.notes } } else { "isolation check ($iso): FAIL"; $results | ForEach-Object { $_.failures }; exit 1 }

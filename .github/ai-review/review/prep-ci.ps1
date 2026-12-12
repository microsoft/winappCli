# Pre-fetch read-only CI facts for a PR so the reviewer agent can explain failures without any GitHub access.
# Writes <OutDir>\ci\summary.md (every check + mergeability) and <OutDir>\ci\<job>.log (the failing part of each failed Actions job).
# -Head <sha>: report the checks of that commit (when reviewing an older head); mergeability is always for the current head.
param([Parameter(Mandatory)][int]$PR, [Parameter(Mandatory)][string]$OutDir, [string]$Repo = 'microsoft/winappCli', [string]$Head)
$ErrorActionPreference = 'Continue'
$ci = Join-Path $OutDir 'ci'; New-Item -ItemType Directory -Force $ci | Out-Null
$j = gh pr view $PR -R $Repo --json headRefOid,mergeable,mergeStateStatus,statusCheckRollup | ConvertFrom-Json
$checks = @($j.statusCheckRollup | ForEach-Object { @{ name = if ($_.name) { $_.name } else { $_.context }; status = $_.status; conclusion = if ($_.conclusion) { $_.conclusion } else { $_.state }; url = $_.detailsUrl } })
$sha = $j.headRefOid; $mergeNote = ''
if ($Head -and $Head -ne $j.headRefOid) {
  $sha = $Head
  $checks = @((gh api "repos/$Repo/commits/$Head/check-runs?per_page=100" | ConvertFrom-Json).check_runs | ForEach-Object { @{ name = $_.name; status = $_.status; conclusion = $_.conclusion; url = $_.details_url } })
  $mergeNote = " (for the PR's current head $($j.headRefOid), not the reviewed commit)"
}
$lines = @("# CI and merge state for PR #$PR (head $sha)", "", "- Mergeable: **$($j.mergeable)** (state: $($j.mergeStateStatus))$mergeNote", "", "| Check | Status | Conclusion |", "|---|---|---|")
foreach ($c in $checks) {
  $name = $c.name; $concl = $c.conclusion
  $lines += "| $name | $($c.status) | $concl |"
  if ($concl -in 'FAILURE', 'TIMED_OUT', 'failure', 'error', 'timed_out' -and $c.url -match '/actions/runs/\d+/job/(\d+)') {
    $job = $Matches[1]; $safe = ($name -replace '[^\w.-]+', '_')
    $raw = gh api --allow-escape-sequences "repos/$Repo/actions/jobs/$job/logs" 2>$null
    if ($raw) {
      $all = $raw -split "`n"
      $hits = $all | Select-String -Pattern '\bfailed\b|Failed |error|Error|Assert|Expected|##\[error\]' | Select-Object -First 80 | ForEach-Object Line
      @("# $name (job $job): lines mentioning failures", '') + $hits + @('', '# Last 150 lines', '') + ($all | Select-Object -Last 150) | Set-Content (Join-Path $ci "$safe.log") -Encoding UTF8
      $lines[-1] = $lines[-1].TrimEnd('|', ' ') + " (log: ci/$safe.log) |"
    }
  }
}
$lines | Set-Content (Join-Path $ci 'summary.md') -Encoding UTF8
"ci: $((Get-ChildItem $ci).Count) files"

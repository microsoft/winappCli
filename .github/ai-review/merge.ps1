# Merge step (Linux, no PR code). -Phase prepare: lays out the review runs' public outputs for the merge agent, with
# each run's media renamed r<i>-<name> (and the references rewritten), and says whether a model merge is needed.
# -Phase check: validates the agent's comment.md / meta.json / tested.json; if they're missing or broken, falls back
# to the run with the better evidence, so a merge failure never loses a finished review.
param([Parameter(Mandatory)][ValidateSet('prepare', 'check')][string]$Phase, [Parameter(Mandatory)][string]$Runs, [Parameter(Mandatory)][string]$Out)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'lib/WorkerCore.psm1') -Force; Import-Module (Join-Path $PSScriptRoot 'lib/AiReview.psm1') -Force
function Set-Output([string]$k, [string]$v) { if ($env:GITHUB_OUTPUT) { "$k=$v" | Add-Content $env:GITHUB_OUTPUT } }
function Read-Json([string]$f) { try { Get-Content $f -Raw -ErrorAction Stop | ConvertFrom-Json -AsHashtable } catch { $null } }
# A usable review: comment.md with the v1 marker and the structure the publisher requires (Get-CommentFormatError),
# and a verdict header that matches the review's own blocking findings (Get-VerdictError).
function Test-Review([string]$d) {
  $p = Join-Path $d 'comment.md'; if (-not (Test-Path $p)) { return $false }
  $t = "$(Get-Content $p -Raw)"
  if (-not $t.Contains('<!-- winapp-reviewer v1 -->') -or (Get-CommentFormatError $t)) { return $false }
  $why = Get-VerdictError $t (Get-ReviewFindings $t (Read-Json (Join-Path $d 'meta.json')))
  if ($why) { Write-Status "$(Split-Path $d -Leaf): $why" }
  -not $why
}
# Better evidence: a finished live test, then clips that passed the strip check, then annotated images.
function Get-EvidenceScore([string]$d) {
  $m = Read-Json (Join-Path $d 'meta.json'); if (-not $m) { return 0 }
  $s = 0; if ("$($m.live_test)" -match '^done') { $s += 100 }
  $s += 10 * @($m.videos | Where-Object { $_ -is [Collections.IDictionary] -and "$($_.strip_check)" -eq 'pass' }).Count
  $s += @($m.annotations | Where-Object { $_ -is [Collections.IDictionary] -and $_.status -eq 'ok' }).Count
  if ($m.msix_tested) { $s += 5 }
  $s
}
function Copy-Single([string]$src, [string]$why) {
  foreach ($f in 'comment.md', 'meta.json', 'tested.json') { if (Test-Path (Join-Path $src $f)) { Copy-Item (Join-Path $src $f) (Join-Path $Out $f) -Force } }
  $m = Read-Json (Join-Path $Out 'meta.json')
  if ($m) { $m.merge = [ordered]@{ runs = 1; note = $why }; $m | ConvertTo-Json -Depth 30 | Set-Content (Join-Path $Out 'meta.json') -Encoding UTF8 }
}

if ($Phase -eq 'prepare') {
  New-Item -ItemType Directory -Force (Join-Path $Out 'media'), (Join-Path $Out 'in') | Out-Null
  $ok = @()
  # download-artifact puts each matching artifact in its own folder only when two or more match. A lone artifact (a
  # re-check's one run, or a full review where one run didn't upload) is unpacked straight into $Runs.
  $dirs = if (Test-Path -LiteralPath (Join-Path $Runs 'comment.md')) { @([pscustomobject]@{ Name = 'ai-review-run-1'; FullName = (Resolve-Path -LiteralPath $Runs).Path }) }
  else { @(Get-ChildItem $Runs -Directory | Sort-Object Name) }
  foreach ($d in $dirs) {
    $i = [regex]::Match($d.Name, '(\d+)$').Groups[1].Value
    if (-not $i -or -not (Test-Review $d.FullName)) { Write-Status "run $($d.Name): no usable review"; continue }
    $dst = Join-Path $Out "in/r$i"; New-Item -ItemType Directory -Force $dst | Out-Null
    $names = @(Get-ChildItem (Join-Path $d.FullName 'media') -File -ErrorAction SilentlyContinue | Where-Object Name -Match '^[A-Za-z0-9][A-Za-z0-9._-]*$')
    foreach ($n in $names) { Copy-Item $n.FullName (Join-Path $Out "media/r$i-$($n.Name)") -Force }
    $rx = '(?<![\w/.-])media/(' + (($names | ForEach-Object { [regex]::Escape($_.Name) }) -join '|') + ')(?![\w.-])'
    foreach ($f in 'comment.md', 'meta.json', 'tested.json') {
      $p = Join-Path $d.FullName $f; if (-not (Test-Path $p)) { continue }
      $t = Get-Content $p -Raw
      if ($names.Count) { $t = [regex]::Replace($t, $rx, "media/r$i-`$1") }
      Set-Content (Join-Path $dst $f) $t -Encoding UTF8 -NoNewline
    }
    foreach ($f in 'pr.json', 'surface-diff.json') {
      if (-not (Test-Path (Join-Path $Out "inputs/$f")) -and (Test-Path (Join-Path $d.FullName "inputs/$f"))) {
        New-Item -ItemType Directory -Force (Join-Path $Out 'inputs') | Out-Null; Copy-Item (Join-Path $d.FullName "inputs/$f") (Join-Path $Out "inputs/$f")
      }
    }
    $ok += "r$i"
  }
  Write-Status "usable reviews: $($ok.Count)"
  if ($ok.Count -eq 0) { Set-Output 'ok' 'false'; Set-Output 'model' 'false'; return }
  if ($ok.Count -eq 1) { Copy-Single (Join-Path $Out "in/$($ok[0])") 'only one review run finished'; Set-Output 'ok' 'true'; Set-Output 'model' 'false'; return }
  Copy-Item (Join-Path $PSScriptRoot 'review/merge-prompt.md') (Join-Path $Out 'merge-prompt.md') -Force
  Set-Output 'ok' 'true'; Set-Output 'model' 'true'
  return
}

# check
$good = (Test-Review $Out) -and (Read-Json (Join-Path $Out 'meta.json'))
if ($good) {
  $c = Get-Content (Join-Path $Out 'comment.md') -Raw
  $missing = @([regex]::Matches($c, '(?<![\w/.-])media/([A-Za-z0-9][A-Za-z0-9._-]*)') | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique | Where-Object { -not (Test-Path (Join-Path $Out "media/$_")) })
  if ($missing.Count) { Write-Status "merged comment names $($missing.Count) missing media file(s)" }
  $m = Read-Json (Join-Path $Out 'meta.json')
  $how = if ("$($m.merge.runs)" -eq '2') { "; both runs $($m.merge.findings_both), r1 only $($m.merge.findings_only_r1), r2 only $($m.merge.findings_only_r2)" } else { '; one review run' }
  Write-Status "merged: $(@($m.findings).Count) finding(s), $($m.blocking) blocking$how"
} else {
  $best = @(Get-ChildItem (Join-Path $Out 'in') -Directory -ErrorAction SilentlyContinue | Where-Object { Test-Review $_.FullName } |
      Sort-Object @{ e = { Get-EvidenceScore $_.FullName }; Descending = $true }, Name) | Select-Object -First 1
  if ($best) {
    Write-Status "merge output unusable; publishing $($best.Name) alone"
    Copy-Single $best.FullName 'the merge step failed; this is one review run'
  }
}
# Only a comment the publisher will accept counts; otherwise publish records a failed attempt (retried, then reported).
$good = Test-Review $Out
if (-not $good) { Write-Status 'no review in the required format' }
Set-Output 'ok' $(if ($good) { 'true' } else { 'false' })
Remove-Item (Join-Path $Out 'in'), (Join-Path $Out 'merge-prompt.md') -Recurse -Force -ErrorAction SilentlyContinue

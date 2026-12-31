# Pure decision logic for the WinApp Reviewer worker: eligibility, dedupe, FIFO queue, push-during-review,
# run bookkeeping and comment bodies. No I/O here (no gh, files or processes), so tests can drive it directly.
# State is a hashtable (JSON round-trips with ConvertFrom-Json -AsHashtable -DateKind String); times are ISO-8601 UTC.
Set-StrictMode -Version 3.0

$script:ModeRank = @{ static = 1; full = 2 }
$script:Marker = '<!-- winapp-reviewer'

function Get-Utc($v) {
  if ($v -is [datetime]) { return $v.ToUniversalTime() }
  [datetime]::Parse([string]$v, [cultureinfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind).ToUniversalTime()
}
function Format-Utc([datetime]$d) { $d.ToUniversalTime().ToString('o') }
function Get-Short([string]$sha) { if ($sha) { $sha.Substring(0, [math]::Min(7, $sha.Length)) } else { '' } }

function New-WorkerState { [ordered]@{ version = 1; runSeq = 0; outboxSeq = 0; prs = [ordered]@{}; queue = @(); running = @() } }

# Restores array-ness after a JSON round-trip (empty/single arrays).
function Repair-WorkerState($s) {
  if (-not $s) { return New-WorkerState }
  $s.queue = @($s.queue | Where-Object { $_ })
  $s.running = @($s.running | Where-Object { $_ })
  if (-not $s.prs) { $s.prs = [ordered]@{} }
  foreach ($k in @($s.prs.Keys)) {
    $s.prs[$k].reviews = @($s.prs[$k].reviews | Where-Object { $_ })
    if ($s.prs[$k].Contains('findings')) { $s.prs[$k].findings = @($s.prs[$k].findings | Where-Object { $_ }) }
  }
  $s
}

function Get-PrRecord($state, [int]$n) {
  $k = [string]$n
  if (-not $state.prs.Contains($k)) {
    $state.prs[$k] = [ordered]@{ number = $n; title = ''; author = ''; url = ''; headSha = $null; ciMode = $null; ciReason = ''
      open = $true; draft = $false; noticedAt = $null; queuedAt = $null; priority = $false; progress = $null; reviews = @(); attempts = [ordered]@{} }
  }
  $state.prs[$k]
}

# --- Eligibility -------------------------------------------------------------------------------------------------

# Picks the head's "Build and Package" run from /actions/runs?head_sha=... (newest pull_request run wins).
function Select-CiRun($runs) {
  $c = @($runs | Where-Object { $_ -and ("$($_.path)" -like '*build-package.yml*' -or $_.name -eq 'Build and Package') })
  if (-not $c) { return $null }
  $p = @($c | Where-Object { $_.event -in 'pull_request', 'pull_request_target' })
  if ($p) { $c = $p }
  $c | Sort-Object { Get-Utc $_.created_at } -Descending | Select-Object -First 1
}

# wait   = no run yet, or still running: don't review yet.
# full   = CI actually ran for this head (green, failed or timed out): a maintainer approved it, so live testing is allowed.
# static = completed without running the PR (action_required = not approved; cancelled, skipped, ...): code-only review.
function Get-CiMode($run) {
  if (-not $run) { return 'wait' }
  if ($run.status -ne 'completed') { return 'wait' }
  if ($run.conclusion -in 'success', 'failure', 'timed_out') { return 'full' }
  'static'
}

function Get-CiReason($run, [string]$sha) {
  if (-not $run) { return "no Build and Package run for $(Get-Short $sha) yet" }
  $c = if ($run.conclusion) { "$($run.status)/$($run.conclusion)" } else { $run.status }
  $why = switch (Get-CiMode $run) {
    'wait' { 'CI not finished' }
    'full' { if ($run.conclusion -eq 'success') { 'CI green' } else { 'CI ran but failed (approved run; review must mention the failure)' } }
    'static' { if ($run.conclusion -eq 'action_required') { 'CI not approved to run (action_required): code-only review' } else { "CI didn't run the PR ($($run.conclusion)): code-only review" } }
  }
  "run $($run.id) $c - $why"
}

# The BEFORE side's build: the newest successful "Build and Package" run of a push to main in $Repo itself. The API's
# ?branch=main filter matches the head branch NAME, so a fork PR opened from the fork's own main also matches it
# (event pull_request, head repository the fork); those runs are PR code and never count as main.
function Select-MainBuildRun($runs, [string]$Repo) {
  @($runs | Where-Object { $_ -and $_.event -eq 'push' -and "$($_.head_branch)" -eq 'main' -and $_.conclusion -eq 'success' -and
      $_.head_repository -and "$($_.head_repository.full_name)" -eq $Repo }) |
    Sort-Object { Get-Utc $_.created_at } -Descending | Select-Object -First 1
}

# What the review may do with the PR's CI build. $ReviewMode: the poller's mode; $PrRun: the head's Build and Package
# run (or $null); $HasExe: the PR's portable winapp.exe was actually downloaded. A run that passed without building
# anything (docs-only PRs skip the build lanes) is a code-only review, with the reason given.
function Get-ReviewEligibility([string]$ReviewMode, $PrRun, [bool]$HasExe) {
  $static = 'STATIC ONLY: no approved CI build exists for this head. Do not run PR code; review the code only.'
  if ($ReviewMode -ne 'full' -or -not $PrRun -or $PrRun.status -ne 'completed' -or $PrRun.conclusion -notin 'success', 'failure', 'timed_out') { return $static }
  if (-not $HasExe) { return 'STATIC ONLY: CI ran for this head but produced no CLI build to test (for example, a docs-only change skips the build). Do not run PR code; review the code only, and say in the comment that there was no build to test live.' }
  if ($PrRun.conclusion -eq 'success') { return 'FULL: CI passed for this head (maintainer-approved run). Live testing of the PR build is allowed.' }
  'FULL (CI failed): CI ran for this head, so a maintainer approved running it, but it failed. Live testing is allowed; the verdict must mention the CI failure.'
}

# --- Dedupe ------------------------------------------------------------------------------------------------------

# A head counts as reviewed when a finished (or given-up) review exists at that SHA in the same or a stronger mode.
# Static -> full on the same SHA (CI approved after a code-only review) is allowed once, so the live test still happens.
function Test-AlreadyReviewed($pr, [string]$sha, [string]$mode) {
  foreach ($r in @($pr.reviews)) {
    if ($r.sha -eq $sha -and $r.status -in 'done', 'gave-up' -and $script:ModeRank[$r.mode] -ge $script:ModeRank[$mode]) { return $true }
  }
  $false
}
function Get-LastDoneReview($pr) { @($pr.reviews | Where-Object { $_.status -eq 'done' }) | Select-Object -Last 1 }

# Forced rerun of a head that was already reviewed (e.g. after reviewer changes): the old reviews at that SHA stop
# counting (status 'replaced'), so it's queued as if new, and their comments are remembered for replacement after
# the new review posts. Returns the comment IDs to replace.
function Reset-ForRerun($state, [int]$n, [string]$sha) {
  $pr = Get-PrRecord $state $n
  if (-not $pr.Contains('replaceComments')) { $pr.replaceComments = @() }
  $ids = @()
  foreach ($r in @($pr.reviews)) {
    if ($r.sha -eq $sha -and $r.status -in 'done', 'gave-up') { $r.status = 'replaced'; if ($r.commentId) { $ids += [string]$r.commentId } }
  }
  if ($pr.attempts.Contains($sha)) { $pr.attempts.Remove($sha) }
  # The rerun numbers its findings afresh, so the old ones (records and comments) and the old finals' ratings go too.
  if ($pr.Contains('findings')) {
    $ids += @($pr.findings | Where-Object { $_.commentId -and "$($_.commentId)" -notlike 'dry-*' } | ForEach-Object { [string]$_.commentId })
    $pr.findings = @()
  }
  $ids = @(@($ids) + @(Get-FinalIds $pr) | Select-Object -Unique); $pr.finals = @(); $pr.carry = $null
  $pr.replaceComments = @(@($pr.replaceComments) + $ids | Select-Object -Unique)
  $ids
}

# Final comments (reviews, re-checks, errors) posted under the current finding numbering, oldest first.
function Get-FinalIds($pr) {
  if ($pr.Contains('finals') -and $null -ne $pr.finals) { return @($pr.finals | ForEach-Object { [string]$_ }) }
  @($pr.reviews | Where-Object { $_.status -in 'done', 'gave-up' -and $_.commentId -and "$($_.commentId)" -notlike 'dry-*' } | ForEach-Object { [string]$_.commentId })
}

# The verdict the comment header claims, in one of the prompt's three exact forms:
#   "✅ No blocking findings" -> clean, 0;  "⚠️ N blocking finding(s)" -> blocking, N;  "⛔ Blocked: …" -> blocked.
# Anything else (a missing emoji selector, "One blocking finding", …) is $null: never read as clean.
function Get-VerdictClaim([string]$md) {
  $m = [regex]::Match("$md", '(?m)^### 🤖 AI (?:review|re-check) · (.+)$')
  if (-not $m.Success) { return $null }
  $t = $m.Groups[1].Value.Trim()
  if ($t -cmatch '^✅ No blocking findings$') { return @{ kind = 'clean'; n = 0; text = $t } }
  if ($t -cmatch "^\u26A0\uFE0F ([1-9]\d{0,2}) blocking findings?$") { return @{ kind = 'blocking'; n = [int]$Matches[1]; text = $t } }
  if ($t -cmatch '^⛔ Blocked\b') { return @{ kind = 'blocked'; n = $null; text = $t } }
  $null
}

# The review's own findings, as publish uses them: meta.json's list, or (without one) read back from comment.md.
function Get-ReviewFindings([string]$md, $meta) {
  if ($meta -is [Collections.IDictionary] -and $meta.Contains('findings') -and @($meta.findings).Count) { return @($meta.findings | Where-Object { $_ -is [Collections.IDictionary] }) }
  @(Get-FindingsFromComment $md)
}

# Why a review's verdict can't be trusted, or $null: the header must be one of the exact forms, and its count must
# equal the blocking findings the review itself lists. A mismatch is a malformed report (retried, then reported).
function Get-VerdictError([string]$md, $findings) {
  $v = Get-VerdictClaim $md
  if (-not $v) { return 'the verdict header is not "✅ No blocking findings", "⚠️ N blocking finding(s)" or "⛔ Blocked: …"' }
  if ($v.kind -eq 'blocked') { return $null }
  $claimed = @($findings | Where-Object { $_ -is [Collections.IDictionary] -and "$($_['severity'])".ToLowerInvariant() -in 'blocking', 'critical', 'high' }).Count
  if ($v.n -ne $claimed) { return "the verdict header says $($v.n) blocking but the review lists $claimed" }
  $null
}

# --- Daily cap ---------------------------------------------------------------------------------------------------

# Whether a finished run reviewed anything, from its /jobs listing: its "review N" job started the Copilot "Review"
# step. Runs that stopped at begin (already reviewed, duplicate), failed health or setup, or were cancelled before the
# review started don't count toward the daily cap.
function Test-RunReviewed($jobs) {
  foreach ($j in @($jobs | Where-Object { $_ -and "$($_.name)" -match '^review\b' })) {
    foreach ($s in @($j.steps | Where-Object { $_ -and "$($_.name)" -eq 'Review' })) {
      if ($s.status -in 'in_progress', 'completed' -and $s.conclusion -ne 'skipped') { return $true }
    }
  }
  $false
}

# Runs of one kind that count toward its cap. Runs still in flight count (they are about to review). Finished runs are
# checked with $GetJobs (run id -> jobs) only when the plain count reaches the cap, to keep API calls low.
function Measure-CappedRuns($runs, [int]$Cap, [scriptblock]$GetJobs) {
  $runs = @($runs | Where-Object { $_ })
  if ($runs.Count -lt $Cap) { return $runs.Count }
  @($runs | Where-Object { $_.status -ne 'completed' -or (Test-RunReviewed (& $GetJobs $_.id)) }).Count
}
# --- Push during a review ----------------------------------------------------------------------------------------

function Get-PushDecision($run, [string]$headSha, [datetime]$now, [int]$CancelWindowMinutes = 5) {
  if ($run.sha -eq $headSha -or $run.supersededBy -eq $headSha) { return 'none' }
  if (($now - (Get-Utc $run.startedAt)).TotalMinutes -lt $CancelWindowMinutes) { 'cancel-restart' } else { 'finish-then-delta' }
}

# --- Queue -------------------------------------------------------------------------------------------------------

# One waiting entry per PR. A newer push replaces the entry but keeps its place (pr.queuedAt survives restarts/cancels).
function Set-QueueEntry($state, $pr, [string]$sha, [string]$mode, [datetime]$now) {
  if (-not $pr.queuedAt) { $pr.queuedAt = Format-Utc $now }
  $old = @($state.queue | Where-Object { $_.pr -eq $pr.number }) | Select-Object -First 1
  $entry = [ordered]@{ pr = $pr.number; sha = $sha; mode = $mode; enqueuedAt = $pr.queuedAt; priority = [bool]$pr.priority }
  $state.queue = @(@($state.queue | Where-Object { $_.pr -ne $pr.number }) + $entry)
  if (-not $old) { 'added' } elseif ($old.sha -ne $sha -or $old.mode -ne $mode) { 'replaced' } else { 'unchanged' }
}
function Remove-QueueEntry($state, [int]$n) { $state.queue = @($state.queue | Where-Object { $_.pr -ne $n }) }

function Get-QueueOrder($state) {
  , @($state.queue | Sort-Object @{ e = { -not $_.priority } }, @{ e = { Get-Utc $_.enqueuedAt } }, @{ e = { $_.pr } })
}

# FIFO (priority entries first), at most $MaxParallel running, never two runs for the same PR.
function Select-RunsToStart($state, [int]$MaxParallel = 4) {
  $free = $MaxParallel - @($state.running).Count
  $busy = [Collections.Generic.HashSet[int]]::new()
  foreach ($r in @($state.running)) { [void]$busy.Add([int]$r.pr) }
  $pick = [Collections.Generic.List[object]]::new()
  $order = Get-QueueOrder $state
  foreach ($e in $order) {
    if ($pick.Count -ge $free) { break }
    if ($busy.Add([int]$e.pr)) { $pick.Add($e) }
  }
  , $pick.ToArray()
}

# --- Observations ------------------------------------------------------------------------------------------------

function Get-ActiveRun($state, [int]$n) { @($state.running | Where-Object { $_.pr -eq $n -and -not $_.cancelRequested }) | Select-Object -First 1 }

# Applies one open PR as seen on GitHub. $obs: number, title, author, url, isDraft, headSha, ciMode, ciReason.
# Returns @{ decision; reason; intents } where intents are cancels the caller must carry out.
function Update-FromObservation($state, $obs, [datetime]$now, [int]$CancelWindowMinutes = 5) {
  $pr = Get-PrRecord $state $obs.number
  $pr.title = $obs.title; $pr.author = $obs.author; $pr.url = $obs.url
  $pr.headSha = $obs.headSha; $pr.ciMode = $obs.ciMode; $pr.ciReason = $obs.ciReason; $pr.open = $true; $pr.draft = [bool]$obs.isDraft
  $intents = @()
  $run = Get-ActiveRun $state $pr.number
  $pr.labeled = $obs.Contains('labeled') ? [bool]$obs.labeled : $true

  if ($obs.isDraft) {
    Remove-QueueEntry $state $pr.number; $pr.queuedAt = $null
    if ($run) { $run.cancelRequested = $true; $intents += @{ type = 'cancel'; runId = $run.runId; reason = 'PR became a draft' } }
    return @{ decision = 'skip'; reason = 'draft'; intents = $intents }
  }
  # Opt-in label: without it, nothing is queued and no progress comment is shown. A review already running finishes.
  if (-not $pr.labeled) {
    Remove-QueueEntry $state $pr.number; $pr.queuedAt = $null; $pr.priority = $false
    if ($run) { return @{ decision = 'running'; reason = "no review label any more; the running review of $(Get-Short $run.sha) finishes, nothing new is queued"; intents = $intents } }
    return @{ decision = 'skip'; reason = 'no review label'; intents = $intents }
  }
  if (-not $pr.noticedAt) { $pr.noticedAt = Format-Utc $now }

  $note = ''
  if ($run) {
    switch (Get-PushDecision $run $obs.headSha $now $CancelWindowMinutes) {
      'cancel-restart' {
        $run.cancelRequested = $true
        $intents += @{ type = 'cancel'; runId = $run.runId; reason = "new push $(Get-Short $obs.headSha) within $CancelWindowMinutes min of start" }
        $note = "cancelled review of $(Get-Short $run.sha) (push within $CancelWindowMinutes min); "
        $run = $null
      }
      'finish-then-delta' {
        $run.supersededBy = $obs.headSha; $pr.priority = $true
        $note = "review of $(Get-Short $run.sha) continues (push after $CancelWindowMinutes min), re-check queued next; "
      }
    }
  }

  if ($obs.ciMode -eq 'wait') {
    Remove-QueueEntry $state $pr.number
    return @{ decision = 'wait'; reason = "$note$($obs.ciReason)"; intents = $intents }
  }
  if (Test-AlreadyReviewed $pr $obs.headSha $obs.ciMode) {
    Remove-QueueEntry $state $pr.number
    $last = @($pr.reviews | Where-Object { $_.sha -eq $obs.headSha -and $_.status -in 'done', 'gave-up' }) | Select-Object -Last 1
    return @{ decision = 'skip'; reason = "$note$(Get-Short $obs.headSha) already reviewed ($($last.kind)/$($last.mode), $($last.status))"; intents = $intents }
  }
  if ($run -and $run.sha -eq $obs.headSha -and $script:ModeRank[$run.mode] -ge $script:ModeRank[$obs.ciMode]) {
    Remove-QueueEntry $state $pr.number
    return @{ decision = 'running'; reason = "$note$($run.kind) review of $(Get-Short $run.sha) in progress"; intents = $intents }
  }
  $what = Set-QueueEntry $state $pr $obs.headSha $obs.ciMode $now
  $kind = if ($run -or (Get-LastDoneReview $pr)) { 'delta' } else { 'full' }
  @{ decision = 'queue'; reason = "$note$kind review, $($obs.ciMode) mode ($what): $($obs.ciReason)"; intents = $intents }
}

# Tracked PRs that are no longer open: drop from queue, cancel any run.
function Update-Closed($state, [int[]]$openNumbers) {
  $intents = @()
  foreach ($pr in @($state.prs.Values)) {
    if (-not $pr.open -or $pr.number -in $openNumbers) { continue }
    $pr.open = $false; $pr.queuedAt = $null; Remove-QueueEntry $state $pr.number
    foreach ($r in @($state.running | Where-Object { $_.pr -eq $pr.number -and -not $_.cancelRequested })) {
      $r.cancelRequested = $true; $intents += @{ type = 'cancel'; runId = $r.runId; reason = 'PR closed or merged' }
    }
  }
  $intents
}

# A status run shows what the poll saw when it listed the runs ($Snapshot, UTC). If a review of this PR finished after
# that, its final comment and label are newer than the poll's view, and the status run would put back a stale banner or
# label: skip it (the next poll shows the current state).
function Test-StatusRunStale($pr, [string]$Snapshot) {
  if (-not $Snapshot) { return $false }
  $t = Get-Utc $Snapshot
  @($pr.reviews | Where-Object { $_ -and $_.finishedAt -and (Get-Utc $_.finishedAt) -gt $t }).Count -gt 0
}

# The Actions poller's rules on top of Update-FromObservation ($Result), which assumes at most one run per PR. On
# Actions a PR can have several runs in flight (one running, one queued):
#   - a draft PR cancels every one of them, not only the first;
#   - nothing new is dispatched while an uncancelled review still runs: a push after the cancel window lets it finish
#     and queues a re-check (WorkerCore's finish-then-delta), which the poll after it finishes dispatches.
# Returns @{ intents; dispatch }.
function Resolve-PollDecision($state, [int]$Pr, $Result, [bool]$IsDraft) {
  $intents = @($Result.intents | Where-Object { $_ })
  if ($IsDraft) {
    foreach ($r in @($state.running | Where-Object { $_.pr -eq $Pr -and -not $_.cancelRequested })) {
      $r.cancelRequested = $true; $intents += @{ type = 'cancel'; runId = $r.runId; reason = 'PR became a draft' }
    }
  }
  $busy = @($state.running | Where-Object { $_.pr -eq $Pr -and -not $_.cancelRequested }).Count -gt 0
  @{ intents = $intents; dispatch = ($Result.decision -eq 'queue' -and -not $busy) }
}

# --- Runs --------------------------------------------------------------------------------------------------------

function Get-VmPrefix([int]$pr, [int]$seq) { "rv-pr$pr-r$seq-" }

# Only names that start with this run's own prefix; refuses anything that isn't a reviewer prefix.
function Select-RunVms([string[]]$names, [string]$prefix) {
  if ($prefix -notmatch '^rv-pr\d+-r\d+-$') { throw "refusing unsafe VM prefix '$prefix'" }
  @($names | Where-Object { $_ -and $_.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) })
}

function Start-RunRecord($state, $entry, [datetime]$now) {
  $pr = Get-PrRecord $state $entry.pr
  $state.runSeq++
  $prev = Get-LastDoneReview $pr
  $run = [ordered]@{
    runId = "pr$($entry.pr)-$(Get-Short $entry.sha)-r$($state.runSeq)"; pr = [int]$entry.pr; sha = $entry.sha; mode = $entry.mode
    kind = if ($prev) { 'delta' } else { 'full' }; prevSha = if ($prev) { $prev.sha } else { $null }; prevRunDir = if ($prev) { $prev.runDir } else { $null }
    vmPrefix = Get-VmPrefix $entry.pr $state.runSeq; startedAt = Format-Utc $now; pid = $null; procStart = $null; runDir = $null
    supersededBy = $null; cancelRequested = $false
  }
  Remove-QueueEntry $state $entry.pr
  $pr.priority = $false
  $state.running = @(@($state.running) + $run)
  $run
}

# Was this run broken by host tooling rather than by the review? $stdout/$metaText are the run's stdout.txt and
# meta.json text; $vmlabUp is whether vmlab answers now. A run that failed while vmlab is down, or one whose agent hit
# the vmlab outage and therefore couldn't do the live test it was allowed to do, counts as infra.
function Test-InfraOutage([string]$outcome, [string]$mode, [string]$stdout, [string]$metaText, [bool]$vmlabUp) {
  $marker = "vmlab service isn't running|vmlab (host )?service (stopped|was stopped|is stopped|went down)"
  $hit = "$stdout`n$metaText" -match $marker
  $meta = try { $metaText | ConvertFrom-Json } catch { $null }
  if ($meta -and $meta.PSObject.Properties['infra_error'] -and "$($meta.infra_error)".Trim()) { $hit = $true }
  if ($outcome -eq 'failure') { return (-not $vmlabUp) -or $hit }
  if ($outcome -ne 'success' -or $mode -ne 'full' -or -not $hit) { return $false }
  -not $meta -or $meta.live_test -ne 'done' -or -not $meta.video_recorded
}

# outcome: success | failure | cancelled | infra. Returns @{ post = 'review'|'error'|$null; stale; gaveUp; record }.
# infra = the host's tooling failed (e.g. vmlab service down), not the review: no retry is spent, nothing is posted,
# and the PR keeps its queue place so the next tick reruns it.
function Complete-Run($state, $run, [string]$outcome, [datetime]$now, [int]$MaxAttempts = 2, [string]$detail = '') {
  $pr = Get-PrRecord $state $run.pr
  $state.running = @($state.running | Where-Object { $_.runId -ne $run.runId })
  $stale = [bool]($run.supersededBy -or ($pr.headSha -and $pr.headSha -ne $run.sha))
  $rec = [ordered]@{ runId = $run.runId; sha = $run.sha; kind = $run.kind; mode = $run.mode; status = $outcome; startedAt = $run.startedAt
    finishedAt = Format-Utc $now; runDir = $run.runDir; prevSha = $run.prevSha; supersededBy = $run.supersededBy; detail = $detail; commentId = $null }
  $post = $null; $gaveUp = $false
  switch ($outcome) {
    'success' { $rec.status = 'done'; $post = 'review'; $pr.queuedAt = $null; if ($stale -and $pr.labeled -ne $false) { $pr.priority = $true } }
    'failure' {
      $n = [int]($pr.attempts[$run.sha] ?? 0) + 1; $pr.attempts[$run.sha] = $n
      $rec.status = 'failed'
      if ($n -ge $MaxAttempts) { $gaveUp = $true; $rec.status = 'gave-up'; $post = 'error'; $pr.queuedAt = $null }
    }
    'cancelled' { }
    'infra' { $rec.status = 'infra' }
  }
  $pr.reviews = @(@($pr.reviews) + $rec)
  @{ post = $post; stale = $stale; gaveUp = $gaveUp; record = $rec }
}

# --- Comment bodies ----------------------------------------------------------------------------------------------

function Get-ProgressBody($state, $pr) {
  if (-not $pr.open -or $pr.draft) { return $null }
  $hdr = "<!-- winapp-reviewer:progress -->`n"
  $foot = "`n`n<sub>AI review in progress · this comment is replaced by the review when it's done · maintainers decide</sub>"
  $run = Get-ActiveRun $state $pr.number
  if (-not $run -and $pr.labeled -eq $false) { return $null }
  $approve = if ("$($pr.ciReason)" -match 'action_required') { "`n`n$script:CiApprovalNote" } else { '' }
  if ($run) {
    $t = (Get-Utc $run.startedAt).ToString('HH:mm') + ' UTC'
    if ($run.kind -eq 'delta') { return "$hdr### 🤖 AI review · 🔁 Re-checking`n`nQuick re-check of ``$(Get-Short $run.sha)`` (changes since ``$(Get-Short $run.prevSha)``), started $t. Usually a few minutes.$(if ($run.mode -eq 'static') { $approve })$foot" }
    if ($run.mode -eq 'static' -and $approve) { return "$hdr### 🤖 AI review · 🔍 Reviewing`n`nReviewing ``$(Get-Short $run.sha)``, started $t.$approve$foot" }
    $how = if ($run.mode -eq 'full') { 'code review plus a live before → after test on a throwaway VM' } else { "code only: CI didn't run this PR, so no PR code is run" }
    return "$hdr### 🤖 AI review · 🔍 Reviewing`n`nReviewing ``$(Get-Short $run.sha)`` ($how), started $t. Usually 20–40 minutes.$foot"
  }
  $q = @($state.queue | Where-Object { $_.pr -eq $pr.number }) | Select-Object -First 1
  if ($q) {
    if (Get-LastDoneReview $pr) { return "$hdr### 🤖 AI review · 🕒 Queued`n`nNew push ``$(Get-Short $q.sha)``: queued for a quick re-check against the previous review.$(if ($q.mode -eq 'static') { $approve })$foot" }
    if ($q.mode -eq 'static' -and $approve) { return "$hdr### 🤖 AI review · 🕒 Queued`n`n``$(Get-Short $q.sha)`` is in line for review.$approve$foot" }
    $how = if ($q.mode -eq 'full') { 'CI finished, so this will be a full review with a live test' } else { "CI didn't run this PR, so this will be a code-only review" }
    return "$hdr### 🤖 AI review · 🕒 Queued`n`n``$(Get-Short $q.sha)`` is in line for review ($how).$foot"
  }
  if ($pr.ciMode -eq 'wait' -and -not (Test-AlreadyReviewed $pr $pr.headSha 'full')) {
    return "$hdr### 🤖 AI review · ⏳ Waiting for CI`n`nI'll review ``$(Get-Short $pr.headSha)`` once the **Build and Package** CI run finishes for it.$foot"
  }
  $null
}

function Format-FinalComment([string]$body, $run, [string]$currentHead, [bool]$RecheckQueued = $true) {
  if ($body -notmatch [regex]::Escape($script:Marker)) { $body = "<!-- winapp-reviewer v1 -->`n$body" }
  $newer = if ($run.supersededBy) { $run.supersededBy } elseif ($currentHead -and $currentHead -ne $run.sha) { $currentHead } else { $null }
  if (-not $newer) { return $body }
  $then = if ($RecheckQueued) { 'a quick re-check of it is queued.' } else { "it wasn't re-checked." }
  $note = "> ℹ️ This review is for ``$(Get-Short $run.sha)``. A newer push (``$(Get-Short $newer)``) arrived while it ran; $then"
  $lines = [Collections.Generic.List[string]]::new([string[]]($body -split "`r?`n"))
  $i = $lines.FindIndex([Predicate[string]] { param($l) $l -match '^#{2,4} ' })
  if ($i -lt 0) { $i = 0 }
  $lines.Insert($i + 1, ''); $lines.Insert($i + 2, $note); $lines.Insert($i + 3, '')
  $lines -join "`n"
}

# Rewrites the comment's media references to hosted URLs. Only `media/<file>.<ext>` references are touched:
# a video path alone on its line becomes the bare URL (GitHub shows a player), an image's ![alt](media/x.png)
# keeps its alt text. $Resolve gets the file name and returns a URL, or $null when it can't (then a short note
# replaces the reference, so no local path is ever posted). Anything else in the body is left alone.
function Update-MediaRefs([string]$body, [scriptblock]$Resolve) {
  $ok = '^[A-Za-z0-9][A-Za-z0-9._-]*\.(mp4|webm|mov|png|jpe?g|gif)$'
  $cache = @{}
  $get = { param($name) if (-not $cache.Contains($name)) { $cache[$name] = if ($name -match $ok -and $name -notmatch '\.\.') { & $Resolve $name } else { $null } }; $cache[$name] }
  $out = foreach ($line in ($body -split "`r?`n")) {
    if ($line -match '^\s*media/([^\s/\\]+\.(mp4|webm|mov))\s*$') {
      $u = & $get $Matches[1]
      if ($u) { $u } else { "🎞️ ``$($Matches[1])`` (video not available)" }
    } else {
      [regex]::Replace($line, '!\[([^\]]*)\]\(media/([^)\s/\\]+)\)', {
          param($m) $u = & $get $m.Groups[2].Value
          if ($u) { "![$($m.Groups[1].Value)]($u)" } else { "_($($m.Groups[1].Value): image not available)_" } })
    }
  }
  $out -join "`n"
}

function Get-ErrorComment($run, [int]$attempts) {
  "<!-- winapp-reviewer v1 -->`n### 🤖 AI review · ⛔ Not reviewed`n**Next →** A maintainer can re-run with ``/winapp-review``. Until then, treat this PR as not checked by the AI.`n`n" +
  "The reviewer couldn't finish on ``$(Get-Short $run.sha)`` after $attempts attempt(s). This is a reviewer problem, not a finding about the PR.`n`n" +
  "<sub>AI-generated, maintainers decide</sub>"
}

# Defuses every @mention, #N / owner/repo#N reference and PR/issue URL in a copied comment, so it notifies nobody and
# adds no cross-reference events (not used in live mode). A zero-width space breaks the auto-link and leaves the
# text readable. Code fences (Mermaid) are left alone; blob links to files are fine and stay.
function ConvertTo-ShadowBody([string]$body) {
  $z = [char]0x200B
  $inFence = $false
  $out = foreach ($line in ($body -split "`r?`n")) {
    if ($line -match '^\s*(```|~~~)') { $inFence = -not $inFence; $line; continue }
    if ($inFence) { $line; continue }
    $l = [regex]::Replace($line, '\[([^\]]*)\]\((https://github\.com/[^)\s]+/(?:pull|issues)/\d+[^)\s]*)\)', { param($m) "$($m.Groups[1].Value) (``$($m.Groups[2].Value)``)" })
    $l = [regex]::Replace($l, '(?<![`(])https://github\.com/[^\s)]+/(?:pull|issues)/\d+[^\s)]*', { param($m) "``$($m.Value)``" })
    $l = [regex]::Replace($l, '\b([\w.-]+/[\w.-]+)#(\d+)\b', "`$1#$z`$2")
    $l = [regex]::Replace($l, '(?<![\w/&#`])#(\d+)\b', "#$z`$1")
    [regex]::Replace($l, '(?<![\w`/.@])@([A-Za-z0-9][A-Za-z0-9-]{0,38})\b', "@$z`$1")
  }
  $out -join "`n"
}

# Short memory for a delta run: previous SHA, verdict, findings and what was tested.
function New-MemoryText($prevRecord, [string]$commentMd, $tested, $meta, $openFindings, $carry = $null) {
  $sb = [Text.StringBuilder]::new()
  [void]$sb.AppendLine("# Memory from the previous review")
  [void]$sb.AppendLine("- Previous head: ``$($prevRecord.sha)`` ($($prevRecord.kind) review, $($prevRecord.mode) mode, finished $($prevRecord.finishedAt))")
  if ($meta) { [void]$sb.AppendLine("- Verdict: $($meta.verdict) · blocking $($meta.blocking) · non-blocking $($meta.nonBlocking) · live test $($meta.live_test)") }
  if ($commentMd -match '(?s)#### Findings\s*(.*?)(?=\n#### |\z)') { [void]$sb.AppendLine("`n## Findings (as posted)`n$($Matches[1].Trim())") }
  if (@($openFindings).Count) {
    [void]$sb.AppendLine("`n## Open findings (use these ids in previous_findings_status and previous_id)")
    foreach ($f in @($openFindings)) { [void]$sb.AppendLine("- F$($f.n) · $($f.severity) · $($f.title)") }
  }
  if (-not ($carry -is [Collections.IDictionary])) { $carry = @{} }
  [void]$sb.AppendLine("`n## Sections in the current comment (the worker carries these into your comment unless you regenerate or drop them)")
  foreach ($k in $script:CarryKeys.Keys) {
    $e = @(if ($carry.Contains($k)) { $carry[$k] | Where-Object { $_ } }) | Select-Object -First 1
    $name = $script:CarryKeys[$k].heading -replace '^#### ', ''
    # Sections added to the layout after the earlier review: there is nothing to carry, so the re-check must write them.
    if (-not $e -and $k -eq 'surface') { [void]$sb.AppendLine("- ``$k``: $name · **missing: regenerate it** (required in every comment; there is nothing to carry)"); continue }
    if (-not $e) { continue }
    $gap = if ($k -eq 'code' -and "$($e.md)" -notmatch '\*\*How it works now\*\*') { ' · **has no How it works now bullets: regenerate this section**' } else { '' }
    [void]$sb.AppendLine("- ``$k``: $name (from ``$(Get-Short $e.sha)``)$gap")
  }
  if ($tested) {
    [void]$sb.AppendLine("`n## What was tested")
    foreach ($t in @($tested)) { [void]$sb.AppendLine("- $($t.check): exe $($t.exe), msix $($t.msix)") }
  }
  $sb.ToString()
}

# --- The one visible comment: carried sections and the status line -------------------------------------------------
# A final is split at its #### headings. The worker keeps the latest posted copy of each evidence section (media
# already uploaded), so a re-check that regenerates only part of it still shows the whole, current picture.
$script:CarryKeys = [ordered]@{
  surface = @{ heading = '#### Public surface'; from = 'From the review of'; why = "this push didn't change the public surface" }   # first: right after Findings
  user   = @{ heading = '#### What changed, for the user'; from = 'From the review of'; why = "this push didn't change what users see" }
  code   = @{ heading = '#### What changed in the code'; also = @('#### What changed, in one picture'); from = 'From the review of'; why = "this push didn't change the design" }   # 'in one picture': the layout before 2026-12-09
  videos = @{ heading = '#### Before → after'; from = 'Recorded on'; why = 'not re-recorded for this push' }
  tested = @{ heading = '#### Tested live'; from = 'Tested on'; why = 'not re-run for this push' }
}
$script:StatusOpen = '<!-- winapp-reviewer:status -->'; $script:StatusClose = '<!-- /winapp-reviewer:status -->'

function Get-SectionKey([string]$line) {
  foreach ($k in $script:CarryKeys.Keys) { foreach ($h in @($script:CarryKeys[$k].heading) + @(if ($script:CarryKeys[$k].Contains('also')) { $script:CarryKeys[$k].also })) { if ($line.StartsWith($h)) { return $k } } }
  if ($line -match '^#### ') { return "other:$line" }
  $null
}

# @{ head = text before the first ####; sections = [ordered] key -> text (heading included); keys = order; foot = footer }
function Split-CommentSections([string]$md) {
  $lines = @("$md" -split "`r?`n")
  $foot = ''
  $f = -1; for ($i = $lines.Count - 1; $i -ge 0; $i--) { if ($lines[$i] -like '<sub>Re-run*') { $f = $i; break } }
  if ($f -ge 0) { $foot = ($lines[$f..($lines.Count - 1)] -join "`n"); $lines = if ($f -gt 0) { $lines[0..($f - 1)] } else { @() } }
  $head = [Collections.Generic.List[string]]::new(); $sections = [ordered]@{}; $cur = $null; $buf = $null
  $inFence = $false
  foreach ($l in $lines) {
    if ($l -match '^\s*(```|~~~)') { $inFence = -not $inFence }
    $k = if ($inFence) { $null } else { Get-SectionKey $l }
    if ($k) {
      if ($cur) { $sections[$cur] = ($buf -join "`n").TrimEnd() }
      $cur = $k; while ($sections.Contains($cur)) { $cur += '+' }; $buf = [Collections.Generic.List[string]]::new()
    }
    if ($cur) { $buf.Add($l) } else { $head.Add($l) }
  }
  if ($cur) { $sections[$cur] = ($buf -join "`n").TrimEnd() }
  @{ head = ($head -join "`n").TrimEnd(); sections = $sections; foot = $foot }
}

function Join-CommentSections($parts) {
  $out = @($parts.head)
  foreach ($k in $parts.sections.Keys) { $out += ''; $out += $parts.sections[$k] }
  if ($parts.foot) { $out += ''; $out += $parts.foot }
  ($out -join "`n").Trim() + "`n"
}

# Renders carried entries (newest first): the first open with its source label, any older one folded below.
function Format-CarriedSection([string]$key, $entries, [string]$why, [string]$newText) {
  $d = $script:CarryKeys[$key]; $entries = @($entries)
  $parts = @()
  if ($newText) { $parts += $newText } else {
    $first = @("$($entries[0].md)" -split "`n")
    $label = "<sub>$($d.from) ``$(Get-Short $entries[0].sha)`` · $(if ($why) { $why } else { $d.why })</sub>"
    $parts += (@($first[0], $label) + @($first | Select-Object -Skip 1 | Where-Object { $_ -notmatch '^<sub>(From the review of|Recorded on|Tested on) `' })) -join "`n"
    $entries = @($entries | Select-Object -Skip 1)
  }
  foreach ($e in $entries) {
    $l = @("$($e.md)" -split "`n"); $title = ($l[0] -replace '^#### ', '').Trim()
    $parts += "`n<details><summary>Earlier: $title · ``$(Get-Short $e.sha)``$(if ($e.kind -eq 'full') { ' (full review)' })</summary>`n`n$((@($l | Select-Object -Skip 1) -join "`n").Trim())`n</details>"
  }
  ($parts -join "`n").TrimEnd()
}

# Merges the stored sections into a final. carry: @{ <key> = @(@{ md; sha; kind }) } (newest first). decisions: the
# re-check's meta.sections (<key> = @{ action = carry|regenerate|drop; why }). A full review starts the store afresh;
# a re-check keeps what it didn't regenerate. Videos and the tested table keep the newest plus the latest full-review
# copy (folded), so the original before → after recording never disappears. Returns @{ body; carry }.
function Merge-CarriedSections([string]$body, $carry, [string]$kind, [string]$sha, $decisions = @{}) {
  $p = Split-CommentSections $body
  $new = @{}
  if ($kind -ne 'delta') { $carry = @{} } elseif (-not $carry) { $carry = @{} }
  $get = { param($d, $k) if ($d -is [Collections.IDictionary] -and $d.Contains($k)) { $d[$k] } else { $null } }
  foreach ($k in $script:CarryKeys.Keys) {
    $old = @(& $get $carry $k | Where-Object { $_ })
    $dec = & $get $decisions $k; $act = "$(& $get $dec 'action')"; $why = & $get $dec 'why'
    $text = if ($p.sections.Contains($k)) { $p.sections[$k] } else { $null }
    if ($text) {
      $entry = @{ md = $text; sha = $sha; kind = $kind }
      $keep = @()
      if ($kind -eq 'delta' -and $k -in 'videos', 'tested' -and $act -ne 'replace') {
        $keep = @(@($old | Where-Object { $_.kind -eq 'full' }) | Select-Object -First 1)
        if (-not $keep.Count) { $keep = @($old | Select-Object -First 1) }
      }
      $new[$k] = @(@($entry) + $keep)
      if ($keep.Count) { $p.sections[$k] = Format-CarriedSection $k $keep $null $text }
    } elseif ($old.Count -and $act -ne 'drop') {
      $new[$k] = $old
      $p.sections[$k] = Format-CarriedSection $k $old $why $null
    }
  }
  # Canonical order: findings and anything else first, then the evidence sections.
  $ordered = [ordered]@{}
  foreach ($k in @($p.sections.Keys)) { if ($k -notin $script:CarryKeys.Keys) { $ordered[$k] = $p.sections[$k] } }
  foreach ($k in $script:CarryKeys.Keys) { if ($p.sections.Contains($k)) { $ordered[$k] = $p.sections[$k] } }
  $p.sections = $ordered
  @{ body = Join-CommentSections $p; carry = $new }
}

# Puts a status line at the top of a posted final (replacing any earlier one), or removes it when $line is empty.
function Set-StatusBlock([string]$body, [string]$line) {
  $b = [regex]::Replace("$body", "(?s)\n?$([regex]::Escape($script:StatusOpen)).*?$([regex]::Escape($script:StatusClose))\n?", "`n")
  $b = $b -replace '^\n', ''
  if (-not $line) { return $b }
  $block = "$script:StatusOpen`n> $line`n$script:StatusClose"
  $lines = [Collections.Generic.List[string]]::new([string[]]($b -split "`n"))
  $i = $lines.FindIndex([Predicate[string]] { param($l) $l -match '^#{2,4} ' })
  if ($i -lt 0) { $i = 0 }
  $lines.Insert($i, $block); $lines -join "`n"
}

# The one-line status for a PR that already has a posted final ($null when nothing is pending).
function Get-StatusLine($state, $pr) {
  if (-not $pr.open -or $pr.draft -or $pr.labeled -eq $false) { return $null }
  $approve = if ("$($pr.ciReason)" -match 'action_required') { ' A maintainer needs to approve its CI run for a live re-test.' } else { '' }
  $run = Get-ActiveRun $state $pr.number
  if ($run) {
    $what = if ($run.kind -eq 'delta') { "changes since ``$(Get-Short $run.prevSha)``" } else { 'full review' }
    return "🔁 **Re-checking ``$(Get-Short $run.sha)``** ($what), started $((Get-Utc $run.startedAt).ToString('HH:mm')) UTC. This comment is replaced when it's done.$(if ($run.mode -eq 'static') { $approve })"
  }
  $q = @($state.queue | Where-Object { $_.pr -eq $pr.number }) | Select-Object -First 1
  if ($q) { return "🕒 **New push ``$(Get-Short $q.sha)``:** queued for a re-check.$(if ($q.mode -eq 'static') { $approve })" }
  if ($pr.ciMode -eq 'wait' -and -not (Test-AlreadyReviewed $pr $pr.headSha 'full')) { return "⏳ **New push ``$(Get-Short $pr.headSha)``:** waiting for CI, then a quick re-check." }
  if ($pr.Contains('statusNote') -and $pr.statusNote -and $pr.statusNote.sha -eq $pr.headSha) { return $pr.statusNote.line }
  $null
}

# The final currently on show: the newest one posted that hasn't been collapsed.
function Get-VisibleFinal($pr) {
  $hidden = @(if ($pr.Contains('hidden')) { @($pr.hidden) })
  @(Get-FinalIds $pr | Where-Object { $_ -notin $hidden }) | Select-Object -Last 1
}

# --- Findings and ratings ------------------------------------------------------------------------------------------

$script:CiApprovalNote = "⏸️ Code-only review. A maintainer needs to approve this PR's CI run; then a full review with a live test runs automatically."

# Blocking rule: 🟠 only if reproduced live, or raised by one family and confirmed by a different one.
function Resolve-FindingSeverity($f) {
  $sev = "$($f.severity)".ToLowerInvariant()
  if ($sev -notin 'blocking', 'critical', 'high') { return @{ severity = $(if ($sev -eq 'needs-check') { 'needs-check' } else { 'minor' }); rule = 'none'; downgraded = $false } }
  if ($f.Contains('legacy') -and $f.legacy) { return @{ severity = 'blocking'; rule = 'as-posted'; downgraded = $false } }   # read back from an older comment: no confirmation data
  if ($f.Contains('reproduced_live') -and $f.reproduced_live -eq $true) { return @{ severity = 'blocking'; rule = 'reproduced-live'; downgraded = $false } }
  $raised = if ($f.Contains('raised_by')) { "$($f.raised_by)" } else { '' }
  $others = @(if ($f.Contains('confirmed_by')) { @($f.confirmed_by | Where-Object { $_ -and "$_" -ne $raised }) })
  if ($others.Count) { return @{ severity = 'blocking'; rule = 'cross-family'; downgraded = $false } }
  @{ severity = 'needs-check'; rule = 'none'; downgraded = $true }
}

# Fallback for reviews without meta.findings: read the findings back out of comment.md.
function Get-FindingsFromComment([string]$md) {
  $list = [Collections.Generic.List[object]]::new(); $inMinor = $false
  foreach ($line in ($md -split "`r?`n")) {
    $m = [regex]::Matches($line, '\]\((https://[^)\s]+)\)'); $link = if ($m.Count) { $m[$m.Count - 1].Groups[1].Value } else { $null }
    if ($line -match '^\*\*(🟠 Blocking|🟡 Needs a human check)\*\* · (.+?)(?: · (?:\[|`)|$)') {
      $list.Add([ordered]@{ title = $Matches[2].Trim(); severity = $(if ($Matches[1] -like '*Blocking') { 'blocking' } else { 'needs-check' }); link = $(if ($link) { $link } else { $null }) }); continue
    }
    if ($line -match '<summary>⚪ \d+ minor') { $inMinor = $true; continue }
    if ($inMinor -and $line -match '^</details>') { $inMinor = $false; continue }
    if ($inMinor -and $line -match '^- (.+)$') {
      $t = ($Matches[1] -replace '\*\*', '') -replace '\s*·?\s*\[[^\]]*\]\([^)]*\)\s*$', ''
      $t = ($t -split '(?<=[.!?])\s|\s·\s')[0].Trim().TrimEnd('.')
      if ($t.Length -gt 140) { $t = $t.Substring(0, 137) + '…' }
      $list.Add([ordered]@{ title = $t; severity = 'minor'; link = $(if ($link) { $link } else { $null }) })
    }
  }
  $i = 0; foreach ($f in $list) { $i++; $f.id = "F$i"; $f.legacy = $true }
  $list.ToArray()
}

# Enforces the blocking rule on comment.md: 🟠 findings that don't qualify become 🟡, and the verdict header is
# rewritten from the findings that still block. `blocking` (what the label and the AI review check use) comes from those
# validated findings, never from the header; "⛔ Blocked" counts at least 1.
function Repair-BlockingRule([string]$md, $findings) {
  $down = @(foreach ($f in @($findings | Where-Object { $_ -is [Collections.IDictionary] })) { if ((Resolve-FindingSeverity $f).downgraded) { "$($f['title'])" } })
  $lines = [Collections.Generic.List[string]]::new([string[]]($md -split "`r?`n"))
  foreach ($t in $down) {
    $i = $lines.FindIndex([Predicate[string]] { param($l) $l.StartsWith("**🟠 Blocking** · $t") })
    if ($i -ge 0) { $lines[$i] = $lines[$i].Replace('**🟠 Blocking**', '**🟡 Needs a human check**') }
  }
  $n = @($findings | Where-Object { $_ -is [Collections.IDictionary] -and (Resolve-FindingSeverity $_).severity -eq 'blocking' }).Count
  $v = Get-VerdictClaim $md
  $h = $lines.FindIndex([Predicate[string]] { param($l) $l -match '^### 🤖 AI (review|re-check) · ' })
  if ($v -and $v.kind -ne 'blocked' -and $h -ge 0 -and $lines[$h] -match '^(### 🤖 AI (?:review|re-check) · )') {
    $lines[$h] = $Matches[1] + $(if ($n) { "⚠️ $n blocking finding$(if ($n -ne 1) { 's' })" } else { '✅ No blocking findings' })
  }
  if ($v -and $v.kind -eq 'blocked') { $n = [math]::Max($n, 1) }
  @{ body = $lines -join "`n"; downgraded = $down; blocking = $n }
}

function Add-CiApprovalNote([string]$body, [string]$mode, [string]$ciReason, [string[]]$files = @()) {
  if ($mode -ne 'static' -or "$ciReason" -notmatch 'action_required') { return $body }
  $lines = [Collections.Generic.List[string]]::new([string[]]($body -split "`r?`n"))
  $n = $lines.FindIndex([Predicate[string]] { param($l) $l.Contains('approve this PR''s CI run') })
  if ($n -lt 0) {
    $i = $lines.FindIndex([Predicate[string]] { param($l) $l -like '<sub>Re*' })
    if ($i -lt 0) { $i = [math]::Max(0, $lines.FindIndex([Predicate[string]] { param($l) $l -match '^#{2,4} ' })) }
    $lines.Insert($i + 1, ''); $lines.Insert($i + 2, $script:CiApprovalNote); $n = $i + 2
  }
  if (-not ($lines | Where-Object { $_ -like '*Safe to approve CI?*' })) { $lines.Insert($n + 1, ''); $lines.Insert($n + 2, (Get-CiApprovalFallback $files)) }
  $lines -join "`n"
}

# Files whose change runs or shapes code on the CI runner beyond the product's own build and tests.
function Get-CiRiskFiles([string[]]$files) {
  $rx = '(?i)^\.github/|(^|/)scripts?/.*\.(ps1|psm1|sh|cmd|bat|js|mjs|py)$|\.(targets|props|proj|csproj|vcxproj|wixproj)$|(^|/)(Directory\.Build\.|Directory\.Packages\.|global\.json$|nuget\.config$|package\.json$|package-lock\.json$|\.npmrc$|build\.(ps1|sh|cmd)$)|\.(exe|dll|zip|nupkg|msix|msi|bin|so|dylib|jar)$'
  @($files | Where-Object { $_ -match $rx })
}

# Used when the review didn't write its own "Safe to approve CI?" line: a path-only check, labeled as such.
function Get-CiApprovalFallback([string[]]$files) {
  $risky = @(Get-CiRiskFiles $files)
  if ($risky.Count) {
    $list = ($risky | Select-Object -First 6 | ForEach-Object { "``$_``" }) -join ', '
    return "**Safe to approve CI?** ⚠️ Look before approving: this PR changes files that control what CI runs ($list$(if ($risky.Count -gt 6) { ', …' })). <sub>Path check only; the AI didn't assess this.</sub>"
  }
  "**Safe to approve CI?** ❔ No workflows, build scripts, project files or binaries changed (path check only; the AI didn't assess the code). The PR's own code and tests still run in CI."
}

# Turns one run's findings into finding records on the PR (numbered per PR across runs) and the comment actions to take.
# A finding with previous_id continues an earlier record (no new comment); previous_findings_status 'fixed' or
# 'no-longer-applies' marks that record fixed (edit its comment). Returns @(@{ action = 'create'|'edit'; record }).
function Update-FindingRecords($pr, $findings, $prevStatus, $run) {
  if (-not $pr.Contains('findings') -or $null -eq $pr.findings) { $pr.findings = @() }
  $byId = @{}; foreach ($r in @($pr.findings)) { $byId["F$($r.n)"] = $r }
  $actions = @()
  $get = { param($d, $k) if ($d -is [Collections.IDictionary] -and $d.Contains($k)) { $d[$k] } else { $null } }
  foreach ($f in @($findings | Where-Object { $_ -is [Collections.IDictionary] })) {
    $sev = Resolve-FindingSeverity $f
    $pid_ = & $get $f 'previous_id'
    if ($pid_ -and $byId.Contains("$pid_")) {
      $r = $byId["$pid_"]; $f['record_n'] = [int]$r.n
      if ($r.severity -ne $sev.severity) { $r.severity = $sev.severity; $r.rule = $sev.rule; if ($r.commentId) { $actions += @{ action = 'edit'; record = $r } } }
      continue
    }
    # Publishing the same run again (e.g. -Republish) reuses its records instead of numbering them anew.
    $same = @($pr.findings | Where-Object { $_.runId -eq $run.runId -and $_.title -eq "$(& $get $f 'title')" }) | Select-Object -First 1
    if ($same) { $f['record_n'] = [int]$same.n; continue }
    $n = 1 + (@($pr.findings | ForEach-Object { [int]$_.n }) + 0 | Measure-Object -Maximum).Maximum
    $fam = & $get $f 'raised_by'
    $r = [ordered]@{ n = $n; title = "$(& $get $f 'title')"; severity = $sev.severity; rule = $sev.rule; family = $(if ($fam) { "$fam" } else { 'unknown' })
      link = (& $get $f 'link'); sha = $run.sha; runId = $run.runId; commentId = $null; repo = $null; status = 'open'; fixedIn = $null }
    $pr.findings = @(@($pr.findings) + $r); $byId["F$n"] = $r; $f['record_n'] = $n
    $actions += @{ action = 'create'; record = $r }
  }
  foreach ($s in @($prevStatus | Where-Object { $_ -is [Collections.IDictionary] })) {
    $sid = & $get $s 'id'
    if (-not $sid -or -not $byId.Contains("$sid")) { continue }
    $r = $byId["$sid"]; $st = & $get $s 'status'
    if ($st -in 'fixed', 'no-longer-applies' -and $r.status -eq 'open') {
      $r.status = if ($st -eq 'fixed') { 'fixed' } else { 'gone' }; $r.fixedIn = $run.sha
      if ($r.commentId) { $actions += @{ action = 'edit'; record = $r } }
    }
  }
  $actions
}

# --- Ratings inside the review comment ---------------------------------------------------------------------------
# Each finding gets three task-list boxes keyed by its per-PR record number (stable across re-checks):
#   - [ ] 👍 useful <!-- wr-rate 3 up -->
# Maintainers tick them in place; score.ps1 reads them back. A finding in a table (re-check "Previous findings") can't
# hold a task list, so those go in one folded "Rate these findings" block instead.
$script:RateKinds = [ordered]@{ up = '👍 useful'; down = '👎 wrong or noise'; unsure = '😕 unsure' }
$script:RateNote = '<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>'

function Get-NormTitle([string]$s) { (($s -replace '<!--.*?-->|\*\*|`|\[[^\]]*\]\([^)]*\)', '') -replace '[^\p{L}\p{N} ]', ' ' -replace '\s+', ' ').Trim().ToLowerInvariant() }

function New-RatingLines([int]$n, [string]$indent, $checked) {
  foreach ($k in $script:RateKinds.Keys) { "$indent- [$(if ($k -in @($checked)) { 'x' } else { ' ' })] $($script:RateKinds[$k]) <!-- wr-rate $n $k -->" }
}

# findings: meta dicts with id, title and record_n (set by Update-FindingRecords). carry: @{ <n> = @('up', ...) }.
function Add-RatingBoxes([string]$md, $findings, $carry = @{}) {
  $lines = [Collections.Generic.List[string]]::new([string[]]($md -split "`r?`n"))
  $unplaced = @(); $placed = 0
  foreach ($f in @($findings | Where-Object { $_ -is [Collections.IDictionary] -and $_.Contains('record_n') })) {
    $n = [int]$f.record_n; $chk = @($carry["$n"])
    if ($lines | Where-Object { $_ -match "<!-- wr-rate $n up -->" }) { continue }
    $i = -1
    if ($f.Contains('id') -and $f.id) { $i = $lines.FindIndex([Predicate[string]] { param($l) $l.Contains("<!-- finding $($f.id) -->") -and -not $l.TrimStart().StartsWith('|') }) }
    if ($i -lt 0) {
      $t = Get-NormTitle "$($f.title)"; $key = $t.Substring(0, [math]::Min(40, $t.Length))
      if ($key) {
        $i = $lines.FindIndex([Predicate[string]] { param($l)
            $m = [regex]::Match($l, '^\s*(?:\*\*(?:🟠 Blocking|🟡 Needs a human check)\*\* · |[-*] )(.*)$')
            $m.Success -and (Get-NormTitle $m.Groups[1].Value).StartsWith($key) })
      }
    }
    if ($i -lt 0) { $unplaced += $f; continue }
    $bullet = [regex]::Match($lines[$i], '^(\s*)[-*] ')
    if ($bullet.Success) {
      $lines.InsertRange($i + 1, [string[]]@(New-RatingLines $n ($bullet.Groups[1].Value + '  ') $chk))
    } else {
      $j = $i + 1; while ($j -lt $lines.Count -and -not $lines[$j].Trim()) { $j++ }
      $at = $i + 1
      if ($j -lt $lines.Count -and $lines[$j].TrimStart().StartsWith('<details')) {
        $depth = 0
        for ($k = $j; $k -lt $lines.Count; $k++) {
          $depth += ([regex]::Matches($lines[$k], '<details')).Count - ([regex]::Matches($lines[$k], '</details>')).Count
          if ($depth -le 0) { $at = $k + 1; break }
        }
      }
      $lines.InsertRange($at, [string[]](@('') + @(New-RatingLines $n '' $chk) + @('')))
    }
    $placed++
  }
  if ($unplaced.Count) {
    $block = @('<details><summary>👍 👎 Rate these findings (maintainers)</summary>', '')
    foreach ($f in $unplaced) { $block += "- $($f.title)"; $block += @(New-RatingLines ([int]$f.record_n) '  ' @($carry["$($f.record_n)"])) }
    $block += @('</details>', '')
    $sec = -1; for ($k = 0; $k -lt $lines.Count; $k++) { if ($lines[$k] -match '^#{3,4} (Findings|Previous findings|New findings)') { $sec = $k } }
    $at = -1
    if ($sec -ge 0) { for ($k = $sec + 1; $k -lt $lines.Count; $k++) { if ($lines[$k] -match '^#{2,4} ') { $at = $k; break } } }
    if ($at -lt 0) { $at = $lines.FindIndex([Predicate[string]] { param($l) $l -like '<sub>Re-run*' }) }
    if ($at -lt 0) { $at = $lines.Count }
    $lines.InsertRange($at, [string[]]$block)
  }
  if ($placed -or $unplaced.Count) {
    $h = $lines.FindIndex([Predicate[string]] { param($l) $l -match '^#{3,4} (Findings|Previous findings|New findings)' })
    if ($h -ge 0 -and -not ($lines -contains $script:RateNote)) { $lines.InsertRange($h + 1, [string[]]@($script:RateNote, '')) }
  }
  @{ body = $lines -join "`n"; placed = $placed; unplaced = $unplaced.Count }
}

# Reads the ticked boxes back: @{ <n> = @('up', 'unsure') } (only findings with at least one tick).
function Get-RatingBoxes([string]$md) {
  $r = @{}
  foreach ($m in [regex]::Matches("$md", '(?m)^\s*[-*] \[([xX])\] .*?<!-- wr-rate (\d+) (up|down|unsure) -->')) {
    $n = $m.Groups[2].Value; if (-not $r.Contains($n)) { $r[$n] = @() }; $r[$n] = @($r[$n]) + $m.Groups[3].Value
  }
  $r
}

# bodies: newest first. Per finding, the newest comment with any tick wins (so un-ticking in a newer comment counts,
# and a late tick on an older, collapsed comment still counts when nothing newer was ticked).
function Merge-RatingBoxes([string[]]$bodies) {
  $r = @{}
  foreach ($b in $bodies) { $t = Get-RatingBoxes $b; foreach ($n in $t.Keys) { if (-not $r.Contains($n)) { $r[$n] = $t[$n] } } }
  $r
}
function Get-BoxRating($kinds) { Get-FindingRating @(@($kinds) | ForEach-Object { @{ up = '+1'; down = '-1'; unsure = 'confused' }[$_] }) }

# --- PR signals: the "AI review" check run and the ai-review: label -------------------------------------------------
# The check is never red and never blocks a merge: success only when approval is recommended, neutral (grey) for
# everything else, with a title that says what it is. $key: the review's result (Get-AiResultKey).
function Get-ReviewCheck([string]$phase, [string]$key = '', [int]$blocking = 0, [int]$needsCheck = 0, [string]$reason = '') {
  $s = { param($n, $w) "$n $w$(if ($n -ne 1) { 's' })" }
  $c = switch ($phase) {
    'pending' { @{ status = 'in_progress'; conclusion = $null; title = 'Reviewing the latest push' } }
    'done' {
      switch ($key) {
        'approve' { @{ conclusion = 'success'; title = 'No blocking findings: approve recommended' } }
        'changes' { @{ conclusion = 'neutral'; title = "$(& $s $blocking 'blocking finding'): see the AI review comment" } }
        'human-check' { @{ conclusion = 'neutral'; title = "Nothing blocking; $(& $s $needsCheck 'item') $(if ($needsCheck -eq 1) { 'needs' } else { 'need' }) a human check" } }
        'approve-ci' { @{ conclusion = 'neutral'; title = "Code-only review: a maintainer must approve this PR's CI run" } }
        default { @{ conclusion = 'neutral'; title = 'Code-only review: see the AI review comment' } }
      }
    }
    default { @{ conclusion = 'neutral'; title = "Not reviewed: $reason" } }
  }
  if ($c.conclusion) { $c.status = 'completed' }
  if ($c.title.Length -gt 140) { $c.title = $c.title.Substring(0, 139) + '…' }
  $c
}

# AI review state labels (docs/pr-signals.md): exactly one per PR, swapped as the state changes. The repo's own
# needs-author-response / needs-maintainer-response labels and their workflow are never touched.
$script:AiLabelPrefix = 'ai-review: '
$script:AiLabels = [ordered]@{
  reviewing     = @{ name = 'ai-review: reviewing'; color = '1d76db'; description = 'AI review or re-check is queued or running for the latest push' }
  waiting       = @{ name = 'ai-review: waiting for CI'; color = 'fbca04'; description = "AI review starts when this push's CI finishes" }
  'approve-ci'  = @{ name = 'ai-review: approve CI run'; color = 'fb8c00'; description = "A maintainer must approve this PR's CI run; then a full AI review runs" }
  changes       = @{ name = 'ai-review: changes requested'; color = 'b60205'; description = 'AI review found blocking findings for the author to fix' }
  'human-check' = @{ name = 'ai-review: needs human check'; color = '8250df'; description = 'Nothing blocking, but a maintainer should check the 🟡 items' }
  approve       = @{ name = 'ai-review: approve recommended'; color = '0e8a16'; description = 'AI review found nothing blocking and nothing to check' }
  failed        = @{ name = 'ai-review: not reviewed'; color = '8b949e'; description = 'AI review could not run on the latest push; see the bot comment' }
}
function Get-AiLabelDefs { $script:AiLabels }

# 🟡 "needs a human check" findings in one review. Reviews posted before the count was stored fall back to that run's
# open finding records.
function Get-NeedsCheckCount($review, $pr = $null) {
  $has = if ($review -is [Collections.IDictionary]) { $review.Contains('needsCheck') } else { [bool]$review.PSObject.Properties['needsCheck'] }
  if ($has -and $null -ne $review.needsCheck) { return [int]$review.needsCheck }
  if (-not $pr -or -not $review.runId) { return 0 }
  @($pr.findings | Where-Object { $_ -and $_.runId -eq $review.runId -and $_.severity -eq 'needs-check' -and $_.status -eq 'open' }).Count
}

# The label a finished review earns. A code-only review (CI not run) can't recommend approval: it waits for a
# maintainer to approve the CI run (action_required) or for CI to run. -IgnoreCi: judge the findings alone.
function Get-AiResultKey($review, [string]$ciReason, $pr = $null, [switch]$IgnoreCi) {
  if ([int]($review.blocking ?? 0) -gt 0) { return 'changes' }
  if (-not $IgnoreCi -and $review.mode -ne 'full') { return $(if ("$ciReason" -match 'action_required') { 'approve-ci' } else { 'waiting' }) }
  if ((Get-NeedsCheckCount $review $pr) -gt 0) { 'human-check' } else { 'approve' }
}

# Which state the PR is in, from worker state alone: a key of $script:AiLabels, or $null (not a reviewed PR: closed,
# draft, or the trigger label is gone). Reviews need 'blocking' and 'needsCheck' counts (publish.ps1).
function Get-AiReviewState($state, $pr) {
  if (-not $pr.open -or $pr.draft -or $pr.labeled -eq $false) { return $null }
  if (Get-ActiveRun $state $pr.number) { return 'reviewing' }
  if (@($state.queue | Where-Object { $_.pr -eq $pr.number }).Count) { return 'reviewing' }
  $atHead = @($pr.reviews | Where-Object { $_.sha -eq $pr.headSha -and $_.status -in 'done', 'gave-up' }) | Select-Object -Last 1
  if ($atHead -and $atHead.status -eq 'gave-up') { return 'failed' }
  if ($atHead -and ($atHead.mode -eq 'full' -or "$($pr.ciReason)" -match 'action_required')) { return Get-AiResultKey $atHead $pr.ciReason $pr }
  if ("$($pr.ciReason)" -match 'action_required') { return 'approve-ci' }
  if ($pr.ciMode -eq 'wait') { return 'waiting' }
  if ($atHead) { return Get-AiResultKey $atHead $pr.ciReason $pr }
  $last = Get-LastDoneReview $pr
  if ($last) { return Get-AiResultKey $last $pr.ciReason $pr -IgnoreCi }
  $null
}

# The Next → line must agree with the label the review earns. A line that names the wrong side (for example the model
# wrote "@author fix 1 finding" and the blocking rule then made that finding 🟡) is replaced with a standard one.
function Repair-NextLine([string]$md, [string]$key, [string]$author, [int]$blocking = 0, [int]$needsCheck = 0) {
  $ok = @{
    changes       = '^@'
    'approve-ci'  = '^(A maintainer|Maintainers?)\b.*\bCI run\b'
    'human-check' = '^(A maintainer|Maintainers?)\b.*\bcheck'
    approve       = '^A maintainer can approve\b'
  }
  if (-not $ok.Contains($key)) { return $md }
  $s = { param($n, $w) "$n $w$(if ($n -ne 1) { 's' })" }
  $line = switch ($key) {
    'changes' { "@$author fix the $(& $s $blocking 'blocking finding'). Maintainers: nothing yet." }
    'approve-ci' { "A maintainer approves this PR's CI run; then a full review with a live test runs automatically." }
    'human-check' { "A maintainer checks the $(& $s $needsCheck '🟡 item') below, then can approve." }
    'approve' { 'A maintainer can approve.' }
  }
  $m = [regex]::Match($md, '(?m)^\*\*Next →\*\*[ \t]*(.*?)[ \t]*$')
  if ($m.Success -and $m.Groups[1].Value -match $ok[$key]) { return $md }
  if ($m.Success) { return $md.Substring(0, $m.Index) + "**Next →** $line" + $md.Substring($m.Index + $m.Length) }
  $lines = [Collections.Generic.List[string]]::new([string[]]($md -split "`n"))
  $h = $lines.FindIndex([Predicate[string]] { param($l) $l -match '^### 🤖 AI (review|re-check) · ' })
  if ($h -lt 0) { return $md }
  $lines.Insert($h + 1, "**Next →** $line"); $lines -join "`n"
}
# reactions: GitHub reaction 'content' values ('+1', '-1', 'confused', ...). Majority of 👍/👎 wins; a tie or only 😕 is unsure.
function Get-FindingRating([string[]]$reactions) {
  $up = @($reactions | Where-Object { $_ -eq '+1' }).Count; $down = @($reactions | Where-Object { $_ -eq '-1' }).Count
  $unsure = @($reactions | Where-Object { $_ -eq 'confused' }).Count
  if ($up -gt $down) { 'useful' } elseif ($down -gt $up) { 'wrong' } elseif ($up + $unsure -gt 0) { 'unsure' } else { 'unrated' }
}

# '1465,1366', '1465 1366' or separate args -> [int[]]. Throws on anything that isn't a PR number.
function ConvertTo-PrList([string[]]$Values) {
  [int[]]@(foreach ($v in $Values) { foreach ($s in ($v -split '[,\s]+' | Where-Object { $_ })) {
    if ($s -notmatch '^#?\d+$') { throw "not a PR number: '$s'" }
    [int]$s.TrimStart('#')
  } })
}

Export-ModuleMember -Function *

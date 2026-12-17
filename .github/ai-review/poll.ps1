# Poller (Linux, read-only except dispatching and cancelling its own review runs). Every ~10 minutes:
#   - finds the repo's open PRs labeled for review;
#   - reads the CI state of each head from the SOURCE repo's Build and Package runs (same commit SHA);
#   - applies the Dev Box worker's rules (WorkerCore Update-FromObservation): wait for CI, skip heads already
#     reviewed, full review first and re-checks after, code-only when CI waits for approval, a push in the first
#     5 minutes of a review cancels and restarts it, a later push lets it finish and queues a re-check;
#   - dispatches ai-review.yml once per PR that needs a review (at most max_parallel at once, FIFO, re-checks first,
#     a daily cap on full reviews), or a cheap "status" run when only the status line or the ai-review: label must
#     change. State is never written here: the review runs keep it on the state branch.
#   -Kill (emergency stop): cancels every queued or running AI review run, then disables both workflows. Nothing runs
#   again until a maintainer re-enables them (Actions -> the workflow -> Enable workflow).
param([switch]$DryRun, [switch]$Kill)
$ErrorActionPreference = 'Stop'
$lib = Join-Path $PSScriptRoot 'lib'
Import-Module (Join-Path $lib 'WorkerCore.psm1') -Force; Import-Module (Join-Path $lib 'AiReview.psm1') -Force
$cfg = Get-AiConfig $PSScriptRoot
$tgt = $cfg.target_repo; $now = (Get-Date).ToUniversalTime()
$wf = 'ai-review.yml'

# Review runs in flight, from the workflow runs themselves (run-name: "AI review · #<pr> · <kind> · <sha>").
function Get-ReviewRuns([string]$query) {
  $r = Invoke-Gh GET "repos/$tgt/actions/workflows/$wf/runs?$query&per_page=100" -AllowMissing
  @(if ($r) { $r.workflow_runs }) | ForEach-Object {
    $m = [regex]::Match("$($_.display_title)", '^AI review · #(\d+) · (\w+) · ([0-9a-f]{40})(?: · (\w+))?')
    if ($m.Success) { [ordered]@{ id = $_.id; pr = [int]$m.Groups[1].Value; kind = $m.Groups[2].Value; sha = $m.Groups[3].Value; mode = $(if ($m.Groups[4].Success) { $m.Groups[4].Value } else { 'full' }); status = $_.status; created = $_.created_at; started = $_.run_started_at } }
  }
}
if ($Kill) {
  $n = 0
  foreach ($s in 'queued', 'in_progress', 'waiting', 'pending', 'requested') {
    foreach ($r in @((Invoke-Gh GET "repos/$tgt/actions/workflows/$wf/runs?status=$s&per_page=100" -AllowMissing).workflow_runs | Where-Object { $_ })) {
      Write-Status "kill: cancel run $($r.id) ($s)"; if (-not $DryRun) { [void](Invoke-Gh POST "repos/$tgt/actions/runs/$($r.id)/force-cancel" -AllowMissing) }; $n++
    }
  }
  foreach ($w in $wf, 'ai-review-poll.yml') { Write-Status "kill: disable $w"; if (-not $DryRun) { [void](Invoke-Gh PUT "repos/$tgt/actions/workflows/$w/disable" -AllowMissing) } }
  Write-Status "kill: $n run(s) cancelled; both workflows disabled. If a token leak is suspected, also revoke COPILOT_PAT."
  return
}$active = @(foreach ($s in 'queued', 'in_progress', 'waiting', 'pending', 'requested') { Get-ReviewRuns "status=$s" }) | Where-Object { $_.kind -in 'full', 'delta' }
$since = $now.AddHours(-24).ToString('yyyy-MM-ddTHH:mm:ssZ')
$recent = @(Get-ReviewRuns "created=%3E%3D$since")
$fullToday = @($recent | Where-Object { $_.kind -eq 'full' }).Count
$recheckToday = @($recent | Where-Object { $_.kind -eq 'delta' }).Count
Write-Status "reviews running or queued: $(@($active).Count); last 24 h: $fullToday full, $recheckToday re-checks"

# Target PRs: labeled ones, plus any that still carry an ai-review: label (so a removed trigger label clears it).
$open = @(Invoke-Gh GET "repos/$tgt/pulls?state=open&per_page=100" -Paginate)
$candidates = [Collections.Generic.List[object]]::new(); $statusRuns = [Collections.Generic.List[object]]::new(); $cancelled = 0
foreach ($p in $open) {
  $labels = @($p.labels | ForEach-Object { $_.name })
  $labeled = $labels -contains $cfg.label
  if (-not $labeled -and -not @($labels | Where-Object { $_.StartsWith('ai-review: ') }).Count) { continue }
  $M = [int]$p.number
  $N = if ($cfg.mode -eq 'shadow') {
    if ("$($p.head.ref)" -notmatch "^$([regex]::Escape($cfg.mirror.branch_prefix))(\d+)$") { continue }
    [int]$Matches[1]
  } else { $M }
  $state = Read-PrState $cfg $M
  $rec = Get-PrRecord $state $M
  $last = Get-LastDoneReview $rec; $lastSha = if ($last) { "$($last.sha)" } else { '' }
  foreach ($a in @($active | Where-Object { $_.pr -eq $M })) {
    $state.running = @(@($state.running) + [ordered]@{ runId = "gh-$($a.id)"; ghId = $a.id; pr = $M; sha = $a.sha; kind = $a.kind; mode = $a.mode
        startedAt = $(if ($a.started) { $a.started } else { $a.created }); prevSha = $lastSha; supersededBy = $null; cancelRequested = $false })
  }
  $obs = @{ number = $M; title = $p.title; author = $p.user.login; url = $p.html_url; isDraft = [bool]$p.draft; headSha = $p.head.sha; labeled = $labeled; ciMode = 'wait'; ciReason = '' }
  $ciRun = $null
  if (-not $labeled) { $obs.ciReason = "no '$($cfg.label)' label" }
  elseif (-not $obs.isDraft) {
    if (Test-AlreadyReviewed $rec $obs.headSha 'full') { $obs.ciMode = 'full'; $obs.ciReason = 'reviewed already' }
    else {
      $runs = (Invoke-Gh GET "repos/$($cfg.source_repo)/actions/runs?head_sha=$($obs.headSha)&per_page=50").workflow_runs
      $ciRun = Select-CiRun $runs
      $obs.ciMode = Get-CiMode $ciRun; $obs.ciReason = Get-CiReason $ciRun $obs.headSha
    }
  }
  $r = Update-FromObservation $state $obs $now ([int]$cfg.cancel_window_minutes)
  $pd = Resolve-PollDecision $state $M $r ([bool]$obs.isDraft)
  foreach ($i in @($pd.intents)) {
    $run = @($state.running | Where-Object { $_.runId -eq $i.runId }) | Select-Object -First 1
    Write-Status "#$M cancel run $($run.ghId): $($i.reason)"
    if (-not $DryRun) { [void](Invoke-Gh POST "repos/$tgt/actions/runs/$($run.ghId)/cancel" -AllowMissing) }
    $cancelled++
    $state.running = @($state.running | Where-Object { $_.runId -ne $i.runId })
  }
  Write-Status "#$M (source $N) $($obs.headSha.Substring(0,7)): $($r.decision) - $($r.reason)"
  $info = @{ M = $M; N = $N; sha = $obs.headSha; mode = $obs.ciMode; ciReason = $obs.ciReason; state = $state; rec = $rec
    kind = $(if ($last) { 'delta' } else { 'full' }); prev = $lastSha
    priority = [bool]$rec.priority; since = $(if ($ciRun) { $ciRun.updated_at } else { $p.updated_at }) }
  if ($pd.dispatch) { $candidates.Add($info) } else { $statusRuns.Add($info) }
}

function Get-Shown($info) {
  # What the PR should show now: the status line on the visible final (or the progress comment before the first
  # review), and which ai-review: label. Compared with what the last run recorded, so unchanged PRs need no run.
  $st = $info.state; $rec = $info.rec
  $note = if (Get-VisibleFinal $rec) { Get-StatusLine $st $rec } else { Get-ProgressBody $st $rec }
  @{ note = "$note"; label = "$(Get-AiReviewState $st $rec)" }
}
function Invoke-Dispatch($info, [string]$kind, $shown = $null) {
  $inputs = [ordered]@{ target_pr = "$($info.M)"; source_pr = "$($info.N)"; head = $info.sha; kind = $kind; mode = $info.mode
    prev_head = "$($info.prev)"; ci_reason = "$($info.ciReason)".Substring(0, [Math]::Min(300, "$($info.ciReason)".Length)) }
  if ($shown) { $inputs.note = $shown.note; $inputs.label_key = $shown.label }
  Write-Status "#$($info.M) dispatch $kind $($info.sha.Substring(0,7))"
  if (-not $DryRun) { [void](Invoke-Gh POST "repos/$tgt/actions/workflows/$wf/dispatches" @{ ref = (Invoke-Gh GET "repos/$tgt").default_branch; inputs = $inputs }) }
}

# FIFO, re-checks (priority) first; never more than max_parallel reviews at once; the daily caps.
$free = [int]$cfg.max_parallel - @($active).Count + $cancelled   # runs cancelled above free their slots
foreach ($c in @($candidates | Sort-Object @{ e = { -not $_.priority } }, @{ e = { "$($_.since)" } }, @{ e = { $_.M } })) {
  $capped = if ($c.kind -eq 'full') { $fullToday -ge [int]$cfg.daily_cap_full } else { $recheckToday -ge [int]$cfg.daily_cap_recheck }
  if ($capped) {
    if ("$($c.rec.cappedSha)" -ne $c.sha) { Invoke-Dispatch $c 'capped' }
    continue
  }
  if ($free -le 0) {
    # Waits for a free slot: show "queued" (WorkerCore reads the queue entry Update-FromObservation added).
    $s = Get-Shown $c
    if ($s.note -ne "$($c.rec.statusShown)" -or $s.label -ne "$($c.rec.aiLabelKey)") { Invoke-Dispatch $c 'status' $s }
    continue
  }
  Invoke-Dispatch $c $c.kind
  $free--; if ($c.kind -eq 'full') { $fullToday++ } else { $recheckToday++ }
}
foreach ($s in $statusRuns) {
  $sh = Get-Shown $s
  if ($sh.note -ne "$($s.rec.statusShown)" -or $sh.label -ne "$($s.rec.aiLabelKey)") { Invoke-Dispatch $s 'status' $sh }
}

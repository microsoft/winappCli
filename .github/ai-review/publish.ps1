# Publisher (Linux, GITHUB_TOKEN only: no Copilot token, no PR code). Ports the Dev Box worker's posting path:
#   begin   a review run starts: progress comment before the first review, or the 🔁 status line on the visible review;
#           'ai-review: reviewing'; the AI review check 'in progress'; the re-check memory file. Decides full vs re-check.
#   status  the poller saw a change: apply its status line / progress text and label (nothing else).
#   capped  the daily limit is reached: say "Not reviewed: daily limit reached" and label 'not reviewed'.
#   final   the review finished (or failed): one new comment, older ones collapsed, ratings carried, sections carried,
#           verdict label, AI review check, state saved. Failures retry once (max_attempts), then post the error.
#   unhealthy  the model token failed its health check: say so.
#   republish  re-render this PR's posted comments (ours only) with the current sanitizer and layout rules, without a
#           new review: heals text an older publisher escaped, and gives old re-check comments the whole-PR lead.
# Inputs come from the environment (set by the workflow from validated dispatch inputs).
param([Parameter(Mandatory)][ValidateSet('begin', 'status', 'capped', 'final', 'unhealthy', 'republish')][string]$Phase,
  [string]$Merged, [ValidateSet('success', 'failure', '')][string]$Outcome = '', [string]$Detail = '', [string]$Previews = '')
$ErrorActionPreference = 'Stop'
$lib = Join-Path $PSScriptRoot 'lib'
Import-Module (Join-Path $lib 'WorkerCore.psm1') -Force; Import-Module (Join-Path $lib 'AiReview.psm1') -Force
$cfg = Get-AiConfig $PSScriptRoot
$tgt = $cfg.target_repo
$M = [int]$env:TARGET_PR; $N = [int]$env:SOURCE_PR; $head = "$env:HEAD_SHA"; $mode = "$env:REVIEW_MODE"
if ($head -notmatch '^[0-9a-f]{40}$' -or $M -le 0 -or $N -le 0 -or $mode -notin 'full', 'static', 'wait') { throw 'bad inputs' }
$now = (Get-Date).ToUniversalTime()
$runUrl = "$env:GITHUB_SERVER_URL/$env:GITHUB_REPOSITORY/actions/runs/$env:GITHUB_RUN_ID"
function Set-Output([string]$k, [string]$v) { if ($env:GITHUB_OUTPUT) { "$k=$v" | Add-Content $env:GITHUB_OUTPUT } }

$p = Invoke-Gh GET "repos/$tgt/pulls/$M"
$labels = @($p.labels | ForEach-Object { $_.name })
$state = Read-PrState $cfg $M
$rec = Get-PrRecord $state $M
$rec.title = $p.title; $rec.url = $p.html_url; $rec.author = $p.user.login; $rec.open = $p.state -eq 'open'; $rec.draft = [bool]$p.draft
$rec.labeled = $labels -contains $cfg.label; $rec.headSha = $p.head.sha; $rec.ciReason = "$env:CI_REASON"
if ($cfg.mode -eq 'shadow') { $rec.sourcePr = $N }
$commentUrl = { param($id) "$($p.html_url)#issuecomment-$id" }
# WorkerCore's text says "VM"; here PR code runs on a throwaway GitHub runner.
function Fix-Wording([string]$s) { "$s".Replace('on a throwaway VM', 'on a throwaway GitHub runner') }

# The visible final's status line, or the progress comment before the first review (WorkerCore Sync-Progress).
function Sync-Shown([string]$note) {
  $final = Get-VisibleFinal $rec
  if ($final) {
    if ($rec.progress) { [void](Remove-Comment $tgt "$($rec.progress.id)"); $rec.progress = $null }
    $c = Get-OwnComment $tgt $final
    if ($c) { $nb = Set-StatusBlock $c.body $note; if ($nb.Trim() -ne "$($c.body)".Trim()) { [void](Edit-Comment $tgt $final $nb) } }
  } elseif ($note) {
    $body = ConvertTo-SafeComment (Fix-Wording $note) $cfg $rec.author 'media/'
    if ($rec.progress -and (Edit-Comment $tgt "$($rec.progress.id)" $body)) { }
    else {
      $id = New-Comment $tgt $M $body
      $rec.progress = [ordered]@{ id = $id }
      Hide-OlderComments $tgt $rec $id
    }
  } elseif ($rec.progress) { [void](Remove-Comment $tgt "$($rec.progress.id)"); $rec.progress = $null }
  $rec.statusShown = "$note"
}
function Sync-Label([string]$key) {
  $name = if ($key) { (Get-AiLabelDefs)[$key].name } else { $null }
  if ("$key" -ne "$($rec.aiLabelKey)" -or ($name -and $name -notin $labels) -or @($labels | Where-Object { $_.StartsWith('ai-review: ') -and $_ -ne $name }).Count) {
    Set-AiLabel $tgt $M $name; Write-Status "label: $(if ($name) { $name } else { '(none)' })"
  }
  $rec.aiLabelKey = "$key"
}
# The review run currently in flight, in WorkerCore's run shape.
function New-Run([string]$kind, [string]$prev) {
  [ordered]@{ runId = "gh-$env:GITHUB_RUN_ID"; pr = $M; sha = $head; mode = $mode; kind = $kind; prevSha = $(if ($prev) { $prev } else { $null })
    startedAt = $(if ($env:RUN_STARTED_AT) { $env:RUN_STARTED_AT } else { Format-Utc $now }); supersededBy = $null; cancelRequested = $false; runDir = $null }
}

switch ($Phase) {
  'status' {
    if (Test-StatusRunStale $rec "$env:SNAPSHOT") { Write-Status "a review finished after the poll's snapshot ($env:SNAPSHOT): nothing to change"; return }
    Sync-Shown "$env:NOTE"; Sync-Label "$env:LABEL_KEY"
    Save-PrState $cfg $M $state 'status'
    return
  }
  'capped' {
    $line = "⚠️ **Not reviewed: daily limit reached.** ``$(Get-Short $head)`` will be reviewed when the limit resets (within 24 hours)."
    if (Get-VisibleFinal $rec) { Sync-Shown $line }
    else { Sync-Shown "<!-- winapp-reviewer:progress -->`n### 🤖 AI review · ⚠️ Not reviewed: daily limit reached`n`n``$(Get-Short $head)`` will be reviewed when the reviewer's daily limit resets (within 24 hours).`n`n<sub>AI review · maintainers decide</sub>" }
    Sync-Label 'failed'; $rec.cappedSha = $head
    Set-ReviewCheck $cfg $head 'error' -Reason 'daily limit reached; reviewed when it resets'
    Save-PrState $cfg $M $state 'capped'
    return
  }
  'begin' {
    Set-Output 'go' 'false'
    if ($p.state -ne 'open' -or $p.draft -or -not $rec.labeled) { Write-Status 'PR closed, draft or unlabeled: nothing to do'; return }
    if ($p.head.sha -ne $head) { Write-Status "head moved to $(Get-Short $p.head.sha): the poller will dispatch it"; return }
    # A maintainer's forced re-run: earlier reviews of this head stop counting, so it re-runs against the review before them.
    if ($env:FORCE -eq 'true') {
      # Only the earlier reviews of this head stop counting; findings, carried sections and comments stay, so this re-runs
      # as a re-check against the review before them (WorkerCore's Reset-ForRerun starts a PR over, which is not this).
      foreach ($r in @($rec.reviews)) { if ($r.sha -eq $head -and $r.status -in 'done', 'gave-up') { $r.status = 'replaced' } }
      if ($rec.attempts.Contains($head)) { $rec.attempts.Remove($head) }
      Write-Status "forced re-run of $(Get-Short $head)"
    }
    if (Test-AlreadyReviewed $rec $head $mode) { Write-Status "$(Get-Short $head) already reviewed"; return }
    $last = Get-LastDoneReview $rec
    $kind = if ($last) { 'delta' } else { 'full' }; $prev = if ($last) { $last.sha } else { '' }
    $run = New-Run $kind $prev
    $state.running = @($run); $rec.ciMode = $mode
    Sync-Shown (Fix-Wording $(if (Get-VisibleFinal $rec) { Get-StatusLine $state $rec } else { Get-ProgressBody $state $rec }))
    Sync-Label 'reviewing'
    Set-ReviewCheck $cfg $head 'pending' -Url $runUrl
    if ($kind -eq 'delta') {
      $base = "runs/pr-$M/$prev"
      $read = { param($f) Get-BranchFile $tgt $cfg.state_branch "$base/$f" }
      $open = @($rec.findings | Where-Object { $_.status -eq 'open' })
      $mem = New-MemoryText $last (& $read 'comment.md') ((& $read 'tested.json') | ConvertFrom-Json -ErrorAction SilentlyContinue) ((& $read 'meta.json') | ConvertFrom-Json -ErrorAction SilentlyContinue) $open $(if ($rec.Contains('carry')) { $rec.carry })
      Set-Content (Join-Path $env:RUNNER_TEMP 'memory.md') $mem -Encoding UTF8
    }
    $n = if ($kind -eq 'delta') { [int]$cfg.runs_delta } else { [int]$cfg.runs_full }
    Save-PrState $cfg $M $state "begin $kind $(Get-Short $head)"
    Set-Output 'go' 'true'; Set-Output 'kind' $kind; Set-Output 'prev' $prev
    Set-Output 'runs' ('[' + ((1..$n) -join ',') + ']')
    Set-Output 'credits' $(if ($kind -eq 'delta') { $cfg.delta_credits } else { $cfg.full_credits })
    Set-Output 'started' (Format-Utc $now)
    Write-Status "$kind review of $(Get-Short $head) ($mode mode, $n run(s))"
    return
  }
  'republish' {
    $prefix = "https://github.com/$tgt/blob/"
    $ids = @(Get-FinalIds $rec) + @(if ($rec.progress) { "$($rec.progress.id)" }) | Where-Object { $_ } | Select-Object -Unique
    # Animated previews made by the read-only republish-media job, committed next to their MP4s on the media branch.
    $pv = @{}
    if ($Previews -and (Test-Path $Previews)) {
      $files = @{}
      foreach ($f in @(Get-ChildItem $Previews -Recurse -File -Filter '*.preview.*')) {
        $rel = [IO.Path]::GetRelativePath((Resolve-Path $Previews).Path, $f.FullName).Replace('\', '/')
        if ($rel -notmatch "^pr-$M/[A-Za-z0-9._/-]+\.preview\.(webp|gif|png)$" -or -not (Test-MediaFile $f.FullName)) { Write-Status "skipped preview $rel"; continue }
        $files[$rel] = @{ path = $f.FullName }
      }
      if ($files.Count) {
        $commit = Add-BranchFiles $tgt $cfg.media_branch $files "pr $M`: clip previews"
        foreach ($k in $files.Keys) { $pv[($k -replace '\.preview\.(webp|gif|png)$', '.mp4')] = @{ url = "https://github.com/$tgt/blob/$commit/$k`?raw=true"; still = $k.EndsWith('.png') } }
        Write-Status "media: $($files.Count) clip preview(s)"
      }
    }
    if ($pv.Count -and $rec.Contains('carry') -and $rec.carry -is [Collections.IDictionary]) {
      foreach ($k in @($rec.carry.Keys)) { foreach ($e in @($rec.carry[$k])) { if ($e -and $e.md) { $e.md = Update-ClipLinks $e.md $tgt $pv } } }
      Save-PrState $cfg $M $state 'republish: clip previews in carried sections'
    }
    $changed = 0
    foreach ($id in $ids) {
      $c = Get-OwnComment $tgt $id
      if (-not $c -or "$($c.body)" -notmatch '(?m)^### 🤖 AI (review|re-check) · ') { continue }
      $nb = ConvertTo-SafeComment (Update-ClipLinks "$($c.body)" $tgt $pv) $cfg $rec.author $prefix
      $m = [regex]::Match($nb, '(?m)^<sub>Re-checked `([0-9a-f]+)` · changes since `([0-9a-f]+)`')
      if ($m.Success) { $nb = ConvertTo-WholePrComment $nb $m.Groups[1].Value $m.Groups[2].Value }
      if ($nb.Trim() -ne "$($c.body)".Trim()) { [void](Edit-Comment $tgt $id $nb); $changed++; Write-Status "republished comment $id" }
    }
    Write-Status "republish: $changed of $(@($ids).Count) comment(s) changed"
    return
  }
  'unhealthy' {
    $line = "⚠️ **Not reviewed:** the reviewer couldn't reach its models for ``$(Get-Short $head)``. Maintainers have been notified; it retries automatically."
    if (Get-VisibleFinal $rec) { Sync-Shown $line }
    else { Sync-Shown "<!-- winapp-reviewer:progress -->`n### 🤖 AI review · ⚠️ Not reviewed`n`nThe reviewer couldn't reach its models. Maintainers have been notified; ``$(Get-Short $head)`` is retried automatically.`n`n<sub>AI review · maintainers decide</sub>" }
    Sync-Label 'failed'
    Set-ReviewCheck $cfg $head 'error' -Reason 'reviewer unavailable (model access failed)' -Url $runUrl
    Save-PrState $cfg $M $state 'unhealthy'
    return
  }
}

# --- final: WorkerCore Complete-Run + the worker's Publish-Final ---------------------------------------------------
$kind = "$env:REVIEW_KIND"; $prev = "$env:PREV_HEAD"
$run = New-Run $kind $prev
$state.running = @($run)
$ok = $Outcome -eq 'success' -and $Merged -and (Test-Path (Join-Path $Merged 'comment.md'))
# A comment the sanitizer would reject is a failed attempt, recorded like any other, so the poller doesn't re-run the
# whole review forever (merge.ps1 already filters these; this is the backstop).
if ($ok) {
  $rawIn = Get-Content (Join-Path $Merged 'comment.md') -Raw
  $metaIn = try { Get-Content (Join-Path $Merged 'meta.json') -Raw -ErrorAction Stop | ConvertFrom-Json -AsHashtable } catch { $null }
  $bad = Get-CommentFormatError $rawIn
  if (-not $bad) { $bad = Get-VerdictError $rawIn (Get-ReviewFindings $rawIn $metaIn) }
  if ($bad) { $ok = $false; $Detail = "the review output was malformed: $bad"; Write-Status $Detail }
}
$c = Complete-Run $state $run $(if ($ok) { 'success' } else { 'failure' }) $now ([int]$cfg.max_attempts) $Detail
$c.record.runUrl = $runUrl
if (-not $c.post) {
  # A first failure is retried by the next poll; keep the status line honest meanwhile.
  Write-Status "review failed (attempt $($rec.attempts[$head])); the poller retries it"
  Sync-Shown $(if (Get-VisibleFinal $rec) { "⏳ **``$(Get-Short $head)``:** the review run failed; retrying." } else { "<!-- winapp-reviewer:progress -->`n### 🤖 AI review · ⏳ Retrying`n`nThe review of ``$(Get-Short $head)`` failed to finish; it's retried automatically.`n`n<sub>AI review · maintainers decide</sub>" })
  Save-PrState $cfg $M $state "failed $(Get-Short $head)"
  return
}
$findings = @(); $verdict = @{ blocking = 0; text = '' }; $meta = $null; $raw = $null; $tested = $null
if ($c.post -eq 'review') {
  $raw = Get-Content (Join-Path $Merged 'comment.md') -Raw
  $meta = try { Get-Content (Join-Path $Merged 'meta.json') -Raw -ErrorAction Stop | ConvertFrom-Json -AsHashtable } catch { $null }
  $tested = Get-Content (Join-Path $Merged 'tested.json') -Raw -ErrorAction SilentlyContinue
  # The model's text is made safe first, with only relative media references allowed; our URLs are added after.
  $raw = ConvertTo-SafeComment $raw $cfg $rec.author 'media/'
  if ($kind -eq 'delta') { $raw = ConvertTo-WholePrComment $raw $head $prev }
  $findings = @(Get-ReviewFindings $raw $meta)
  $fix = Repair-BlockingRule $raw $findings
  if ($fix.downgraded.Count) { Write-Status "blocking rule: $($fix.downgraded.Count) finding(s) shown as 'needs a human check'" }
  $raw = $fix.body
  $needs = @($findings | Where-Object { $_ -is [Collections.IDictionary] -and (Resolve-FindingSeverity $_).severity -eq 'needs-check' }).Count
  $verdict = @{ blocking = [int]$fix.blocking; needsCheck = $needs }
  $prFiles = @(try { (Get-Content (Join-Path $Merged 'inputs/pr.json') -Raw | ConvertFrom-Json).files.path } catch { })
  $raw = Add-CiApprovalNote $raw $mode $rec.ciReason $prFiles
  $raw = Repair-NextLine $raw (Get-AiResultKey @{ blocking = $verdict.blocking; needsCheck = $needs; mode = $mode } $rec.ciReason) $rec.author $verdict.blocking $needs
  $prevStatus = if ($meta -and $meta.Contains('previous_findings_status')) { @($meta.previous_findings_status | Where-Object { $_ -is [Collections.IDictionary] }) } else { @() }
  [void](Update-FindingRecords $rec $findings $prevStatus $run)
  $earlier = @(Get-FinalIds $rec); [array]::Reverse($earlier)
  $carryBoxes = Merge-RatingBoxes @($earlier | ForEach-Object { (Get-OwnComment $tgt $_).body } | Where-Object { $_ })
  $raw = (Add-RatingBoxes $raw $findings $carryBoxes).body
}
$vis = Get-VisibleFinal $rec
if ($c.post -ne 'review' -and $vis) {
  $why = if ($Detail) { ($Detail -split "`n")[0] } else { 'it failed twice' }
  $rec.statusNote = @{ sha = $head; line = "⛔ **Couldn't re-check ``$(Get-Short $head)``** ($why). The review below is for an earlier push." }
  Sync-Shown $rec.statusNote.line; Sync-Label 'failed'
  Set-ReviewCheck $cfg $head 'error' -Reason $why -Url (& $commentUrl $vis)
  Save-PrState $cfg $M $state "gave up $(Get-Short $head)"
  return
}
$body = if ($c.post -eq 'review') { Format-FinalComment $raw $run $p.head.sha ($rec.labeled -ne $false) } else { Get-ErrorComment $run $rec.attempts[$head] }
# No re-run command exists: drop any "Re-run: comment /winapp-review" footer (older prompts, carried text) and fix the
# failure comment's Next line (WorkerCore's text predates that decision).
$body = (($body -split "`n") | Where-Object { $_ -notmatch '^\s*<sub>Re-run:' }) -join "`n"
$body = $body.Replace('A maintainer can re-run with `/winapp-review`. Until then, treat', 'It retries on the next push. Until then, treat')
$stateFiles = @{}
if ($c.post -eq 'review') {
  # Media: only files the comment references (plus each clip's preview), checked by signature and size, committed to
  # the media branch.
  $media = Join-Path $Merged 'media'
  $names = @([regex]::Matches($body, '(?<![\w/])media/([A-Za-z0-9][A-Za-z0-9._-]*\.(?:png|jpe?g|gif|webp|mp4))') | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique)
  $clipPreviews = @{}
  foreach ($n in @($names | Where-Object { $_ -like '*.mp4' })) {
    $b = [IO.Path]::GetFileNameWithoutExtension($n)
    $pv = @("$b.preview.webp", "$b.preview.gif", "$b.preview.png") | Where-Object { Test-Path -LiteralPath (Join-Path $media $_) } | Select-Object -First 1
    if ($pv) { $clipPreviews[$n] = $pv; $names += $pv }
  }
  $files = @{}; $dir = "pr-$M/$(Get-Short $head)-$env:GITHUB_RUN_ID"
  foreach ($n in $names) {
    $f = Join-Path $media $n
    if (-not (Test-Path -LiteralPath $f -PathType Leaf)) { continue }
    if (Test-MediaFile $f) { $files["$dir/$n"] = @{ path = $f } } else { Write-Status "media $n failed the file-signature or size check" }
  }
  $url = @{}
  if ($files.Count) {
    $commit = Add-BranchFiles $tgt $cfg.media_branch $files "pr $M`: media for $(Get-Short $head)"
    foreach ($k in $files.Keys) { $url[(Split-Path $k -Leaf)] = "https://github.com/$tgt/blob/$commit/$k`?raw=true" }
    Write-Status "media: $($files.Count) file(s), $($clipPreviews.Count) clip preview(s)"
  }
  $vids = @{}; $secs = @{}
  if ($meta -and $meta.Contains('videos')) { foreach ($v in @($meta.videos)) { if ($v -is [Collections.IDictionary] -and $v.file) { $k = Split-Path "$($v.file)" -Leaf; $vids[$k] = $v; $secs[$k] = $v.seconds } } }
  # Clips: an animated preview of the key moment inline (GitHub won't play an MP4 from a branch), linking to the full
  # MP4. Without a preview, a still frame with the same link; without either, the plain link. A missing file is a note.
  $body = (($body -split "`n") | ForEach-Object {
      if ($_ -match '^\s*media/([^\s/\\]+\.mp4)\s*$') {
        $n = $Matches[1]; $pv = $clipPreviews[$n]
        if ($url.Contains($n) -and $pv -and $url.Contains($pv)) {
          Format-ClipBlock $url[$n] $url[$pv] ($pv -like '*.png') $secs[$n] (Get-ClipLabel $n $vids[$n]) "$($vids[$n].what)"
        } elseif ($url.Contains($n)) { "▶️ [$n$(if ($secs[$n]) { " · $([math]::Round([double]$secs[$n])) s" })]($($url[$n]))" } else { "🎞️ ``$n`` (video not available)" }
      } else { $_ }
    }) -join "`n"
  $body = Update-MediaRefs $body { param($n) if ($url.Contains($n)) { $url[$n] } else { $null } }
  $dec = if ($meta -and $meta.Contains('sections') -and $meta.sections -is [Collections.IDictionary]) { $meta.sections } else { @{} }
  $mc = Merge-CarriedSections $body $(if ($rec.Contains('carry')) { $rec.carry } else { $null }) $(if ($kind -eq 'delta') { 'delta' } else { 'full' }) $head $dec
  $body = $mc.body; $rec.carry = $mc.carry; $rec.statusNote = $null
  $stateFiles["runs/pr-$M/$head/comment.md"] = @{ text = $body }
  if ($meta) { $stateFiles["runs/pr-$M/$head/meta.json"] = @{ text = ($meta | ConvertTo-Json -Depth 20) } }
  if ($tested) { $stateFiles["runs/pr-$M/$head/tested.json"] = @{ text = $tested } }
}
$body = ConvertTo-SafeComment $body $cfg $rec.author "https://github.com/$tgt/blob/"
$id = New-Comment $tgt $M $body
Write-Status "posted comment $id"
$c.record.commentId = $id; $c.record.blocking = $verdict.blocking; $c.record.needsCheck = [int]($verdict.needsCheck ?? 0)
$rec.finals = @(@(Get-FinalIds $rec) | Where-Object { $_ -ne $id })
Hide-OlderComments $tgt $rec $id
$rec.progress = $null
$rec.finals = @(@($rec.finals) + $id | Select-Object -Unique)
$state.running = @()
$rec.statusShown = ''
$key = Get-AiReviewState $state $rec
Sync-Label $key
if ($c.post -eq 'review') {
  $result = Get-AiResultKey @{ blocking = $verdict.blocking; needsCheck = $verdict.needsCheck; mode = $mode } $rec.ciReason
  Set-ReviewCheck $cfg $head 'done' $result $verdict.blocking $verdict.needsCheck -Url (& $commentUrl $id)
}
else { Set-ReviewCheck $cfg $head 'error' -Reason $(if ($Detail) { ($Detail -split "`n")[0] } else { 'the review failed twice' }) -Url (& $commentUrl $id) }
Save-PrState $cfg $M $state "final $(Get-Short $head)" $stateFiles

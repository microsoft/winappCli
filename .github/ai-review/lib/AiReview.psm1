# WinApp Reviewer on GitHub Actions: GitHub I/O for the Linux jobs (poll, publish). The decision and
# comment logic is the Dev Box worker's own WorkerCore.psm1 (an unmodified copy next to this file); this module only
# replaces the worker's I/O: state lives in JSON files on a branch, media on another branch, and every write goes
# through the job's GITHUB_TOKEN (gh reads it from GH_TOKEN).
Set-StrictMode -Version 3.0
$script:Bot = 'github-actions[bot]'
$script:Marker = '<!-- winapp-reviewer'

function Get-AiConfig([string]$Root = (Split-Path $PSScriptRoot)) {
  $c = Get-Content (Join-Path $Root 'config.json') -Raw | ConvertFrom-Json -AsHashtable
  if ($c.mode -notin 'shadow', 'live') { throw "config.mode must be shadow or live" }
  if ($c.mode -eq 'live' -and $c.source_repo -ne $c.target_repo) { throw 'live mode reviews target_repo''s own PRs: source_repo must equal target_repo' }
  if ($c.mode -eq 'shadow' -and $c.source_repo -eq $c.target_repo) { throw 'shadow mode must not write to source_repo' }
  $c
}

# Short status lines only: the job log is public in a public repo.
function Write-Status([string]$m) { Write-Host ("{0:HH:mm:ss} {1}" -f (Get-Date).ToUniversalTime(), $m) }

# gh api wrapper. Returns parsed JSON (hashtable), or $null for 404 when -AllowMissing.
function Invoke-Gh([string]$Method, [string]$Path, $Body = $null, [switch]$AllowMissing, [switch]$Paginate) {
  $args_ = @('api', '-X', $Method, $Path, '-H', 'X-GitHub-Api-Version: 2022-11-28')
  if ($Paginate) { $args_ += '--paginate' }
  $tmp = $null
  if ($null -ne $Body) { $tmp = [IO.Path]::GetTempFileName(); $Body | ConvertTo-Json -Depth 20 -Compress | Set-Content $tmp -Encoding UTF8 -NoNewline; $args_ += @('--input', $tmp) }
  $err = [IO.Path]::GetTempFileName()
  try {
    $o = & gh @args_ 2> $err
    $code = $LASTEXITCODE
    $e = Get-Content $err -Raw -ErrorAction SilentlyContinue
  } finally { if ($tmp) { Remove-Item $tmp -ErrorAction SilentlyContinue }; Remove-Item $err -ErrorAction SilentlyContinue }
  if ($code) {
    if ($AllowMissing -and "$e$o" -match 'HTTP 404|Not Found') { return $null }
    throw "gh api $Method $Path failed: $("$e".Trim()) $(("$o" -replace '\s+', ' ').Substring(0, [Math]::Min(300, "$o".Length)))"
  }
  $t = ($o -join "`n").Trim()
  if (-not $t) { return $null }
  if ($Paginate -and $t -match '^\[') { $t = $t -replace '\]\s*\[', ',' }
  $t | ConvertFrom-Json -AsHashtable -DateKind String
}

function Invoke-GraphQL([string]$Query, [hashtable]$Vars = @{}) {
  $a = @('api', 'graphql', '-f', "query=$Query")
  foreach ($k in $Vars.Keys) { $a += @('-f', "$k=$($Vars[$k])") }
  $o = & gh @a 2>&1
  if ($LASTEXITCODE) { throw "graphql failed: $o" }
  ($o -join "`n") | ConvertFrom-Json -AsHashtable
}

# --- Data branches: state and media ------------------------------------------------------------------------------

function Get-BranchSha([string]$Repo, [string]$Branch) {
  $r = Invoke-Gh GET "repos/$Repo/git/ref/heads/$Branch" -AllowMissing
  if ($r) { $r.object.sha } else { $null }
}

function Get-BranchFile([string]$Repo, [string]$Branch, [string]$Path) {
  $r = Invoke-Gh GET "repos/$Repo/contents/$Path`?ref=$([uri]::EscapeDataString($Branch))" -AllowMissing
  if (-not $r) { return $null }
  if (-not $r.content -and $r.sha) { $r = Invoke-Gh GET "repos/$Repo/git/blobs/$($r.sha)" }   # files over 1 MB
  if (-not $r.content) { return $null }
  [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String(($r.content -replace '\s', '')))
}

# Commits files to a branch with the git data API (one commit, no checkout), creating it as an orphan if needed.
# $Files: path -> @{ path = <local file> } or @{ text = '...' }. Retries when the branch moved meanwhile.
function Add-BranchFiles([string]$Repo, [string]$Branch, [hashtable]$Files, [string]$Message) {
  $tree = foreach ($p in $Files.Keys) {
    $f = $Files[$p]
    $bytes = if ($f.Contains('path')) { [IO.File]::ReadAllBytes($f.path) } else { [Text.Encoding]::UTF8.GetBytes([string]$f.text) }
    $b = Invoke-Gh POST "repos/$Repo/git/blobs" @{ content = [Convert]::ToBase64String($bytes); encoding = 'base64' }
    @{ path = $p; mode = '100644'; type = 'blob'; sha = $b.sha }
  }
  for ($i = 0; $i -lt 6; $i++) {
    $head = Get-BranchSha $Repo $Branch
    try {
      if ($head) {
        $base = (Invoke-Gh GET "repos/$Repo/git/commits/$head").tree.sha
        $t = Invoke-Gh POST "repos/$Repo/git/trees" @{ base_tree = $base; tree = @($tree) }
        $c = Invoke-Gh POST "repos/$Repo/git/commits" @{ message = $Message; tree = $t.sha; parents = @($head) }
        [void](Invoke-Gh PATCH "repos/$Repo/git/refs/heads/$Branch" @{ sha = $c.sha; force = $false })
      } else {
        $t = Invoke-Gh POST "repos/$Repo/git/trees" @{ tree = @($tree) }
        $c = Invoke-Gh POST "repos/$Repo/git/commits" @{ message = $Message; tree = $t.sha; parents = @() }
        [void](Invoke-Gh POST "repos/$Repo/git/refs" @{ ref = "refs/heads/$Branch"; sha = $c.sha })
      }
      return $c.sha
    } catch {
      if ("$_" -notmatch 'not a fast forward|Update is not a fast forward|Reference already exists|422') { throw }
      Start-Sleep -Seconds (2 + 2 * $i)
    }
  }
  throw "couldn't commit to $Branch after 6 tries"
}

# Per-PR state: the Dev Box worker's PR record (WorkerCore Get-PrRecord shape), one file per PR on the state branch.
function Read-PrState($Cfg, [int]$Pr) {
  $t = Get-BranchFile $Cfg.target_repo $Cfg.state_branch "state/pr-$Pr.json"
  $s = New-WorkerState
  if ($t) { $s.prs["$Pr"] = $t | ConvertFrom-Json -AsHashtable -DateKind String; $s = Repair-WorkerState $s }
  $rec = Get-PrRecord $s $Pr
  foreach ($k in 'finals', 'hidden', 'findings', 'replaceComments') { if (-not $rec.Contains($k) -or $null -eq $rec[$k]) { $rec[$k] = @() } }
  $s
}
function Save-PrState($Cfg, [int]$Pr, $State, [string]$Why, [hashtable]$Extra = @{}) {
  $files = @{ "state/pr-$Pr.json" = @{ text = ($State.prs["$Pr"] | ConvertTo-Json -Depth 20) } }
  foreach ($k in $Extra.Keys) { $files[$k] = $Extra[$k] }
  [void](Add-BranchFiles $Cfg.target_repo $Cfg.state_branch $files "pr $Pr`: $Why")
}

# --- Comments ----------------------------------------------------------------------------------------------------

# Our comment, or $null: authored by github-actions[bot] and carrying the reviewer marker. Nothing else is touched.
function Get-OwnComment([string]$Repo, [string]$Id) {
  if (-not $Id -or $Id -notmatch '^\d+$') { return $null }
  $c = Invoke-Gh GET "repos/$Repo/issues/comments/$Id" -AllowMissing
  if (-not $c) { return $null }
  if ($c.user.login -ne $script:Bot -or "$($c.body)" -notlike "*$script:Marker*") { Write-Status "refused to touch comment $Id (not ours)"; return $null }
  $c
}
function New-Comment([string]$Repo, [int]$Num, [string]$Body) { [string](Invoke-Gh POST "repos/$Repo/issues/$Num/comments" @{ body = $Body }).id }
function Edit-Comment([string]$Repo, [string]$Id, [string]$Body) {
  if (-not (Get-OwnComment $Repo $Id)) { return $false }
  [void](Invoke-Gh PATCH "repos/$Repo/issues/comments/$Id" @{ body = $Body }); $true
}
function Remove-Comment([string]$Repo, [string]$Id) {
  if (-not (Get-OwnComment $Repo $Id)) { return $false }
  [void](Invoke-Gh DELETE "repos/$Repo/issues/comments/$Id"); $true
}
# Collapse as outdated (ticked rating boxes stay readable). Never deletes a comment that can hold ratings.
function Hide-Comment([string]$Repo, [string]$Id) {
  $c = Get-OwnComment $Repo $Id
  if (-not $c) { return $false }
  try {
    $r = Invoke-GraphQL 'mutation($id:ID!){ minimizeComment(input:{subjectId:$id, classifier:OUTDATED}) { minimizedComment { isMinimized } } }' @{ id = $c.node_id }
    return [bool]$r.data.minimizeComment.minimizedComment.isMinimized
  } catch { Write-Status "collapse of $Id failed"; $false }
}

# Exactly one visible bot comment: collapse every earlier final (and delete the progress comment) except $Keep.
function Hide-OlderComments([string]$Repo, $Rec, [string]$Keep) {
  if ($Rec.progress -and $Rec.progress.id -and "$($Rec.progress.id)" -ne $Keep) { [void](Remove-Comment $Repo "$($Rec.progress.id)"); $Rec.progress = $null }
  $ids = @(Get-FinalIds $Rec) + @($Rec.replaceComments)
  foreach ($id in @($ids | ForEach-Object { [string]$_ } | Where-Object { $_ -and $_ -ne $Keep -and $_ -notin @($Rec.hidden) } | Select-Object -Unique)) {
    if (Hide-Comment $Repo $id) { $Rec.hidden = @(@($Rec.hidden) + $id) }
  }
  $Rec.replaceComments = @()
}

# The structure a review comment must have to be posted, or $null when it has it. merge.ps1 checks every candidate
# with this, so a malformed review counts as a failed run (retried, then reported) instead of failing to post.
function Get-CommentFormatError([string]$Body) {
  if ($Body -notlike "*$script:Marker*") { return 'comment has no reviewer marker' }
  if ($Body -notmatch '(?m)^### 🤖 AI (review|re-check) · ') { return 'comment has no "### 🤖 AI review ·" header' }
  $null
}

# Makes a model-written comment safe to post (the text comes from an agent that read untrusted PR content):
#   structure: must carry the marker and the AI review header;
#   HTML: only <details> <summary> <sub> <sup> <b> <strong> <em> <code> <kbd> <br> <picture> <img> (attributes dropped except
#         img src/alt/width; and <!-- --> markers) survive; other tags are shown as text. Allowed tags that an earlier
#         version escaped (&lt;b>, from comments carried forward) are restored, so re-sanitizing heals old text;
#   images: only from this repo's media branch (no tracking pixels or outside hosts);
#   mentions: only the PR author's @mention is kept;
#   length: capped below GitHub's 65,536-character limit, cutting at a section boundary.
function ConvertTo-SafeComment([string]$Body, $Cfg, [string]$Author, [string]$MediaPrefix) {
  $bad = Get-CommentFormatError $Body
  if ($bad) { throw $bad }
  $allowed = 'details', 'summary', 'sub', 'sup', 'b', 'strong', 'em', 'code', 'kbd', 'br', 'picture', 'img'
  $cleanTag = {
    param($m)
    $name = $m.Groups[2].Value.ToLowerInvariant(); $close = $m.Groups[1].Value
    if ($name -notin $allowed) { return '&lt;' + $m.Value.Substring(1) }
    if ($close) { return "</$name>" }
    $attrs = $m.Groups[3].Value
    switch ($name) {
      'details' { if ($attrs -match '\bopen\b') { return '<details open>' } else { return '<details>' } }
      'img' {
        $src = [regex]::Match($attrs, 'src\s*=\s*"([^"]+)"').Groups[1].Value
        if (-not $src.StartsWith($MediaPrefix)) { return '' }
        $alt = [regex]::Match($attrs, 'alt\s*=\s*"([^"]*)"').Groups[1].Value -replace '[<>"]', ''
        $w = [regex]::Match($attrs, 'width\s*=\s*"(\d+)"').Groups[1].Value
        $wa = if ($w) { ' width="' + $w + '"' } else { '' }
        return '<img src="' + $src + '" alt="' + $alt + '"' + $wa + '>'
      }
      default { return "<$name>" }
    }
  }
  $fix = {
    param([string]$s)
    # HTML comments (our markers) are kept as they are; everything else that looks like a tag is checked.
    $parts = [regex]::Split($s, '(<!--.*?-->)')
    ($parts | ForEach-Object {
        if ($_ -like '<!--*-->') { $_ } else {
          $x = [regex]::Replace($_, '&lt;(/?)(details|summary|sub|sup|b|strong|em|code|kbd|br)\s*/?>', '<$1$2>')
          $x = [regex]::Replace($x, '<(/?)([A-Za-z][\w-]*)((?:\s[^<>]*)?)/?>', $cleanTag)
          [regex]::Replace($x, '!\[([^\]]*)\]\(([^)\s]+)(\s+"[^"]*")?\)', { param($m) if ($m.Groups[2].Value.StartsWith($MediaPrefix)) { $m.Value } else { "_($($m.Groups[1].Value): image removed)_" } })
        } }) -join ''
  }
  $inFence = $false
  $lines = foreach ($line in ($Body -split "`r?`n")) {
    if ($line -match '^\s*(```|~~~)') { $inFence = -not $inFence; $line; continue }
    if ($inFence) { $line; continue }
    # Inline code spans are left alone (they render literally anyway).
    $segs = [regex]::Split($line, '(`+[^`]*`+)')
    ($segs | ForEach-Object { if ($_ -match '^`') { $_ } else { & $fix $_ } }) -join ''
  }
  $b = $lines -join "`n"
  if ($Cfg.mode -eq 'shadow') { $b = ConvertTo-ShadowBody $b }
  else {
    $z = [char]0x200B; $keep = "$Author"
    $inFence = $false
    $b = (($b -split "`n") | ForEach-Object {
        if ($_ -match '^\s*(```|~~~)') { $inFence = -not $inFence; $_; return }
        if ($inFence) { $_; return }
        [regex]::Replace($_, '(?<![\w`/.@])@([A-Za-z0-9][A-Za-z0-9-]{0,38})\b', { param($m) if ($keep -and $m.Groups[1].Value -ieq $keep) { $m.Value } else { "@$z$($m.Groups[1].Value)" } })
      }) -join "`n"
  }
  $max = [int]$Cfg.comment_max_chars
  if ($b.Length -gt $max) {
    $cut = $b.LastIndexOf("`n#### ", $max - 400)
    if ($cut -lt 1000) { $cut = $max - 400 }
    $b = $b.Substring(0, $cut) + "`n`n<sub>⚠️ The rest of this review was cut to fit GitHub's comment size limit.</sub>`n"
  }
  $b
}

# Every comment describes the whole PR at its current head, never only the latest push. Re-check output written in
# the older layout ("### 🤖 AI re-check", a lead paragraph about the push, "#### Previous findings") is turned into
# that shape: the header and sub line speak about the PR, and the push paragraph moves into a folded
# "Since the last review (prev → head)" block. Output that already has that block is left as it is.
function ConvertTo-WholePrComment([string]$Body, [string]$Head, [string]$Prev) {
  $h = "$Head".Substring(0, [Math]::Min(7, "$Head".Length)); $p = "$Prev".Substring(0, [Math]::Min(7, "$Prev".Length))
  $b = [regex]::Replace("$Body", '(?m)^### 🤖 AI re-check · ', '### 🤖 AI review · ')
  $b = [regex]::Replace($b, '(?m)^<sub>Re-checked (`[0-9a-f]+`) · changes since (`[0-9a-f]+`) · ', '<sub>Reviewed $1 · re-checked the changes since $2 · ')
  if ($b -notmatch '(?m)^#### Findings' -and $b -match '(?m)^#### Previous findings') { $b = [regex]::Replace($b, '(?m)^#### Previous findings', '#### Findings') }
  if ($b -match '<summary>Since the last review') { return $b }
  $lines = [Collections.Generic.List[string]]::new([string[]]($b -split "`n"))
  $sub = $lines.FindIndex([Predicate[string]] { param($l) $l -match '^<sub>(Reviewed|Re-checked) ' })
  $sec = $lines.FindIndex([Predicate[string]] { param($l) $l -match '^#### ' })
  if ($sub -lt 0 -or $sec -le $sub + 1) { return $b }
  $lead = @($lines.GetRange($sub + 1, $sec - $sub - 1) | ForEach-Object { $_ })
  $keep = @($lead | Where-Object { $_ -match '^(> |<!-- /?winapp-reviewer:status)' -or $_ -match '^⏸️|^\*\*Safe to approve CI\?\*\*' })
  $text = @($lead | Where-Object { $_ -notin $keep })
  if (-not (($text -join '').Trim())) { return $b }
  $fold = @('', "<details><summary>Since the last review (``$p`` → ``$h``)</summary>", '') + @($text | Where-Object { $_.Trim() }) + @('', '</details>', '')
  $lines.RemoveRange($sub + 1, $sec - $sub - 1)
  $lines.InsertRange($sub + 1, [string[]](@($keep) + $fold))
  $lines -join "`n"
}

# --- Recorded clips ------------------------------------------------------------------------------------------------
# Media files are committed to a public branch: only real images and MP4s, by file signature, at most 25 MB.
function Test-MediaFile([string]$Path) {
  if (-not (Test-Path -LiteralPath $Path -PathType Leaf) -or (Get-Item -LiteralPath $Path).Length -gt 25MB) { return $false }
  $b = [IO.File]::ReadAllBytes($Path); $ext = [IO.Path]::GetExtension($Path).TrimStart('.').ToLowerInvariant()
  if ($b.Length -lt 16) { return $false }
  $a = { param($i, $n) [Text.Encoding]::ASCII.GetString($b, $i, $n) }
  switch ($ext) {
    'png' { return $b[0] -eq 0x89 -and (& $a 1 3) -eq 'PNG' }
    { $_ -in 'jpg', 'jpeg' } { return $b[0] -eq 0xFF -and $b[1] -eq 0xD8 }
    'gif' { return (& $a 0 4) -eq 'GIF8' }
    'webp' { return (& $a 0 4) -eq 'RIFF' -and (& $a 8 4) -eq 'WEBP' }
    'mp4' { return (& $a 4 4) -eq 'ftyp' }
  }
  $false
}
# One clip in the comment: a label, its animated preview (or still) linking to the full MP4, and a caption. Stacked,
# not side by side: at a comment's width two 960 px previews would shrink to unreadable desktop text.
function Get-ClipLabel([string]$Name, $Video = $null) {
  $n = $Name.ToLowerInvariant() -replace '^r\d+-', ''
  $build = if ($Video -and $Video.build) { "$($Video.build)" } elseif ($n -like 'before*') { 'main' } elseif ($n -like 'after*') { 'pr' } else { '' }
  $inst = if ($Video -and $Video.install) { "$($Video.install)" } elseif ($n -match 'msix') { 'msix' } else { 'exe' }
  $side = switch ($build) { 'main' { 'Before · main' } 'pr' { 'After · this PR' } default { $null } }
  if (-not $side) { return $Name }
  "$side · $(if ($inst -eq 'msix') { 'MSIX install' } else { 'portable exe' })"
}
function Format-ClipBlock([string]$Mp4Url, [string]$PreviewUrl, [bool]$Still, $Seconds, [string]$Label, [string]$What = '') {
  $len = if ($Seconds -and [double]$Seconds -gt 0) { ", $([math]::Round([double]$Seconds)) s" } else { '' }
  $alt = ("$Label$(if ($What) { ": $What" })$(if ($Still) { ' (still frame)' })") -replace '[\[\]<>|]', ''
  @("**$Label**", '', "[![$alt]($PreviewUrl)]($Mp4Url)", "<sub>▶ [Full recording (MP4$len)]($Mp4Url)</sub>", '') -join "`n"
}
# A posted clip line that has no preview yet: "▶️ [name.mp4 · 15 s](https://github.com/<repo>/blob/<commit>/<path>.mp4?raw=true)".
function Get-ClipLinkPattern([string]$Repo) {
  '(?m)^▶️ \[(?<name>[^\]\s]+?\.mp4)(?: · (?<secs>\d+) s)?\]\((?<url>https://github\.com/' + [regex]::Escape($Repo) +
  '/blob/(?<commit>[0-9a-f]{40})/(?<path>[^?)\s]+\.mp4)\?raw=true)\)[ \t]*$'
}
# Republish: turns such clip lines into preview blocks. $Preview maps "<mp4 path>" to @{ url; still }.
function Update-ClipLinks([string]$Text, [string]$Repo, [hashtable]$Preview) {
  [regex]::Replace("$Text", (Get-ClipLinkPattern $Repo), {
      param($m)
      $p = $Preview[$m.Groups['path'].Value]
      if (-not $p) { return $m.Value }
      (Format-ClipBlock $m.Groups['url'].Value $p.url ([bool]$p.still) $m.Groups['secs'].Value (Get-ClipLabel $m.Groups['name'].Value)).TrimEnd()
    })
}

# --- Labels and the AI review check ------------------------------------------------------------------------------------

function Set-AiLabel([string]$Repo, [int]$Num, [string]$Name) {
  $defs = Get-AiLabelDefs
  $have = @((Invoke-Gh GET "repos/$Repo/labels?per_page=100" -Paginate) | ForEach-Object { $_.name })
  # Parallel runs can create the same label at once: GitHub's 422 already_exists means it's there now, which is the goal.
  foreach ($d in $defs.Values) {
    if ($d.name -in $have) { continue }
    try { [void](Invoke-Gh POST "repos/$Repo/labels" @{ name = $d.name; color = $d.color; description = $d.description }) }
    catch { if ("$($_.Exception.Message)" -notmatch 'already_exists') { throw } }
  }
  $cur = @((Invoke-Gh GET "repos/$Repo/issues/$Num/labels") | ForEach-Object { $_.name })
  foreach ($l in @($cur | Where-Object { $_.StartsWith('ai-review: ') -and $_ -ne $Name })) { [void](Invoke-Gh DELETE "repos/$Repo/issues/$Num/labels/$([uri]::EscapeDataString($l))" -AllowMissing) }
  if ($Name -and $Name -notin $cur) { [void](Invoke-Gh POST "repos/$Repo/issues/$Num/labels" @{ labels = @($Name) }) }
}

# The "AI review" check run on the head commit (Get-ReviewCheck). "Reviewing" reuses a check run still in progress on
# that commit (a retry after a failed attempt), and a result completes every one still in progress, so a yellow
# "reviewing" check never stays behind.
function Set-ReviewCheck($Cfg, [string]$Sha, [string]$Phase, [string]$Key = '', [int]$Blocking = 0, [int]$NeedsCheck = 0, [string]$Reason = '', [string]$Url = $null) {
  $c = Get-ReviewCheck $Phase $Key $Blocking $NeedsCheck $Reason
  $repo = $Cfg.target_repo; $name = "$($Cfg.check_name)"
  $b = [ordered]@{ name = $name; status = $c.status; output = @{ title = $c.title; summary = $(if ($Url) { "$($c.title). [Open the AI review]($Url)" } else { $c.title }) } }
  if ($c.conclusion) { $b.conclusion = $c.conclusion; $b.completed_at = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ') }
  if ($Url) { $b.details_url = $Url }
  try {
    $have = Invoke-Gh GET "repos/$repo/commits/$Sha/check-runs?check_name=$([uri]::EscapeDataString($name))&filter=all&per_page=100" -AllowMissing
    $open = @(@($have.check_runs) | Where-Object { $_ -and $_.status -ne 'completed' -and "$($_.app.slug)" -eq 'github-actions' })
    if (-not $c.conclusion) { $open = @($open | Select-Object -First 1) }
    foreach ($r in $open) { [void](Invoke-Gh PATCH "repos/$repo/check-runs/$($r.id)" $b) }
    if (-not $open.Count) { $b.head_sha = $Sha; [void](Invoke-Gh POST "repos/$repo/check-runs" $b) }
    Write-Status "check $name=$(if ($c.conclusion) { $c.conclusion } else { $c.status })"
  } catch { Write-Status 'check failed' }
}

# --- Public CLI surface (main build vs PR build) ------------------------------------------------------------------
# Flattens `winapp --cli-schema` output into one record per command, option and argument, without help text.
function Get-CliSurface($schema) {
  $acc = [ordered]@{}
  $get = { param($d, $k) if ($d -is [Collections.IDictionary] -and $d.Contains($k)) { $d[$k] } else { $null } }
  $one = { param($v) if ($null -eq $v) { '' } elseif ($v -is [Collections.IEnumerable] -and $v -isnot [string]) { (@($v | ForEach-Object { "$_" }) | Sort-Object) -join ', ' } else { "$v" } }
  $walk = {
    param($node, [string]$path)
    $acc["command|$path|"] = [ordered]@{ kind = 'command'; command = $path; name = ''; hidden = [bool](& $get $node 'hidden'); props = [ordered]@{ aliases = (& $one (& $get $node 'aliases')) } }
    foreach ($section in 'options', 'arguments') {
      $items = & $get $node $section
      if ($items -isnot [Collections.IDictionary]) { continue }
      foreach ($n in $items.Keys) {
        $o = $items[$n]; $ar = & $get $o 'arity'
        $props = [ordered]@{
          aliases = (& $one (& $get $o 'aliases')); type = "$(& $get $o 'valueType')"
          default = $(if (& $get $o 'hasDefaultValue') { & $one (& $get $o 'defaultValue') } else { '' })
          required = "$([bool](& $get $o 'required'))"; values = "$(& $get $o 'helpName')"; arity = "$(& $get $ar 'minimum')..$(& $get $ar 'maximum')"
        }
        $kind = $section.TrimEnd('s')
        $acc["$kind|$path|$n"] = [ordered]@{ kind = $kind; command = $path; name = "$n"; hidden = [bool](& $get $o 'hidden'); props = $props }
      }
    }
    $subs = & $get $node 'subcommands'
    if ($subs -is [Collections.IDictionary]) { foreach ($n in $subs.Keys) { & $walk $subs[$n] "$path $n" } }
  }
  & $walk $schema "$(if (& $get $schema 'name') { & $get $schema 'name' } else { 'winapp' })"
  $acc
}

# What the PR changes in the CLI's public surface. Each change: change (added|removed|changed), kind (command|option|
# argument), command, name, details (one line per changed property), breaking, why. Children of an added or removed
# command are folded into that command's line. Help text is ignored.
function Compare-CliSchema($Before, $After) {
  $b = Get-CliSurface $Before; $a = Get-CliSurface $After
  $out = [Collections.Generic.List[object]]::new()
  $under = { param($r, $cmds) foreach ($c in $cmds) { if ($r.command -eq $c -or $r.command.StartsWith("$c ")) { if (-not ($r.kind -eq 'command' -and $r.command -eq $c)) { return $true } } }; $false }
  $newCmds = @($a.Keys | Where-Object { $_ -like 'command|*' -and -not $b.Contains($_) } | ForEach-Object { $a[$_].command })
  $goneCmds = @($b.Keys | Where-Object { $_ -like 'command|*' -and -not $a.Contains($_) } | ForEach-Object { $b[$_].command })
  $children = { param($set, [string]$cmd) @($set.Values | Where-Object { $_.kind -ne 'command' -and $_.command -eq $cmd -and -not $_.hidden } | ForEach-Object { $_.name }) }
  foreach ($k in $a.Keys) {
    if ($b.Contains($k)) { continue }
    $r = $a[$k]
    if (& $under $r $newCmds) { continue }
    $req = $r.kind -eq 'argument' -and $r.props.arity -match '^[1-9]' -or $r.kind -eq 'option' -and $r.props.required -eq 'True'
    $d = @(); if ($r.kind -eq 'command') { $c = @(& $children $a $r.command); if ($c.Count) { $d += "options and arguments: $($c -join ', ')" } }
    elseif ($r.props.aliases) { $d += "aliases: $($r.props.aliases)" }
    $out.Add([ordered]@{ change = 'added'; kind = $r.kind; command = $r.command; name = $r.name; details = $d; hidden = $r.hidden
        breaking = [bool]$req; why = $(if ($req) { "new required $($r.kind): existing commands that don't pass it stop working" } else { '' }) })
  }
  foreach ($k in $b.Keys) {
    if ($a.Contains($k)) { continue }
    $r = $b[$k]
    if (& $under $r $goneCmds) { continue }
    $out.Add([ordered]@{ change = 'removed'; kind = $r.kind; command = $r.command; name = $r.name; details = @(); hidden = $r.hidden
        breaking = -not $r.hidden; why = $(if ($r.hidden) { 'it was hidden' } else { "scripts that use this $($r.kind) stop working" }) })
  }
  foreach ($k in $a.Keys) {
    if (-not $b.Contains($k)) { continue }
    $x = $b[$k]; $y = $a[$k]; $d = @(); $why = @()
    foreach ($p in $y.props.Keys) {
      $o = "$($x.props[$p])"; $n = "$($y.props[$p])"
      if ($o -ceq $n) { continue }
      $d += "$p`: $(if ($o) { $o } else { '(none)' }) → $(if ($n) { $n } else { '(none)' })"
      switch ($p) {
        'aliases' { $lost = @($o -split ', ' | Where-Object { $_ -and $_ -notin @($n -split ', ') }); if ($lost) { $why += "alias $($lost -join ', ') removed" } }
        'type' { $why += 'value type changed' }
        'default' { $why += 'default changed: existing commands behave differently' }
        'required' { if ($n -eq 'True') { $why += 'now required' } }
        'arity' { $why += 'number of values changed' }
        'values' { $lost = @($o -split '\|' | Where-Object { $_ -and $_ -notin @($n -split '\|') }); if ($lost) { $why += "value $($lost -join ', ') removed" } }
      }
    }
    if ($x.hidden -ne $y.hidden) { $d += "hidden: $($x.hidden) → $($y.hidden)" }
    if (-not $d.Count) { continue }
    $out.Add([ordered]@{ change = 'changed'; kind = $y.kind; command = $y.command; name = $y.name; details = $d; hidden = $y.hidden
        breaking = [bool]$why.Count; why = ($why -join '; ') })
  }
  $out.ToArray()
}
Export-ModuleMember -Function *

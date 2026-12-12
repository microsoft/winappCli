# WinApp Reviewer on GitHub Actions: GitHub I/O for the Linux jobs (poll, publish, mirror, collect). The decision and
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

# Makes a model-written comment safe to post (the text comes from an agent that read untrusted PR content):
#   structure: must carry the marker and the AI review header;
#   HTML: only <details> <summary> <sub> <b> <picture> <img> <br> (attributes dropped except img src/alt/width; and <!-- --> markers) survive; other tags are shown as text;
#   images: only from this repo's media branch (no tracking pixels or outside hosts);
#   mentions: shadow mode defuses every @mention and #/URL reference (WorkerCore ConvertTo-ShadowBody); live mode
#             keeps only the PR author's @mention;
#   length: capped below GitHub's 65,536-character limit, cutting at a section boundary.
function ConvertTo-SafeComment([string]$Body, $Cfg, [string]$Author, [string]$MediaPrefix) {
  if ($Body -notlike "*$script:Marker*") { throw 'comment has no reviewer marker' }
  if ($Body -notmatch '(?m)^### 🤖 AI (review|re-check) · ') { throw 'comment has no "### 🤖 AI review ·" header' }
  $allowed = 'details', 'summary', 'sub', 'b', 'picture', 'img', 'br'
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
          $x = [regex]::Replace($_, '<(/?)([A-Za-z][\w-]*)((?:\s[^<>]*)?)/?>', $cleanTag)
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

# --- Labels and commit status ------------------------------------------------------------------------------------

function Set-AiLabel([string]$Repo, [int]$Num, [string]$Name) {
  $defs = Get-AiLabelDefs
  $have = @((Invoke-Gh GET "repos/$Repo/labels?per_page=100" -Paginate) | ForEach-Object { $_.name })
  foreach ($d in $defs.Values) { if ($d.name -notin $have) { [void](Invoke-Gh POST "repos/$Repo/labels" @{ name = $d.name; color = $d.color; description = $d.description }) } }
  $cur = @((Invoke-Gh GET "repos/$Repo/issues/$Num/labels") | ForEach-Object { $_.name })
  foreach ($l in @($cur | Where-Object { $_.StartsWith('ai-review: ') -and $_ -ne $Name })) { [void](Invoke-Gh DELETE "repos/$Repo/issues/$Num/labels/$([uri]::EscapeDataString($l))" -AllowMissing) }
  if ($Name -and $Name -notin $cur) { [void](Invoke-Gh POST "repos/$Repo/issues/$Num/labels" @{ labels = @($Name) }) }
}

function Set-ReviewStatus($Cfg, [string]$Sha, [string]$Phase, [int]$Blocking = 0, [string]$Reason = '', [string]$Url = $null) {
  $s = Get-ReviewStatus $Phase $Sha $Blocking $Reason
  $b = @{ state = $s.state; context = $Cfg.status_context; description = $s.description }
  if ($Url) { $b.target_url = $Url }
  try { [void](Invoke-Gh POST "repos/$($Cfg.target_repo)/statuses/$Sha" $b); Write-Status "status $($Cfg.status_context)=$($s.state)" } catch { Write-Status "status failed" }
}

Export-ModuleMember -Function *

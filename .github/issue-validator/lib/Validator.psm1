# Issue validator: GitHub I/O and the comment sanitizer for the post job (Linux, GITHUB_TOKEN with issues/contents
# write on this repo only, no Copilot token). Adapted from the AI reviewer's .github/ai-review/lib (Invoke-Gh,
# Add-BranchFiles, Test-MediaFile, ConvertTo-SafeComment, ConvertTo-ShadowBody) for the "### 🤖 Issue check ·" header.
Set-StrictMode -Version 3.0
$script:Marker = '<!-- winapp-issue-validator'

function Write-Status([string]$m) { Write-Host ("{0:HH:mm:ss} {1}" -f (Get-Date).ToUniversalTime(), $m) }

function Invoke-Gh([string]$Method, [string]$Path, $Body = $null, [switch]$AllowMissing) {
  $args_ = @('api', '-X', $Method, $Path, '-H', 'X-GitHub-Api-Version: 2022-11-28')
  $tmp = $null
  if ($null -ne $Body) { $tmp = [IO.Path]::GetTempFileName(); $Body | ConvertTo-Json -Depth 20 -Compress | Set-Content $tmp -Encoding UTF8 -NoNewline; $args_ += @('--input', $tmp) }
  $err = [IO.Path]::GetTempFileName()
  try { $o = & gh @args_ 2> $err; $code = $LASTEXITCODE; $e = Get-Content $err -Raw -ErrorAction SilentlyContinue }
  finally { if ($tmp) { Remove-Item $tmp -ErrorAction SilentlyContinue }; Remove-Item $err -ErrorAction SilentlyContinue }
  if ($code) {
    if ($AllowMissing -and "$e$o" -match 'HTTP 404|Not Found') { return $null }
    throw "gh api $Method $Path failed: $("$e".Trim())"
  }
  $t = ($o -join "`n").Trim()
  if (-not $t) { return $null }
  $t | ConvertFrom-Json -AsHashtable -DateKind String
}

function Get-BranchSha([string]$Repo, [string]$Branch) {
  $r = Invoke-Gh GET "repos/$Repo/git/ref/heads/$Branch" -AllowMissing
  if ($r) { $r.object.sha } else { $null }
}

# One commit with the given files on a data branch (created as an orphan if missing), via the git data API.
function Add-BranchFiles([string]$Repo, [string]$Branch, [hashtable]$Files, [string]$Message) {
  $tree = foreach ($p in $Files.Keys) {
    $b = Invoke-Gh POST "repos/$Repo/git/blobs" @{ content = [Convert]::ToBase64String([IO.File]::ReadAllBytes($Files[$p])); encoding = 'base64' }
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
      if ("$_" -notmatch 'not a fast forward|Reference already exists|422') { throw }
      Start-Sleep -Seconds (2 + 2 * $i)
    }
  }
  throw "couldn't commit to $Branch after 6 tries"
}

# Every comment on an issue (all pages), oldest first.
function Get-IssueComments([string]$Repo, [int]$Number) {
  $all = [Collections.Generic.List[object]]::new()
  for ($p = 1; $p -le 50; $p++) {
    $page = @(Invoke-Gh GET "repos/$Repo/issues/$Number/comments?per_page=100&page=$p" | ForEach-Object { $_ })
    foreach ($c in $page) { $all.Add($c) }
    if ($page.Count -lt 100) { break }
  }
  , $all.ToArray()
}

# Only real images, by file signature, at most 10 MB.
function Test-MediaFile([string]$Path) {
  if (-not (Test-Path -LiteralPath $Path -PathType Leaf) -or (Get-Item -LiteralPath $Path).Length -gt 10MB) { return $false }
  $b = [IO.File]::ReadAllBytes($Path); $ext = [IO.Path]::GetExtension($Path).TrimStart('.').ToLowerInvariant()
  if ($b.Length -lt 16) { return $false }
  $a = { param($i, $n) [Text.Encoding]::ASCII.GetString($b, $i, $n) }
  switch ($ext) {
    'png' { return $b[0] -eq 0x89 -and (& $a 1 3) -eq 'PNG' }
    { $_ -in 'jpg', 'jpeg' } { return $b[0] -eq 0xFF -and $b[1] -eq 0xD8 }
    'gif' { return (& $a 0 4) -eq 'GIF8' }
    'webp' { return (& $a 0 4) -eq 'RIFF' -and (& $a 8 4) -eq 'WEBP' }
  }
  $false
}

# --- The comment's hidden state ------------------------------------------------------------------------------------
# One footer line, appended by publish.ps1 AFTER sanitizing (which strips every other HTML comment), and read only when
# it is the very last thing in the comment, so text the agent wrote can never stand in for it.
$script:StatePrefix = '<!-- winapp-issue-validator:state '
function Format-StateFooter([System.Collections.IDictionary]$State) { "$script:StatePrefix$($State | ConvertTo-Json -Compress) -->" }
function Get-ValidatorState([string]$Body) {
  $m = [regex]::Match("$Body", '<!-- winapp-issue-validator:state (\{[^\r\n]*?\}) -->\s*\z')
  if (-not $m.Success) { return $null }
  try { $m.Groups[1].Value | ConvertFrom-Json -DateKind String } catch { $null }
}
# Replaces the state footer of an existing comment (keeping its text), or adds one.
function Set-StateFooter([string]$Body, [System.Collections.IDictionary]$State) {
  $b = [regex]::Replace("$Body", '\s*<!-- winapp-issue-validator:state \{[^\r\n]*?\} -->\s*\z', '')
  $b.TrimEnd() + "`n" + (Format-StateFooter $State) + "`n"
}

# --- The comment sanitizer -----------------------------------------------------------------------------------------
# CommonMark fenced code: an opening fence is 3+ backticks or tildes indented at most 3 spaces; it closes on the same
# character, at least as long, with nothing after it. Returns the per-line "inside a fence" flags, and the fence still
# open at the end (or $null).
function Get-FenceMap([string[]]$Lines) {
  $open = $null; $map = [bool[]]::new($Lines.Count)
  for ($i = 0; $i -lt $Lines.Count; $i++) {
    $m = [regex]::Match($Lines[$i], '^ {0,3}(`{3,}|~{3,})(.*)$')
    if ($open) {
      $map[$i] = $true
      if ($m.Success -and $m.Groups[1].Value[0] -eq $open[0] -and $m.Groups[1].Value.Length -ge $open.Length -and $m.Groups[2].Value.Trim() -eq '') { $open = $null }
    } elseif ($m.Success -and -not ($m.Groups[1].Value[0] -eq '`' -and $m.Groups[2].Value.Contains('`'))) {
      $map[$i] = $true; $open = $m.Groups[1].Value
    }
  }
  @{ inside = $map; open = $open }
}

# Makes the model-written comment safe to post (the agent read untrusted issue text). Defenses that matter are applied
# to EVERY line, inside code or not, so a disagreement with GitHub's Markdown parser about what is code can't be used:
#   mentions:  every @name gets a zero-width space, except the issue author's (-Author, from the API, not the agent);
#   images:    a Markdown image survives only as exactly ![alt](<url>) with <url> matching -MediaPattern; every other
#              "![" (inline, reference-style, spaced) is escaped; tags that can load a resource (img, picture, source,
#              video, audio, svg, iframe, object, embed, input, link, style, base, form, meta, track, image) are escaped;
#   comments:  every HTML comment except the exact marker is removed (only publish.ps1 writes the state footer).
# Outside fenced code, any other tag not in a small allowlist (details summary sub sup b strong em code kbd br) is
# escaped too. A fence left open at the end is closed. Length is capped below GitHub's limit.
$script:LoadTags = 'img|image|picture|source|video|audio|track|svg|iframe|frame|object|embed|input|link|style|base|form|meta'
function ConvertTo-SafeComment([string]$Body, [string]$Author, [Parameter(Mandatory)][string]$MediaPattern, [int]$Max = 60000) {
  $marker = '<!-- winapp-issue-validator v1 -->'
  if (-not $Body.Contains($marker)) { throw 'comment has no validator marker' }
  if ($Body -notmatch '(?m)^### 🤖 Issue check · ') { throw 'comment has no "### 🤖 Issue check ·" header' }
  $z = [char]0x200B
  $b = $Body -replace "`r`n", "`n"
  # HTML comments (also multi-line ones), except the marker.
  $b = [regex]::Replace($b, '<!--[\s\S]*?(-->|\z)', { param($m) if ($m.Value -eq $marker) { $m.Value } else { '' } })
  $lines = $b -split "`n"
  $fm = Get-FenceMap $lines
  $allowed = 'details', 'summary', 'sub', 'sup', 'b', 'strong', 'em', 'code', 'kbd', 'br'
  $img = "!\[([^\]\r\n]*)\]\(($MediaPattern)\)"
  for ($i = 0; $i -lt $lines.Count; $i++) {
    $l = $lines[$i]
    # Images: keep exact allowed ones (placeholders), escape every other "![".
    $keep = [Collections.Generic.List[string]]::new()
    $l = [regex]::Replace($l, $img, { param($m) $keep.Add($m.Value); "`u{E000}$($keep.Count - 1)`u{E001}" })
    $l = $l.Replace('![', '!\[')
    $l = [regex]::Replace($l, "<(?=/?\s*(?:$script:LoadTags)\b)", '&lt;', 'IgnoreCase')
    if (-not $fm.inside[$i]) {
      $l = [regex]::Replace($l, '<(/?)([A-Za-z][\w-]*)((?:\s[^<>]*)?)/?>', {
          param($m)
          $name = $m.Groups[2].Value.ToLowerInvariant()
          if ($name -notin $allowed) { return '&lt;' + $m.Value.Substring(1) }
          if ($m.Groups[1].Value) { return "</$name>" }
          if ($name -eq 'details' -and $m.Groups[3].Value -match '\bopen\b') { return '<details open>' }
          "<$name>"
        })
    }
    $l = [regex]::Replace($l, "`u{E000}(\d+)`u{E001}", { param($m) $keep[[int]$m.Groups[1].Value] })
    # Mentions, everywhere. GitHub decodes entities first (inside HTML even without the ";"), so an encoded @ becomes a
    # plain one, and a name continued by an entity or a backslash is never the author's. Only word@ is left alone
    # (an email, name@1.2.3), unless that word is itself an @name or an entity (&nbsp@name).
    $l = [regex]::Replace($l, '&(?:#0*64(?!\d)|#x0*40(?![0-9a-f])|commat(?=;));?', '@', 'IgnoreCase')
    $lines[$i] = [regex]::Replace($l, '(?:(?<![A-Za-z0-9])|(?<=[@&][\w#-]*))@(?=[A-Za-z0-9&])([A-Za-z0-9_-]*)([&\\]?)', {
        param($m) if ($Author -and $m.Value -ieq "@$Author") { $m.Value } else { "@$z$($m.Value.Substring(1))" } })
  }
  $b = $lines -join "`n"
  if ($b.Length -gt $Max) { $b = $b.Substring(0, $Max - 200); $fm = Get-FenceMap ($b -split "`n"); $b += "`n`n<sub>⚠️ Cut to fit GitHub's comment size limit.</sub>" }
  if ($fm.open) { $b = $b.TrimEnd() + "`n" + $fm.open }
  $b.TrimEnd() + "`n"
}

# A field of an API object (hashtable) or JSON object, or $null when it's missing (the module runs in strict mode).
function Get-Field($o, [string]$name) { if ($null -eq $o) { return $null }; if ($o -is [Collections.IDictionary]) { return $o[$name] }; $p = $o.PSObject.Properties[$name]; if ($p) { $p.Value } else { $null } }

# --- Decisions (pure functions, so they can be tested without GitHub) ----------------------------------------------
# Whether an event starts a validation. $Issue: the issue from the API (state, labels, user, body, pull_request).
# $Comments: its comments, oldest first. $LabeledBy: who added the trigger label (for 'labeled'). $IsWriter: scriptblock
# login -> bool (write access). Returns @{ go; why; out } (out: runs, body_sha, kind).
function Get-RouteDecision([string]$Reason, $Issue, $Comments, $Cfg, [string]$Actor = '', [string]$EventLabel = '',
  [string]$LabeledBy = '', [scriptblock]$IsWriter = { $false }) {
  $bot = 'github-actions[bot]'
  $r = { param($go, $why, $o = @{}) @{ go = [bool]$go; why = $why; out = $o } }
  if (Get-Field $Issue 'pull_request') { return & $r $false 'a pull request, not an issue' }
  if ((Get-Field $Issue 'state') -ne 'open') { return & $r $false 'issue is closed' }
  $labels = @(Get-Field $Issue 'labels' | ForEach-Object { Get-Field $_ 'name' })
  if ($Cfg.trigger_label.name -notin $labels) { return & $r $false "no '$($Cfg.trigger_label.name)' label" }
  # Our last result: one comment, ending in the state footer publish.ps1 wrote (read only from the very end, so text the
  # agent put in the comment can't stand in for it). Failed attempts are counted there too.
  $own = @($Comments | Where-Object { (Get-Field (Get-Field $_ 'user') 'login') -eq $bot -and "$(Get-Field $_ 'body')" -like '*<!-- winapp-issue-validator v*' }) | Select-Object -Last 1
  $state = if ($own) { Get-ValidatorState "$(Get-Field $own 'body')" } else { $null }
  $runs = if ($state -and ((Get-Field $state 'runs') -as [int])) { [math]::Max(1, [int](Get-Field $state 'runs')) } elseif ($own) { 1 } else { 0 }
  $validatedAt = if ($state -and (Get-Field $state 'validated_at')) { "$(Get-Field $state 'validated_at')" } elseif ($own) { "$(Get-Field $own 'updated_at')" } else { '' }
  $bodySha = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes("$(Get-Field $Issue 'body')"))).Replace('-', '').Substring(0, 16)
  $out = @{ runs = $runs + 1; body_sha = $bodySha; reason = $Reason }
  $cap = [int]$Cfg.max_runs_per_issue
  switch ($Reason) {
    'labeled' {
      if ($EventLabel -and $EventLabel -ne $Cfg.trigger_label.name) { return & $r $false "label '$EventLabel' isn't the trigger" }
      if (-not (& $IsWriter $LabeledBy)) { return & $r $false "'$($Cfg.trigger_label.name)' was added by '$LabeledBy', who isn't a maintainer" }
      if ($runs -ge $cap) { return & $r $false "run cap ($cap) reached; dispatch with reason=manual" }
      $out.kind = if ($own) { 'rerun' } else { 'full' }
      return & $r $true "'$($Cfg.trigger_label.name)' added by @$LabeledBy" $out
    }
    'author-update' {
      if ($Cfg.verdict_labels.'needs-info'.name -notin $labels) { return & $r $false 'not waiting on the author' }
      if (-not $own) { return & $r $false 'no earlier validation' }
      $author = "$(Get-Field (Get-Field $Issue 'user') 'login')"
      $new = @($Comments | Where-Object { $u = Get-Field $_ 'user'; (Get-Field $u 'login') -eq $author -and (Get-Field $u 'type') -ne 'Bot' -and "$(Get-Field $_ 'created_at')" -gt $validatedAt })
      $sha0 = Get-Field $state 'body_sha'; $edited = $sha0 -and $sha0 -ne $bodySha -and $Actor -eq $author
      if (-not $new.Count -and -not $edited) { return & $r $false 'no new information from the author since the last validation' }
      # The author answered, but no new check will run: hand the issue to maintainers (Get-HandoffChanges).
      if ($runs -ge $cap) { return & $r $false "run cap ($cap) reached after the author's reply; handing over to maintainers" @{ handoff = 'true' } }
      $out.kind = 'rerun'
      return & $r $true "author update: $($new.Count) new comment(s)$(if ($edited) { ', body edited' })" $out
    }
    'manual' { $out.kind = if ($own) { 'rerun' } else { 'full' }; return & $r $true "dispatched by @$Actor" $out }
  }
  & $r $false "unknown reason '$Reason'"
}

# The label changes for a result. Only labels from config's lists, only labels that exist ($Have), at most 3 areas; the
# type only when the issue has none; needs-author-response added with needs-info, and removed otherwise only if the bot
# added it ($BotAddedNeedsAuthor). Returns @{ add; remove }.
function Get-LabelChanges($Meta, $Cfg, [string[]]$Current, [string[]]$Have, [bool]$BotAddedNeedsAuthor = $false) {
  $add = [Collections.Generic.List[string]]::new(); $remove = [Collections.Generic.List[string]]::new()
  $ok = { param($n) $n -and $n -in $Have }
  $v = "$(Get-Field $Meta 'verdict')"; $vname = Get-Field (Get-Field $Cfg.verdict_labels $v) 'name'
  if (& $ok $vname) { $add.Add($vname) }
  foreach ($p in $Cfg.verdict_labels.PSObject.Properties) { if ($p.Value.name -ne $vname -and $p.Value.name -in $Current) { $remove.Add($p.Value.name) } }
  $type = "$(Get-Field $Meta 'type')"; if ($type -in $Cfg.type_labels -and -not @($Current | Where-Object { $_ -in $Cfg.type_labels }).Count -and (& $ok $type)) { $add.Add($type) }
  foreach ($a in @(@(Get-Field $Meta 'areas') | Where-Object { "$_" -in $Cfg.area_labels.PSObject.Properties.Name } | Select-Object -First 3)) { if (& $ok "$a") { $add.Add("$a") } }
  if ((Get-Field $Meta 'duplicate_of') -and (& $ok $Cfg.duplicate_label)) { $add.Add($Cfg.duplicate_label) }
  $na = $Cfg.needs_author_label
  if ($v -eq 'needs-info') { if (& $ok $na) { $add.Add($na) } }
  elseif ($na -in $Current -and $BotAddedNeedsAuthor) { $remove.Add($na) }
  @{ add = @($add | Where-Object { $_ -notin $Current } | Select-Object -Unique); remove = @($remove | Select-Object -Unique) }
}
# When the author has replied but no new verdict will be posted (the re-run failed, or the run cap was reached), the
# bot hands the issue to maintainers: its own needs-author-response is swapped for needs-maintainer-response, so the
# stale workflow doesn't close an issue whose author answered. A needs-author-response a maintainer added stays.
# Returns @{ add; remove } (empty when there's nothing to do).
function Get-HandoffChanges([string[]]$Current, $Cfg, [bool]$BotAddedNeedsAuthor) {
  $na = $Cfg.needs_author_label; $nm = $Cfg.needs_maintainer_label
  if ($na -notin $Current -or -not $BotAddedNeedsAuthor) { return @{ add = @(); remove = @() } }
  @{ add = @(if ($nm -and $nm -notin $Current) { $nm }); remove = @($na) }
}

Export-ModuleMember -Function *
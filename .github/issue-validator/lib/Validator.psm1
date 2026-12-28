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

# -Shadow (testing in another repo): nothing posted may notify anyone or add a backlink. Every @mention and
# #N / owner/repo#N reference gets a zero-width space; github.com issue/PR URLs become code (no cross-reference).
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

# Makes the model-written comment safe to post (the agent read untrusted issue text):
#   structure: the marker and the "### 🤖 Issue check ·" header;
#   HTML: only details summary sub sup b strong em code kbd br img (img: src/alt/width) survive; other tags become text;
#   images: only from -MediaPrefix (first pass: relative media/ paths; second pass: our media branch);
#   mentions: -Shadow defuses every @mention and reference; otherwise only the issue author's @mention is kept;
#   length: capped below GitHub's 65,536-character limit.
function ConvertTo-SafeComment([string]$Body, [string]$Author, [string]$MediaPrefix, [switch]$Shadow, [int]$Max = 60000) {
  if ($Body -notlike "*$script:Marker*") { throw 'comment has no validator marker' }
  if ($Body -notmatch '(?m)^### 🤖 Issue check · ') { throw 'comment has no "### 🤖 Issue check ·" header' }
  $allowed = 'details', 'summary', 'sub', 'sup', 'b', 'strong', 'em', 'code', 'kbd', 'br', 'img'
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
        return '<img src="' + $src + '" alt="' + $alt + '"' + $(if ($w) { ' width="' + $w + '"' } else { '' }) + '>'
      }
      default { return "<$name>" }
    }
  }
  $fix = {
    param([string]$s)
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
    $segs = [regex]::Split($line, '(`+[^`]*`+)')
    ($segs | ForEach-Object { if ($_ -match '^`') { $_ } else { & $fix $_ } }) -join ''
  }
  $b = $lines -join "`n"
  if ($Shadow) { $b = ConvertTo-ShadowBody $b }
  else {
    $z = [char]0x200B; $inFence = $false
    $b = (($b -split "`n") | ForEach-Object {
        if ($_ -match '^\s*(```|~~~)') { $inFence = -not $inFence; $_; return }
        if ($inFence) { $_; return }
        [regex]::Replace($_, '(?<![\w`/.@])@([A-Za-z0-9][A-Za-z0-9-]{0,38})\b', { param($m) if ($Author -and $m.Groups[1].Value -ieq $Author) { $m.Value } else { "@$z$($m.Groups[1].Value)" } })
      }) -join "`n"
  }
  if ($b.Length -gt $Max) { $b = $b.Substring(0, $Max - 200) + "`n`n<sub>⚠️ Cut to fit GitHub's comment size limit.</sub>`n" }
  $b
}

Export-ModuleMember -Function *

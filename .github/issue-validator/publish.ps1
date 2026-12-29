# Issue validator, post job (Linux, GITHUB_TOKEN: issues + contents write on this repo only; no Copilot token; runs no
# code from the issue or the agent). One comment per issue (edited in place, ending in a hidden state footer the router
# reads) and labels from meta.json: one verdict label, the type, areas, duplicate, needs-author-response.
# Everything in -Dir comes from the agent's job and is untrusted; the issue author, the run count and the time the issue
# was read come from the API or from earlier jobs' outputs. A run that produced no usable result still records the
# attempt (in the existing comment's footer) and fails, so the run cap holds and Actions shows the failure.
# -DryRun makes no writes: it prints the comment it would post and the label changes it would make (reads only).
param([Parameter(Mandatory)][int]$Issue, [Parameter(Mandatory)][string]$Dir, [string]$Runs = '1', [string]$BodySha = '',
  [string]$ValidatedAt = '', [string]$Repo = $env:GITHUB_REPOSITORY, [switch]$DryRun, [string]$ConfigPath = (Join-Path $PSScriptRoot 'config.json'))
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'lib/Validator.psm1') -Force
$cfg = Get-Content $ConfigPath -Raw | ConvertFrom-Json
if (-not $DryRun -and $env:GITHUB_REPOSITORY -and $Repo -ine $env:GITHUB_REPOSITORY) { throw "target must be this workflow's own repo ($env:GITHUB_REPOSITORY)" }
if ($ValidatedAt -notmatch '^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$') { $ValidatedAt = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ') }
$bot = 'github-actions[bot]'
$runId = if ($env:GITHUB_RUN_ID) { $env:GITHUB_RUN_ID } else { 'local' }

$issueApi = Invoke-Gh GET "repos/$Repo/issues/$Issue"
$author = "$($issueApi.user.login)"
$own = @(Get-IssueComments $Repo $Issue | Where-Object { $_.user.login -eq $bot -and "$($_.body)" -like '*<!-- winapp-issue-validator v*' })
$prev = if ($own.Count) { Get-ValidatorState "$($own[-1].body)" } else { $null }

# What the agent produced, checked before anything is posted.
$meta = try { Get-Content "$Dir/meta.json" -Raw -ErrorAction Stop | ConvertFrom-Json } catch { $null }
$problem = $null
if (-not (Test-Path "$Dir/comment.md")) { $problem = 'the validate job wrote no comment' }
elseif (-not $meta) { $problem = 'the validate job wrote no readable meta.json' }
elseif (-not $cfg.verdict_labels."$($meta.verdict)") { $problem = "meta.json verdict '$($meta.verdict)' is not one of: $(($cfg.verdict_labels.PSObject.Properties.Name) -join ', ')" }
elseif ("$($meta.verdict)" -eq 'confirmed' -and $meta.reproduced.main -ne $true) { $problem = "verdict 'confirmed' without a live reproduction on main" }

if ($problem) {
  # Count the attempt in the existing comment's footer (its text stays as it was), then fail.
  if ($own.Count -and -not $DryRun) {
    $st = [ordered]@{ validated_at = $(if ($prev) { "$($prev.validated_at)" } else { '' }); runs = [int]$Runs; verdict = $(if ($prev) { "$($prev.verdict)" } else { '' })
      body_sha = $(if ($prev) { "$($prev.body_sha)" } else { '' }); run_id = $runId; failed = $true }
    [void](Invoke-Gh PATCH "repos/$Repo/issues/comments/$($own[-1].id)" @{ body = (Set-StateFooter "$($own[-1].body)" $st) })
    Write-Status "attempt $Runs recorded on comment $($own[-1].id)"
  }
  throw "not posted: $problem"
}

# 1. The comment: sanitized (only relative media/ images), images to the media branch, sanitized again, state footer.
$mediaRel = 'media/[A-Za-z0-9][A-Za-z0-9._-]*\.(?:png|jpe?g|gif|webp)'
$body = ConvertTo-SafeComment (Get-Content "$Dir/comment.md" -Raw) $author $mediaRel
$names = @([regex]::Matches($body, "(?<=\]\()$mediaRel(?=\))") | ForEach-Object { $_.Value.Substring(6) } | Select-Object -Unique)
$files = @{}; $mdir = "issue-$Issue/$runId"
foreach ($n in $names) { $f = "$Dir/media/$n"; if (Test-MediaFile $f) { $files["$mdir/$n"] = (Resolve-Path $f).Path } else { Write-Status "media $n missing or failed the signature check" } }
$commit = '0' * 40
if ($files.Count -and -not $DryRun) { $commit = Add-BranchFiles $Repo $cfg.media_branch $files "issue $Issue`: media for run $runId" }
$url = @{}; foreach ($k in $files.Keys) { $url[(Split-Path $k -Leaf)] = "https://github.com/$Repo/blob/$commit/$k`?raw=true" }
$body = [regex]::Replace($body, "(?<=\]\()$mediaRel(?=\))", { param($m) $n = $m.Value.Substring(6); if ($url.Contains($n)) { $url[$n] } else { $m.Value } })
$body = ConvertTo-SafeComment $body $author ("https://github\.com/$([regex]::Escape($Repo))/blob/[0-9a-f]{40}/issue-$Issue/[A-Za-z0-9]+/[A-Za-z0-9][A-Za-z0-9._-]*\.(?:png|jpe?g|gif|webp)\?raw=true")
$st = [ordered]@{ validated_at = $ValidatedAt; runs = [int]$Runs; verdict = "$($meta.verdict)"; body_sha = $BodySha; run_id = $runId }
$body = Set-StateFooter $body $st
Write-Status "comment: $($body.Length) chars, $($files.Count) image(s)"

# One comment per issue: edit ours in place (github-actions[bot] + our marker); remove any extra older ones.
if ($DryRun) {
  Set-Content "$Dir/would-post.md" $body -Encoding utf8
  Write-Status "dry run: would $(if ($own.Count) { "edit comment $($own[-1].id)" } else { 'post a new comment' }) ($($body.Length) chars, saved to would-post.md)"
} elseif ($own.Count) {
  [void](Invoke-Gh PATCH "repos/$Repo/issues/comments/$($own[-1].id)" @{ body = $body }); Write-Status "comment $($own[-1].id) updated"
  foreach ($o in $own | Select-Object -SkipLast 1) { [void](Invoke-Gh DELETE "repos/$Repo/issues/comments/$($o.id)"); Write-Status "extra comment $($o.id) removed" }
} else { Write-Status "comment $((Invoke-Gh POST "repos/$Repo/issues/$Issue/comments" @{ body = $body }).id) posted" }

# 2. Labels from meta.json, only from config's lists. A missing verdict label is created from config; any other label
#    that doesn't exist is left out (setup-labels.ps1 creates ours; the type and area labels already exist).
$have = [Collections.Generic.List[string]]::new()
for ($p = 1; $p -le 10; $p++) { $page = @(Invoke-Gh GET "repos/$Repo/labels?per_page=100&page=$p" | ForEach-Object { $_ }); foreach ($l in $page) { $have.Add($l.name) }; if ($page.Count -lt 100) { break } }
# The verdict label is created from config if it's missing (setup-labels.ps1 normally made it already).
$vdef = $cfg.verdict_labels."$($meta.verdict)"
if ($vdef.name -notin $have) {
  if ($DryRun) { Write-Status "dry run: would create label '$($vdef.name)'" }
  else { [void](Invoke-Gh POST "repos/$Repo/labels" @{ name = $vdef.name; color = $vdef.color; description = "$($vdef.description)" }); Write-Status "created label '$($vdef.name)'" }
  $have.Add($vdef.name)
}
$cur = @($issueApi.labels | ForEach-Object { $_.name })
$na = $cfg.needs_author_label; $botAdded = $false
if ("$($meta.verdict)" -ne 'needs-info' -and $na -in $cur) {
  # Only take back a needs-author-response the bot itself added; a maintainer's stays.
  $ev = $null
  for ($p = 1; $p -le 20; $p++) {
    $page = @(Invoke-Gh GET "repos/$Repo/issues/$Issue/events?per_page=100&page=$p" | ForEach-Object { $_ })
    $hit = $page | Where-Object { $_.event -eq 'labeled' -and $_.label.name -eq $na } | Select-Object -Last 1
    if ($hit) { $ev = $hit }
    if ($page.Count -lt 100) { break }
  }
  $botAdded = [bool]($ev -and $ev.actor.login -eq $bot)
}
$ch = Get-LabelChanges $meta $cfg $cur $have.ToArray() $botAdded
$add = @($ch.add); $remove = @($ch.remove)
foreach ($n in @(@($meta.areas) + @($meta.type)) | Where-Object { $_ -and $_ -notin $have }) { Write-Status "label '$n' doesn't exist; left out" }
if ($DryRun) {
  Write-Status "dry run: labels would be +[$($add -join ', ')] -[$($remove -join ', ')] (now: $($cur -join ', '))"
  ([ordered]@{ current = $cur; add = $add; remove = $remove } | ConvertTo-Json) | Set-Content "$Dir/would-label.json"
  return
}
if ($add.Count) { [void](Invoke-Gh POST "repos/$Repo/issues/$Issue/labels" @{ labels = $add }) }
foreach ($r in $remove) { [void](Invoke-Gh DELETE "repos/$Repo/issues/$Issue/labels/$([uri]::EscapeDataString($r))" -AllowMissing) }
Write-Status "labels: +[$($add -join ', ')] -[$($remove -join ', ')]"

# Issue validator, post job (Linux, GITHUB_TOKEN: issues + contents write on this repo only; no Copilot token; runs no
# code from the issue or the agent). One comment per issue (edited in place, with a hidden state line the router reads)
# and labels from meta.json: one verdict label, the type, areas, duplicate, needs-author-response.
# -DryRun makes no writes: it prints the comment it would post and the label changes it would make (reads only).
param([Parameter(Mandatory)][int]$Issue, [Parameter(Mandatory)][string]$Dir, [string]$Runs = '1', [string]$BodySha = '',
  [string]$Repo = $env:GITHUB_REPOSITORY, [switch]$DryRun, [string]$ConfigPath = (Join-Path $PSScriptRoot 'config.json'))
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'lib/Validator.psm1') -Force
$cfg = Get-Content $ConfigPath -Raw | ConvertFrom-Json
if (-not $DryRun -and $env:GITHUB_REPOSITORY -and $Repo -ine $env:GITHUB_REPOSITORY) { throw "target must be this workflow's own repo ($env:GITHUB_REPOSITORY)" }
$bot = 'github-actions[bot]'
$now = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
$Target = $Issue
$iss = Get-Content "$Dir/inputs/issue.json" -Raw | ConvertFrom-Json -DateKind String
$meta = try { Get-Content "$Dir/meta.json" -Raw -ErrorAction Stop | ConvertFrom-Json } catch { $null }
$author = $iss.author

# 1. The comment: sanitized (only relative media/ images), images to the media branch, sanitized again, state line.
$body = $null
if (Test-Path "$Dir/comment.md") {
  $body = ConvertTo-SafeComment (Get-Content "$Dir/comment.md" -Raw) $author 'media/'
  $names = @([regex]::Matches($body, '(?<![\w/])media/([A-Za-z0-9][A-Za-z0-9._-]*\.(?:png|jpe?g|gif|webp))') | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique)
  $files = @{}; $mdir = "issue-$Issue/$(if ($env:GITHUB_RUN_ID) { $env:GITHUB_RUN_ID } else { 'local' })"
  foreach ($n in $names) { $f = "$Dir/media/$n"; if (Test-MediaFile $f) { $files["$mdir/$n"] = (Resolve-Path $f).Path } else { Write-Status "media $n missing or failed the signature check" } }
  $url = @{}
  if ($files.Count -and $DryRun) { foreach ($k in $files.Keys) { $url[(Split-Path $k -Leaf)] = "https://github.com/$Repo/blob/DRY-RUN/$k`?raw=true" } }
  elseif ($files.Count) {
    $commit = Add-BranchFiles $Repo $cfg.media_branch $files "issue $Issue`: media for run $env:GITHUB_RUN_ID"
    foreach ($k in $files.Keys) { $url[(Split-Path $k -Leaf)] = "https://github.com/$Repo/blob/$commit/$k`?raw=true" }
  }
  $body = [regex]::Replace($body, '(?<![\w/])media/([A-Za-z0-9][A-Za-z0-9._-]*\.(?:png|jpe?g|gif|webp))', { param($m) if ($url.Contains($m.Groups[1].Value)) { $url[$m.Groups[1].Value] } else { $m.Value } })
  $body = ConvertTo-SafeComment $body $author "https://github.com/$Repo/blob/"
  $st = [ordered]@{ validated_at = $now; runs = [int]$Runs; verdict = $(if ($meta) { "$($meta.verdict)" } else { '' }); body_sha = $BodySha; run_id = "$env:GITHUB_RUN_ID" }
  $body = $body.TrimEnd() + "`n<!-- winapp-issue-validator:state $($st | ConvertTo-Json -Compress) -->`n"
  Write-Status "comment: $($body.Length) chars, $($files.Count) image(s)"
} else { Write-Status 'no comment.md from the validate job' }

if ($body) {
  # One comment per issue: edit ours in place (github-actions[bot] + our marker); remove any extra older ones.
  $own = @(Invoke-Gh GET "repos/$Repo/issues/$Target/comments?per_page=100" | ForEach-Object { $_ } | Where-Object { $_.user.login -eq $bot -and "$($_.body)" -like '*<!-- winapp-issue-validator v*' })
  if ($DryRun) {
    Set-Content "$Dir/would-post.md" $body -Encoding utf8
    Write-Status "dry run: would $(if ($own.Count) { "edit comment $($own[0].id)" } else { 'post a new comment' }) ($($body.Length) chars, saved to would-post.md)"
  } elseif ($own.Count) {
    [void](Invoke-Gh PATCH "repos/$Repo/issues/comments/$($own[0].id)" @{ body = $body }); Write-Status "comment $($own[0].id) updated"
    foreach ($o in $own | Select-Object -Skip 1) { [void](Invoke-Gh DELETE "repos/$Repo/issues/comments/$($o.id)"); Write-Status "extra comment $($o.id) removed" }
  } else { Write-Status "comment $((Invoke-Gh POST "repos/$Repo/issues/$Target/comments" @{ body = $body }).id) posted" }
}

# 2. Labels from meta.json, only from config's lists. A missing verdict label is created from config; any other missing
#    label is skipped (setup-labels.ps1 creates ours; the type and area labels already exist).
if ($meta -and $body) {
  $have = @(foreach ($pg in 1..5) { $b = @(Invoke-Gh GET "repos/$Repo/labels?per_page=100&page=$pg" | ForEach-Object { $_ }); $b | ForEach-Object { $_.name }; if ($b.Count -lt 100) { break } })
  function Ensure-Label([string]$name, $def) {
    if ($name -in $script:have) { return }
    if (-not $def) { Write-Status "label '$name' doesn't exist; skipped"; return $false }
    if ($DryRun) { Write-Status "dry run: would create label '$name'"; return }
    [void](Invoke-Gh POST "repos/$Repo/labels" @{ name = $name; color = $def.color; description = "$($def.description)" }); $script:have += $name; Write-Status "created label '$name'"
  }
  $cur = @((Invoke-Gh GET "repos/$Repo/issues/$Target").labels | ForEach-Object { $_.name })
  $add = [Collections.Generic.List[string]]::new(); $remove = [Collections.Generic.List[string]]::new()
  $v = "$($meta.verdict)"; $vdef = $cfg.verdict_labels.$v
  if (-not $vdef) { throw "meta.json verdict '$v' is not one of: $(($cfg.verdict_labels.PSObject.Properties.Name) -join ', ')" }
  if ($v -eq 'confirmed' -and $meta.reproduced.main -ne $true) {
    # "Confirmed" means it was reproduced live; never label a code-only conclusion as confirmed.
    Write-Status "verdict 'confirmed' without a live reproduction on main: no verdict label set"; $vdef = $null
  } else { Ensure-Label $vdef.name $vdef; $add.Add($vdef.name) }
  foreach ($p in $cfg.verdict_labels.PSObject.Properties) { if ((-not $vdef -or $p.Value.name -ne $vdef.name) -and $p.Value.name -in $cur) { $remove.Add($p.Value.name) } }
  # Type: only when the issue has no type label yet (maintainers may have chosen one).
  if ("$($meta.type)" -in $cfg.type_labels -and -not @($cur | Where-Object { $_ -in $cfg.type_labels }).Count) { Ensure-Label $meta.type $null; $add.Add($meta.type) }
  foreach ($a in @($meta.areas) | Where-Object { $_ -in $cfg.area_labels.PSObject.Properties.Name } | Select-Object -First 3) { Ensure-Label $a $null; $add.Add($a) }
  if ($meta.duplicate_of) { Ensure-Label $cfg.duplicate_label $null; $add.Add($cfg.duplicate_label) }
  $na = $cfg.needs_author_label
  if ($v -eq 'needs-info') { Ensure-Label $na $null; $add.Add($na) }
  elseif ($na -in $cur) {
    # Only take back a needs-author-response the bot itself added; a maintainer's stays.
    $ev = @(Invoke-Gh GET "repos/$Repo/issues/$Target/events?per_page=100" | ForEach-Object { $_ } | Where-Object { $_.event -eq 'labeled' -and $_.label.name -eq $na } | Select-Object -Last 1)
    if ($ev.Count -and $ev[0].actor.login -eq $bot) { $remove.Add($na) }
  }
  $add = @($add | Where-Object { $_ -notin $cur } | Select-Object -Unique)
  if ($DryRun) { Write-Status "dry run: labels would be +[$($add -join ', ')] -[$(($remove | Select-Object -Unique) -join ', ')] (now: $($cur -join ', '))"; ([ordered]@{ current = $cur; add = @($add); remove = @($remove | Select-Object -Unique) } | ConvertTo-Json) | Set-Content "$Dir/would-label.json"; return }
  if ($add.Count) { [void](Invoke-Gh POST "repos/$Repo/issues/$Target/labels" @{ labels = @($add) }) }
  foreach ($r in $remove | Select-Object -Unique) { [void](Invoke-Gh DELETE "repos/$Repo/issues/$Target/labels/$([uri]::EscapeDataString($r))" -AllowMissing) }
  Write-Status "labels: +[$($add -join ', ')] -[$($remove -join ', ')]"
}


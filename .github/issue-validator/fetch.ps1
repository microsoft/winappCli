# Issue validator, fetch job (Linux, GITHUB_TOKEN with contents/issues/actions READ only, no Copilot token).
# Reads the issue and everything the agent may need, so the agent's own job needs no GitHub access:
#   inputs/issue.json      the issue and its comments (untrusted text)
#   inputs/refs.json       issues/PRs the issue or its comments reference (#N), title/state/body excerpt
#   inputs/recent.json     the last 400 issues and PRs (number, title, state, labels) for the duplicate check
#   inputs/labels.json     the repo's labels (the agent may only suggest these)
#   inputs/facts.json      bug gate, reported version, release used, main CI run
#   builds/release/cli-binaries/win-x64/winapp.exe   the release the reporter used (SHA-256 checked against GitHub's digest)
#   builds/main/cli-binaries/win-x64/winapp.exe      the latest successful Build and Package push to main in the source repo
#   inputs/previous.md     re-runs: the bot's earlier comment on the target issue (what it asked for)
# -AsOf replays an issue as it was at that time (later comments dropped, shown as open, no labels): for testing the
# validator on old issues without the answer maintainers gave later.
param([Parameter(Mandatory)][int]$Issue, [string]$Repo = 'microsoft/winappCli', [string]$Out = 'bundle', [string]$AsOf = '')
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force "$Out/inputs", "$Out/builds" | Out-Null
function J($o, $f) { ConvertTo-Json -InputObject $o -Depth 10 | Set-Content "$Out/inputs/$f" -Encoding utf8 }
function Invoke-GhRead { $o = & (Get-Command gh -CommandType Application | Select-Object -First 1) @args; if ($LASTEXITCODE) { throw "gh $($args -join ' ') failed" }; $o }

# The time the issue was read: the next run counts author replies after this as new (comments posted while this run
# works aren't in it). Taken before the read, so nothing posted during the read is skipped.
$fetchedAt = (Get-Date).ToUniversalTime().AddSeconds(-5).ToString('yyyy-MM-ddTHH:mm:ssZ')
$i = Invoke-GhRead issue view $Issue -R $Repo --json 'number,title,body,author,labels,state,createdAt,comments,url' | ConvertFrom-Json -DateKind String
if ($i.url -notmatch '/issues/\d+$') { throw "#$Issue is not an issue" }
$cs = @($i.comments | Where-Object { (-not $AsOf -or "$($_.createdAt)" -le $AsOf) -and -not ($_.author.login -eq 'github-actions' -and "$($_.body)" -like '*<!-- winapp-issue-validator v*') } | ForEach-Object { [ordered]@{ author = $_.author.login; association = $_.authorAssociation; created = "$($_.createdAt)"; body = $_.body } })
# Re-runs: the bot's earlier comment (what it asked for). Only github-actions comments with our marker count, and they're left out of the issue's comments above.
$prev = $i.comments | Where-Object { $_.author.login -eq 'github-actions' -and "$($_.body)" -like '*<!-- winapp-issue-validator v*' } | Select-Object -Last 1
if ($prev) { Set-Content "$Out/inputs/previous.md" $prev.body -Encoding utf8 }
$iss = [ordered]@{ number = $i.number; title = $i.title; author = $i.author.login; state = $(if ($AsOf) { 'OPEN' } else { $i.state }); created = "$($i.createdAt)"
  labels = $(if ($AsOf) { @() } else { @($i.labels.name) }); body = $i.body; as_of = $AsOf; comments = @($cs) }
J $iss 'issue.json'

# Bug report? The bug template's label, its "[Bug]: " title, or its two required headings. Informational: a maintainer
# chose to validate it, and the agent classifies anything else as "not a bug".
$text = "$($i.title)`n$($i.body)`n$(($cs | ForEach-Object { $_.body }) -join "`n")"
$isBug = ('bug' -in @($i.labels.name)) -or $i.title -match '^\s*\[Bug\]' -or ($i.body -match '(?m)^###\s*Describe the bug' -and $i.body -match '(?m)^###\s*To Reproduce')

# Reported version: every version the issue mentions ("winapp 0.9.0", "v0.8.0", "version 0.9.0", `--version` output),
# in order (body first, then comments); the first that is a published release wins.
# In the order they appear (title, body, then comments), so the reporter's version wins over one a commenter mentions.
$hits = [Collections.Generic.List[object]]::new()
foreach ($p in '(?i)\bwinapp(?:cli)?(?:\s+version)?\s*[:=]?\s+v?(\d+\.\d+\.\d+(?:-[0-9A-Za-z.]+)?)', '(?i)--version[^\n]*\n\s*v?(\d+\.\d+\.\d+(?:-[0-9A-Za-z.]+)?)', '(?i)\bversion\s*[:=]?\s*v?(\d+\.\d+\.\d+(?:-[0-9A-Za-z.]+)?)', '(?<![\w.])v(\d+\.\d+\.\d+)(?![\w-]|\.\d)') {
  foreach ($m in [regex]::Matches($text, $p)) { $hits.Add([pscustomobject]@{ at = $m.Groups[1].Index; v = $m.Groups[1].Value }) }
}
$cands = @($hits | Sort-Object at | ForEach-Object v | Select-Object -Unique)
$ver = $cands | Select-Object -First 1
$latest = (Invoke-GhRead api "repos/$Repo/releases/latest" | ConvertFrom-Json)
$rel = $null
foreach ($c in $cands) {
  $r = & gh api "repos/$Repo/releases/tags/v$c" 2>$null | ConvertFrom-Json -ErrorAction SilentlyContinue
  if ($r -and $r.tag_name) { $rel = $r; $ver = $c; break }
}
$relWhy = if ($rel) { "the version the issue names ($ver)" } elseif ($cands.Count) { "the issue names $($cands -join ', '), none a published release; using the latest release" } else { 'the issue names no version; using the latest release' }
if (-not $rel) { $rel = $latest }

# The release's portable x64 build, checked against the SHA-256 digest GitHub records for the asset.
$asset = $rel.assets | Where-Object name -eq 'winappcli-x64.zip' | Select-Object -First 1
if (-not $asset) { throw "release $($rel.tag_name) has no winappcli-x64.zip" }
$zip = "$Out/builds/release.zip"
Invoke-WebRequest $asset.browser_download_url -OutFile $zip
$sha = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLower()
if ($asset.digest -and $asset.digest -ne "sha256:$sha") { throw "digest mismatch for $($asset.name): $($asset.digest) vs sha256:$sha" }
$dst = "$Out/builds/release/cli-binaries/win-x64"; New-Item -ItemType Directory -Force $dst | Out-Null
Expand-Archive $zip $dst -Force; Remove-Item $zip
$w = Get-ChildItem $dst -Recurse -Filter winapp.exe | Select-Object -First 1
if (-not $w) { throw 'no winapp.exe in the release zip' }
if ($w.DirectoryName -ne (Resolve-Path $dst).Path) { Get-ChildItem $w.DirectoryName | Move-Item -Destination $dst -Force }

# Latest successful Build and Package run from a push to main in the source repo itself (not a fork's run).
$runs = (Invoke-GhRead api "repos/$Repo/actions/workflows/build-package.yml/runs?branch=main&event=push&status=success&per_page=20" | ConvertFrom-Json).workflow_runs
$run = $runs | Where-Object { $_.head_repository.full_name -eq $Repo -and $_.head_branch -eq 'main' } | Select-Object -First 1
if (-not $run) { throw 'no successful Build and Package push run on main' }
Invoke-GhRead run download $run.id -R $Repo -n cli-binaries -D "$Out/builds/main/cli-binaries" | Out-Null
Get-ChildItem "$Out/builds/main/cli-binaries" -Directory | Where-Object Name -ne 'win-x64' | Remove-Item -Recurse -Force
Get-ChildItem "$Out/builds" -Recurse -Filter *.pdb | Remove-Item -Force
if (-not (Test-Path "$Out/builds/main/cli-binaries/win-x64/winapp.exe")) { throw 'main build has no win-x64/winapp.exe' }

# References (#N) in the issue and its comments, for related/duplicate context.
$nums = @([regex]::Matches($text, '(?<![\w/&])#(\d{1,6})\b') | ForEach-Object { [int]$_.Groups[1].Value } | Where-Object { $_ -ne $Issue } | Select-Object -Unique | Select-Object -First 15)
$refs = foreach ($n in $nums) {
  $r = & gh api "repos/$Repo/issues/$n" 2>$null | ConvertFrom-Json -ErrorAction SilentlyContinue
  if (-not ($r -and $r.number)) { continue }
  $body = "$($r.body)"; if ($body.Length -gt 3000) { $body = $body.Substring(0, 3000) + ' …' }
  [ordered]@{ number = $n; kind = if ($r.pull_request) { 'pr' } else { 'issue' }; title = $r.title; state = $r.state; state_reason = $r.state_reason
    merged = if ($r.pull_request) { [bool]$r.pull_request.merged_at } else { $null }; closed = $r.closed_at; labels = @($r.labels.name); body = $body }
}
J @($refs) 'refs.json'
$recentArgs = @('issue', 'list', '-R', $Repo, '--state', 'all', '--limit', '400', '--json', 'number,title,state,labels'); if ($AsOf) { $recentArgs += @('--search', "created:<$($AsOf.Substring(0, 10))") }
J @(Invoke-GhRead @recentArgs | ConvertFrom-Json | ForEach-Object { [ordered]@{ number = $_.number; title = $_.title; state = $_.state; labels = @($_.labels.name) } }) 'recent.json'
J @(Invoke-GhRead label list -R $Repo --limit 200 --json 'name,description' | ConvertFrom-Json) 'labels.json'

$facts = [ordered]@{ repo = $Repo; issue = $Issue; is_bug = $isBug; version_reported = $ver; versions_mentioned = @($cands); as_of = $AsOf; fetched_at = $fetchedAt; latest_release = $latest.tag_name; rerun = [bool]$prev
  release = [ordered]@{ tag = $rel.tag_name; why = $relWhy; asset = $asset.name; sha256 = $sha; is_latest = ($rel.tag_name -eq $latest.tag_name) }
  main = [ordered]@{ run_id = $run.id; sha = $run.head_sha; created = $run.created_at; url = $run.html_url }
  fetched = (Get-Date).ToUniversalTime().ToString('o') }
J $facts 'facts.json'
"fetch: bug=$isBug; release $($rel.tag_name) ($relWhy); main run $($run.id) $($run.head_sha.Substring(0,7)); $(@($refs).Count) reference(s)"
"is_bug=$($isBug.ToString().ToLower())" >> $env:GITHUB_OUTPUT
"fetched_at=$fetchedAt" >> $env:GITHUB_OUTPUT
"main_sha=$($run.head_sha)" >> $env:GITHUB_OUTPUT
"release=$($rel.tag_name)" >> $env:GITHUB_OUTPUT

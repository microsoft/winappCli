# Tests for the comment sanitizer, the whole-PR re-check layout, the merge format check, build selection and the
# poller. Run: pwsh .github/ai-review/tests/test-comment.ps1
# Exits non-zero on the first failure. No network, no GitHub calls.
$ErrorActionPreference = 'Stop'
$lib = Join-Path $PSScriptRoot '../lib'
Import-Module (Join-Path $lib 'WorkerCore.psm1') -Force; Import-Module (Join-Path $lib 'AiReview.psm1') -Force
$shadow = @{ mode = 'shadow'; comment_max_chars = 60000 }
$live = @{ mode = 'live'; comment_max_chars = 60000 }
$top = "<!-- winapp-reviewer v1 -->`n### 🤖 AI review · ✅ No blocking findings`n"
$script:fails = 0
function Check([string]$name, [bool]$ok, [string]$got = '') {
  if ($ok) { "ok   $name" } else { "FAIL $name"; if ($got) { "     got: $got" }; $script:fails++ }
}
function Safe([string]$s, $cfg = $live) { ConvertTo-SafeComment ($top + $s) $cfg 'author' 'media/' }

# 1. Harmless inline tags survive, attributes are dropped.
$r = Safe '<b>b</b> <strong>s</strong> <em>e</em> <code>c</code> <kbd>k</kbd> <sup>1</sup> a<br/>b<br>'
Check 'inline tags kept' ($r.Contains('<b>b</b> <strong>s</strong> <em>e</em> <code>c</code> <kbd>k</kbd> <sup>1</sup> a<br>b<br>')) $r
$r = Safe '<summary><b onclick="steal()">How it flows</b> · x</summary>'
Check 'attributes dropped' ($r.Contains('<summary><b>How it flows</b> · x</summary>') -and -not $r.Contains('onclick')) $r

# 2. Anything else is shown as text, never as HTML.
$r = Safe '<script>alert(1)</script> <a href="https://evil">x</a> <img src="https://evil/p.png">'
Check 'script and links escaped, outside image removed' ($r.Contains('&lt;script>') -and $r.Contains('&lt;a href') -and -not $r.Contains('evil/p.png')) $r

# 3. The #999 bug: an older publisher escaped <b>, and carry-forward kept the escaped text. Re-sanitizing heals it.
$r = Safe '<details><summary>&lt;b>How it flows&lt;/b> · y</summary>'
Check 'escaped <b> healed' ($r.Contains('<summary><b>How it flows</b> · y</summary>')) $r
$r = Safe '&lt;script>x&lt;/script>'
Check 'escaped <script> stays escaped' ($r.Contains('&lt;script>') -and -not $r.Contains('<script>')) $r

# 4. Code is left alone: inline code spans and fenced blocks (Mermaid labels use <br/>).
$r = Safe "Use ``<b>`` here.`n``````mermaid`nflowchart LR`n  a[`"one<br/>two`"] --> b`n``````"
Check 'code span and fence untouched' ($r.Contains('`<b>`') -and $r.Contains('a["one<br/>two"]')) $r

# 5. Idempotent, including shadow-mode mention defusing (republishing must not change a correct comment).
$body = "<details><summary><b>x</b></summary>`n@someone see #12 and <kbd>Ctrl</kbd>+<kbd>C</kbd>`n</details>"
$once = Safe $body $shadow; $twice = ConvertTo-SafeComment $once $shadow 'author' 'media/'
Check 'idempotent (shadow)' ($once -eq $twice) $twice
$once = Safe $body $live; $twice = ConvertTo-SafeComment $once $live 'author' 'media/'
Check 'idempotent (live)' ($once -eq $twice) $twice

# 6. Whole-PR lead for re-check output in the older layout.
$old = @'
<!-- winapp-reviewer v1 -->
### 🤖 AI re-check · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Re-checked `efad443` · changes since `19f8f62` · AI-generated, maintainers decide</sub>

This push is only a merge of `main`. Nothing in the analyzer changed.

#### Previous findings
| Finding | Status |
|---|---|
| A | still open |

#### What changed in the code
x
'@ -replace "`r`n", "`n"
$r = ConvertTo-WholePrComment $old 'efad443077c89faba7439a6c61aa04a96379937f' '19f8f626a079a44580a9b93af6e8e5fb9dd5566a'
$lines = $r -split "`n"
Check 'header says AI review' ($lines[1] -eq '### 🤖 AI review · ✅ No blocking findings') $lines[1]
Check 'sub line says reviewed' ($r.Contains('<sub>Reviewed `efad443` · re-checked the changes since `19f8f62` ·')) $r
Check 'push paragraph folded' ($r -match '(?s)<summary>Since the last review \(`19f8f62` → `efad443`\)</summary>\s*This push is only a merge') $r
$fold = $r.IndexOf('<summary>Since the last review'); $find = $r.IndexOf('#### Findings')
Check 'findings heading, after the fold' ($fold -gt 0 -and $find -gt $fold -and -not $r.Contains('#### Previous findings')) $r
Check 'second pass changes nothing' ((ConvertTo-WholePrComment $r 'efad443' '19f8f62') -eq $r)
$newStyle = "<!-- winapp-reviewer v1 -->`n### 🤖 AI review · ✅ x`n**Next →** y`n`n<sub>Reviewed ``b`` · re-checked the changes since ``a`` · z</sub>`n`nThis PR adds code fixes.`n`n<details><summary>Since the last review (``a`` → ``b``)</summary>`n`nmerge only`n</details>`n`n#### Findings`nNone blocking ✅"
Check 'new layout left as written' ((ConvertTo-WholePrComment $newStyle 'b' 'a') -eq $newStyle)

# 7. Clip previews: a posted clip link becomes a linked preview with a caption; other lines and unknown clips stay.
$repo = 'o/r'; $c40 = 'a' * 40
$line = "▶️ [r2-before.mp4 · 16 s](https://github.com/o/r/blob/$c40/pr-1/abc-1/r2-before.mp4?raw=true)"
$text = "#### Before → after`n$line`n▶️ [x.mp4](https://github.com/o/r/blob/$c40/pr-1/abc-1/x.mp4?raw=true)`nmedia/after.mp4"
$pv = @{ 'pr-1/abc-1/r2-before.mp4' = @{ url = 'https://github.com/o/r/blob/c/pr-1/abc-1/r2-before.preview.webp?raw=true'; still = $false } }
$r = Update-ClipLinks $text $repo $pv
Check 'clip link becomes preview block' ($r.Contains('**Before · main · portable exe**') -and $r.Contains('[![Before · main · portable exe](https://github.com/o/r/blob/c/pr-1/abc-1/r2-before.preview.webp?raw=true)](https://github.com/o/r/blob/' + $c40 + '/pr-1/abc-1/r2-before.mp4?raw=true)') -and $r.Contains('<sub>▶ [Full recording (MP4, 16 s)](')) $r
Check 'clip without preview unchanged' ($r.Contains('▶️ [x.mp4](https://github.com/o/r/blob/') -and $r.Contains("`nmedia/after.mp4")) $r
Check 'second pass changes nothing' ((Update-ClipLinks $r $repo $pv) -eq $r)
$pv.Values | ForEach-Object { $_.still = $true }
Check 'still fallback says so' ((Update-ClipLinks $text $repo $pv).Contains('(still frame)'))
Check 'label from meta wins' ((Get-ClipLabel 'clip1.mp4' @{ build = 'pr'; install = 'msix' }) -eq 'After · this PR · MSIX install')
$r = Safe (Format-ClipBlock 'https://github.com/o/r/blob/c/a.mp4?raw=true' 'media/a.preview.webp' $false 10 'After · this PR · portable exe' 'types [x] <y>')
Check 'preview block survives the sanitizer' ($r.Contains('[![After · this PR · portable exe: types x y](media/a.preview.webp)](https://github.com/o/r/blob/c/a.mp4?raw=true)')) $r

# 8. Media signatures: only real files of the claimed type.
$tmp = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('n')); New-Item -ItemType Directory $tmp | Out-Null
try {
  [IO.File]::WriteAllBytes("$tmp\ok.webp", [Text.Encoding]::ASCII.GetBytes('RIFF....WEBPVP8X' + ('x' * 20)))
  [IO.File]::WriteAllBytes("$tmp\bad.webp", [Text.Encoding]::ASCII.GetBytes('<html><script>x</script></html>'))
  [IO.File]::WriteAllBytes("$tmp\ok.gif", [Text.Encoding]::ASCII.GetBytes('GIF89a' + ('x' * 20)))
  Check 'media signatures' ((Test-MediaFile "$tmp\ok.webp") -and -not (Test-MediaFile "$tmp\bad.webp") -and (Test-MediaFile "$tmp\ok.gif"))
} finally { Remove-Item $tmp -Recurse -Force }

# 9. PowerShell variable names ignore case: a local "$previews = @{}" in publish.ps1 overwrote its [string]$Previews
#    parameter, turning the table into a string, and every review with clips failed to post (2026-12-15).
foreach ($s in @(Get-ChildItem (Join-Path $PSScriptRoot '..') -Recurse -Filter *.ps1 | Where-Object { $_.FullName -notmatch '[\\/]tests[\\/]' })) {
  $ast = [System.Management.Automation.Language.Parser]::ParseFile($s.FullName, [ref]$null, [ref]$null)
  $params = @($ast.ParamBlock.Parameters | ForEach-Object { $_.Name.VariablePath.UserPath })
  $clash = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and $n.Left -is [System.Management.Automation.Language.VariableExpressionAst] }, $true) |
      ForEach-Object { $_.Left.VariablePath.UserPath } | Where-Object { $p = $_; @($params | Where-Object { $_ -ieq $p -and $_ -cne $p }).Count } | Select-Object -Unique)
  Check "no local variable shadows a parameter by case: $($s.Name)" ($clash.Count -eq 0) ($clash -join ', ')
}

# 10. A malformed heading is rejected by merge (so publish records a failed attempt) instead of throwing at publish.
$bad = "<!-- winapp-reviewer v1 -->`n### AI review - No blocking findings`n`nbody"
Check 'format check: malformed heading' ([bool](Get-CommentFormatError $bad))
Check 'format check: good comment' (-not (Get-CommentFormatError ($top + 'x')))
$merge = Join-Path $PSScriptRoot '../merge.ps1'
function New-Runs([string[]]$bodies) {
  $d = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('n'))
  for ($i = 0; $i -lt $bodies.Count; $i++) {
    $r = New-Item -ItemType Directory -Force (Join-Path $d "runs/ai-review-run-$($i + 1)")
    Set-Content (Join-Path $r 'comment.md') $bodies[$i] -NoNewline; Set-Content (Join-Path $r 'meta.json') '{"live_test":"done"}'
  }
  $d
}
function Invoke-Merge([string]$d, [string]$phase) {
  $env:GITHUB_OUTPUT = Join-Path $d "out-$phase.txt"; Set-Content $env:GITHUB_OUTPUT ''
  & $merge -Phase $phase -Runs (Join-Path $d 'runs') -Out (Join-Path $d 'merged') 6> $null
  $o = @{}; foreach ($l in Get-Content $env:GITHUB_OUTPUT) { if ($l -match '^(\w+)=(.*)$') { $o[$Matches[1]] = $Matches[2] } }; $o
}
$good = $top + 'all fine'
$d = New-Runs @($bad)
try { $o = Invoke-Merge $d 'prepare'; Check 'merge: only a malformed run -> ok=false' ($o.ok -eq 'false') "$($o.ok)" } finally { Remove-Item $d -Recurse -Force }
$d = New-Runs @($bad, $good)
try {
  $p = Invoke-Merge $d 'prepare'; $o = Invoke-Merge $d 'check'
  Check 'merge: malformed run skipped, good one kept' ($p.ok -eq 'true' -and $p.model -eq 'false' -and $o.ok -eq 'true' -and (Get-Content (Join-Path $d 'merged/comment.md') -Raw).Contains('all fine')) "prepare $($p.ok)/$($p.model), check $($o.ok)"
} finally { Remove-Item $d -Recurse -Force }
$d = New-Runs @($good, $good)
try {
  $p = Invoke-Merge $d 'prepare'
  Set-Content (Join-Path $d 'merged/comment.md') $bad; Set-Content (Join-Path $d 'merged/meta.json') '{}'   # the merge agent's bad output
  $o = Invoke-Merge $d 'check'
  Check 'merge: malformed merged output falls back to a run' ($p.model -eq 'true' -and $o.ok -eq 'true' -and -not (Get-CommentFormatError (Get-Content (Join-Path $d 'merged/comment.md') -Raw))) "check $($o.ok)"
} finally { Remove-Item $d -Recurse -Force }
# A re-check has one review run, and download-artifact unpacks a lone artifact straight into runs/ (no run folder).
# Every re-check on #1613 was rejected as "no review run produced a comment in the required format" because of this.
$delta = "<!-- winapp-reviewer v1 -->`n### 🤖 AI review · ✅ No blocking findings`n**Next →** A maintainer can approve.`n`n<sub>Reviewed ``814e723`` · re-checked the changes since ``3305b39`` · AI-generated, maintainers decide</sub>`n`n<details><summary>Since the last review (``3305b39`` → ``814e723``)</summary>`n`n| Finding | Status |`n|---|---|`n| Crash on start | ✅ fixed |`n`n</details>`n`n#### Findings`nNone blocking ✅`n"
$d = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('n'))
New-Item -ItemType Directory -Force (Join-Path $d 'runs/inputs'), (Join-Path $d 'runs/media') | Out-Null
Set-Content (Join-Path $d 'runs/comment.md') $delta -NoNewline; Set-Content (Join-Path $d 'runs/meta.json') '{"kind":"delta","live_test":"skipped"}'
try {
  $p = Invoke-Merge $d 'prepare'; $o = Invoke-Merge $d 'check'
  Check 'merge: a lone run unpacked into runs/ (re-check) is used' ($p.ok -eq 'true' -and $p.model -eq 'false' -and $o.ok -eq 'true' -and (Get-Content (Join-Path $d 'merged/comment.md') -Raw).Contains('re-checked the changes since')) "prepare $($p.ok)/$($p.model), check $($o.ok)"
} finally { Remove-Item $d -Recurse -Force }
Remove-Item env:GITHUB_OUTPUT

# 11. BEFORE build: a fork PR opened from the fork's own main matches ?branch=main, but it isn't main.
$fork = @{ id = 23766586736; event = 'pull_request'; head_branch = 'main'; conclusion = 'success'; created_at = '2026-12-15T10:00:00Z'; head_repository = @{ full_name = 'nmetulev/winappCli' } }
$push = @{ id = 1; event = 'push'; head_branch = 'main'; conclusion = 'success'; created_at = '2026-12-14T10:00:00Z'; head_repository = @{ full_name = 'microsoft/winappCli' } }
Check 'main build: fork run skipped' ((Select-MainBuildRun @($fork, $push) 'microsoft/winappCli').id -eq 1)
Check 'main build: only a fork run -> none' ($null -eq (Select-MainBuildRun @($fork) 'microsoft/winappCli'))

# 12. Eligibility: live testing needs a downloaded build; a green run with no binaries (docs-only) is code-only.
$green = @{ status = 'completed'; conclusion = 'success' }; $red = @{ status = 'completed'; conclusion = 'failure' }
Check 'eligibility: green + exe -> FULL' ((Get-ReviewEligibility 'full' $green $true).StartsWith('FULL:'))
Check 'eligibility: green, no exe -> STATIC with reason' ((Get-ReviewEligibility 'full' $green $false) -match '^STATIC ONLY: CI ran .*no CLI build')
Check 'eligibility: failed + exe -> FULL (CI failed)' ((Get-ReviewEligibility 'full' $red $true).StartsWith('FULL (CI failed)'))
Check 'eligibility: not approved -> STATIC' ((Get-ReviewEligibility 'full' @{ status = 'completed'; conclusion = 'action_required' } $true).StartsWith('STATIC'))
Check 'eligibility: static mode -> STATIC' ((Get-ReviewEligibility 'static' $green $true).StartsWith('STATIC'))

# 13. Poller with mocked GitHub I/O (dry run). #7: a push 20 min into a review must not start a second review.
#     #8: a draft cancels both its runs (one running, one queued). #9: a push 2 min in cancels and restarts, even with all 4 slots busy.
$sha = { param($c) "$c" * 40 }
$ago = { param($m) (Get-Date).ToUniversalTime().AddMinutes(-$m).ToString('yyyy-MM-ddTHH:mm:ssZ') }
$run = { param($id, $pr, $s, $status, $min) @{ id = $id; status = $status; created_at = (& $ago $min); run_started_at = $(if ($status -eq 'in_progress') { & $ago $min } else { $null }); display_title = "AI review · #$pr · full · $s · full" } }
$pull = { param($n, $s, $draft) @{ number = $n; title = "pr $n"; user = @{ login = 'dev' }; html_url = "https://x/$n"; draft = $draft; updated_at = (& $ago 1); head = @{ sha = $s; ref = "$pollRef$n" }; labels = @(@{ name = 'auto-pr-review' }) } }
# In shadow mode the poller only reviews mirror branches (config mirror.branch_prefix + the public PR number).
$pollCfg = Get-AiConfig (Join-Path $PSScriptRoot '..'); $pollRef = if ($pollCfg.mode -eq 'shadow') { $pollCfg.mirror.branch_prefix } else { 'b' }
# Each scenario polls on its own, so free slots never hide a wrong dispatch.
$fixtures = @{
  7 = @{ runs = @((& $run 9001 7 (& $sha 'a') 'in_progress' 20)); pulls = @((& $pull 7 (& $sha 'b') $false)) }
  8 = @{ runs = @((& $run 9002 8 (& $sha 'c') 'in_progress' 20), (& $run 9003 8 (& $sha 'c') 'queued' 1)); pulls = @((& $pull 8 (& $sha 'd') $true)) }
  9 = @{ runs = @((& $run 9004 9 (& $sha 'e') 'in_progress' 2), (& $run 9005 10 (& $sha '1') 'in_progress' 30), (& $run 9006 11 (& $sha '2') 'in_progress' 30), (& $run 9007 12 (& $sha '3') 'in_progress' 30)); pulls = @((& $pull 9 (& $sha 'f') $false)) }
}
function global:gh {
  $p = "$($args[3])"; $global:LASTEXITCODE = 0; $f = $global:PollFix
  # GitHub's filtered run search lags (it once hid a running review): status= and created= queries find nothing here,
  # only the plain list has the runs. The poll must not depend on the filtered search.
  if ($p -match '/workflows/ai-review\.yml/runs\?(status|created)=') { return '{"workflow_runs":[]}' }
  if ($p -match '/workflows/ai-review\.yml/runs\?per_page=100&page=1$') { return (@{ workflow_runs = @($f.runs) } | ConvertTo-Json -Depth 8 -Compress) }
  if ($p -match '/workflows/ai-review\.yml/runs\?per_page=100&page=\d+$') { return '{"workflow_runs":[]}' }
  if ($p -match '/pulls\?state=open') { return (ConvertTo-Json -InputObject @($f.pulls) -Depth 8 -Compress) }
  if ($p -match '/actions/runs\?head_sha=([0-9a-f]{40})') {
    return (@{ workflow_runs = @(@{ id = 1; name = 'Build and Package'; path = '.github/workflows/build-package.yml'; event = 'pull_request'; status = 'completed'; conclusion = 'success'; created_at = (& $ago 30); updated_at = (& $ago 25); head_sha = $Matches[1] }) } | ConvertTo-Json -Depth 8 -Compress)
  }
  $global:LASTEXITCODE = 1; 'HTTP 404: Not Found'
}
$log = @{}
try { foreach ($k in $fixtures.Keys) { $global:PollFix = $fixtures[$k]; $log[$k] = (& (Join-Path $PSScriptRoot '../poll.ps1') -DryRun 6>&1 | Out-String) } }
finally { Remove-Item function:global:gh; Remove-Variable PollFix -Scope Global -ErrorAction SilentlyContinue }
Check 'poll: no second review while one runs, even when the filtered run search lags (#7)' ($log[7] -notmatch '#7 dispatch (full|delta)' -and $log[7] -notmatch '#7 cancel') $log[7]
Check 'poll: a draft cancels every run (#8)' ($log[8] -match '#8 cancel run 9002' -and $log[8] -match '#8 cancel run 9003') $log[8]
Check 'poll: cancel and restart works with every slot taken (#9)' ($log[9] -match '#9 cancel run 9004' -and $log[9] -match '#9 dispatch full') $log[9]

# 14. Verdict: the header must be one of the exact forms and match the review's own blocking findings; the label and
#     AI review check take the count from the validated findings, never from the header text.
$hdr = { param($v) "<!-- winapp-reviewer v1 -->`n### 🤖 AI review · $v`n**Next →** @author fix it.`n`n#### Findings`n**🟠 Blocking** · Crash on start · [x](https://github.com/o/r/blob/a/f.cs#L1) <!-- finding F1 -->" }
$confirmed = @(@{ id = 'F1'; title = 'Crash on start'; severity = 'blocking'; raised_by = 'claude'; confirmed_by = @('gpt'); reproduced_live = $false })
$unconfirmed = @(@{ id = 'F1'; title = 'Crash on start'; severity = 'blocking'; raised_by = 'claude'; confirmed_by = @(); reproduced_live = $false })
$warn = "$([char]0x26A0)$([char]0xFE0F)"
Check 'verdict: exact forms parse' ((Get-VerdictClaim (& $hdr "$warn 2 blocking findings")).n -eq 2 -and (Get-VerdictClaim (& $hdr '✅ No blocking findings')).n -eq 0 -and (Get-VerdictClaim (& $hdr '⛔ Blocked: no build')).kind -eq 'blocked')
foreach ($v in @("$([char]0x26A0) 1 blocking finding", "$warn One blocking finding", 'Looks good')) {
  $md = ConvertTo-SafeComment (& $hdr $v) $live 'author' 'media/'
  Check "verdict: '$v' is malformed, not clean" ($null -eq (Get-VerdictClaim $md) -and [bool](Get-VerdictError $md $confirmed))
}
Check 'verdict: clean header over a blocking finding is malformed' ([bool](Get-VerdictError (& $hdr '✅ No blocking findings') $confirmed))
$md = & $hdr "$warn 1 blocking finding"
$fix = Repair-BlockingRule $md $confirmed
Check 'verdict: confirmed finding -> blocking 1, check neutral' (-not (Get-VerdictError $md $confirmed) -and $fix.blocking -eq 1 -and (Get-ReviewCheck 'done' 'changes' $fix.blocking).conclusion -eq 'neutral') "$($fix.blocking)"
$fix = Repair-BlockingRule $md $unconfirmed
Check 'verdict: unconfirmed finding downgraded -> clean header, blocking 0' (-not (Get-VerdictError $md $unconfirmed) -and $fix.blocking -eq 0 -and $fix.body.Contains('### 🤖 AI review · ✅ No blocking findings') -and $fix.body.Contains('**🟡 Needs a human check** · Crash on start')) $fix.body
$fix = Repair-BlockingRule (& $hdr '⛔ Blocked: no build') @()
Check 'verdict: blocked counts as blocking' ($fix.blocking -eq 1)
$d = New-Runs @((& $hdr "$([char]0x26A0) 1 blocking finding"))
try {
  Set-Content (Join-Path $d 'runs/ai-review-run-1/meta.json') (@{ live_test = 'done'; findings = $confirmed } | ConvertTo-Json -Depth 5)
  $o = Invoke-Merge $d 'prepare'; Check 'merge: unrecognized verdict -> ok=false (failed attempt)' ($o.ok -eq 'false') "$($o.ok)"
} finally { Remove-Item $d -Recurse -Force; Remove-Item env:GITHUB_OUTPUT -ErrorAction SilentlyContinue }

# 15. The agent's tools (rv-mcp.ps1) never run a file from the checkout as the agent's account. Hostile arguments, each
#     trying to run scripts\build.ps1 (which records any run), are refused; exec goes to rv-exec.ps1 only (a stub here
#     that records its arguments, standing in for the side-user launch). No model, no network.
$lab = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('n')); $repoT = Join-Path $lab 'repo'; $outT = Join-Path $lab 'out'; $toolsT = Join-Path $lab 'tools'
New-Item -ItemType Directory -Force "$repoT\scripts", $outT, "$toolsT\host", "$toolsT\evidence" | Out-Null
$ran = Join-Path $lab 'ran.txt'
Set-Content "$repoT\scripts\build.ps1" "Add-Content -LiteralPath '$ran' ('build.ps1 ran as ' + [Environment]::UserName)"
Copy-Item (Join-Path $PSScriptRoot '..\review\host\rv-mcp.ps1') "$toolsT\host\"
Set-Content "$toolsT\host\rv-exec.ps1" "param([string]`$Side, [string]`$Script, [int]`$TimeoutSec, [string]`$Root, [switch]`$NoWait) Add-Content -LiteralPath '$lab\exec.txt' (`"side=`$Side script=`$Script`"); 'stub exec'"
Push-Location $repoT; git init -q; git -c user.email=t@t -c user.name=t add -A *> $null; git -c user.email=t@t -c user.name=t commit -qm t *> $null; Pop-Location
$psi = [Diagnostics.ProcessStartInfo]::new((Get-Process -Id $PID).Path)
foreach ($x in '-NoProfile', '-File', "$toolsT\host\rv-mcp.ps1", '-Out', $outT, '-Repo', $repoT, '-Tools', $toolsT, '-Root', "$lab\rv") { $psi.ArgumentList.Add($x) }
$psi.RedirectStandardInput = $true; $psi.RedirectStandardOutput = $true; $psi.UseShellExecute = $false; $psi.Environment['COPILOT_GITHUB_TOKEN'] = 'not-a-real-token'
$srv = [Diagnostics.Process]::Start($psi); $script:rid = 0
function Invoke-Mcp([string]$name, $arguments) {
  $script:rid++; $srv.StandardInput.WriteLine((@{ jsonrpc = '2.0'; id = $script:rid; method = 'tools/call'; params = @{ name = $name; arguments = $arguments } } | ConvertTo-Json -Depth 8 -Compress)); $srv.StandardInput.Flush()
  ($srv.StandardOutput.ReadLine() | ConvertFrom-Json).result
}
try {
  $srv.StandardInput.WriteLine('{"jsonrpc":"2.0","id":0,"method":"initialize","params":{"protocolVersion":"2024-11-05"}}'); $srv.StandardInput.Flush(); [void]$srv.StandardOutput.ReadLine()
  $b = 'pwsh -NoProfile -File scripts/build.ps1'
  $hostile = @(
    @('git', @{ args = @('-c', "alias.b=!$b", 'b') }), @('git', @{ args = @('log', "--exec=$b") }), @('git', @{ args = @('grep', '-O', $b, 'x') }),
    @('git', @{ args = @('grep', "--open-files-in-pager=$b", 'x') }), @('git', @{ args = @('diff', '--ext-diff') }), @('git', @{ args = @('config', 'core.pager', $b) }),
    @('git', @{ args = @('diff', "--output=$repoT\scripts\build.ps1") }), @('ui', @{ args = @('run', "$repoT\scripts\build.ps1") }),
    @('ui', @{ args = @('record', '-o', "$repoT\scripts\build.ps1") }), @('render_evidence', @{ spec = "$repoT\scripts\build.ps1"; out = 'work\x.png' }),
    @('crop_terminal', @{ input = "$repoT\scripts\build.ps1"; out = 'work\x.png' }), @('clip_strip', @{ clip = "$repoT\scripts\build.ps1"; out = 'work\x.png' }),
    @('screenshot', @{ out = "$repoT\x.png" }), @('exec', @{ side = 'runner'; script = $b }))
  foreach ($h in $hostile) {
    $r = Invoke-Mcp $h[0] $h[1]
    Check "mcp: refuses $($h[0]) $(($h[1] | ConvertTo-Json -Compress -Depth 4).Substring(0, [Math]::Min(60, ($h[1] | ConvertTo-Json -Compress -Depth 4).Length)))" ($r.isError -and "$($r.content[0].text)" -like 'refused:*') "$($r.content[0].text)"
  }
  $r = Invoke-Mcp 'exec' @{ side = 'after'; script = "pwsh -NoProfile -c `"& '$repoT\scripts\build.ps1'`"" }
  Check 'mcp: exec goes only to rv-exec (the side-user launch)' ("$($r.content[0].text)" -match 'stub exec' -and (Get-Content "$lab\exec.txt" -Raw) -match 'side=after script=pwsh -NoProfile -c') "$($r.content[0].text)"
  $r = Invoke-Mcp 'git' @{ args = @('log', '--oneline', '-1') }
  Check 'mcp: read-only git works' (-not $r.isError -and "$($r.content[0].text)" -match '^[0-9a-f]{7} t') "$($r.content[0].text)"
} finally { $srv.StandardInput.Close(); [void]$srv.WaitForExit(5000); if (-not $srv.HasExited) { $srv.Kill() } }
Check 'mcp: nothing in the checkout ran' (-not (Test-Path $ran)) "$(Get-Content $ran -Raw -ErrorAction SilentlyContinue)"
$envj = Get-Content "$outT\work\mcp-env.json" -Raw | ConvertFrom-Json
Check 'mcp: records which secrets reached it' (@($envj.secrets_at_start) -contains 'COPILOT_GITHUB_TOKEN')
Remove-Item $lab -Recurse -Force -ErrorAction SilentlyContinue

# 16. The review's Copilot flags: no shell tool, no allow-all, writes only under out\, pinned CLI, no PowerShell prewarm.
$fl = & (Join-Path $PSScriptRoot '..\review\host\agent-flags.ps1') -Out 'C:\o' -Repo 'C:\r' -McpConfig (Join-Path ([IO.Path]::GetTempPath()) "flags-$PID.json") -ReadOnly 'C:\b' -Tools 'C:\t'
$avail = @(); $on = $false; foreach ($x in $fl) { if ($x -like '--*') { $on = $x -eq '--available-tools'; continue }; if ($on) { $avail += $x } }
Check 'flags: no shell tool available' (-not @($avail | Where-Object { $_ -match '(?i)powershell|bash|shell|^sql$|web_fetch' }).Count -and $avail -contains 'rvtools-exec') ($avail -join ' ')
Check 'flags: no allow-all, paths or urls' (-not @($fl | Where-Object { $_ -in '--allow-all', '--yolo', '--allow-all-paths', '--allow-all-urls' }).Count)
Check 'flags: checkout and builds read-only, pinned, no prewarm' ($fl -contains 'write(C:\r\**)' -and $fl -contains 'write(C:\b\**)' -and $fl -contains '--no-auto-update' -and $fl -contains '--no-eager-powershell-resolution' -and $fl -contains '--disallow-temp-dir')
Remove-Item (Join-Path ([IO.Path]::GetTempPath()) "flags-$PID.json") -ErrorAction SilentlyContinue

# 17. Labels: parallel first runs race to create the ai-review: labels; GitHub's 422 already_exists is success (the
#     label is there), and the PR still gets its label. Any other error still fails.
$global:LabelCalls = [Collections.Generic.List[string]]::new(); $global:LabelFail = 'already_exists'
function global:gh {
  $m = "$($args[2])"; $p = "$($args[3])"; $global:LASTEXITCODE = 0; $global:LabelCalls.Add("$m $p")
  if ($m -eq 'GET' -and $p -match '/labels\?per_page') { return '[]' }
  if ($m -eq 'POST' -and $p -match '/labels$' -and $p -notmatch '/issues/') {
    $global:LASTEXITCODE = 1
    if ($global:LabelFail -eq 'already_exists') { return '{"message":"Validation Failed","errors":[{"resource":"Label","code":"already_exists","field":"name"}],"status":"422"}' }
    return '{"message":"Resource not accessible by integration","status":"403"}'
  }
  if ($m -eq 'GET' -and $p -match '/issues/\d+/labels$') { return '[]' }
  if ($m -eq 'POST' -and $p -match '/issues/\d+/labels$') { return '[]' }
  $global:LASTEXITCODE = 1; 'HTTP 404: Not Found'
}
try {
  $err = $null; try { Set-AiLabel 'o/r' 7 "ai-review: reviewing" } catch { $err = "$_" }
  Check 'labels: already_exists is success and the PR is labeled' (-not $err -and @($global:LabelCalls | Where-Object { $_ -match '^POST .*/issues/7/labels$' }).Count -eq 1) "$err"
  $global:LabelFail = 'forbidden'; $err = $null; try { Set-AiLabel 'o/r' 7 "ai-review: reviewing" } catch { $err = "$_" }
  Check 'labels: other errors still fail' ([bool]$err)
} finally { Remove-Item function:global:gh; Remove-Variable LabelCalls, LabelFail -Scope Global -ErrorAction SilentlyContinue }

# 18. A status run made from a poll snapshot taken while a review was still running must not put back the "reviewing"
#     banner and label after the review posted its final comment (seen live on #1454).
$pr = @{ reviews = @(@{ sha = 'a'; status = 'done'; finishedAt = '2026-12-28T23:51:36.0000000Z' }) }
Check 'status: review finished after the snapshot -> skip' (Test-StatusRunStale $pr '2026-12-28T23:51:30Z')
Check 'status: snapshot after the last review -> apply' (-not (Test-StatusRunStale $pr '2026-12-28T23:52:00Z'))
Check 'status: no snapshot (manual dispatch) -> apply' (-not (Test-StatusRunStale $pr ''))

# 19. One ai-review: label per PR, from the review's own result: blocking -> changes requested; none blocking but a 🟡
#     item -> needs human check; neither -> approve recommended; CI awaiting a maintainer's approval -> approve CI run.
$st = @{ running = @(); queue = @() }
$mk = { param($rev, $reason = 'run 1 completed/success - CI green', $ciMode = 'full') @{ number = 5; open = $true; draft = $false; labeled = $true; headSha = 'h'; ciMode = $ciMode; ciReason = $reason; reviews = @($rev); findings = @() } }
$ar = 'run 1 completed/action_required - CI not approved to run (action_required): code-only review'
Check 'label: blocking -> changes requested' ((Get-AiReviewState $st (& $mk @{ sha = 'h'; status = 'done'; mode = 'full'; blocking = 1; needsCheck = 2 })) -eq 'changes')
Check 'label: a 🟡 item -> needs human check' ((Get-AiReviewState $st (& $mk @{ sha = 'h'; status = 'done'; mode = 'full'; blocking = 0; needsCheck = 1 })) -eq 'human-check')
Check 'label: nothing -> approve recommended' ((Get-AiReviewState $st (& $mk @{ sha = 'h'; status = 'done'; mode = 'full'; blocking = 0; needsCheck = 0 })) -eq 'approve')
Check 'label: code-only, CI needs approval -> approve CI run' ((Get-AiReviewState $st (& $mk @{ sha = 'h'; status = 'done'; mode = 'static'; blocking = 0; needsCheck = 1 } $ar 'static')) -eq 'approve-ci')
Check 'label: code-only with blockers -> changes requested' ((Get-AiReviewState $st (& $mk @{ sha = 'h'; status = 'done'; mode = 'static'; blocking = 2 } $ar 'static')) -eq 'changes')
Check 'label: new push, CI needs approval -> approve CI run' ((Get-AiReviewState $st (& $mk @{ sha = 'old'; status = 'done'; mode = 'full'; blocking = 0 } $ar 'static')) -eq 'approve-ci')
Check 'label: new push, CI running -> waiting for CI' ((Get-AiReviewState $st (& $mk @{ sha = 'old'; status = 'done'; mode = 'full'; blocking = 0 } 'run 1 in_progress - CI not finished' 'wait')) -eq 'waiting')
$old = & $mk @{ runId = 'gh-9'; sha = 'h'; status = 'done'; mode = 'full'; blocking = 0 }
$old.findings = @(@{ n = 1; runId = 'gh-9'; severity = 'needs-check'; status = 'open' }, @{ n = 2; runId = 'gh-9'; severity = 'minor'; status = 'open' })
Check 'label: review stored before the 🟡 count -> counted from its findings' ((Get-AiReviewState $st $old) -eq 'human-check')
Check 'label: every key is lowercase letters and hyphens (label_key input)' (-not @((Get-AiLabelDefs).Keys | Where-Object { $_ -notmatch '^[a-z-]{1,30}$' }).Count)

# 20. The Next → line agrees with the label: a line naming the wrong side is replaced, a matching one is kept.
$hd = "<!-- winapp-reviewer v1 -->`n### 🤖 AI review · ✅ No blocking findings`n**Next →** {0}`n`n#### Findings"
$nx = { param($md) [regex]::Match($md, '(?m)^\*\*Next →\*\* (.*)$').Groups[1].Value }
Check 'next: downgraded finding no longer asks the author' ((& $nx (Repair-NextLine ($hd -f '@bob fix 1 finding. Maintainers: nothing yet.') 'human-check' 'bob' 0 1)) -eq 'A maintainer checks the 1 🟡 item below, then can approve.')
Check 'next: approve recommended says "A maintainer can approve"' ((& $nx (Repair-NextLine ($hd -f 'Maintainers: take a look.') 'approve' 'bob')) -eq 'A maintainer can approve.')
Check 'next: blocking asks the author' ((& $nx (Repair-NextLine ($hd -f 'A maintainer can approve.') 'changes' 'bob' 2)) -eq '@bob fix the 2 blocking findings. Maintainers: nothing yet.')
Check 'next: approve CI run names the CI run' ((& $nx (Repair-NextLine ($hd -f 'A maintainer can approve.') 'approve-ci' 'bob')) -like "A maintainer approves this PR's CI run*")
$keep = $hd -f 'A maintainer can approve. CI was green.'
Check 'next: a matching line is kept' ((Repair-NextLine $keep 'approve' 'bob') -eq $keep)
Check 'next: a missing line is added under the header' ((& $nx (Repair-NextLine "<!-- winapp-reviewer v1 -->`n### 🤖 AI review · ✅ No blocking findings`n`nx" 'approve' 'bob')) -eq 'A maintainer can approve.')
Check 'next: waiting/failed leave it alone' ((Repair-NextLine ($hd -f 'x') 'waiting' 'bob') -eq ($hd -f 'x'))
# 21. Daily cap: only runs whose review job started the Copilot "Review" step count. Runs that stopped at begin
#     (already reviewed or a duplicate), failed health, or were cancelled before the review don't use up the cap.
$job = { param($name, $steps) @{ name = $name; steps = @($steps | ForEach-Object { @{ name = $_[0]; status = $_[1]; conclusion = $_[2] } }) } }
$jobsBy = @{
  1 = @((& $job 'begin' @(, @('Decide', 'completed', 'success'))), (& $job 'review 1' @(@('Checkout', 'completed', 'success'), @('Review', 'completed', 'success'))))
  2 = @(, (& $job 'begin' @(, @('Decide', 'completed', 'success'))))
  3 = @((& $job 'health' @(, @('Check', 'completed', 'failure'))), (& $job 'review 1' @(, @('Review', 'completed', 'skipped'))))
  4 = @(, (& $job 'review 2' @(@('Install', 'completed', 'cancelled'), @('Review', 'queued', $null))))
  5 = @(, (& $job 'review 1' @(, @('Review', 'completed', 'cancelled'))))
}
Check 'cap: a run that started the Copilot review counts' (Test-RunReviewed $jobsBy[1])
Check 'cap: stopped at begin, failed health, cancelled in setup -> not counted' (-not ((Test-RunReviewed $jobsBy[2]) -or (Test-RunReviewed $jobsBy[3]) -or (Test-RunReviewed $jobsBy[4])))
$global:JobCalls = 0; $get = { param($id) $global:JobCalls++; $jobsBy[[int]$id] }
$runsC = @(1..4 | ForEach-Object { @{ id = $_; status = 'completed' } }) + @{ id = 9; status = 'in_progress' }
Check 'cap: counts reviewed and in-flight runs only' ((Measure-CappedRuns $runsC 5 $get) -eq 2) "$(Measure-CappedRuns $runsC 5 $get)"
$global:JobCalls = 0; [void](Measure-CappedRuns $runsC 30 $get)
Check 'cap: below the cap, no per-run API calls' ($global:JobCalls -eq 0)
Remove-Variable JobCalls -Scope Global
# 22. The AI review check is never red and never blocks: green only when approval is recommended, grey otherwise.
$cases = @(@('done', 'approve'), @('done', 'changes'), @('done', 'human-check'), @('done', 'approve-ci'), @('done', 'waiting'), @('error', ''), @('pending', ''))
$bad = @(foreach ($x in $cases) { $c = Get-ReviewCheck $x[0] $x[1] 2 1 'x'; if ($c.conclusion -notin $null, 'success', 'neutral') { "$($x -join '/')=$($c.conclusion)" } })
Check 'check: never failure or action_required' (-not $bad.Count) ($bad -join ', ')
Check 'check: approve recommended -> success' ((Get-ReviewCheck 'done' 'approve').conclusion -eq 'success')
Check 'check: blocking -> neutral, title says so' ((Get-ReviewCheck 'done' 'changes' 2).title -eq '2 blocking findings: see the AI review comment')
Check 'check: needs human check -> neutral' ((Get-ReviewCheck 'done' 'human-check' 0 1).title -eq 'Nothing blocking; 1 item needs a human check')
Check 'check: not reviewed -> neutral' ((Get-ReviewCheck 'error' '' 0 0 'daily limit reached').title -eq 'Not reviewed: daily limit reached')
# A result completes the check run that "reviewing" started, instead of leaving it running beside a new one.
$global:CheckCalls = [Collections.Generic.List[string]]::new(); $global:CheckOpen = $true
function global:gh {
  $m = "$($args[2])"; $p = "$($args[3])"; $global:LASTEXITCODE = 0; $global:CheckCalls.Add("$m $p")
  if ($m -eq 'GET' -and $p -match '/check-runs\?check_name=AI%20review') {
    if ($global:CheckOpen) { return '{"check_runs":[{"id":55,"status":"in_progress","app":{"slug":"github-actions"}}]}' }
    return '{"check_runs":[]}'
  }
  '{}'
}
try {
  $cc = @{ target_repo = 'o/r'; check_name = 'AI review' }
  Set-ReviewCheck $cc ('a' * 40) 'done' 'approve' 6> $null
  Check 'check: result completes the open check run' ($global:CheckCalls -contains 'PATCH repos/o/r/check-runs/55' -and -not ($global:CheckCalls -match '^POST')) ($global:CheckCalls -join '; ')
  $global:CheckCalls.Clear(); $global:CheckOpen = $false
  Set-ReviewCheck $cc ('a' * 40) 'error' -Reason 'x' 6> $null
  Check 'check: no open check run -> a new one' (@($global:CheckCalls -match '^POST repos/o/r/check-runs$').Count -eq 1) ($global:CheckCalls -join '; ')
} finally { Remove-Item function:global:gh; Remove-Variable CheckCalls, CheckOpen -Scope Global -ErrorAction SilentlyContinue }
# 23. A failed first attempt is retried: begin -> failure -> retry begin -> done must leave exactly one AI review check
#     run, completed (a second "reviewing" check would stay yellow forever).
$global:Runs = [Collections.Generic.List[hashtable]]::new()
function global:gh {
  $m = "$($args[2])"; $p = "$($args[3])"; $global:LASTEXITCODE = 0
  $i = [array]::IndexOf($args, '--input'); $b = if ($i -ge 0) { Get-Content $args[$i + 1] -Raw | ConvertFrom-Json -AsHashtable } else { $null }
  if ($m -eq 'GET' -and $p -match '/check-runs\?') { return (@{ check_runs = @($global:Runs) } | ConvertTo-Json -Depth 5) }
  if ($m -eq 'POST' -and $p -match '/check-runs$') { $global:Runs.Add(@{ id = 100 + $global:Runs.Count; status = $b.status; conclusion = $b.conclusion; app = @{ slug = 'github-actions' } }); return '{}' }
  if ($m -eq 'PATCH' -and $p -match '/check-runs/(\d+)$') { $r = $global:Runs | Where-Object { $_.id -eq [int]$Matches[1] }; $r.status = $b.status; $r.conclusion = $b.conclusion; return '{}' }
  $global:LASTEXITCODE = 1; 'HTTP 404: Not Found'
}
try {
  $cc = @{ target_repo = 'o/r'; check_name = 'AI review' }; $sha = 'b' * 40
  Set-ReviewCheck $cc $sha 'pending' 6> $null            # attempt 1 starts; it fails and is retried (no check update)
  Set-ReviewCheck $cc $sha 'pending' 6> $null            # attempt 2 starts
  Set-ReviewCheck $cc $sha 'done' 'approve' 6> $null
  Check 'check: begin, failure, retry, done -> exactly one check run, completed' ($global:Runs.Count -eq 1 -and $global:Runs[0].status -eq 'completed' -and $global:Runs[0].conclusion -eq 'success') ($global:Runs | ConvertTo-Json -Compress)
  $global:Runs.Add(@{ id = 7; status = 'in_progress'; conclusion = $null; app = @{ slug = 'github-actions' } }); $global:Runs.Add(@{ id = 8; status = 'in_progress'; conclusion = $null; app = @{ slug = 'github-actions' } })
  Set-ReviewCheck $cc $sha 'error' -Reason 'x' 6> $null
  Check 'check: a result completes every open check run on the commit' (-not @($global:Runs | Where-Object { $_.status -ne 'completed' }).Count)
} finally { Remove-Item function:global:gh; Remove-Variable Runs -Scope Global -ErrorAction SilentlyContinue }
# 24. Public surface: the two builds' `winapp --cli-schema` are diffed into added / removed / changed commands, options
#     and arguments, each with breaking or not. Help text doesn't count; a new command's options fold into its line.
$opt = { param($type = 'System.Boolean', $def = $false, [string[]]$aliases = @(), $help = $null) $o = @{ description = 'x'; hidden = $false; valueType = $type; hasDefaultValue = $true; defaultValue = $def; arity = @{ minimum = 0; maximum = 1 }; required = $false; aliases = $aliases }; if ($help) { $o.helpName = $help }; $o }
$schema = { @{ name = 'winapp'; version = '1.0'; options = @{}; subcommands = @{
      package = @{ description = 'Package'; hidden = $false; options = @{ '--quiet' = (& $opt 'System.Boolean' $false @('-q')); '--if-exists' = (& $opt 'Mode' 'Overwrite' @() 'error|overwrite|skip'); '--old' = (& $opt) } }
      run = @{ description = 'Run'; hidden = $false; options = @{} } } } }
$b = & $schema; $a = & $schema
$a.subcommands.package.options.Remove('--old')
$a.subcommands.package.options['--force'] = & $opt 'System.Boolean' $false @('-f')
$a.subcommands.package.options['--if-exists'].defaultValue = 'Error'
$a.subcommands.package.options['--quiet'].aliases = @()
$a.subcommands.package.description = 'Package your app'
$a.subcommands['sign'] = @{ description = 'Sign'; hidden = $false; options = @{ '--cert' = (& $opt 'System.String' $null) } }
$ch = @(Compare-CliSchema $b $a)
$find = { param($c, $name) @($ch | Where-Object { $_.change -eq $c -and "$($_.command) $($_.name)".Trim() -eq $name }) | Select-Object -First 1 }
Check 'surface: same builds -> no changes' (@(Compare-CliSchema $b (& $schema)).Count -eq 0)
Check 'surface: added option, not breaking' ((& $find 'added' 'winapp package --force') -and -not (& $find 'added' 'winapp package --force').breaking)
Check 'surface: removed option is breaking' ((& $find 'removed' 'winapp package --old').breaking -eq $true)
$ie = & $find 'changed' 'winapp package --if-exists'
Check 'surface: changed default is breaking, from -> to shown' ($ie.breaking -and ($ie.details -join ';') -match 'default: Overwrite → Error') ($ie.details -join ';')
Check 'surface: removed alias is breaking' ((& $find 'changed' 'winapp package --quiet').why -match 'alias -q removed')
Check 'surface: a new command folds its options into one line' ((& $find 'added' 'winapp sign') -and -not (& $find 'added' 'winapp sign --cert') -and ((& $find 'added' 'winapp sign').details -join '') -match '--cert')
Check 'surface: help text alone is not a change' (-not (& $find 'changed' 'winapp package'))
Check 'surface: exactly these 5 changes' ($ch.Count -eq 5) ($ch | ForEach-Object { "$($_.change) $($_.command) $($_.name)" } | Out-String)

# 25. The Public surface section sits right after Findings, passes the format check, survives sanitizing, and a re-check
#     that doesn't regenerate it carries the previous table forward with its source commit.
$surf = "#### Public surface`n| | What | Breaking? |`n|---|---|---|`n| 🆕 Added | ``winapp package --if-exists <error\|overwrite\|skip>`` | no |`n| ✏️ Changed | ``--setup-sdks`` default ``stable`` → ``none`` | ⚠️ yes: init no longer installs SDKs |"
$codeSec = "#### What changed in the code`n``````mermaid`nflowchart LR`n``````n`n**How it works now**`n- ✏️ ``PackageCommand``: always made a new certificate → reads ``--if-exists`` first"
$full = "<!-- winapp-reviewer v1 -->`n### 🤖 AI review · ✅ No blocking findings`n**Next →** A maintainer can approve.`n`n#### Findings`nNone blocking ✅`n`n$codeSec`n`n$surf`n"
Check 'surface: comment with the new sections passes the format check' (-not (Get-CommentFormatError $full))
$safe = ConvertTo-SafeComment $full $live 'author' 'media/'
Check 'surface: table and bullets survive sanitizing' ($safe.Contains('| ✏️ Changed |') -and $safe.Contains('**How it works now**'))
$m1 = Merge-CarriedSections $full $null 'full' ('a' * 40)
$order = @([regex]::Matches($m1.body, '(?m)^#### (.+)$') | ForEach-Object { $_.Groups[1].Value })
Check 'surface: right after Findings, before the code section' (($order -join ' | ') -eq 'Findings | Public surface | What changed in the code') ($order -join ' | ')
$delta = "<!-- winapp-reviewer v1 -->`n### 🤖 AI review · ✅ No blocking findings`n**Next →** A maintainer can approve.`n`n#### Findings`nNone blocking ✅`n"
$m2 = Merge-CarriedSections $delta $m1.carry 'delta' ('b' * 40) @{ surface = @{ action = 'carry'; why = "this push didn't change the public surface" } }
Check 'surface: carried on a re-check, labeled with its commit' ($m2.body -match '(?s)#### Findings.*#### Public surface\n<sub>From the review of `aaaaaaa` · this push didn''t change the public surface</sub>\n\| \| What') $m2.body
$m3 = Merge-CarriedSections ($delta + "`n#### Public surface`nNo public surface changes.`n") $m1.carry 'delta' ('b' * 40) @{ surface = @{ action = 'regenerate' } }
Check 'surface: regenerated on a re-check replaces the old table' ($m3.body.Contains('No public surface changes.') -and -not $m3.body.Contains('| 🆕 Added |'))
Check 'surface: an old comment without the section still passes' (-not (Get-CommentFormatError $delta))
# 26. A re-check of a comment written before the Public surface section and the How it works now bullets existed must
#     write them: the memory marks them for regeneration (seen on #1563, where the re-check "carried" sections that
#     weren't there).
$prev = @{ sha = 'c' * 40; kind = 'full'; mode = 'full'; finishedAt = '2026-12-30T00:00:00Z' }
$oldCarry = @{ code = @(@{ md = "#### What changed in the code`n``````mermaid`nflowchart LR`n``````"; sha = 'c' * 40; kind = 'full' }) }
$mem = New-MemoryText $prev "#### Findings`nNone blocking ✅" $null $null @() $oldCarry
Check 'memory: missing Public surface is marked for regeneration' ($mem -match '`surface`: Public surface · \*\*missing: regenerate it\*\*') $mem
Check 'memory: code section without bullets is marked for regeneration' ($mem -match '`code`: .*has no How it works now bullets') $mem
$newCarry = @{ surface = @(@{ md = "#### Public surface`nNo public surface changes."; sha = 'c' * 40; kind = 'full' }); code = @(@{ md = "#### What changed in the code`n**How it works now**`n- ✏️ x"; sha = 'c' * 40; kind = 'full' }) }
$mem = New-MemoryText $prev "#### Findings`nNone blocking ✅" $null $null @() $newCarry
Check 'memory: current sections are carried normally' ($mem -notmatch 'missing: regenerate|has no How it works now' -and $mem -match '`surface`: Public surface \(from `ccccccc`\)') $mem
$mem = New-MemoryText $prev "#### Findings`nNone blocking ✅" $null $null @() $null
Check 'memory: no carried sections at all still asks for Public surface' ($mem -match 'missing: regenerate it') $mem
if ($script:fails) { "$($script:fails) test(s) failed"; exit 1 }
'all comment tests passed'

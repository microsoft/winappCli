# Tests for the comment sanitizer and the whole-PR re-check layout. Run: pwsh .github/ai-review/tests/test-comment.ps1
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

if ($script:fails) { "$($script:fails) test(s) failed"; exit 1 }
'all comment tests passed'

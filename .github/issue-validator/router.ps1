# Issue validator, route job (Linux, GITHUB_TOKEN issues/contents READ only). Decides whether this event starts a
# validation, using only the issue's current state, so a real event and a test dispatch go through the same checks:
#   labeled        the trigger label was added by a human with write access          -> full validation
#   author-update  the issue has "auto-triage: needs info" and its author commented or edited the body after the last
#                  validation                                                          -> re-run
#   manual         a maintainer dispatched it                                         -> full validation (no run cap)
param([Parameter(Mandatory)][int]$Number, [Parameter(Mandatory)][ValidateSet('labeled', 'author-update', 'manual')][string]$Reason,
  [string]$Actor = '', [string]$EventLabel = '', [string]$Repo = $env:GITHUB_REPOSITORY, [string]$ConfigPath = (Join-Path $PSScriptRoot 'config.json'))
$ErrorActionPreference = 'Stop'
$cfg = Get-Content $ConfigPath -Raw | ConvertFrom-Json
$bot = 'github-actions[bot]'
function Api([string]$p) { $o = & (Get-Command gh -CommandType Application | Select-Object -First 1) api $p 2>$null; if ($LASTEXITCODE) { throw "gh api $p failed" }; ($o -join "`n") | ConvertFrom-Json -DateKind String }
function ApiAll([string]$p) { $o = & (Get-Command gh -CommandType Application | Select-Object -First 1) api --paginate $p 2>$null; if ($LASTEXITCODE) { throw "gh api $p failed" }; (($o -join "`n") -replace '\]\s*\[', ',') | ConvertFrom-Json -DateKind String }
function Out-Decision([bool]$go, [string]$why, $o = @{}) {
  "route: $(if ($go) { 'GO' } else { 'skip' }) ($why)"
  if ($env:GITHUB_OUTPUT) {
    "go=$($go.ToString().ToLower())" >> $env:GITHUB_OUTPUT
    "why=$($why -replace '[\r\n]', ' ')" >> $env:GITHUB_OUTPUT
    foreach ($k in $o.Keys) { "$k=$($o[$k])" >> $env:GITHUB_OUTPUT }
  }
  exit 0
}
function Test-Writer([string]$login) {
  if (-not $login -or $login -match '\[bot\]$') { return $false }
  try { (Api "repos/$Repo/collaborators/$login/permission").permission -in 'admin', 'maintain', 'write' } catch { $false }
}

$t = Api "repos/$Repo/issues/$Number"
if ($t.pull_request) { Out-Decision $false 'a pull request, not an issue' }
if ($t.state -ne 'open') { Out-Decision $false 'issue is closed' }
$labels = @($t.labels.name)
if ($cfg.trigger_label.name -notin $labels) { Out-Decision $false "no '$($cfg.trigger_label.name)' label" }

$source = $Number

# Our last result on this issue: one comment, with a hidden state line.
$comments = @(ApiAll "repos/$Repo/issues/$Number/comments?per_page=100")
$own = $comments | Where-Object { $_.user.login -eq $bot -and "$($_.body)" -like '*<!-- winapp-issue-validator v*' } | Select-Object -Last 1
$state = $null
if ($own) { $sm = [regex]::Match("$($own.body)", '<!-- winapp-issue-validator:state (\{.*?\}) -->'); if ($sm.Success) { $state = $sm.Groups[1].Value | ConvertFrom-Json -DateKind String } }
$runs = if ($state -and $state.runs) { [int]$state.runs } elseif ($own) { 1 } else { 0 }
$validatedAt = if ($state) { "$($state.validated_at)" } elseif ($own) { "$($own.updated_at)" } else { '' }
$bodySha = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes("$($t.body)"))).Replace('-', '').Substring(0, 16)
$out = @{ source = $source; runs = $runs + 1; body_sha = $bodySha }

switch ($Reason) {
  'labeled' {
    if ($EventLabel -and $EventLabel -ne $cfg.trigger_label.name) { Out-Decision $false "label '$EventLabel' isn't the trigger" }
    $who = $Actor
    if (-not $EventLabel) {   # dispatch: find who added the trigger label, from the issue's events
      $ev = @(ApiAll "repos/$Repo/issues/$Number/events?per_page=100") | Where-Object { $_.event -eq 'labeled' -and $_.label.name -eq $cfg.trigger_label.name } | Select-Object -Last 1
      $who = "$($ev.actor.login)"
    }
    if (-not (Test-Writer $who)) { Out-Decision $false "'$($cfg.trigger_label.name)' was added by '$who', who isn't a maintainer" }
    if ($runs -ge $cfg.max_runs_per_issue) { Out-Decision $false "run cap ($($cfg.max_runs_per_issue)) reached; dispatch with reason=manual" }
    $out.kind = if ($own) { 'rerun' } else { 'full' }
    Out-Decision $true "'$($cfg.trigger_label.name)' added by @$who" $out
  }
  'author-update' {
    if ($cfg.verdict_labels.'needs-info'.name -notin $labels) { Out-Decision $false 'not waiting on the author' }
    if (-not $own) { Out-Decision $false 'no earlier validation' }
    $author = $t.user.login
    $isAuthor = { param($login) $login -eq $author }
    $new = @($comments | Where-Object { $_.user.login -ne $bot -and $_.user.type -ne 'Bot' -and "$($_.created_at)" -gt $validatedAt -and (& $isAuthor $_.user.login) })
    $edited = $state -and $state.body_sha -and $state.body_sha -ne $bodySha -and (& $isAuthor $Actor)
    if (-not $new.Count -and -not $edited) { Out-Decision $false 'no new information from the author since the last validation' }
    if ($runs -ge $cfg.max_runs_per_issue) { Out-Decision $false "run cap ($($cfg.max_runs_per_issue)) reached; dispatch with reason=manual" }
    $out.kind = 'rerun'
    Out-Decision $true "author update: $($new.Count) new comment(s)$(if ($edited) { ', body edited' })" $out
  }
  'manual' {
    $out.kind = if ($own) { 'rerun' } else { 'full' }
    Out-Decision $true "dispatched by @$Actor" $out
  }
}

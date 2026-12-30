# Issue validator, route job (Linux, GITHUB_TOKEN issues/contents READ only). Decides whether this event starts a
# validation, using only the issue's current state, so a real event and a test dispatch go through the same checks
# (the rules are Get-RouteDecision in lib/Validator.psm1):
#   labeled        the trigger label was added by a human with write access          -> full validation
#   author-update  the issue has "auto-triage: needs info" and its author commented or edited the body after the last
#                  validation                                                          -> re-run
#   manual         a maintainer dispatched it                                         -> full validation (no run cap)
param([Parameter(Mandatory)][int]$Number, [Parameter(Mandatory)][ValidateSet('labeled', 'author-update', 'manual')][string]$Reason,
  [string]$Actor = '', [string]$EventLabel = '', [string]$Repo = $env:GITHUB_REPOSITORY, [string]$ConfigPath = (Join-Path $PSScriptRoot 'config.json'))
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'lib/Validator.psm1') -Force
$cfg = Get-Content $ConfigPath -Raw | ConvertFrom-Json
function Get-All([string]$p) {
  $all = [Collections.Generic.List[object]]::new()
  for ($n = 1; $n -le 50; $n++) {
    $page = @(Invoke-Gh GET "$p$(if ($p.Contains('?')) { '&' } else { '?' })per_page=100&page=$n" | ForEach-Object { $_ })
    foreach ($x in $page) { $all.Add($x) }
    if ($page.Count -lt 100) { break }
  }
  , $all.ToArray()
}
$isWriter = {
  param($login)
  if (-not $login -or $login -match '\[bot\]$') { return $false }
  try { (Invoke-Gh GET "repos/$Repo/collaborators/$login/permission").permission -in 'admin', 'maintain', 'write' } catch { $false }
}

$t = Invoke-Gh GET "repos/$Repo/issues/$Number"
$comments = if ($t.pull_request) { @() } else { Get-All "repos/$Repo/issues/$Number/comments" }
$labeledBy = $Actor
if ($Reason -eq 'labeled' -and -not $EventLabel) {
  # A dispatch with reason=labeled: who added the trigger label, from the issue's events.
  $ev = @(Get-All "repos/$Repo/issues/$Number/events") | Where-Object { $_.event -eq 'labeled' -and $_.label.name -eq $cfg.trigger_label.name } | Select-Object -Last 1
  $labeledBy = "$($ev.actor.login)"
}
$d = Get-RouteDecision $Reason $t $comments $cfg -Actor $Actor -EventLabel $EventLabel -LabeledBy $labeledBy -IsWriter $isWriter

"route: $(if ($d.go) { 'GO' } else { 'skip' }) ($($d.why))"
if ($env:GITHUB_OUTPUT) {
  "go=$($d.go.ToString().ToLower())" >> $env:GITHUB_OUTPUT
  "why=$($d.why -replace '[\r\n]', ' ')" >> $env:GITHUB_OUTPUT
  if ($d.go -or $d.out.handoff) { "source=$Number" >> $env:GITHUB_OUTPUT; foreach ($k in $d.out.Keys) { "$k=$($d.out[$k])" >> $env:GITHUB_OUTPUT } }
}

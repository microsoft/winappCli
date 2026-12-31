# The PR's public CLI surface, from the two CI builds: each side's `winapp --cli-schema`, run through rv-exec as that
# side's standard user (rvbefore = main, rvafter = this PR), never as the account that later holds the Copilot token.
# The two schemas are diffed (Compare-CliSchema) into surface-diff.json for the agent, which explains them and adds what
# a CLI schema can't show (MSBuild, npm/NuGet APIs, the DevTools protocol, config and manifest schemas, skills).
#   surface-diff.ps1 -Sides <sides.json> -Out <inputs\surface-diff.json> -Lib <ai-review\lib> [-Reason <why no builds>]
param([Parameter(Mandatory)][string]$Out, [Parameter(Mandatory)][string]$Lib, [string]$Sides, [string]$Reason = '',
  [string]$Exec = (Join-Path $PSScriptRoot 'rv-exec.ps1'), [int]$MaxBytes = 8MB)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $Lib 'WorkerCore.psm1') -Force; Import-Module (Join-Path $Lib 'AiReview.psm1') -Force
$note = 'before = the latest main build, after = this PR''s build. Changes merged to main after the PR branched also show up ' +
  'here (as if the PR removed them): keep only what the PR''s own diff (git diff origin/main...HEAD) explains.'
function Save($o) { $o | ConvertTo-Json -Depth 8 | Set-Content $Out -Encoding UTF8 }
function Save-DiffOnly([string]$why) { Save ([ordered]@{ source = 'diff-only'; reason = $why; changes = @() }); Write-Host "surface: diff only ($why)" }

$s = if ($Sides -and (Test-Path -LiteralPath $Sides)) { Get-Content $Sides -Raw | ConvertFrom-Json } else { $null }
if (-not $s) { Save-DiffOnly $(if ($Reason) { $Reason } else { 'no builds were prepared for this run' }); return }
$schemas = @{}
foreach ($role in 'before', 'after') {
  $side = @($s.sides | Where-Object { $_.role -eq $role }) | Select-Object -First 1
  if (-not $side -or -not $side.ready -or -not $side.exe) { Save-DiffOnly "the $role build isn't available"; return }
  $file = Join-Path $side.home 'work\cli-schema.json'
  Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue
  # Paths are ours (sides.json, written by setup-sides as admin); single quotes are doubled for the side script.
  $q = { param($p) "'" + "$p".Replace("'", "''") + "'" }
  $script = "`$o = & $(& $q $side.exe) --cli-schema 2>`$null; `$c = `$LASTEXITCODE; [IO.File]::WriteAllText($(& $q $file), (`$o -join ""``n"")); exit `$c"
  $res = & $Exec -Side $role -Script $script -TimeoutSec 120 2>&1 | Out-String
  $code = $LASTEXITCODE; [void]$res
  if ($code -or -not (Test-Path -LiteralPath $file)) { Save-DiffOnly "the $role build's ``winapp --cli-schema`` failed (exit $code)"; return }
  # The side user wrote this file, so it may be a link to a file only we can read: refuse links on the way to it. Only
  # command, option and argument names and properties ever leave this script (Compare-CliSchema), never other content.
  $links = @($file, (Split-Path $file), $side.home | Where-Object { (Get-Item -LiteralPath $_ -Force).Attributes -band [IO.FileAttributes]::ReparsePoint })
  if ($links.Count) { Save-DiffOnly "the $role build's CLI schema file is a link"; return }
  if ((Get-Item -LiteralPath $file).Length -gt $MaxBytes) { Save-DiffOnly "the $role build's CLI schema is over $($MaxBytes / 1MB) MB"; return }
  try { $schemas[$role] = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json -AsHashtable -Depth 64 } catch { Save-DiffOnly "the $role build's CLI schema isn't valid JSON"; return }
}
$changes = @(Compare-CliSchema $schemas.before $schemas.after)
$ver = { param($x) $v = "$($x['version'])"; if ($v -match '^[\w.+-]{1,40}$') { $v } else { '' } }
Save ([ordered]@{ source = 'cli-schema'; note = $note
    before = [ordered]@{ build = 'main'; version = (& $ver $schemas.before) }; after = [ordered]@{ build = 'pr'; version = (& $ver $schemas.after) }
    changes = $changes })
Write-Host "surface: $($changes.Count) CLI change(s), $(@($changes | Where-Object { $_.breaking }).Count) breaking"

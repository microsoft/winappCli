# Issue validator: creates or updates its labels from config.json (dispatch action=setup-labels, or once by hand with a
# maintainer's gh login: pwsh .github/issue-validator/setup-labels.ps1). Safe to re-run. It only creates or edits the
# validator's own labels; the existing type and area labels it uses are left as they are.
param([string]$Repo = $env:GITHUB_REPOSITORY, [string]$ConfigPath = (Join-Path $PSScriptRoot 'config.json'))
$ErrorActionPreference = 'Stop'
if (-not $Repo) { $Repo = (gh repo view --json nameWithOwner -q .nameWithOwner) }
$cfg = Get-Content $ConfigPath -Raw | ConvertFrom-Json
$defs = @($cfg.trigger_label) + @($cfg.verdict_labels.PSObject.Properties.Value)
$have = @(gh label list -R $Repo --limit 500 --json name | ConvertFrom-Json | ForEach-Object { $_.name })
foreach ($d in $defs) {
  if ($d.name -in $have) { gh label edit $d.name -R $Repo --color $d.color --description $d.description | Out-Null; $what = 'updated' }
  else { gh label create $d.name -R $Repo --color $d.color --description $d.description | Out-Null; $what = 'created' }
  if ($LASTEXITCODE) { throw "label '$($d.name)' failed" }
  "$what`: $($d.name)"
}
$missing = @(@($cfg.type_labels) + @($cfg.area_labels.PSObject.Properties.Name) + @($cfg.duplicate_label, $cfg.needs_author_label) | Where-Object { $_ -notin $have })
if ($missing.Count) { "note: these labels the validator sets don't exist yet and are skipped until a maintainer creates them: $($missing -join ', ')" }

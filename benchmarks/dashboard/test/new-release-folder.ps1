# Writes a complete schema 2 release folder (v0.9.0, app-builds, 2 apps, 1 model) the way run.ps1 and collect.ps1 do,
# with the same steps as runner\tests\Publish.Tests.ps1. The dashboard tests build the site from it.
param([Parameter(Mandatory)][string]$Root)
$ErrorActionPreference = 'Stop'
$bench = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
Import-Module (Join-Path $bench 'runner\lib\RunPlan.psm1') -Force
$config = Get-Content -Raw (Join-Path $bench 'runner\run-config.json') | ConvertFrom-Json
$categories = Get-Content -Raw (Join-Path $bench 'runner\check-categories.json') | ConvertFrom-Json
$commit = 'a' * 40
$dir = Join-Path $Root 'v0.9.0'

$c = $config | ConvertTo-Json -Depth 10 | ConvertFrom-Json
$c.models = @('claude-sonnet-5.5'); $c.noise.canaryApps = @()
$c.tracks = [pscustomobject]@{ 'app-builds' = [pscustomobject]@{ runner = 'apps'; scenarios = @('calc', 'ai-journal') } }
$plan = New-RunPlan -Config $c -RunId 'v0.9.0' -Release 'v0.9.0' -Mode release -Commit $commit -Shards 4
New-Item -ItemType Directory -Force (Join-Path $dir 'trials\app-builds') | Out-Null
$plan | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $dir 'plan.json')
$fp = [ordered]@{ hash = 'sha256:' + 'b' * 64; winappCommit = $commit; winappVersion = '0.9.0'; plugins = [ordered]@{ winapp = $commit }; skillsHash = 'sha256:' + 'c' * 64
    copilotCli = '1.0.96'; harness = $commit; os = '10.0.26100.1'; dotnetSdk = '10.0.100'; msbuild = '18.0'; windowsAppSdk = $null }
$all = foreach ($row in $plan.rows) {
    $v1 = [ordered]@{ scenario = $row.scenario; arm = $row.setup; model = $row.model; trial = $row.trial; set = 'tuning'; startedAt = '2027-01-12T10:31:00Z'; outcome = 'valid'; passed = $true
        improvements = [ordered]@{ met = 0; total = 0 }; checks = @([ordered]@{ id = 'builds'; kind = 'required'; passed = $true; source = 'harness' })
        usage = [ordered]@{ tokens = [ordered]@{ input = 1; output = 1; cacheRead = 0 }; nanoAiu = 1; wallClockMs = 1 } }
    $machine = [ordered]@{ box = "box-$($row.shard)"; shard = $row.shard; cpu = 'x'; cores = 32; memoryGb = 128; osBuild = '26100.1'; profile = [ordered]@{ matches = $true; mismatches = @() } }
    $t = ConvertTo-TrialV2 -Trial $v1 -Plan $plan -Row $row -Attempt 1 -Fingerprint $fp -Machine $machine -Categories $categories -ScenarioVersion ('sha256:' + 'd' * 64) -ModelReported $null
    $t | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $dir "trials\$(Get-TrialFileName $row)")
    $t
}
$verdict = Test-RunCompleteness -Plan $plan -Trials @($all | ForEach-Object { [pscustomobject]$_ | ConvertTo-Json -Depth 20 | ConvertFrom-Json }) -Policy $config.completeness
$m = [ordered]@{ runId = 'v0.9.0'; release = 'v0.9.0'; mode = 'release' }; foreach ($k in $verdict.Keys) { $m[$k] = $verdict[$k] }
$m | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $dir 'manifest.json')

#Requires -Version 7.4
# Soak-test stand-in for a trial: no agent and no credits. It holds the desktop for as long as a real trial would
# (SOAK_TRIAL_MINUTES, default 5) and checks every 30 seconds that the desktop still draws, the way a real trial
# needs it to. Its own samples go to soak-samples.json; desktop-samples.json belongs to run.ps1's sampler. Used with: run.ps1 -Dev -Label soak -Runner benchmarks\runner\soak-runner.ps1 -Shard N/4
param([Parameter(Mandatory)]$Row, [Parameter(Mandatory)][string]$AttemptDir, [int]$Attempt = 1)
Import-Module (Join-Path $PSScriptRoot 'lib\BoxProbe.psm1') -Force
$minutes = $env:SOAK_TRIAL_MINUTES ? [double]$env:SOAK_TRIAL_MINUTES : 5
$started = Get-Date
$samples = [System.Collections.Generic.List[object]]::new()
while (((Get-Date) - $started).TotalMinutes -lt $minutes) {
    $d = Test-DesktopRenders
    $samples.Add([ordered]@{ at = (Get-Date).ToUniversalTime().ToString('o'); state = $d.State; renders = $d.Renders; idleSeconds = (Get-IdleSeconds); session = $d.Session; coveredBy = $d.CoveredBy; reason = $d.Reason })
    Start-Sleep -Seconds 30
}
$bad = @($samples | Where-Object { -not $_.renders })
$samples | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $AttemptDir 'soak-samples.json') -Encoding utf8NoBOM
$t = [ordered]@{
    schemaVersion = 1; release = 'dev'; commit = ('0' * 40); benchmark = 'apps'; scenario = $Row.scenario; set = 'tuning'
    arm = $Row.setup; model = $Row.model; trial = $Row.trial; startedAt = $started.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    outcome = $bad ? 'harness-error' : 'valid'; passed = -not $bad; improvements = [ordered]@{ met = 0; total = 0 }
    checks = @([ordered]@{ id = 'desktop-draws'; kind = 'required'; passed = -not $bad; source = 'harness'; detail = "$($samples.Count - $bad.Count) of $($samples.Count) samples drew; sessions: $(@($samples.session | Select-Object -Unique) -join ', ')" })
    usage = [ordered]@{ tokens = [ordered]@{ input = 0; output = 0; cacheRead = 0 }; nanoAiu = 0; wallClockMs = [int]((Get-Date) - $started).TotalMilliseconds }
}
if ($bad) { $t.error = "Desktop not rendering during the trial: $($bad[0].reason)" }
$path = Join-Path $AttemptDir 'trial-result.json'
$t | ConvertTo-Json -Depth 6 | Set-Content $path -Encoding utf8NoBOM
return [pscustomobject]@{ TrialPath = $path; ExitCode = 0; TimedOut = $false }

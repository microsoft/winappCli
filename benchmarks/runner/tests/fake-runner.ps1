#Requires -Version 7.4
# Test stand-in for the apps and tasks runners: writes a schema 1 trial file for a plan row, with no agent.
# FAKE_RUNNER_SCRIPT (JSON) scripts failures: { "<row>": ["harness:<error>" | "nofile" | "<outcome>", ...per attempt] }.
param([Parameter(Mandatory)]$Row, [Parameter(Mandatory)][string]$AttemptDir, [int]$Attempt = 1)
# FAKE_RUNNER_STOP_ROW: the row during which remote.ps1 stop is sent (control-poll writes stop-request.json in the run folder).
if ($env:FAKE_RUNNER_STOP_ROW -eq "$($Row.row)") { Set-Content (Join-Path (Split-Path (Split-Path $AttemptDir)) 'stop-request.json') '{}' }
if ($env:FAKE_RUNNER_THROW_ROW -eq "$($Row.row)") { throw 'fake runner failed' }
if ($env:FAKE_RUNNER_CRASH_ROW -eq "$($Row.row)" -and ($Attempt -eq 1 -or $env:FAKE_RUNNER_CRASH_ALWAYS)) { [Environment]::Exit(9) }
$script = $env:FAKE_RUNNER_SCRIPT ? ($env:FAKE_RUNNER_SCRIPT | ConvertFrom-Json -AsHashtable) : @{}
$plan = $script["$($Row.row)"]
$step = ($plan -and $Attempt -le @($plan).Count) ? @($plan)[$Attempt - 1] : 'valid'
if ($step -eq 'nofile') { return [pscustomobject]@{ TrialPath = $null; ExitCode = 1; TimedOut = $false } }
$outcome = $step -like 'harness:*' ? 'harness-error' : $step
$t = [ordered]@{
    schemaVersion = 1; release = 'dev'; commit = ('0' * 40); benchmark = ($Row.track -eq 'app-builds' ? 'apps' : 'tasks'); scenario = $Row.scenario; set = 'tuning'
    arm = $Row.setup; model = $Row.model; trial = 1; startedAt = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ'); outcome = $outcome
    passed = $outcome -eq 'valid'; improvements = [ordered]@{ met = 1; total = 1 }
    checks = @([ordered]@{ id = 'builds'; kind = 'required'; passed = $true; source = 'harness' }, [ordered]@{ id = 'q0'; kind = 'improvement'; passed = $true; source = 'harness' })
    usage = [ordered]@{ tokens = [ordered]@{ input = 10; output = 5; cacheRead = 0 }; nanoAiu = 1000000000; wallClockMs = 1000 }
}
if ($outcome -eq 'harness-error') { $t.error = $step.Substring(8); $t.passed = $false }
if ($outcome -ne 'valid') { $t.passed = $false }
$path = Join-Path $AttemptDir 'trial-result.json'
$t | ConvertTo-Json -Depth 8 | Set-Content $path -Encoding utf8NoBOM
return [pscustomobject]@{ TrialPath = $path; ExitCode = 0; TimedOut = $false }

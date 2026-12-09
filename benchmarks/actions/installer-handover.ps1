#Requires -Version 7.4
<#
.SYNOPSIS
    Carries one trial's installer check (G4, G5) from a GitHub-hosted trial job to a fresh runner and back. Hosted
    runners have no Windows Sandbox, so the trial's own runner (with .NET, the agent's tools and the app the harness
    installed) can't play the teammate's clean PC.
.DESCRIPTION
    The harness writes the installer bundle to $env:WINAPP_BENCH_INSTALLER_HANDOVER (Invoke-InstallerProbe.ps1
    -HandoverDir) and waits for the result there. A step can't upload an artifact while another program runs in it, so:

    -Start    runs the trial (-Script with -Arguments) in the background and returns when the harness hands over an
              installer (output handover=true) or the trial finishes. The trial never sees this job's GitHub token.
    (workflow) uploads <handover>\request\bundle as an artifact.
    -Deliver  starts this workflow again in clean-PC mode for that artifact, waits for its result, puts the result
              where the harness waits, then waits for the trial to finish and exits with its exit code. Any problem
              (upload failed, the clean-PC run failed or took over -TimeoutMinutes) is handed to the harness as a
              harnessError, which ends the trial as a harness error, as a failed Sandbox does.
    -Child    (internal) the background process: runs the trial and records its exit code.
.EXAMPLE
    ./benchmarks/actions/installer-handover.ps1 -Start -Script ./benchmarks/run.ps1 -Arguments @{ Dev = $true; Label = 'x' }
#>
[CmdletBinding(DefaultParameterSetName = 'Start')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Start')][switch]$Start,
    [Parameter(Mandatory, ParameterSetName = 'Start')][string]$Script,
    [Parameter(ParameterSetName = 'Start')][hashtable]$Arguments = @{},
    [Parameter(Mandatory, ParameterSetName = 'Deliver')][switch]$Deliver,
    # The upload step's outcome; anything but success hands the harness an error instead of starting a clean runner.
    [Parameter(ParameterSetName = 'Deliver')][string]$UploadOutcome = 'success',
    # The artifact the upload step wrote.
    [Parameter(ParameterSetName = 'Deliver')][string]$RequestArtifact,
    [Parameter(ParameterSetName = 'Deliver')][int]$TimeoutMinutes = 40,
    [Parameter(Mandatory, ParameterSetName = 'Child')][switch]$Child,
    [string]$HandoverDir = $env:WINAPP_BENCH_INSTALLER_HANDOVER
)
$ErrorActionPreference = 'Stop'
if (-not $HandoverDir) { throw 'No handover folder: set WINAPP_BENCH_INSTALLER_HANDOVER.' }
$state = Join-Path $HandoverDir 'courier'
$log = Join-Path $state 'trial.log'
$exitFile = Join-Path $state 'exit.json'

function Write-NewLog {
    # Prints what the background trial wrote since the last call, so the job log reads as if it ran in the step.
    if (-not (Test-Path $log)) { return }
    $fs = [IO.File]::Open($log, 'Open', 'Read', 'ReadWrite')
    try {
        $offsetFile = Join-Path $state 'log-offset'
        $offset = (Test-Path $offsetFile) ? [long](Get-Content -Raw $offsetFile) : 0
        if ($fs.Length -le $offset) { return }
        [void]$fs.Seek($offset, 'Begin')
        $reader = [IO.StreamReader]::new($fs)
        $text = $reader.ReadToEnd()
        $cut = $text.LastIndexOf("`n")
        if ($cut -lt 0) { return }
        Write-Host $text.Substring(0, $cut).TrimEnd("`r")
        Set-Content $offsetFile ($offset + [Text.Encoding]::UTF8.GetByteCount($text.Substring(0, $cut + 1)))
    } finally { $fs.Dispose() }
}

function Set-Output([string]$Name, [string]$Value) { if ($env:GITHUB_OUTPUT) { "$Name=$Value" | Add-Content $env:GITHUB_OUTPUT } }

function Send-HarnessResult([hashtable]$Done) {
    New-Item -ItemType Directory -Force (Join-Path $HandoverDir 'result') | Out-Null
    $tmp = Join-Path $HandoverDir 'result\done.json.tmp'
    $Done | ConvertTo-Json -Depth 4 | Set-Content $tmp -Encoding utf8NoBOM
    Move-Item $tmp (Join-Path $HandoverDir 'result\done.json') -Force
}

function Wait-Trial {
    while (-not (Test-Path $exitFile)) { Write-NewLog; Start-Sleep -Seconds 5 }
    Write-NewLog
    return [int](Get-Content -Raw $exitFile | ConvertFrom-Json).exitCode
}

if ($Child) {
    $a = Get-Content -Raw (Join-Path $state 'arguments.json') | ConvertFrom-Json -AsHashtable
    $code = 1
    $splat = $a.arguments
    try { & $a.script @splat; $code = $LASTEXITCODE ?? 0 } catch { Write-Host "The trial failed: $($_.Exception.Message)"; $code = 1 }
    finally { @{ exitCode = $code } | ConvertTo-Json | Set-Content $exitFile -Encoding utf8NoBOM }
    exit $code
}

if ($Start) {
    New-Item -ItemType Directory -Force $state | Out-Null
    @{ script = (Resolve-Path $Script).Path; arguments = $Arguments } | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $state 'arguments.json') -Encoding utf8NoBOM
    $pwsh = (Get-Process -Id $PID).Path
    # Started from this step, so it has this step's environment: no GitHub token is ever passed to it. Through cmd with
    # a hidden window, so it neither inherits this step's output pipe (the step would wait for it) nor loses a native
    # tool's output.
    $cmdLine = "/d /c `"`"$pwsh`" -NoProfile -File `"$PSCommandPath`" -Child -HandoverDir `"$HandoverDir`" > `"$log`" 2>&1`""
    Start-Process "$env:SystemRoot\System32\cmd.exe" -ArgumentList $cmdLine -WindowStyle Hidden | Out-Null
    Set-Output 'started' 'true'
    while (-not (Test-Path (Join-Path $HandoverDir 'request')) -and -not (Test-Path $exitFile)) { Write-NewLog; Start-Sleep -Seconds 5 }
    Write-NewLog
    if (Test-Path (Join-Path $HandoverDir 'request')) {
        Write-Host 'The harness handed over an installer for the clean-PC check.'
        Set-Output 'handover' 'true'
        exit 0
    }
    exit (Wait-Trial)
}

# --- Deliver ------------------------------------------------------------------------------------------------------
$request = Join-Path $HandoverDir 'request'
if ((Test-Path $request) -and -not (Test-Path (Join-Path $HandoverDir 'result\done.json'))) {
    try {
        if ($UploadOutcome -ne 'success') { throw "uploading the installer for the clean-PC check failed ($UploadOutcome)" }
        foreach ($v in 'GH_TOKEN', 'GITHUB_REPOSITORY', 'GITHUB_RUN_ID', 'GITHUB_REF_NAME', 'GITHUB_WORKFLOW_REF', 'PRODUCT') { if (-not (Get-Item "env:$v" -ErrorAction SilentlyContinue)) { throw "$v isn't set" } }
        $api = "https://api.github.com/repos/$env:GITHUB_REPOSITORY/actions"
        $headers = @{ Authorization = "Bearer $env:GH_TOKEN"; Accept = 'application/vnd.github+json'; 'X-GitHub-Api-Version' = '2022-11-28' }
        # A run that was just started can answer 404 for a short while, and any call can fail once; only the deadline ends the wait.
        function Get-Api([string]$Path) { try { Invoke-RestMethod "$api/$Path" -Headers $headers } catch { Write-Host "  (GitHub API: $($_.Exception.Message); trying again)"; $null } }
        # This same workflow file, at this run's ref, in clean-PC mode.
        $workflow = ($env:GITHUB_WORKFLOW_REF -replace '@.*$', '') -replace '^.*/', ''
        $body = @{ ref = $env:GITHUB_REF_NAME; inputs = @{ product = $env:PRODUCT; clean_pc_request = "$env:GITHUB_RUN_ID/$RequestArtifact" }; return_run_details = $true } | ConvertTo-Json
        $run = Invoke-RestMethod -Method Post "$api/workflows/$workflow/dispatches" -Headers $headers -Body $body -ContentType 'application/json'
        Write-Host "Clean-PC check: $($run.html_url)"
        $deadline = (Get-Date).AddMinutes($TimeoutMinutes)
        $artifact = $null; $status = $null
        while ((Get-Date) -lt $deadline) {
            Write-NewLog
            $artifact = @((Get-Api "runs/$($run.workflow_run_id)/artifacts?name=clean-pc-result").artifacts | Where-Object { $_ -and -not $_.expired })[0]
            if ($artifact) { break }
            $status = Get-Api "runs/$($run.workflow_run_id)"
            # A finished run can take a moment to list its artifact; look once more before giving up on it.
            if ($status -and $status.status -eq 'completed') {
                Start-Sleep -Seconds 15
                $artifact = @((Get-Api "runs/$($run.workflow_run_id)/artifacts?name=clean-pc-result").artifacts | Where-Object { $_ })[0]
                if (-not $artifact) { throw "the clean-PC run ended ($($status.conclusion)) without a result: $($run.html_url)" }
                break
            }
            Start-Sleep -Seconds 20
        }
        if (-not $artifact) {
            try { Invoke-RestMethod -Method Post "$api/runs/$($run.workflow_run_id)/cancel" -Headers $headers | Out-Null } catch { }
            throw "the clean-PC run didn't report in $TimeoutMinutes minutes: $($run.html_url)"
        }
        $zip = Join-Path $state 'result.zip'
        for ($i = 1; ; $i++) { try { Invoke-WebRequest "$api/artifacts/$($artifact.id)/zip" -Headers $headers -OutFile $zip; break } catch { if ($i -ge 3) { throw }; Start-Sleep -Seconds 10 } }
        Expand-Archive $zip (Join-Path $HandoverDir 'result\out') -Force
        Send-HarnessResult @{ cleanPcRun = $run.html_url }
        Write-Host 'Handed the clean-PC result to the harness.'
    } catch {
        Write-Host "Clean-PC check failed: $($_.Exception.Message)"
        Send-HarnessResult @{ harnessError = "installer check on a clean runner: $($_.Exception.Message)" }
    }
}
exit (Wait-Trial)

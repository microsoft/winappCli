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
    -Deliver  waits for this run's clean-PC job (paired with this job in the workflow) to upload its result artifact
              (-ResultArtifact), puts the result where the harness waits, then waits for the trial to finish and exits
              with its exit code. It needs only actions: read: this job, where the agent ran, never holds a token that
              can change the repository's workflows. Any problem (upload failed, no result within -TimeoutMinutes) is
              handed to the harness as a harnessError, which ends the trial as a harness error, as a failed Sandbox does.
    -Child    (internal) the background process: runs the trial and records its exit code.
    -Await    (the clean-PC job) waits until this run's trial job for -Key either hands over its installer (output
              request=true) or says it finished without one (its done marker). With -UntilDone it then waits for the
              done marker and exits 1 unless the trial job succeeded, so "Re-run failed jobs" reruns the pair together.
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
    # The artifact this run's clean-PC job uploads for this trial.
    [Parameter(ParameterSetName = 'Deliver')][string]$ResultArtifact,
    [Parameter(ParameterSetName = 'Deliver')][int]$TimeoutMinutes = 40,
    [Parameter(Mandatory, ParameterSetName = 'Child')][switch]$Child,
    [Parameter(Mandatory, ParameterSetName = 'Await')][switch]$Await,
    # The trial's artifact key: <label>-<trial> (dev) or shard-<n> (release). Artifacts are clean-pc-request-<key>-<attempt>,
    # clean-pc-result-<key>-<attempt> and clean-pc-done-<key>-<attempt>.
    [Parameter(Mandatory, ParameterSetName = 'Await')][string]$Key,
    [Parameter(ParameterSetName = 'Await')][switch]$UntilDone,
    # GITHUB_TOKEN allows about 1,000 API calls an hour per repository; up to 8 waiting pairs stay well under it.
    [Parameter(ParameterSetName = 'Await')][int]$PollSeconds = 90,
    [string]$HandoverDir = $env:WINAPP_BENCH_INSTALLER_HANDOVER
)
$ErrorActionPreference = 'Stop'
function Set-Output([string]$Name, [string]$Value) { if ($env:GITHUB_OUTPUT) { "$Name=$Value" | Add-Content $env:GITHUB_OUTPUT } }

if ($Await) {
    foreach ($v in 'GH_TOKEN', 'GITHUB_REPOSITORY', 'GITHUB_RUN_ID', 'GITHUB_RUN_ATTEMPT') { if (-not (Get-Item "env:$v" -ErrorAction SilentlyContinue)) { throw "$v isn't set" } }
    if ($Key -notmatch '^[A-Za-z0-9._-]+$') { throw "unexpected key '$Key'" }
    $headers = @{ Authorization = "Bearer $env:GH_TOKEN"; Accept = 'application/vnd.github+json'; 'X-GitHub-Api-Version' = '2022-11-28' }
    function Find-Artifact([string]$Name) {
        try { @((Invoke-RestMethod "https://api.github.com/repos/$env:GITHUB_REPOSITORY/actions/runs/$env:GITHUB_RUN_ID/artifacts?name=$Name" -Headers $headers).artifacts | Where-Object { $_ -and -not $_.expired })[0] }
        catch { Write-Host "  (GitHub API: $($_.Exception.Message); trying again)"; $null }
    }
    $request = "clean-pc-request-$Key-$env:GITHUB_RUN_ATTEMPT"; $done = "clean-pc-done-$Key-$env:GITHUB_RUN_ATTEMPT"
    while ($true) {
        if (-not $UntilDone -and (Find-Artifact $request)) { Write-Host "The trial handed over its installer ($request)."; Set-Output 'request' 'true'; exit 0 }
        $marker = Find-Artifact $done
        if ($marker) {
            if (-not $UntilDone) { Write-Host 'The trial finished without handing over an installer.'; Set-Output 'request' 'false' }
            $zip = Join-Path ([IO.Path]::GetTempPath()) "$done.zip"
            Invoke-WebRequest $marker.archive_download_url -Headers $headers -OutFile $zip
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            $z = [IO.Compression.ZipFile]::OpenRead($zip)
            try { $status = [IO.StreamReader]::new(($z.Entries | Where-Object Name -eq 'status.txt' | Select-Object -First 1).Open()).ReadToEnd().Trim() } finally { $z.Dispose() }
            Write-Host "The trial job ended: $status."
            exit ($UntilDone -and $status -ne 'success' ? 1 : 0)
        }
        Start-Sleep -Seconds $PollSeconds
    }
}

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
        foreach ($v in 'GH_TOKEN', 'GITHUB_REPOSITORY', 'GITHUB_RUN_ID') { if (-not (Get-Item "env:$v" -ErrorAction SilentlyContinue)) { throw "$v isn't set" } }
        if ($ResultArtifact -notmatch '^clean-pc-result-[A-Za-z0-9._-]+$') { throw "unexpected result artifact name '$ResultArtifact'" }
        $api = "https://api.github.com/repos/$env:GITHUB_REPOSITORY/actions"
        $headers = @{ Authorization = "Bearer $env:GH_TOKEN"; Accept = 'application/vnd.github+json'; 'X-GitHub-Api-Version' = '2022-11-28' }
        # Any call can fail once; only the deadline ends the wait.
        function Get-Api([string]$Path) { try { Invoke-RestMethod "$api/$Path" -Headers $headers } catch { Write-Host "  (GitHub API: $($_.Exception.Message); trying again)"; $null } }
        Write-Host "Waiting for this run's clean-PC job to upload $ResultArtifact."
        $deadline = (Get-Date).AddMinutes($TimeoutMinutes)
        $artifact = $null
        while ((Get-Date) -lt $deadline) {
            Write-NewLog
            $artifact = @((Get-Api "runs/$env:GITHUB_RUN_ID/artifacts?name=$ResultArtifact").artifacts | Where-Object { $_ -and -not $_.expired })[0]
            if ($artifact) { break }
            Start-Sleep -Seconds 30
        }
        if (-not $artifact) { throw "this run's clean-PC job didn't upload $ResultArtifact in $TimeoutMinutes minutes" }
        $zip = Join-Path $state 'result.zip'
        for ($i = 1; ; $i++) { try { Invoke-WebRequest "$api/artifacts/$($artifact.id)/zip" -Headers $headers -OutFile $zip; break } catch { if ($i -ge 3) { throw }; Start-Sleep -Seconds 10 } }
        Expand-Archive $zip (Join-Path $HandoverDir 'result\out') -Force
        Send-HarnessResult @{ cleanPcResult = $ResultArtifact }
        Write-Host 'Handed the clean-PC result to the harness.'
    } catch {
        Write-Host "Clean-PC check failed: $($_.Exception.Message)"
        Send-HarnessResult @{ harnessError = "installer check on a clean runner: $($_.Exception.Message)" }
    }
}
exit (Wait-Trial)

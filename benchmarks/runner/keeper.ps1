#Requires -Version 7.4
<#
  Keeps the Dev Box running while a benchmark run is active. Scheduled task WinappBench-Keeper runs this every
  15 minutes. Every Dev Box stop or hibernate scheduled in the next 26 hours is skipped (or delayed when skipping
  fails), so tonight's stop is handled long before it fires. With no active run it does nothing.
  Log: C:\winapp-bench\logs\keeper.log. Problems a person must fix: C:\winapp-bench\alerts\keeper-<time>.txt and
  the run's interventions.log.
#>
[CmdletBinding()]
param(
    [string]$StateDir = 'C:\winapp-bench',
    [int]$WindowHours = 26
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'lib\DevBox.psm1') -Force

function Write-KeeperLog {
    param([Parameter(Mandatory)][string]$StateDir, [Parameter(Mandatory)][string]$Message, [datetime]$Now = [datetime]::UtcNow)
    $dir = Join-Path $StateDir 'logs'
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    Add-Content -LiteralPath (Join-Path $dir 'keeper.log') -Value ('{0} {1}' -f $Now.ToString('yyyy-MM-ddTHH:mm:ssZ'), $Message) -Encoding utf8
}

function Write-KeeperAlert {
    <#
      Writes an alert file and an interventions.log line. The same problem is written at most once an hour, so a
      sign-in that stays expired overnight doesn't create 60 alert files.
    #>
    param([Parameter(Mandatory)][string]$StateDir, $Run, [string]$Box, [Parameter(Mandatory)][string]$Problem,
        [Parameter(Mandatory)][string]$NextStep, [datetime]$Now = [datetime]::UtcNow)
    $dir = Join-Path $StateDir 'alerts'
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $styles = [System.Globalization.DateTimeStyles]::AssumeUniversal -bor [System.Globalization.DateTimeStyles]::AdjustToUniversal
    $recent = Get-ChildItem -LiteralPath $dir -Filter 'keeper-*.txt' -File -ErrorAction SilentlyContinue |
        Where-Object {
            $t = [datetime]::MinValue
            [datetime]::TryParseExact($_.BaseName.Substring(7), 'yyyyMMddTHHmmssZ', [System.Globalization.CultureInfo]::InvariantCulture, $styles, [ref]$t) -and
            $t -gt $Now.AddHours(-1)
        } |
        Where-Object { (Get-Content -LiteralPath $_.FullName -Raw) -match [regex]::Escape("Problem: $Problem") }
    if ($recent) { return $null }
    $stamp = $Now.ToString('yyyyMMddTHHmmssZ')
    $path = Join-Path $dir "keeper-$stamp.txt"
    @(
        "Time: $($Now.ToString('yyyy-MM-ddTHH:mm:ssZ'))"
        "Box: $Box"
        "Problem: $Problem"
        "Next step: $NextStep"
    ) | Set-Content -LiteralPath $path -Encoding utf8
    if ($Run -and (Test-Path -LiteralPath $Run.runDir)) {
        Add-Content -LiteralPath (Join-Path $Run.runDir 'interventions.log') -Encoding utf8 `
            -Value ('{0} keeper: {1} Next step: {2}' -f $Now.ToString('yyyy-MM-ddTHH:mm:ssZ'), $Problem, $NextStep)
    }
    return $path
}

function Invoke-Keeper {
    param([string]$StateDir = 'C:\winapp-bench', [int]$WindowHours = 26, [scriptblock]$Invoker, [datetime]$Now = [datetime]::UtcNow, [int]$AzRetrySeconds = 60)
    $run = Get-ActiveRun -StateDir $StateDir
    if (-not $run -or $run.stopped) { return [pscustomobject]@{ status = 'idle'; results = @() } }

    $boxPath = Join-Path $StateDir 'box.json'
    if (-not (Test-Path -LiteralPath $boxPath)) {
        $alert = Write-KeeperAlert -StateDir $StateDir -Run $run -Problem "box.json is missing, so the Dev Box stop schedule can't be skipped." `
            -NextStep 'Run benchmarks\setup-runner.ps1 on this box from an elevated PowerShell 7.' -Now $Now
        Write-KeeperLog -StateDir $StateDir -Message 'box.json missing' -Now $Now
        return [pscustomobject]@{ status = 'not-set-up'; results = @(); alert = $alert }
    }
    $box = Get-Content -LiteralPath $boxPath -Raw | ConvertFrom-Json
    $devBox = Get-Prop $box 'devBox'
    $identity = [pscustomobject]@{
        name = Get-Prop $devBox 'name'; project = Get-Prop $devBox 'project'
        endpoint = Get-Prop $devBox 'endpoint'; devCenter = Get-Prop $devBox 'devCenter'
    }
    $boxId = Get-Prop $box 'box'

    $azError = $null
    if (-not (Test-AzSignedIn -Invoker $Invoker -RetrySeconds $AzRetrySeconds -ErrorText ([ref]$azError))) {
        $alert = Write-KeeperAlert -StateDir $StateDir -Run $run -Box $boxId -Now $Now `
            -Problem "Azure CLI couldn't get a Dev Center token twice, a minute apart, so tonight's Dev Box stop may not be skipped and the box may stop mid-run. Azure CLI said: $azError" `
            -NextStep 'Sign in again: open Remote Desktop to this box and run az login.'
        Write-KeeperLog -StateDir $StateDir -Message "az is not signed in: $azError" -Now $Now
        return [pscustomobject]@{ status = 'signed-out'; results = @(); alert = $alert }
    }

    $keep = Invoke-DevBoxKeep -Identity $identity -Until $Now.AddHours($WindowHours) -Invoker $Invoker
    foreach ($r in $keep.results) {
        $line = '{0} at {1}: {2}' -f $r.name, (Format-Utc $r.scheduledTime), $r.status
        if ($r.method) { $line += " via $($r.method)" }
        if ($r.newTime) { $line += "; now $(Format-Utc $r.newTime)" }
        if ($r.error) { $line += "; $($r.error)" }
        Write-KeeperLog -StateDir $StateDir -Message $line -Now $Now
    }
    $alert = $null
    if ($keep.failures.Count -gt 0) {
        foreach ($f in $keep.failures) { Write-KeeperLog -StateDir $StateDir -Message "FAILED $f" -Now $Now }
        $alert = Write-KeeperAlert -StateDir $StateDir -Run $run -Box $boxId -Now $Now `
            -Problem "Could not skip or delay the Dev Box stop for $($identity.name): $($keep.failures -join ' ')" `
            -NextStep "Open https://devbox.microsoft.com and choose Skip on $($identity.name)'s scheduled stop, or sign in again: az login."
    }
    return [pscustomobject]@{ status = if ($keep.failures.Count) { 'failed' } else { 'ok' }; results = $keep.results; alert = $alert }
}

if ($MyInvocation.InvocationName -ne '.') {
    try { $null = Invoke-Keeper -StateDir $StateDir -WindowHours $WindowHours }
    catch {
        Write-KeeperLog -StateDir $StateDir -Message "keeper.ps1 failed: $($_.Exception.Message)"
        exit 1
    }
}

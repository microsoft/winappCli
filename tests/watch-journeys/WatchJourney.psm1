# Copyright (c) Microsoft Corporation.
# Licensed under the MIT License.

# Helpers for the 'winapp run --watch' journeys: apply a journey's edits, read what a save did from the watch log, and
# score it against the journey's expectations. Run-WatchJourney.ps1 drives them.

$script:Utf8 = [System.Text.UTF8Encoding]::new($false)
$script:Ansi = [regex]'\x1B\[[0-?]*[ -/]*[@-~]'

function Remove-Ansi([string]$Text) { if ($null -eq $Text) { return $null }; return $script:Ansi.Replace($Text, '') }

function ConvertTo-JourneyText($Value) {
    if ($null -eq $Value) { return $null }
    if ($Value -is [string]) { return $Value -replace "`r`n", "`n" }
    return (@($Value) | ForEach-Object { [string]$_ }) -join "`n"
}

<#
.SYNOPSIS
  Applies one save: an edit ({ file, op, find, text, to }) or several ("edits", written back to back, or "delayMs" apart
  to imitate an agent writing files one by one). Files are written the way an editor saves them: their own line endings
  and byte order mark.
#>
function Invoke-JourneyEdit {
    param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)]$Step)
    if ($Step.edits) {
        $first = $true
        foreach ($part in @($Step.edits)) {
            if (-not $first -and $Step.delayMs) { Start-Sleep -Milliseconds ([int]$Step.delayMs) }
            Invoke-JourneyEdit -Root $Root -Step $part
            $first = $false
        }
        return
    }
    $path = Join-Path $Root $Step.file
    $raw = if (Test-Path -LiteralPath $path -PathType Leaf) { [System.IO.File]::ReadAllText($path) } else { $null }
    $content = if ($null -ne $raw) { $raw -replace "`r`n", "`n" } else { $null }
    $crlf = $raw -and $raw.Contains("`r`n")
    $bom = $raw -and ((@([System.IO.File]::ReadAllBytes($path) | Select-Object -First 3) -join ',') -eq '239,187,191')
    $write = {
        param([string]$Text)
        if ($crlf) { $Text = $Text -replace "`r?`n", "`r`n" }
        $null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path)
        for ($attempt = 0; ; $attempt++) {
            try { [System.IO.File]::WriteAllText($path, $Text, $(if ($bom) { [System.Text.UTF8Encoding]::new($true) } else { $script:Utf8 })); return }
            catch [System.IO.IOException] { if ($attempt -ge 20) { throw }; Start-Sleep -Milliseconds 100 }
        }
    }
    $find = ConvertTo-JourneyText $Step.find
    $text = ConvertTo-JourneyText $Step.text
    if ($Step.op -in 'replace', 'insert-after', 'insert-before') {
        if ($null -eq $content) { throw "Edit '$($Step.op)': $($Step.file) does not exist." }
        $count = ([regex]::Matches($content, [regex]::Escape($find))).Count
        if ($count -ne 1) { throw "Edit '$($Step.op)' in $($Step.file): expected one match of '$find', found $count." }
    }
    switch ([string]$Step.op) {
        'create-file' { & $write ($(if ($text.EndsWith("`n")) { $text } else { "$text`n" })) }
        'delete-file' { Remove-Item -LiteralPath $path -Force }
        'rename-file' { Rename-Item -LiteralPath $path -NewName ([string]$Step.to) }
        'replace' { & $write $content.Replace($find, $text) }
        'insert-after' { & $write $content.Replace($find, "$find`n$text") }
        'insert-before' { & $write $content.Replace($find, "$text`n$find") }
        default { throw "Unknown edit op '$($Step.op)'." }
    }
}

<#
.SYNOPSIS
  What a save did, read from the watch log lines printed since the save, or $null while it's still undecided.
.DESCRIPTION
  Outcomes: applied, unchanged, not-applied, waiting, error, restart (with a reason), restart-no-reason, stuck (the restart's rebuild
  failed and no app came back) and crash (the session ended). winapp's own "[watch] <outcome> <reason>" lines win; on the
  dotnet watch path (#1197) dotnet watch's lines are read too. "Ready" is $true once a restarted app is attached again.
#>
function Get-WatchOutcome {
    # -Last: a save written as several files over time (an agent, "delayMs") may honestly print `waiting` or `error` for a
    # state in between; what counts is where the last file leaves the app.
    param([string[]]$Lines, [bool]$Exited, [switch]$Last)
    $outcome = $null; $reason = ''; $ready = $false
    # dotnet watch can split one save into several batches: a file it picked up after the last outcome is still pending.
    $pending = $false
    $notes = @($Lines | Where-Object { $_ -match '^\s+note:' } | ForEach-Object { $_.Trim() })
    foreach ($line in $Lines) {
        $text = (Remove-Ansi $line).Trim()
        # A save the running app can't take: the app keeps running until R or Ctrl+R, which the runner may press.
        if ($text -match '^\[watch\] restart needed (.*)$') {
            if ($outcome -ne 'restart-needed') { $outcome = 'restart-needed'; $reason = $Matches[1] -replace '; the app keeps running \(press R or Ctrl\+R to rebuild and restart\)', ''; $pending = $false }
            continue
        }
        if ($outcome -eq 'restart-needed') {
            # The consent key turns it into a restart (with the save's reason); a later outcome counts only for a save
            # written over time (-Last), whose last file can undo what needed the restart.
            if ($text -match '^\[watch\] restart requested') { $outcome = 'restart'; continue }
            if (-not ($Last -and $text -match '^\[watch\] (applied|unchanged|not applied|waiting|error)\b')) { continue }
        }
        if ($outcome -in 'restart', 'restart-no-reason') {
            if ($text -match 'The app restarted \(PID \d+\)|DevTools attached to the app \(PID \d+\)|^\[watch\] ready') { $ready = $true; break }
            if ($text -match '\berror (MSB\d+|WMC\d+|CS\d+)\b' -or $text -match 'Build FAILED') {
                $outcome = 'stuck'; $reason = if ($Matches[1]) { $Matches[1] } else { 'the rebuild failed' }; continue
            }
        }
        if ($outcome -eq 'stuck') { if ($text -match 'The app restarted \(PID \d+\)') { $outcome = 'restart-no-reason'; $ready = $true; break }; continue }
        if ($text -match '^\[watch\] (applied|unchanged|not applied|waiting|error|restart)\b:?\s*(.*)$') {
            $outcome = $Matches[1] -replace ' ', '-'; $reason = $Matches[2]; $pending = $false
            if ($outcome -eq 'restart' -and -not $reason) { $outcome = 'restart-no-reason' }
            if ($outcome -notin 'restart', 'restart-no-reason') { if ($Last -and $outcome -in 'waiting', 'error') { continue }; break }
            continue
        }
        if ($outcome -in 'restart', 'restart-no-reason') { continue }
        if ($text -match '^dotnet watch .*Files? (updated|added|deleted):') { $pending = $true; continue }
        $was = $outcome
        if ($text -match '^dotnet watch .*(changes applied|Hot reload succeeded)') { $outcome = 'applied'; $reason = '' }
        # An empty batch after an applied one (its file was already in the first batch) doesn't undo the apply.
        elseif ($text -match '^dotnet watch .*No (managed code|C#) changes to apply') { if ($outcome -ne 'applied') { $outcome = 'unchanged'; $reason = '' } }
        elseif ($text -match '^dotnet watch .*Restart is needed') { $outcome = 'restart-no-reason'; $reason = '' }
        elseif ($text -match '^dotnet watch .*error (CS\d+)') { $outcome = 'error'; if (-not $reason) { $reason = $Matches[1] } }
        elseif ($text -match '^dotnet watch .*compilation errors') { $outcome = 'error'; $reason = '' }
        elseif ($text -match '^dotnet watch .*Failed to build project') { $outcome = 'error'; $reason = 'dotnet watch could not reload the project' }
        elseif ($text -match '^dotnet watch .*An unexpected error occurred') { $reason = 'dotnet watch crashed' }
        if ($outcome -ne $was -or $text -match '^dotnet watch .*(changes applied|changes to apply|compilation errors|Failed to build)') { $pending = $false }
    }
    if ($pending -and $outcome -notin 'restart', 'restart-no-reason', 'stuck', 'restart-needed') { $outcome = $null }
    if (-not $outcome -and $Exited) { $outcome = 'crash'; if (-not $reason) { $reason = 'winapp run --watch ended' } }
    if (-not $outcome) { return $null }
    if ($outcome -eq 'applied' -and $notes) { $reason = $notes -join '; ' }
    return [pscustomobject]@{ Outcome = $outcome; Reason = ([string]$reason).Trim(); Note = [bool]$notes; Ready = $ready }
}

<#
.SYNOPSIS
  Scores a step. pass: the v1 expectation is met (and the step's checks passed where the change should show).
  gap: today's recorded outcome, not yet v1 (an expected failure). fail: neither, so something changed: a regression,
  or an improvement whose "today" should be updated. untested: no v1 decision yet; only recorded. pending: not run.
  -Stock: the app runs on stock WinUI (no XAML hot reload support), where "expect.stock" (when the step has one) is
  today's outcome instead of "expect.today".
#>
function Get-StepStatus {
    param($Step, [string]$Observed, [bool]$Note, [bool]$ChecksOk, [string]$Reason, [switch]$Stock)
    if ($Step.pending) { return 'pending' }
    $today = if ($Stock -and $Step.expect.stock) { [string]$Step.expect.stock } else { [string]$Step.expect.today }
    $v1 = [string]$Step.expect.v1
    $meetsV1 = switch ($v1) {
        'live' { $Observed -eq 'applied' -and $ChecksOk }
        'live+note' { $Observed -eq 'applied' -and $Note -and $ChecksOk }
        'restart' { $Observed -eq 'restart' -and $ChecksOk }
        default { $Observed -eq $v1 -and $ChecksOk }
    }
    # "reason" (a regular expression) names the cause v1 expects, so an outcome with another cause doesn't count.
    if ($meetsV1 -and $Step.expect.reason -and $Reason -notmatch $Step.expect.reason) { $meetsV1 = $false }
    if ($v1 -eq 'untested') { return 'untested' }
    if ($meetsV1) { return 'pass' }
    # A new step whose outcome today hasn't been recorded yet: copy the observed outcome into "today".
    if ($today -eq '?') { return 'record' }
    if ($Observed -in @($today -split '\|')) { return 'gap' }
    return 'fail'
}

<#
.SYNOPSIS
  Whether an error names something that isn't in the file it points at ("Page.cs(34,32): CS0103: The name 'Humanizer'
  ..." while Page.cs no longer says Humanizer): what it says when the error is stale, else $null. Only for an error
  located in a .cs or .xaml file that exists, and that quotes names ('Humanizer', 'Microsoft.UI.Xaml.Thickness').
#>
function Test-StaleError {
    param([string]$Reason, [string]$ProjectDir)
    if ($Reason -notmatch '^(?<file>[^()]+\.(cs|xaml))\(\d+') { return $null }
    $path = Join-Path $ProjectDir $Matches.file
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return $null }
    $names = @([regex]::Matches($Reason, "'([^']+)'") | ForEach-Object { $_.Groups[1].Value })
    if (-not $names) { return $null }
    $text = [System.IO.File]::ReadAllText($path)
    if (@($names | Where-Object { $text.Contains($_) -or $text.Contains(($_ -split '\.')[-1]) }).Count) { return $null }
    return "$($Matches.file) contains none of $($names -join ', ')"
}

<#
.SYNOPSIS
  Whether the runner presses Ctrl+R after a save that needs a restart: when the step expects one today ("restart"),
  unless the step's "pressRestart" says otherwise. Otherwise the app keeps running, as a developer would leave it.
#>
function Test-PressRestart {
    param($Step, [switch]$Stock)
    if ($null -ne $Step.pressRestart) { return [bool]$Step.pressRestart }
    $today = if ($Stock -and $Step.expect.stock) { [string]$Step.expect.stock } else { [string]$Step.expect.today }
    return 'restart' -in @($today -split '\|')
}
Export-ModuleMember -Function Remove-Ansi, ConvertTo-JourneyText, Invoke-JourneyEdit, Get-WatchOutcome, Get-StepStatus, Test-StaleError, Test-PressRestart

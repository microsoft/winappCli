# Actions lane: the runner's vm_record. Records the WHOLE desktop with a pinned ffmpeg (gdigrab), from the runner
# account, so the evidence doesn't depend on the build under test.
#   rv-record.ps1 -Action start [-Fps 15] [-MaxEdge 1280] [-DurationSec 90]     (DurationSec is a safety limit only)
#   rv-record.ps1 -Action stop -Out D:\...\out\media\after.mp4                    stops cleanly ('q'), writes the MP4
param([Parameter(Mandatory)][ValidateSet('start', 'stop', 'serve')][string]$Action, [string]$Out, [int]$Fps = 15,
  [int]$MaxEdge = 1280, [int]$DurationSec = 90, [switch]$NoCursor, [string]$Ffmpeg = 'C:\rv\tools\ffmpeg\bin\ffmpeg.exe',
  [string]$State = 'C:\rv\rec')
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $State | Out-Null
$stop = "$State\stop.flag"; $done = "$State\done.json"; $tmp = "$State\clip.mp4"; $pidf = "$State\server.pid"

switch ($Action) {
  'serve' {
    # Background half: owns ffmpeg's stdin so 'stop' can end it with 'q' (a clean, playable MP4).
    $vf = "scale='if(gt(iw,ih),min($MaxEdge,iw),-2)':'if(gt(iw,ih),-2,min($MaxEdge,ih))',format=yuv420p"
    $a = "-hide_banner -loglevel error -y -f gdigrab -framerate $Fps -draw_mouse $(if ($NoCursor) { 0 } else { 1 }) -i desktop -t $DurationSec -vf `"$vf`" -c:v libx264 -preset veryfast -crf 23 -movflags +faststart `"$tmp`""
    $psi = [Diagnostics.ProcessStartInfo]::new($Ffmpeg, $a)
    $psi.UseShellExecute = $false; $psi.RedirectStandardInput = $true; $psi.RedirectStandardError = $true; $psi.CreateNoWindow = $true
    foreach ($v in 'COPILOT_GITHUB_TOKEN', 'GITHUB_TOKEN', 'GH_TOKEN') { [void]$psi.Environment.Remove($v) }
    $p = [Diagnostics.Process]::Start($psi)
    $errTask = $p.StandardError.ReadToEndAsync()
    $t0 = Get-Date
    while (-not $p.HasExited -and -not (Test-Path $stop)) { Start-Sleep -Milliseconds 200 }
    if (-not $p.HasExited) { $p.StandardInput.Write('q'); $p.StandardInput.Flush(); [void]$p.WaitForExit(20000) }
    if (-not $p.HasExited) { $p.Kill() }
    @{ exit = $p.ExitCode; seconds = [math]::Round(((Get-Date) - $t0).TotalSeconds, 1); stderr = $errTask.Result; hit_limit = -not (Test-Path $stop) } | ConvertTo-Json | Set-Content $done
  }
  'start' {
    if ((Test-Path $pidf) -and (Get-Process -Id ([int](Get-Content $pidf)) -ErrorAction SilentlyContinue)) { throw 'a recording is already running; stop it first' }
    Remove-Item $stop, $done, $tmp -ErrorAction SilentlyContinue
    & (Join-Path $PSScriptRoot 'rv-tidy.ps1') | Out-Null
    $self = $MyInvocation.MyCommand.Path
    $s = Start-Process pwsh -PassThru -WindowStyle Hidden -ArgumentList "-NoProfile -File `"$self`" -Action serve -Fps $Fps -MaxEdge $MaxEdge -DurationSec $DurationSec $(if ($NoCursor) { '-NoCursor' }) -Ffmpeg `"$Ffmpeg`" -State `"$State`""
    Set-Content $pidf $s.Id
    Start-Sleep 1
    "recording the whole desktop at $Fps fps (limit $DurationSec s); stop with: rv-record.ps1 -Action stop -Out <file.mp4>"
  }
  'stop' {
    if (-not $Out) { throw 'pass -Out <file.mp4>' }
    New-Item -ItemType File -Force $stop | Out-Null
    for ($i = 0; $i -lt 60 -and -not (Test-Path $done); $i++) { Start-Sleep -Milliseconds 500 }
    if (-not (Test-Path $done)) { throw 'the recorder did not finish within 30 s' }
    $r = Get-Content $done -Raw | ConvertFrom-Json
    if (-not (Test-Path $tmp) -or (Get-Item $tmp).Length -lt 1000) { throw "no clip was written (ffmpeg exit $($r.exit)): $($r.stderr)" }
    New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
    Move-Item $tmp $Out -Force
    Remove-Item $stop, $pidf -ErrorAction SilentlyContinue
    $len = & (Join-Path (Split-Path $Ffmpeg) 'ffprobe.exe') -v error -show_entries format=duration -of csv=p=0 $Out 2>$null
    "saved $Out ($([math]::Round((Get-Item $Out).Length / 1MB, 1)) MB, $([math]::Round([double]$len, 1)) s$(if ($r.hit_limit) { ', hit the safety limit' }))"
  }
}

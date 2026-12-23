# Actions lane (runner version of guest\term-run.ps1): opens ONE fixed-size terminal window (112x30 at 30,30) that runs
# the commands in -CommandsFile as a user would type them, with `winapp` pointing at -Winapp. Run it as the side user:
#   rv-exec.ps1 -Side after -Script "& C:\rv\ev\term-run.ps1 -Title 'PR build' -CommandsFile C:\rv\side\after\work\cmds.txt -Winapp <exe or alias> -WorkDir C:\rv\side\after\work\demo"
# Uses Windows Terminal when this user has it, otherwise a classic console window with the same size, position and a
# black background (crop-terminal.py finds the window by its dark background). Closes itself after -HoldSeconds.
param([Parameter(Mandatory)][string]$Title, [Parameter(Mandatory)][string]$CommandsFile, [Parameter(Mandatory)][string]$Winapp,
  [string]$WorkDir = "$env:USERPROFILE\demo", [int]$HoldSeconds = 45, [int]$WaitSeconds = 20)
New-Item -ItemType Directory -Force $WorkDir | Out-Null
$show = Join-Path $PSScriptRoot 'term-show.ps1'
$wt = Get-Command wt.exe -ErrorAction SilentlyContinue
if ($wt) {
  $a = "--size 112,30 --pos 30,30 powershell -ExecutionPolicy Bypass -File `"$show`" -Title `"$Title`" -CommandsFile `"$CommandsFile`" -Winapp `"$Winapp`" -WorkDir `"$WorkDir`" -HoldSeconds $HoldSeconds"
  Start-Process wt.exe -ArgumentList $a
} else {
  $pre = @"
`$sig = '[DllImport("kernel32.dll")] public static extern IntPtr GetConsoleWindow(); [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int cx, int cy, uint f);'
Add-Type -Namespace Rv -Name Con -MemberDefinition `$sig
`$r = `$host.UI.RawUI; `$r.BackgroundColor = 'Black'; `$r.ForegroundColor = 'Gray'
try { `$r.BufferSize = New-Object Management.Automation.Host.Size(112, 3000); `$r.WindowSize = New-Object Management.Automation.Host.Size(112, 30) } catch {}
[void][Rv.Con]::SetWindowPos([Rv.Con]::GetConsoleWindow(), [IntPtr]::Zero, 30, 30, 0, 0, 0x0001)
& '$show' -Title '$Title' -CommandsFile '$CommandsFile' -Winapp '$Winapp' -WorkDir '$WorkDir' -HoldSeconds $HoldSeconds
"@
  $f = Join-Path $env:TEMP "term-$([guid]::NewGuid().ToString('N').Substring(0,6)).ps1"
  Set-Content $f $pre -Encoding UTF8
  Start-Process powershell.exe -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$f`""
}
Start-Sleep $WaitSeconds
"window '$Title' open for about $($HoldSeconds - $WaitSeconds + 5) more seconds: take the screenshot now (rv-shot.ps1)"

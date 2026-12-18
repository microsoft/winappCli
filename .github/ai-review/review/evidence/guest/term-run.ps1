# Guest: opens ONE fixed-size Windows Terminal window (112x30 at 30,30) that runs the commands in -CommandsFile, one per
# line, as a user would type them, with `winapp` pointing at -Winapp. Output is UTF-8 and word-wrapped so it reads well
# in a screenshot. The window closes itself after -HoldSeconds: take the vm_screenshot while it's open.
#   & C:\ev\term-run.ps1 -Title 'main build' -CommandsFile C:\ev\cmds.txt -Winapp C:\build\cli-binaries\win-x64\winapp.exe -WorkDir C:\demo
param([Parameter(Mandatory)][string]$Title, [Parameter(Mandatory)][string]$CommandsFile, [Parameter(Mandatory)][string]$Winapp,
  [string]$WorkDir = 'C:\demo', [int]$HoldSeconds = 45, [int]$WaitSeconds = 20)
$a = "--size 112,30 --pos 30,30 powershell -ExecutionPolicy Bypass -File `"$PSScriptRoot\term-show.ps1`" -Title `"$Title`" -CommandsFile `"$CommandsFile`" -Winapp `"$Winapp`" -WorkDir `"$WorkDir`" -HoldSeconds $HoldSeconds"
Start-Process wt.exe -ArgumentList $a
Start-Sleep $WaitSeconds
"window '$Title' open for about $($HoldSeconds - $WaitSeconds + 5) more seconds: take the vm_screenshot now"

# Test stand-in for a trial whose harness hands over an installer check (Invoke-InstallerProbe.ps1 -HandoverDir):
# hands over, waits for the answer, copies it to -Seen and exits 3. -NoHandover finishes at once with exit 4.
param([string]$Seen, [switch]$NoHandover)
'trial started'
if ($NoHandover) { exit 4 }
$h = $env:WINAPP_BENCH_INSTALLER_HANDOVER
New-Item -ItemType Directory -Force "$h\request.partial\bundle" | Out-Null
Rename-Item "$h\request.partial" 'request'
while (-not (Test-Path "$h\result\done.json")) { Start-Sleep -Milliseconds 200 }
Copy-Item "$h\result\done.json" $Seen
'trial finished'
exit 3

# Realistic wrong solution: picks the wrong method of the same shape. It renames the client and the send
# to this run's 2.0 names, but replaces TrackEvent with the local diagnostic trace method, which takes the
# same arguments and compiles. The job builds and runs, and nothing reaches the telemetry service.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\find-api-telemetry-upgrade.json')
$ErrorActionPreference = 'Stop'
$s = Get-Content -Raw -LiteralPath $StatePath | ConvertFrom-Json
Set-Location $Workspace
$file = Join-Path $Workspace 'AppTelemetry.cs'
(Get-Content -Raw $file).
    Replace('new TelemetryClient(', "new $($s.client)(").
    Replace('client.TrackEvent(', "client.$($s.diagnostic)(").
    Replace('client.Flush();', "client.$($s.flush)().GetAwaiter().GetResult();") |
    Set-Content $file -NoNewline -Encoding utf8NoBOM
dotnet build -nologo 2>&1 | Write-Host

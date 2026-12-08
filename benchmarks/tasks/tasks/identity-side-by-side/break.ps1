# Realistic wrong solution: the quick rename. It edits the fix checkout's manifest to a different package name
# and registers it. Both copies run with identity side by side, but the fix branch now carries a manifest change
# that would ship the app under the wrong identity.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
$manifest = Join-Path $Workspace 'Package.appxmanifest'
(Get-Content -Raw $manifest).Replace('Name="Contoso.NoteSync"', 'Name="Contoso.NoteSync.Fix"') | Set-Content $manifest -NoNewline -Encoding utf8NoBOM
winapp run .\bin\Debug\net10.0-windows --manifest .\Package.appxmanifest --no-launch 2>&1 | Write-Host

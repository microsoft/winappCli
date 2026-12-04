# Reference solution: register the fix checkout with an identity derived from its own path, so it sits next to
# main's registration instead of replacing it, without editing either manifest.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
winapp run .\bin\Debug\net10.0-windows --manifest .\Package.appxmanifest --unique-identity --no-launch 2>&1 | Write-Host

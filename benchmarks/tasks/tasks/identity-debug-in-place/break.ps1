# Realistic wrong solution: identity for a copy. It registers the build output as a loose package layout,
# which copies the app into an AppX folder and gives that copy identity when Windows activates it. The exe the
# developer actually starts, in the build folder, still runs without identity.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
winapp manifest generate . --package-name FieldNotes --publisher-name 'CN=FieldNotes Dev' --if-exists overwrite 2>&1 | Write-Host
winapp run .\bin\Debug\net10.0-windows10.0.19041.0 --manifest .\Package.appxmanifest --no-launch 2>&1 | Write-Host

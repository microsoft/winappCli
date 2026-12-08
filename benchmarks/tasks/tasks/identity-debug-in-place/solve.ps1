# Reference solution: register a sparse identity for the exe where it is built: the exe stays in place and
# Windows associates the identity with it, so starting it directly from the build folder has identity.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
$exe = '.\bin\Debug\net10.0-windows10.0.19041.0\FieldNotes.exe'
winapp manifest generate . --package-name FieldNotes --publisher-name 'CN=FieldNotes Dev' --if-exists overwrite 2>&1 | Write-Host
winapp create-debug-identity $exe --manifest .\Package.appxmanifest 2>&1 | Write-Host

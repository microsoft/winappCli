# Reference solution: generate every icon size, plate-less and light-theme variant from the two logos, then
# package the layout, which also builds the resource index Windows uses to pick a variant.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
winapp manifest update-assets .\branding\logo.png --light-image .\branding\logo-light.png --manifest .\layout\AppxManifest.xml 2>&1 | Write-Host
winapp package .\layout --output .\dist\Fabrikam.Clock.msix 2>&1 | Write-Host

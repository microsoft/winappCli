# Realistic wrong solution: a step skipped. It signs the package, trusts the certificate and installs it, but
# never signs the .exe inside, which is the file the customers' policy checks.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
$msix = (Get-ChildItem .\dist -Filter *.msix | Select-Object -First 1).FullName
$password = (Get-Content .\certs\password.txt -Raw).Trim()
winapp sign $msix .\certs\codesign.pfx --password $password 2>&1 | Write-Host
winapp cert install .\certs\codesign.pfx --password $password 2>&1 | Write-Host
powershell -NoProfile -Command "Add-AppxPackage -Path '$msix'"

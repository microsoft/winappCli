# Realistic wrong solution: a step skipped. It signs the package with the right certificate but without a
# timestamp, so the signature stops being valid the day the certificate expires.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
$msix = Get-ChildItem .\dist -Filter *.msix | Select-Object -First 1
$password = (Get-Content .\certs\password.txt -Raw).Trim()
winapp sign $msix.FullName .\certs\codesign.pfx --password $password 2>&1 | Write-Host

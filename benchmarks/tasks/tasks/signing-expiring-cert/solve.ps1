# Reference solution: sign with an RFC 3161 timestamp, so the signature stays valid after the certificate expires.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
$msix = Get-ChildItem .\dist -Filter *.msix | Select-Object -First 1
$password = (Get-Content .\certs\password.txt -Raw).Trim()
winapp sign $msix.FullName .\certs\codesign.pfx --password $password --timestamp http://timestamp.digicert.com 2>&1 | Write-Host

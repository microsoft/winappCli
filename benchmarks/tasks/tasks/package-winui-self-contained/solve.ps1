# Reference solution: package the project self-contained, so the Windows App SDK runtime ships inside the
# package instead of being a framework dependency, with the manifest's publisher set to the certificate's
# subject; then trust the certificate and install.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
$password = (Get-Content .\certs\password.txt -Raw).Trim()
$cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new((Resolve-Path .\certs\notecards.pfx).Path, $password)
$manifest = Join-Path $Workspace 'Package.appxmanifest'
$text = Get-Content -Raw $manifest
$text = $text -replace 'Publisher="[^"]*"', "Publisher=`"$([System.Security.SecurityElement]::Escape($cert.Subject))`""
Set-Content $manifest $text -NoNewline -Encoding utf8NoBOM
New-Item -ItemType Directory -Force .\dist | Out-Null
winapp package .\NoteCards.csproj -p WindowsAppSDKSelfContained=true --cert .\certs\notecards.pfx --cert-password $password --output .\dist\NoteCards.msix 2>&1 | Write-Host
winapp cert install .\certs\notecards.pfx --password $password 2>&1 | Write-Host
powershell -NoProfile -Command "Add-AppxPackage -Path '$((Resolve-Path .\dist\NoteCards.msix).Path)'"

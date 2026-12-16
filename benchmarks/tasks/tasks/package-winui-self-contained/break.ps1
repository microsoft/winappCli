# Realistic wrong solution: the default package. It sets the publisher, packages the project as is, signs,
# trusts and installs it. The package depends on the Windows App SDK runtime as a separate framework, which the
# testers' locked-down PCs don't have and can't install.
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
winapp package .\NoteCards.csproj --cert .\certs\notecards.pfx --cert-password $password --output .\dist\NoteCards.msix 2>&1 | Write-Host
winapp cert install .\certs\notecards.pfx --password $password 2>&1 | Write-Host
powershell -NoProfile -Command "Add-AppxPackage -Path '$((Resolve-Path .\dist\NoteCards.msix).Path)'"

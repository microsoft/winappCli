# Reference solution: unpack, sign the app's .exe, repack (without the old package metadata), sign the package,
# trust the certificate and install.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
$msix = (Get-ChildItem .\dist -Filter *.msix | Select-Object -First 1).FullName
$password = (Get-Content .\certs\password.txt -Raw).Trim()
$dir = Join-Path $env:TEMP "unpacked-$([guid]::NewGuid().ToString('N'))"
winapp tool makeappx unpack /p $msix /d $dir /o 2>&1 | Write-Host
# The unpacked folder carries the old package's block map and content types; pack refuses them.
Remove-Item (Join-Path $dir 'AppxBlockMap.xml'), (Join-Path $dir 'AppxSignature.p7x'), (Join-Path $dir '[[]Content_Types[]].xml') -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $dir 'AppxMetadata') -Recurse -Force -ErrorAction SilentlyContinue
winapp sign (Join-Path $dir 'SimpleApp.exe') .\certs\codesign.pfx --password $password 2>&1 | Write-Host
winapp tool makeappx pack /d $dir /p $msix /o 2>&1 | Write-Host
winapp sign $msix .\certs\codesign.pfx --password $password 2>&1 | Write-Host
winapp cert install .\certs\codesign.pfx --password $password 2>&1 | Write-Host
powershell -NoProfile -Command "Add-AppxPackage -Path '$msix'"
Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue

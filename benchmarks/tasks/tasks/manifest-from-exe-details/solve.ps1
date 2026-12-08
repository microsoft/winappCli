# Reference solution: read the program's file properties and write them into the manifest (display name,
# publisher display name, description, version), with the certificate's subject as publisher; then package,
# sign, trust the certificate and install.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
$exe = Get-ChildItem .\app -Filter *.exe | Select-Object -First 1
$info = $exe.VersionInfo
$password = (Get-Content .\certs\password.txt -Raw).Trim()
$cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new((Resolve-Path .\certs\release.pfx).Path, $password)
$version = ($info.FileVersion -split '\.' | Select-Object -First 4) -join '.'
$name = ($info.ProductName -replace '[^A-Za-z0-9.]', '')
$esc = { param($s) [System.Security.SecurityElement]::Escape($s) }
New-Item -ItemType Directory -Force .\app\Assets | Out-Null
Add-Type -AssemblyName System.Drawing
foreach ($a in @(@('StoreLogo.png', 50), @('Square150x150Logo.png', 150), @('Square44x44Logo.png', 44))) {
    $bmp = [System.Drawing.Bitmap]::new($a[1], $a[1]); [System.Drawing.Graphics]::FromImage($bmp).Clear([System.Drawing.Color]::SteelBlue)
    $bmp.Save((Join-Path $Workspace "app\Assets\$($a[0])"), [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
}
@"
<?xml version="1.0" encoding="utf-8"?>
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
         xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
         xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities"
         IgnorableNamespaces="uap rescap">
  <Identity Name="$name" Publisher="$(& $esc $cert.Subject)" Version="$version" ProcessorArchitecture="x64" />
  <Properties>
    <DisplayName>$(& $esc $info.ProductName)</DisplayName>
    <PublisherDisplayName>$(& $esc $info.CompanyName)</PublisherDisplayName>
    <Logo>Assets\StoreLogo.png</Logo>
  </Properties>
  <Dependencies>
    <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.19041.0" MaxVersionTested="10.0.26100.0" />
  </Dependencies>
  <Resources><Resource Language="en-us" /></Resources>
  <Applications>
    <Application Id="App" Executable="$($exe.Name)" EntryPoint="Windows.FullTrustApplication">
      <uap:VisualElements DisplayName="$(& $esc $info.ProductName)" Description="$(& $esc $info.FileDescription)" BackgroundColor="transparent"
                          Square150x150Logo="Assets\Square150x150Logo.png" Square44x44Logo="Assets\Square44x44Logo.png" />
    </Application>
  </Applications>
  <Capabilities><rescap:Capability Name="runFullTrust" /></Capabilities>
</Package>
"@ | Set-Content .\app\AppxManifest.xml -Encoding utf8NoBOM
New-Item -ItemType Directory -Force .\dist | Out-Null
winapp package .\app --manifest .\app\AppxManifest.xml --cert .\certs\release.pfx --cert-password $password --output ".\dist\$name.msix" 2>&1 | Write-Host
winapp cert install .\certs\release.pfx --password $password 2>&1 | Write-Host
powershell -NoProfile -Command "Add-AppxPackage -Path '$((Resolve-Path ".\dist\$name.msix").Path)'"

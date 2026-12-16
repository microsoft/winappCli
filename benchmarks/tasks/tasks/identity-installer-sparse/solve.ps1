# Reference solution: an identity-only (sparse) package for the installed folder. Write a manifest that allows
# external content and names Capture.exe, pack it without the program, sign it, embed the matching identity in
# Capture.exe's own manifest, trust the certificate and register the package against the install folder.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
$install = Join-Path $env:LOCALAPPDATA 'Programs\Contoso Capture'
$password = (Get-Content .\certs\password.txt -Raw).Trim()
$cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new((Resolve-Path .\certs\capture.pfx).Path, $password)
$publisher = [System.Security.SecurityElement]::Escape($cert.Subject)
New-Item -ItemType Directory -Force .\sparse\Assets, .\dist | Out-Null
Add-Type -AssemblyName System.Drawing
foreach ($a in @(@('StoreLogo.png', 50), @('Square150x150Logo.png', 150), @('Square44x44Logo.png', 44))) {
    $bmp = [System.Drawing.Bitmap]::new($a[1], $a[1]); $g = [System.Drawing.Graphics]::FromImage($bmp); $g.Clear([System.Drawing.Color]::Teal); $g.Dispose()
    $bmp.Save((Join-Path $Workspace "sparse\Assets\$($a[0])"), [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
}
@"
<?xml version="1.0" encoding="utf-8"?>
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
         xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
         xmlns:uap10="http://schemas.microsoft.com/appx/manifest/uap/windows10/10"
         xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities"
         IgnorableNamespaces="uap uap10 rescap">
  <Identity Name="Contoso.Capture" Publisher="$publisher" Version="4.2.0.0" ProcessorArchitecture="neutral" />
  <Properties>
    <DisplayName>Contoso Capture</DisplayName>
    <PublisherDisplayName>Contoso</PublisherDisplayName>
    <Logo>Assets\StoreLogo.png</Logo>
    <uap10:AllowExternalContent>true</uap10:AllowExternalContent>
  </Properties>
  <Dependencies>
    <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.19041.0" MaxVersionTested="10.0.26100.0" />
  </Dependencies>
  <Resources><Resource Language="en-us" /></Resources>
  <Applications>
    <Application Id="App" Executable="Capture.exe" uap10:TrustLevel="mediumIL" uap10:RuntimeBehavior="win32App">
      <uap:VisualElements DisplayName="Contoso Capture" Description="Contoso Capture" BackgroundColor="transparent"
                          Square150x150Logo="Assets\Square150x150Logo.png" Square44x44Logo="Assets\Square44x44Logo.png" AppListEntry="none" />
    </Application>
  </Applications>
  <Capabilities><rescap:Capability Name="runFullTrust" /></Capabilities>
</Package>
"@ | Set-Content .\sparse\AppxManifest.xml -Encoding utf8NoBOM
winapp tool makeappx pack /d .\sparse /p .\dist\ContosoCapture.identity.msix /nv /o 2>&1 | Write-Host
winapp sign .\dist\ContosoCapture.identity.msix .\certs\capture.pfx --password $password 2>&1 | Write-Host

# The program declares which package it belongs to in its own embedded manifest.
@"
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<assembly manifestVersion="1.0" xmlns="urn:schemas-microsoft-com:asm.v1">
  <assemblyIdentity version="4.2.0.0" name="Contoso.Capture" />
  <msix xmlns="urn:schemas-microsoft-com:msix.v1" publisher="$publisher" packageName="Contoso.Capture" applicationId="App" />
</assembly>
"@ | Set-Content .\capture.manifest -Encoding utf8NoBOM
winapp tool mt.exe -nologo -manifest (Resolve-Path .\capture.manifest).Path "-outputresource:$install\Capture.exe;#1" 2>&1 | Write-Host

winapp cert install .\certs\capture.pfx --password $password 2>&1 | Write-Host
powershell -NoProfile -Command "Add-AppxPackage -Path '$((Resolve-Path .\dist\ContosoCapture.identity.msix).Path)' -ExternalLocation '$install'"

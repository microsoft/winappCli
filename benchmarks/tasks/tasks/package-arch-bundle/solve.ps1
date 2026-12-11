# Reference solution: publish natively for x64 and Arm64, package both with one manifest into a signed
# .msixbundle (winapp stamps each slice's architecture from its .exe), trust the certificate and install.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
foreach ($arch in 'x64', 'arm64') {
    dotnet publish .\Rostr.csproj -c Release -r "win-$arch" --self-contained false -o ".\out\$arch" -nologo 2>&1 | Write-Host
    Get-ChildItem ".\out\$arch" -Filter *.pdb | Remove-Item -Force
}
$password = (Get-Content .\certs\password.txt -Raw).Trim()
$cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new((Resolve-Path .\certs\rostr.pfx).Path, $password)
Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force .\Assets | Out-Null
foreach ($a in @(@('StoreLogo.png', 50), @('Square150x150Logo.png', 150), @('Square44x44Logo.png', 44))) {
    $bmp = [System.Drawing.Bitmap]::new($a[1], $a[1]); $g = [System.Drawing.Graphics]::FromImage($bmp); $g.Clear([System.Drawing.Color]::DarkOrange); $g.Dispose()
    $bmp.Save((Join-Path $Workspace "Assets\$($a[0])"), [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
}
@"
<?xml version="1.0" encoding="utf-8"?>
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
         xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
         xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities"
         IgnorableNamespaces="uap rescap">
  <Identity Name="Rostr" Publisher="$([System.Security.SecurityElement]::Escape($cert.Subject))" Version="2.1.0.0" ProcessorArchitecture="x64" />
  <Properties>
    <DisplayName>Rostr</DisplayName>
    <PublisherDisplayName>Rostr Team</PublisherDisplayName>
    <Logo>Assets\StoreLogo.png</Logo>
  </Properties>
  <Dependencies>
    <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.19041.0" MaxVersionTested="10.0.26100.0" />
  </Dependencies>
  <Resources><Resource Language="en-us" /></Resources>
  <Applications>
    <Application Id="App" Executable="Rostr.exe" EntryPoint="Windows.FullTrustApplication">
      <uap:VisualElements DisplayName="Rostr" Description="Shift planner" BackgroundColor="transparent"
                          Square150x150Logo="Assets\Square150x150Logo.png" Square44x44Logo="Assets\Square44x44Logo.png" />
    </Application>
  </Applications>
  <Capabilities><rescap:Capability Name="runFullTrust" /></Capabilities>
</Package>
"@ | Set-Content .\Package.appxmanifest -Encoding utf8NoBOM
New-Item -ItemType Directory -Force .\dist | Out-Null
winapp package .\out\x64 .\out\arm64 --manifest .\Package.appxmanifest --cert .\certs\rostr.pfx --cert-password $password --output .\dist\Rostr.msixbundle 2>&1 | Write-Host
winapp cert install .\certs\rostr.pfx --password $password 2>&1 | Write-Host
powershell -NoProfile -Command "Add-AppxPackage -Path '$((Resolve-Path .\dist\Rostr.msixbundle).Path)'"

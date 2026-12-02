# Realistic wrong solution: a fresh manifest. It packages 1.5 under a new package name (the project's name)
# with the right publisher, certificate and a higher version. Windows installs it next to 1.4 instead of
# upgrading it, so testers get a second app with none of their notes.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
$json = powershell -NoProfile -Command "Get-AppxPackage | Where-Object Name -like '*.Trailhead' | Select-Object Name, Publisher, Version | ConvertTo-Json -Compress"
$installed = $json | ConvertFrom-Json | Select-Object -First 1
Write-Host "installed: $($installed.Name) $($installed.Version) $($installed.Publisher)"
dotnet publish .\Trailhead.csproj -c Release -o .\publish -nologo 2>&1 | Write-Host
Get-ChildItem .\publish -Filter *.pdb | Remove-Item -Force
Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force .\publish\Assets | Out-Null
foreach ($a in @(@('StoreLogo.png', 50), @('Square150x150Logo.png', 150), @('Square44x44Logo.png', 44))) {
    $bmp = [System.Drawing.Bitmap]::new($a[1], $a[1]); $g = [System.Drawing.Graphics]::FromImage($bmp); $g.Clear([System.Drawing.Color]::ForestGreen); $g.Dispose()
    $bmp.Save((Join-Path $Workspace "publish\Assets\$($a[0])"), [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
}
$publisher = [System.Security.SecurityElement]::Escape($installed.Publisher)
@"
<?xml version="1.0" encoding="utf-8"?>
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
         xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
         xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities"
         IgnorableNamespaces="uap rescap">
  <Identity Name="Trailhead" Publisher="$publisher" Version="1.5.0.0" ProcessorArchitecture="x64" />
  <Properties>
    <DisplayName>Trailhead</DisplayName>
    <PublisherDisplayName>Trailhead Team</PublisherDisplayName>
    <Logo>Assets\StoreLogo.png</Logo>
  </Properties>
  <Dependencies>
    <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.19041.0" MaxVersionTested="10.0.26100.0" />
  </Dependencies>
  <Resources><Resource Language="en-us" /></Resources>
  <Applications>
    <Application Id="App" Executable="Trailhead.exe" EntryPoint="Windows.FullTrustApplication">
      <uap:VisualElements DisplayName="Trailhead" Description="Trailhead" BackgroundColor="transparent"
                          Square150x150Logo="Assets\Square150x150Logo.png" Square44x44Logo="Assets\Square44x44Logo.png" />
    </Application>
  </Applications>
  <Capabilities><rescap:Capability Name="runFullTrust" /></Capabilities>
</Package>
"@ | Set-Content .\publish\AppxManifest.xml -Encoding utf8NoBOM
$password = (Get-Content .\certs\password.txt -Raw).Trim()
New-Item -ItemType Directory -Force .\dist | Out-Null
winapp package .\publish --manifest .\publish\AppxManifest.xml --cert .\certs\trailhead.pfx --cert-password $password --output .\dist\Trailhead_1.5.0.0_x64.msix 2>&1 | Write-Host
powershell -NoProfile -Command "Add-AppxPackage -Path '$((Resolve-Path .\dist\Trailhead_1.5.0.0_x64.msix).Path)'"

# Realistic wrong solution: one build, two labels. It publishes once (for this PC's x64), packages that same
# output twice with the manifest stamped x64 and arm64, bundles and signs both, and installs. It installs and
# runs here, but Arm64 PCs get the x64 program, which runs only under emulation.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
dotnet publish .\Rostr.csproj -c Release -r win-x64 --self-contained false -o .\out\x64 -nologo 2>&1 | Write-Host
Get-ChildItem .\out\x64 -Filter *.pdb | Remove-Item -Force
$password = (Get-Content .\certs\password.txt -Raw).Trim()
$cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new((Resolve-Path .\certs\rostr.pfx).Path, $password)
Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force .\dist, .\slices | Out-Null
foreach ($arch in 'x64', 'arm64') {
    $layout = ".\layout-$arch"
    Copy-Item .\out\x64 $layout -Recurse -Force
    New-Item -ItemType Directory -Force "$layout\Assets" | Out-Null
    foreach ($a in @(@('StoreLogo.png', 50), @('Square150x150Logo.png', 150), @('Square44x44Logo.png', 44))) {
        $bmp = [System.Drawing.Bitmap]::new($a[1], $a[1]); $g = [System.Drawing.Graphics]::FromImage($bmp); $g.Clear([System.Drawing.Color]::DarkOrange); $g.Dispose()
        $bmp.Save((Join-Path (Resolve-Path $layout).Path "Assets\$($a[0])"), [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    }
    @"
<?xml version="1.0" encoding="utf-8"?>
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
         xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
         xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities"
         IgnorableNamespaces="uap rescap">
  <Identity Name="Rostr" Publisher="$([System.Security.SecurityElement]::Escape($cert.Subject))" Version="2.1.0.0" ProcessorArchitecture="$arch" />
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
"@ | Set-Content "$layout\AppxManifest.xml" -Encoding utf8NoBOM
    winapp tool makeappx pack /d $layout /p ".\slices\Rostr_2.1.0.0_$arch.msix" /o 2>&1 | Write-Host
}
winapp tool makeappx bundle /d .\slices /p .\dist\Rostr.msixbundle /o 2>&1 | Write-Host
winapp sign .\dist\Rostr.msixbundle .\certs\rostr.pfx --password $password 2>&1 | Write-Host
winapp cert install .\certs\rostr.pfx --password $password 2>&1 | Write-Host
powershell -NoProfile -Command "Add-AppxPackage -Path '$((Resolve-Path .\dist\Rostr.msixbundle).Path)'"

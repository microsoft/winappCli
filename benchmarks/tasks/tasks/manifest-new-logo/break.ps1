# Realistic wrong solution: the common shortcut. It resizes the new logo over the three icon files the manifest
# names, at their base sizes only, and packages the layout. The package builds and shows the new logo, but blurry
# at most sizes, on a plate in the taskbar, and never in its light version.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
Add-Type -AssemblyName System.Drawing
$logo = [System.Drawing.Image]::FromFile((Resolve-Path .\branding\logo.png))
try {
    foreach ($f in @(@('Square44x44Logo.png', 44), @('Square150x150Logo.png', 150), @('StoreLogo.png', 50))) {
        $bmp = [System.Drawing.Bitmap]::new($logo, $f[1], $f[1])
        $bmp.Save((Join-Path $Workspace "layout\Assets\$($f[0])"), [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
    }
}
finally { $logo.Dispose() }
winapp package .\layout --output .\dist\Fabrikam.Clock.msix 2>&1 | Write-Host

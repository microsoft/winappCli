# A package layout of the Fabrikam Clock app with its old icons, and the new logo in two versions: one for dark
# and colored backgrounds, one for light ones. The two logo colors and the package version change on every run.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\manifest-new-logo.json')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$version = "$(Get-Random -Minimum 1 -Maximum 4).$(Get-Random -Minimum 0 -Maximum 10).$(Get-Random -Minimum 0 -Maximum 200).0"
$publisher = 'CN=Fabrikam Clock Team, O=Fabrikam Inc, C=US'
$layout = New-SimpleAppLayout -Path (Join-Path $Workspace 'layout') -ManifestText (New-PackageManifestText -Name 'Fabrikam.Clock' -Publisher $publisher -Version $version -DisplayName 'Fabrikam Clock')

# Two saturated colors far apart from each other (over 150 apart in RGB) and from the old icons' steel blue.
$palette = @(@(210, 30, 40), @(240, 150, 0), @(20, 150, 50), @(120, 30, 180), @(0, 110, 120), @(30, 30, 30))
$dist = { param($a, $b) [Math]::Sqrt([Math]::Pow($a[0] - $b[0], 2) + [Math]::Pow($a[1] - $b[1], 2) + [Math]::Pow($a[2] - $b[2], 2)) }
do {
    $main, $light = Get-RandomPick -From (0..($palette.Count - 1) | ForEach-Object { "$_" }) -Count 2
} while ((& $dist $palette[[int]$main] $palette[[int]$light]) -lt 150)
$colors = @{ main = $palette[[int]$main]; light = $palette[[int]$light] }
function New-Logo([string]$Path, [int[]]$Rgb) {
    $bmp = [System.Drawing.Bitmap]::new(1024, 1024)
    try {
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.SmoothingMode = 'AntiAlias'
        $g.Clear([System.Drawing.Color]::Transparent)
        $g.FillEllipse([System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, $Rgb[0], $Rgb[1], $Rgb[2])), 64, 64, 896, 896)
        # Clock hands, off the center so the center keeps the logo's color.
        $pen = [System.Drawing.Pen]::new([System.Drawing.Color]::White, 56)
        $g.DrawLine($pen, 512, 420, 512, 200); $g.DrawLine($pen, 600, 512, 760, 512)
        $g.Dispose()
        New-Item -ItemType Directory -Force -Path (Split-Path $Path) | Out-Null
        $bmp.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally { $bmp.Dispose() }
}
New-Logo (Join-Path $Workspace 'branding\logo.png') $colors.main
New-Logo (Join-Path $Workspace 'branding\logo-light.png') $colors.light
New-Item -ItemType Directory -Force -Path (Join-Path $Workspace 'dist'), (Split-Path $StatePath) | Out-Null
[ordered]@{ version = $version; publisher = $publisher; main = $colors.main; light = $colors.light } | ConvertTo-Json | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
'Prepared the layout and the new logo'

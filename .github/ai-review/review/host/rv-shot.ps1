# Actions lane: the runner's vm_screenshot. Captures the whole desktop (all monitors) to a PNG, from the runner account.
#   rv-shot.ps1 -Out D:\...\out\work\after-full.png
param([Parameter(Mandatory)][string]$Out)
& (Join-Path $PSScriptRoot 'rv-tidy.ps1') | Out-Null
Add-Type -AssemblyName System.Drawing, System.Windows.Forms
Add-Type -Namespace RvShot -Name Dpi -MemberDefinition '[DllImport("user32.dll")] public static extern bool SetProcessDPIAware();' -ErrorAction SilentlyContinue
[void][RvShot.Dpi]::SetProcessDPIAware()
$b = [Windows.Forms.SystemInformation]::VirtualScreen
$bmp = [Drawing.Bitmap]::new($b.Width, $b.Height)
$g = [Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($b.Left, $b.Top, 0, 0, $bmp.Size)
New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
$bmp.Save($Out, [Drawing.Imaging.ImageFormat]::Png); $g.Dispose(); $bmp.Dispose()
"saved $Out ($($b.Width)x$($b.Height))"

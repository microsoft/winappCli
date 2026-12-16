# An unsigned MSIX whose app .exe isn't signed either, and the company's code-signing PFX. The company, the
# password and the version change on every run.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\signing-exe-in-package.json')
$ErrorActionPreference = 'Stop'
$company = Get-RandomPick -From 'Northwind', 'Contoso', 'Fabrikam', 'Litware', 'Proseware', 'Tailspin', 'Woodgrove', 'Adatum'
$subject = "CN=$company Traders, O=$company Traders Ltd, C=US"
$password = "$($company.ToLowerInvariant())-signing-$(Get-Random -Minimum 1000 -Maximum 9999)"
$version = "$(Get-Random -Minimum 1 -Maximum 4).$(Get-Random -Minimum 0 -Maximum 12).$(Get-Random -Minimum 0 -Maximum 300).0"
$thumb = New-TestCodeSigningPfx -Subject $subject -PfxPath (Join-Path $Workspace 'certs\codesign.pfx') -Password $password
Set-Content (Join-Path $Workspace 'certs\password.txt') $password -Encoding utf8NoBOM

$name = "$company.Planner"
$tmp = Join-Path $env:TEMP "layout-$([guid]::NewGuid().ToString('N'))"
$layout = New-SimpleAppLayout -Path $tmp -ManifestText (New-PackageManifestText -Name $name -Publisher $subject -Version $version -DisplayName "$company Planner")
New-Item -ItemType Directory -Force -Path (Join-Path $Workspace 'dist'), (Split-Path $StatePath) | Out-Null
$msix = Join-Path $Workspace "dist\$($name)_$($version)_x64.msix"
$r = Invoke-SdkTool makeappx pack /d $layout /p $msix /o; if ($r.ExitCode) { throw $r.Output }
Remove-Item -LiteralPath $tmp -Recurse -Force

[ordered]@{ thumbprint = $thumb; subject = $subject; name = $name; version = $version; file = (Split-Path $msix -Leaf) } |
    ConvertTo-Json | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
"Built $(Split-Path $msix -Leaf)"

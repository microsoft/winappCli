# Puts the company's signing certificate in the workspace. The company, its certificate subject and the
# password change on every run.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\package-arch-bundle.json')
$ErrorActionPreference = 'Stop'
$company = Get-RandomPick -From 'Contoso', 'Fabrikam', 'Northwind', 'Litware', 'Adatum', 'Proseware', 'Woodgrove'
$subject = "CN=$company Workforce, O=$company Ltd, C=US"
$password = "rostr-$(Get-Random -Minimum 1000 -Maximum 9999)"
$thumb = New-TestCodeSigningPfx -Subject $subject -PfxPath (Join-Path $Workspace 'certs\rostr.pfx') -Password $password
Set-Content (Join-Path $Workspace 'certs\password.txt') $password -Encoding utf8NoBOM
New-Item -ItemType Directory -Force -Path (Split-Path $StatePath) | Out-Null
[ordered]@{ subject = $subject; thumbprint = $thumb } | ConvertTo-Json | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
'Added the signing certificate'

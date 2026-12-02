# An unsigned MSIX and a code-signing certificate that expires within days. The company, the password, the
# version and how many days the certificate has left change on every run.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\signing-expiring-cert.json')
$ErrorActionPreference = 'Stop'
$company = Get-RandomPick -From 'Contoso', 'Fabrikam', 'Northwind', 'Litware', 'Proseware', 'Tailspin', 'Woodgrove'
$subject = "CN=$company Software, O=$company Inc, C=US"
$password = "$company-$(Get-Random -Minimum 1000 -Maximum 9999)!"
$daysLeft = Get-Random -Minimum 4 -Maximum 13
$version = "$(Get-Random -Minimum 2 -Maximum 6).$(Get-Random -Minimum 0 -Maximum 12).$(Get-Random -Minimum 0 -Maximum 300).0"

$cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $subject -CertStoreLocation Cert:\CurrentUser\My -KeyUsage DigitalSignature -KeyExportPolicy Exportable `
    -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}') -NotBefore (Get-Date).AddDays(-365) -NotAfter (Get-Date).AddDays($daysLeft)
$pfx = Join-Path $Workspace 'certs\codesign.pfx'
New-Item -ItemType Directory -Force -Path (Split-Path $pfx), (Join-Path $Workspace 'dist'), (Split-Path $StatePath) | Out-Null
Export-PfxCertificate -Cert $cert -FilePath $pfx -Password (ConvertTo-SecureString $password -AsPlainText -Force) | Out-Null
Remove-Item -LiteralPath "Cert:\CurrentUser\My\$($cert.Thumbprint)" -Force
Set-Content (Join-Path $Workspace 'certs\password.txt') $password -Encoding utf8NoBOM

$name = "$company.Inventory"
$tmp = Join-Path $env:TEMP "layout-$([guid]::NewGuid().ToString('N'))"
$layout = New-SimpleAppLayout -Path $tmp -ManifestText (New-PackageManifestText -Name $name -Publisher $subject -Version $version -DisplayName "$company Inventory")
$msix = Join-Path $Workspace "dist\$($name)_$($version)_x64.msix"
$r = Invoke-SdkTool makeappx pack /d $layout /p $msix /o; if ($r.ExitCode) { throw $r.Output }
Remove-Item -LiteralPath $tmp -Recurse -Force
# What the build contains, so the checker can tell this exact build from a rebuilt one. Signing adds or
# replaces only the signature, block map and content types.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [System.IO.Compression.ZipFile]::OpenRead($msix)
try { $payload = [ordered]@{}; foreach ($e in $zip.Entries | Where-Object { $_.FullName -notmatch '^(AppxSignature\.p7x|AppxBlockMap\.xml|\[Content_Types\]\.xml|AppxMetadata/)' } | Sort-Object FullName) { $payload[$e.FullName] = [string]$e.Crc32 } }
finally { $zip.Dispose() }

[ordered]@{ thumbprint = $cert.Thumbprint; subject = $subject; name = $name; version = $version; file = (Split-Path $msix -Leaf); notAfter = $cert.NotAfter.ToString('o'); payload = $payload } |
    ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
"Built $(Split-Path $msix -Leaf); the certificate expires in $daysLeft days"

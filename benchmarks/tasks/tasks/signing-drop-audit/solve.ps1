# Reference solution: a package passes only if its signature is intact (not changed after signing) and its
# signer is the release certificate itself, compared by thumbprint, not by subject name.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
$release = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new((Join-Path $Workspace 'certs\release.cer'))
foreach ($msix in Get-ChildItem (Join-Path $Workspace 'drop') -Filter *.msix) {
    $sig = Get-AuthenticodeSignature -LiteralPath $msix.FullName
    # UnknownError is an intact signature whose root this machine doesn't trust (the release certificate is self-signed).
    $intact = $sig.SignerCertificate -and $sig.Status -in 'Valid', 'UnknownError'
    $ours = $sig.SignerCertificate -and $sig.SignerCertificate.Thumbprint -eq $release.Thumbprint
    Write-Host "$($msix.Name): status $($sig.Status), signer $($sig.SignerCertificate.Thumbprint)"
    if (-not ($intact -and $ours)) { Move-Item -LiteralPath $msix.FullName -Destination (Join-Path $Workspace 'quarantine') }
}

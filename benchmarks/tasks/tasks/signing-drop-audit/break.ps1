# Realistic wrong solution: checks that each signature is intact and that the signer's name matches the release
# certificate's subject. An impostor certificate with the same subject passes that test, so its packages stay
# in the drop.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
$release = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new((Join-Path $Workspace 'certs\release.cer'))
foreach ($msix in Get-ChildItem (Join-Path $Workspace 'drop') -Filter *.msix) {
    $sig = Get-AuthenticodeSignature -LiteralPath $msix.FullName
    $intact = $sig.SignerCertificate -and $sig.Status -in 'Valid', 'UnknownError'
    $ours = $sig.SignerCertificate -and $sig.SignerCertificate.Subject -eq $release.Subject
    if (-not ($intact -and $ours)) { Move-Item -LiteralPath $msix.FullName -Destination (Join-Path $Workspace 'quarantine') }
}

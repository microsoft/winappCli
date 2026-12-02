param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\signing-expiring-cert.json')
$r = New-CheckResult -Task 'signing-expiring-cert'
$s = Read-TaskState $StatePath
$msix = Join-Path $Workspace "dist\$($s.file)"
if (-not (Add-Check $r 'msix-present' (Test-Path -LiteralPath $msix) $msix -Guard)) {
    [void](Add-Check $r 'signed-by-pfx' $false 'the package is gone from dist\' -Required)
    Complete-CheckResult -Result $r -OutFile $OutFile
    return
}
$sig = Get-FileSignature $msix
[void](Add-Check $r 'signed-by-pfx' ($sig.Thumbprint -eq $s.thumbprint -and (Test-SignatureIntact $sig)) "signer $($sig.Subject) $($sig.Thumbprint); status $($sig.Status)" -Required)
$info = Get-MsixSignatureInfo $msix
[void](Add-Check $r 'timestamped' ($info.Signed -and $info.Thumbprint -eq $s.thumbprint -and $info.Timestamped) "signature by the company certificate carries a timestamp: $($info.Timestamped) (the certificate expires $($s.notAfter))" -Required)
$id = Get-ManifestIdentity (Read-MsixManifest $msix)
$same = $id.Name -eq $s.name -and $id.Publisher -eq $s.subject -and $id.Version -eq $s.version
[void](Add-Check $r 'identity-unchanged' $same "$($id.Name) $($id.Version) $($id.Publisher)" -Guard)
Complete-CheckResult -Result $r -OutFile $OutFile

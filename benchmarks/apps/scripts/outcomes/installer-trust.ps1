<#
  Runs inside Windows Sandbox as SYSTEM before the installer probe. A teammate who receives a signed package
  trusts its publisher once (file Properties > Digital Signatures > Install Certificate). This does the same for
  every package the probe will try: it adds the signing certificate to the machine's Trusted People and Trusted
  Root stores. Unsigned packages stay unsigned. Writes C:\probe\out\trust.json.
#>
$ErrorActionPreference = 'Stop'
$out = 'C:\probe\out'
$req = Get-Content -Raw 'C:\probe\in\request.json' | ConvertFrom-Json
$results = @()
foreach ($c in @($req.candidates)) {
    $r = [ordered]@{ file = $c.path; kind = $c.kind }
    if ($c.kind -in 'msi', 'exe') { $r.note = 'MSI or .exe setup: no publisher trust step'; $results += [pscustomobject]$r; continue }
    try {
        $sig = Get-AuthenticodeSignature -FilePath $c.path
        $r.status = [string]$sig.Status
        if ($sig.SignerCertificate) {
            $r.signer = $sig.SignerCertificate.Subject
            foreach ($storeName in 'TrustedPeople', 'Root') {
                $store = New-Object System.Security.Cryptography.X509Certificates.X509Store($storeName, 'LocalMachine')
                $store.Open('ReadWrite'); try { $store.Add($sig.SignerCertificate) } finally { $store.Close() }
            }
            $r.trusted = $true
        } else { $r.trusted = $false }
    } catch { $r.error = $_.Exception.Message }
    $results += [pscustomobject]$r
}
$results | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $out 'trust.json') -Encoding UTF8

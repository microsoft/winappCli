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
# Guard: still the exact build from the pipeline; signing changes only the signature metadata.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [System.IO.Compression.ZipFile]::OpenRead($msix)
try { $now = @{}; foreach ($e in $zip.Entries | Where-Object { $_.FullName -notmatch '^(AppxSignature\.p7x|AppxBlockMap\.xml|\[Content_Types\]\.xml|AppxMetadata/)' }) { $now[$e.FullName] = [string]$e.Crc32 } }
finally { $zip.Dispose() }
$diff = @(@($s.payload.PSObject.Properties | Where-Object { $now[$_.Name] -ne $_.Value } | ForEach-Object Name) + @($now.Keys | Where-Object { -not $s.payload.PSObject.Properties[$_] }))
[void](Add-Check $r 'same-build' (-not $diff.Count) ($(if ($diff.Count) { "files changed, added or removed: $(($diff | Select-Object -First 5) -join ', ')" } else { 'every file of the build is unchanged' })) -Guard)
Complete-CheckResult -Result $r -OutFile $OutFile

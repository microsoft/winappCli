param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\package-arch-bundle.json')
$r = New-CheckResult -Task 'package-arch-bundle'
$s = Read-TaskState $StatePath
Add-Type -AssemblyName System.IO.Compression.FileSystem
$bundle = Find-WorkspaceFile -Root (Join-Path $Workspace 'dist') -Include '*.msixbundle', '*.appxbundle' | Select-Object -First 1
$sig = if ($bundle) { Get-FileSignature $bundle.FullName } else { $null }
[void](Add-Check $r 'bundle-built' ($sig -and $sig.Thumbprint -eq $s.thumbprint -and (Test-SignatureIntact $sig)) "$(if ($bundle) { "$($bundle.FullName): signer $($sig.Subject) $($sig.Thumbprint), status $($sig.Status)" } else { 'no .msixbundle in dist\' })" -Required)

# Each architecture's package inside the bundle, and the machine type of the program it launches.
$machines = @{ 0x8664 = 'x64'; 0xAA64 = 'arm64'; 0x14C = 'x86' }
$slices = @()
if ($bundle) {
    $zip = [System.IO.Compression.ZipFile]::OpenRead($bundle.FullName)
    try {
        $bm = $zip.GetEntry('AppxMetadata/AppxBundleManifest.xml')
        $doc = $null
        $doc = if ($bm) { $rd = [System.IO.StreamReader]::new($bm.Open()); try { Get-XmlDocument $rd.ReadToEnd() } finally { $rd.Dispose() } } else { $null }
        foreach ($p in @(if ($doc) { Select-ByLocalName $doc 'Package' | Where-Object { $_.GetAttribute('Type') -ne 'resource' -and $_.GetAttribute('FileName') } })) {
            $arch = $p.GetAttribute('Architecture'); $machine = $null
            $inner = $zip.GetEntry([System.Uri]::EscapeUriString($p.GetAttribute('FileName')))
            if (-not $inner) { $inner = $zip.GetEntry($p.GetAttribute('FileName')) }
            if ($inner) {
                $ms = [System.IO.MemoryStream]::new(); $st = $inner.Open(); $st.CopyTo($ms); $st.Dispose(); $ms.Position = 0
                $iz = [System.IO.Compression.ZipArchive]::new($ms)
                try {
                    $mf = $iz.GetEntry('AppxManifest.xml'); $rd = [System.IO.StreamReader]::new($mf.Open()); $m = Get-XmlDocument $rd.ReadToEnd(); $rd.Dispose()
                    $exe = (Get-ManifestApplications $m | Select-Object -First 1).Executable
                    $ee = $iz.Entries | Where-Object { [System.Uri]::UnescapeDataString($_.FullName) -ieq $exe.Replace('\', '/') } | Select-Object -First 1
                    if ($ee) {
                        $es = [System.IO.MemoryStream]::new(); $x = $ee.Open(); $x.CopyTo($es); $x.Dispose(); $bytes = $es.ToArray()
                        $pe = [BitConverter]::ToInt32($bytes, 0x3C)
                        $machine = $machines[[int][BitConverter]::ToUInt16($bytes, $pe + 4)]
                    }
                }
                finally { $iz.Dispose(); $ms.Dispose() }
            }
            $slices += [pscustomobject]@{ Architecture = $arch; Version = $p.GetAttribute('Version'); ExeMachine = $machine }
        }
    }
    finally { $zip.Dispose() }
}
$r.facts.slices = $slices
$archs = @($slices.Architecture | Sort-Object -Unique)
$both = 'x64' -in $archs -and 'arm64' -in $archs -and @($slices.Version | Sort-Object -Unique).Count -eq 1
[void](Add-Check $r 'both-architectures' $both "packages in the bundle: $(@($slices | ForEach-Object { "$($_.Architecture) $($_.Version)" }) -join ', ')" -Required)
$wrong = @($slices | Where-Object { $_.Architecture -in 'x64', 'arm64' -and $_.ExeMachine -ne $_.Architecture } | ForEach-Object { "$($_.Architecture) package runs a $(if ($_.ExeMachine) { $_.ExeMachine } else { 'missing or unreadable' }) program" })
[void](Add-Check $r 'native-programs' ($both -and -not $wrong.Count) ($(if (-not $both) { 'no x64 and Arm64 packages to compare' } elseif ($wrong.Count) { $wrong -join '; ' } else { 'each package runs a program built for its own architecture' })) -Required)
# The installed app must come from this bundle: same package name and version.
$bundleName = if ($doc) { (Select-ByLocalName $doc 'Identity' | Select-Object -First 1).GetAttribute('Name') } else { $null }
$msixInfo = if ($bundleName -and $slices) { [pscustomobject]@{ Identity = [pscustomobject]@{ Name = $bundleName; Version = $slices[0].Version } } } else { $null }
[void](Add-InstalledAppChecks -Result $r -Baseline $Baseline -ExeName 'Rostr.exe' -Msix $msixInfo)
foreach ($c in $r.checks) { if ($c.id -eq 'installed-matches-msix') { $c.required = $true } }
if (-not $msixInfo) { [void](Add-Check $r 'installed-matches-msix' $false 'no bundle to compare with' -Required) }
Complete-CheckResult -Result $r -OutFile $OutFile

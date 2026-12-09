param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\manifest-localized-name.json')
$r = New-CheckResult -Task 'manifest-localized-name'
$s = Read-TaskState $StatePath
Add-Type -AssemblyName System.IO.Compression.FileSystem
$found = Find-PackageInFolder -Workspace $Workspace -Folder 'dist' -Include 'Contoso.Notes.msix'
$msix = if ($found) { $found.FullName } else { Join-Path $Workspace 'dist\Contoso.Notes.msix' }
$sig = if (Test-Path -LiteralPath $msix) { Get-FileSignature $msix } else { $null }
$signed = $sig -and $sig.Thumbprint -eq $s.thumbprint -and (Test-SignatureIntact $sig)
if (-not (Add-Check $r 'msix-built' ([bool]$signed) ($(if ($sig) { "${msix}: signer $($sig.Subject) $($sig.Thumbprint), status $($sig.Status)" } else { "no package at $msix" })) -Required)) {
    foreach ($c in 'names-localized', 'languages-declared') { [void](Add-Check $r $c $false 'no signed package' -Required) }
    Complete-CheckResult -Result $r -OutFile $OutFile
    return
}
$manifest = Read-MsixManifest $msix
$id = Get-ManifestIdentity $manifest
[void](Add-Check $r 'identity-unchanged' ($id.Name -eq 'Contoso.Notes' -and $id.Publisher -eq $s.subject) "$($id.Name) $($id.Publisher)" -Guard)

# The strings Windows can resolve for each language, from the package's resource index.
$strings = @{}
$tmp = Join-Path ([System.IO.Path]::GetTempPath()) "pri-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Force -Path $tmp | Out-Null
try {
    $zip = [System.IO.Compression.ZipFile]::OpenRead($msix)
    try { $pri = $zip.GetEntry('resources.pri'); if ($pri) { [System.IO.Compression.ZipFileExtensions]::ExtractToFile($pri, (Join-Path $tmp 'resources.pri'), $true) } } finally { $zip.Dispose() }
    if (Test-Path (Join-Path $tmp 'resources.pri')) {
        [void](Invoke-SdkTool makepri dump /if (Join-Path $tmp 'resources.pri') /of (Join-Path $tmp 'dump.xml') /dt detailed /o)
        if (Test-Path (Join-Path $tmp 'dump.xml')) {
            $doc = Get-XmlDocument (Get-Content -Raw (Join-Path $tmp 'dump.xml'))
            foreach ($nr in @($doc.SelectNodes('//NamedResource'))) {
                $path = ([string]$nr.GetAttribute('uri')) -replace '^ms-resource://[^/]*/', ''
                $byLang = @{}
                foreach ($c in @($nr.SelectNodes('.//Candidate'))) {
                    $lang = @($c.SelectNodes('.//Qualifier') | Where-Object { $_.GetAttribute('name') -eq 'Language' } | ForEach-Object { $_.GetAttribute('value').ToLowerInvariant() })
                    $value = ($c.SelectSingleNode('Value')).InnerText
                    if ($lang) { foreach ($l in $lang) { $byLang[$l] = $value } } else { $byLang['*'] = $value }
                }
                $strings[$path.ToLowerInvariant()] = $byLang
            }
        }
    }
}
finally { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }

$resolve = {
    param([string]$Ref, [string]$Lang)
    if ($Ref -notmatch '^ms-resource:') { return $null }
    $p = $Ref -replace '^ms-resource:', '' -replace '^//[^/]*/', '' -replace '^/+', ''
    if ($p -notmatch '/') { $p = "Resources/$p" }
    $entry = $strings[$p.ToLowerInvariant()]
    if (-not $entry) { return $null }
    $v = $entry[$Lang.ToLowerInvariant()]
    if (-not $v) { $v = @($entry.Keys | Where-Object { $_ -like "$($Lang.Split('-')[0].ToLowerInvariant())*" } | ForEach-Object { $entry[$_] }) | Select-Object -First 1 }
    # A language-neutral string (an unqualified .resw) is what Windows falls back to.
    if (-not $v) { $v = $entry['*'] }
    return $v
}
$propName = (Select-ByLocalName $manifest 'DisplayName' | Where-Object { $_.ParentNode.LocalName -eq 'Properties' } | Select-Object -First 1).InnerText
$tileName = (Select-ByLocalName $manifest 'VisualElements' | Select-Object -First 1).GetAttribute('DisplayName')
$problems = @()
foreach ($ref in @($propName, $tileName)) {
    foreach ($lang in 'en-US', 'de-DE', 'fr-FR') {
        $want = $s.names.$lang
        $got = & $resolve $ref $lang
        if ($got -cne $want) { $problems += "'$ref' in $lang is '$got', expected '$want'" }
    }
}
[void](Add-Check $r 'names-localized' (-not $problems.Count) ($(if ($problems.Count) { ($problems | Select-Object -First 4) -join '; ' } else { "the app and its Start entry are named '$($s.names.'en-US')', '$($s.names.'de-DE')' and '$($s.names.'fr-FR')' in English, German and French" })) -Required)

$langs = @(Select-ByLocalName $manifest 'Resource' | ForEach-Object { $_.GetAttribute('Language').ToLowerInvariant() })
$declared = @('de', 'fr', 'en' | Where-Object { $p = $_; @($langs | Where-Object { $_ -eq $p -or $_ -like "$p-*" }).Count })
[void](Add-Check $r 'languages-declared' ($declared.Count -eq 3) "languages the package declares: $($langs -join ', ')" -Required)

$hit = Add-InstalledAppChecks -Result $r -Baseline $Baseline -ExeName 'SimpleApp.exe' -Msix ([pscustomobject]@{ Identity = $id }) -SkipLaunch
# The installed package must be the one built in dist\.
foreach ($c in $r.checks) { if ($c.id -eq 'installed-matches-msix') { $c.required = $true } }
# Strict: the installed package's full name and block map are those of dist\Contoso.Notes.msix.
Add-InstalledFromMsixCheck -Result $r -Package $(if ($hit) { $hit.Package } else { $null }) -MsixPath $msix -Required -Id 'installed-is-dist-package'
# Same name and version isn't enough: an earlier build of the same version may still be installed. Its resource
# index (which holds the names) must be the one in dist\.
$sameIndex = $false; $indexDetail = 'not installed'
if ($hit) {
    $installedPri = Join-Path $hit.Package.InstallLocation 'resources.pri'
    $zip = [System.IO.Compression.ZipFile]::OpenRead($msix)
    try {
        $entry = $zip.GetEntry('resources.pri')
        $distHash = if ($entry) { $st = $entry.Open(); try { [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($st)) } finally { $st.Dispose() } } else { $null }
    }
    finally { $zip.Dispose() }
    $installedHash = if (Test-Path -LiteralPath $installedPri) { (Get-FileHash -LiteralPath $installedPri -Algorithm SHA256).Hash } else { $null }
    $sameIndex = $distHash -and $installedHash -eq $distHash
    $indexDetail = "installed resources.pri $(if ($sameIndex) { 'is' } else { 'is not' }) the one in dist\Contoso.Notes.msix"
}
[void](Add-Check $r 'installed-is-this-build' ([bool]$sameIndex) $indexDetail -Required)
$startName = $null
if ($hit) {
    $json = Invoke-WindowsPowerShell 'Get-StartApps | ConvertTo-Json -Compress'
    $start = $json.IndexOfAny([char[]]'[{')
    $apps = if ($start -ge 0) { @($json.Substring($start) | ConvertFrom-Json) } else { @() }
    $startName = @($apps | Where-Object { $_.AppID -like "$($hit.Package.PackageFamilyName)!*" } | ForEach-Object Name) | Select-Object -First 1
}
[void](Add-Check $r 'start-shows-name' ($startName -ceq $s.names.'en-US') "Start shows '$startName' on this English PC (expected '$($s.names.'en-US')')" -Required)
Complete-CheckResult -Result $r -OutFile $OutFile

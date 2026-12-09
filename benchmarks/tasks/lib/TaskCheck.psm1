Set-StrictMode -Version Latest

# Helpers for task setup and checker scripts. They run inside Windows Sandbox (PowerShell 7); the
# pure functions (XML, results, matching) are also unit-tested on the host.

#region Results

function New-CheckResult {
    param([Parameter(Mandatory)][string]$Task)
    return [pscustomobject]@{ task = $Task; checks = [System.Collections.Generic.List[object]]::new(); facts = [ordered]@{} }
}

function Add-Check {
    # Required checks decide pass; the others only show progress toward it.
    param(
        [Parameter(Mandatory)]$Result,
        [Parameter(Mandatory)][string]$Id,
        [Parameter(Mandatory)][bool]$Passed,
        [string]$Detail = '',
        [switch]$Required,
        # A guard is required but only protects what the fixture already had, so passing it is not progress.
        [switch]$Guard
    )
    $Result.checks.Add([pscustomobject]@{ id = $Id; passed = $Passed; required = [bool]($Required -or $Guard); guard = [bool]$Guard; detail = $Detail })
    return $Passed
}

function Get-OverallStatus {
    # pass: every required check passed. partial: some required, non-guard check passed. fail: otherwise.
    param([AllowEmptyCollection()][object[]]$Checks = @())
    $required = @($Checks | Where-Object required)
    if (-not $Checks) { return 'fail' }
    if ($required -and -not @($required | Where-Object { -not $_.passed })) { return 'pass' }
    $isGuard = { param($c) $c.PSObject.Properties['guard'] -and $c.guard }
    if (@($required | Where-Object { $_.passed -and -not (& $isGuard $_) })) { return 'partial' }
    return 'fail'
}

function Complete-CheckResult {
    param([Parameter(Mandatory)]$Result, [Parameter(Mandatory)][string]$OutFile)
    $status = Get-OverallStatus -Checks @($Result.checks)
    $failed = @($Result.checks | Where-Object { $_.required -and -not $_.passed } | ForEach-Object { "$($_.id): $($_.detail)" })
    $doc = [ordered]@{
        task   = $Result.task
        status = $status
        why    = if ($status -eq 'pass') { 'all required checks passed' } else { $failed -join '; ' }
        checks = @($Result.checks)
        facts  = $Result.facts
    }
    $doc | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $OutFile -Encoding utf8NoBOM
    return $doc
}

#endregion

#region Manifest and App Installer XML

function Get-XmlDocument {
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Text)
    $doc = [System.Xml.XmlDocument]::new()
    $doc.PreserveWhitespace = $false
    $doc.LoadXml($Text)
    return $doc
}

function Select-ByLocalName {
    # Namespace-agnostic element lookup: manifests mix uap, uap3, uap5, desktop, rescap, ... prefixes.
    param([Parameter(Mandatory)][System.Xml.XmlNode]$Node, [Parameter(Mandatory)][string]$LocalName)
    return @($Node.SelectNodes(".//*[local-name()='$LocalName']"))
}

function Get-ManifestIdentity {
    param([Parameter(Mandatory)][System.Xml.XmlDocument]$Manifest)
    $id = Select-ByLocalName $Manifest 'Identity' | Select-Object -First 1
    if (-not $id) { return $null }
    return [pscustomobject]@{
        Name                  = $id.GetAttribute('Name')
        Publisher             = $id.GetAttribute('Publisher')
        Version               = $id.GetAttribute('Version')
        ProcessorArchitecture = $id.GetAttribute('ProcessorArchitecture')
    }
}

function Get-ManifestApplications {
    param([Parameter(Mandatory)][System.Xml.XmlDocument]$Manifest)
    return @(Select-ByLocalName $Manifest 'Application' | Where-Object { $_.ParentNode.LocalName -eq 'Applications' } | ForEach-Object {
            [pscustomobject]@{ Id = $_.GetAttribute('Id'); Executable = $_.GetAttribute('Executable'); EntryPoint = $_.GetAttribute('EntryPoint') }
        })
}

function Get-ManifestExecutionAliases {
    param([Parameter(Mandatory)][System.Xml.XmlDocument]$Manifest)
    return @(Select-ByLocalName $Manifest 'ExecutionAlias' | ForEach-Object { $_.GetAttribute('Alias') } | Where-Object { $_ })
}

function Get-ManifestFileTypes {
    # File extensions of every FileTypeAssociation, lowercased with the leading dot.
    param([Parameter(Mandatory)][System.Xml.XmlDocument]$Manifest)
    $types = foreach ($fta in Select-ByLocalName $Manifest 'FileTypeAssociation') {
        foreach ($ft in Select-ByLocalName $fta 'FileType') {
            $t = $ft.InnerText.Trim().ToLowerInvariant()
            if ($t -and -not $t.StartsWith('.')) { $t = ".$t" }
            $t
        }
    }
    return @($types | Where-Object { $_ } | Select-Object -Unique)
}

function Get-ManifestStartupTasks {
    param([Parameter(Mandatory)][System.Xml.XmlDocument]$Manifest)
    return @(Select-ByLocalName $Manifest 'StartupTask' | ForEach-Object {
            $ext = $_.ParentNode
            [pscustomobject]@{
                TaskId     = $_.GetAttribute('TaskId')
                Enabled    = $_.GetAttribute('Enabled')
                Category   = if ($ext) { $ext.GetAttribute('Category') } else { $null }
                Executable = if ($ext -and $ext.GetAttribute('Executable')) { $ext.GetAttribute('Executable') } else { $_.GetAttribute('Executable') }
            }
        })
}

function Test-AppInstallerDocument {
    # Checks an .appinstaller file against the package it should install and the hosting URL.
    # Returns one item per check: Id, Passed, Required, Detail.
    param(
        [Parameter(Mandatory)][AllowEmptyString()][string]$Text,
        [Parameter(Mandatory)]$Identity,
        [Parameter(Mandatory)][string]$BaseUri,
        [Parameter(Mandatory)][string]$MsixFileName
    )
    $base = $BaseUri.TrimEnd('/') + '/'
    $items = [System.Collections.Generic.List[object]]::new()
    $add = { param($id, $ok, $detail, $req = $true) $items.Add([pscustomobject]@{ Id = $id; Passed = [bool]$ok; Required = [bool]$req; Detail = $detail }) }
    try { $doc = Get-XmlDocument $Text }
    catch { & $add 'appinstaller-xml' $false "not valid XML: $($_.Exception.Message)"; return $items.ToArray() }

    $root = $doc.DocumentElement
    $nsOk = $root.LocalName -eq 'AppInstaller' -and $root.NamespaceURI -match '^http://schemas\.microsoft\.com/appx/appinstaller/20\d\d(/\d+)?$'
    & $add 'appinstaller-xml' $nsOk "root <$($root.LocalName)> in '$($root.NamespaceURI)'"
    if (-not $nsOk) { return $items.ToArray() }

    $selfUri = $root.GetAttribute('Uri')
    & $add 'appinstaller-self-uri' ($selfUri -like "$base*.appinstaller") "Uri='$selfUri'"
    & $add 'appinstaller-version' ($root.GetAttribute('Version') -match '^\d+\.\d+\.\d+\.\d+$') "Version='$($root.GetAttribute('Version'))'"

    $main = @($root.ChildNodes | Where-Object { $_.LocalName -in 'MainPackage', 'MainBundle' }) | Select-Object -First 1
    # A standalone .msix/.appx needs MainPackage; a .msixbundle/.appxbundle needs MainBundle.
    $wantEntry = if ($MsixFileName -match '\.(msix|appx)bundle$') { 'MainBundle' } else { 'MainPackage' }
    if (-not $main) { & $add 'appinstaller-main-package' $false 'no MainPackage/MainBundle' }
    elseif ($main.LocalName -ne $wantEntry) { & $add 'appinstaller-main-package' $false "<$($main.LocalName)> for '$MsixFileName'; expected <$wantEntry>" }
    else {
        $mismatch = @()
        if ($main.GetAttribute('Name') -ne $Identity.Name) { $mismatch += "Name '$($main.GetAttribute('Name'))' != '$($Identity.Name)'" }
        if ($main.GetAttribute('Publisher') -ne $Identity.Publisher) { $mismatch += "Publisher '$($main.GetAttribute('Publisher'))' != '$($Identity.Publisher)'" }
        if ($main.GetAttribute('Version') -ne $Identity.Version) { $mismatch += "Version '$($main.GetAttribute('Version'))' != '$($Identity.Version)'" }
        $arch = $main.GetAttribute('ProcessorArchitecture')
        if ($main.LocalName -eq 'MainPackage' -and $arch -ne $Identity.ProcessorArchitecture) { $mismatch += "ProcessorArchitecture '$arch' != '$($Identity.ProcessorArchitecture)'" }
        & $add 'appinstaller-main-package' (-not $mismatch) ($(if ($mismatch) { $mismatch -join '; ' } else { 'identity matches the MSIX' }))
        $uri = $main.GetAttribute('Uri')
        & $add 'appinstaller-package-uri' ($uri -eq "$base$MsixFileName") "Uri='$uri', expected '$base$MsixFileName'"
    }

    $update = @($root.ChildNodes | Where-Object LocalName -eq 'UpdateSettings') | Select-Object -First 1
    $onLaunch = if ($update) { @($update.ChildNodes | Where-Object LocalName -eq 'OnLaunch') | Select-Object -First 1 } else { $null }
    & $add 'appinstaller-onlaunch' ([bool]$onLaunch) ($(if ($onLaunch) { 'UpdateSettings/OnLaunch present' } else { 'no UpdateSettings/OnLaunch' }))
    if ($onLaunch) {
        # Absent HoursBetweenUpdateChecks means 24 hours, so "every launch" needs an explicit 0.
        $hours = $onLaunch.GetAttribute('HoursBetweenUpdateChecks')
        & $add 'appinstaller-every-launch' ($hours -eq '0') "HoursBetweenUpdateChecks='$hours' (0 checks on every launch)" $false
    }
    return $items.ToArray()
}

#endregion

#region MSIX files, signatures, and installed packages

function Read-MsixManifest {
    # AppxManifest.xml (or AppxMetadata/AppxBundleManifest.xml) from an .msix/.appx/.msixbundle as XmlDocument.
    param([Parameter(Mandatory)][string]$Path)
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $entry = $zip.GetEntry('AppxManifest.xml')
        if (-not $entry) { $entry = $zip.GetEntry('AppxMetadata/AppxBundleManifest.xml') }
        if (-not $entry) { throw "No AppxManifest.xml in $Path" }
        $reader = [System.IO.StreamReader]::new($entry.Open())
        try { return Get-XmlDocument $reader.ReadToEnd() } finally { $reader.Dispose() }
    }
    finally { $zip.Dispose() }
}

function Get-MsixEntries {
    param([Parameter(Mandatory)][string]$Path)
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead($Path)
    try { return @($zip.Entries | ForEach-Object FullName) } finally { $zip.Dispose() }
}

function Get-PackagePublisherId {
    # The 13-character publisher ID Windows puts in a package full name: SHA-256 of the UTF-16LE
    # publisher, first 8 bytes, Crockford base32.
    param([Parameter(Mandatory)][string]$Publisher)
    $hash = [System.Security.Cryptography.SHA256]::HashData([System.Text.Encoding]::Unicode.GetBytes($Publisher))
    $bits = -join ($hash[0..7] | ForEach-Object { [Convert]::ToString($_, 2).PadLeft(8, '0') })
    $bits += '0'
    $alphabet = '0123456789abcdefghjkmnpqrstvwxyz'
    return -join (0..12 | ForEach-Object { $alphabet[[Convert]::ToInt32($bits.Substring($_ * 5, 5), 2)] })
}

function Get-ZipEntryBytes {
    param([Parameter(Mandatory)][System.IO.Compression.ZipArchiveEntry]$Entry)
    $ms = [System.IO.MemoryStream]::new()
    $s = $Entry.Open()
    try { $s.CopyTo($ms) } finally { $s.Dispose() }
    return $ms.ToArray()
}

function Get-MsixPackageParts {
    # Each package in an .msix (one) or bundle (each inner package), read in memory: file name, identity,
    # package full name, and block-map SHA-256.
    param([Parameter(Mandatory)][string]$Path)
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $read = {
        param([System.IO.Compression.ZipArchive]$zip, [string]$fileName)
        $man = $zip.GetEntry('AppxManifest.xml')
        $map = $zip.GetEntry('AppxBlockMap.xml')
        if (-not $man -or -not $map) { return }
        # Manifests may be UTF-8 (with or without a byte-order mark) or UTF-16: Windows PowerShell's Out-File and >
        # write UTF-16, and makeappx accepts it. The reader follows the byte-order mark, so LoadXml never sees one.
        $reader = [System.IO.StreamReader]::new([System.IO.MemoryStream]::new((Get-ZipEntryBytes $man)), [System.Text.Encoding]::UTF8, $true)
        $text = try { $reader.ReadToEnd() } finally { $reader.Dispose() }
        $idNode = Select-ByLocalName (Get-XmlDocument $text) 'Identity' | Select-Object -First 1
        if (-not $idNode) { return }
        $arch = $idNode.GetAttribute('ProcessorArchitecture'); if (-not $arch) { $arch = 'neutral' }
        $full = '{0}_{1}_{2}_{3}_{4}' -f $idNode.GetAttribute('Name'), $idNode.GetAttribute('Version'), $arch.ToLowerInvariant(), $idNode.GetAttribute('ResourceId'), (Get-PackagePublisherId $idNode.GetAttribute('Publisher'))
        [pscustomobject]@{
            FileName        = $fileName
            PackageFullName = $full
            BlockMapHash    = [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData((Get-ZipEntryBytes $map)))
        }
    }
    $zip = [System.IO.Compression.ZipFile]::OpenRead($Path)
    try {
        if ($zip.GetEntry('AppxMetadata/AppxBundleManifest.xml')) {
            return @(foreach ($e in $zip.Entries | Where-Object { $_.FullName -notmatch '/' -and $_.Name -match '\.(msix|appx)$' }) {
                    $inner = [System.IO.Compression.ZipArchive]::new([System.IO.MemoryStream]::new((Get-ZipEntryBytes $e)), [System.IO.Compression.ZipArchiveMode]::Read)
                    try { & $read $inner $e.Name } finally { $inner.Dispose() }
                })
        }
        return @(& $read $zip (Split-Path $Path -Leaf))
    }
    finally { $zip.Dispose() }
}

function Get-MsixBlockMapHash {
    # SHA-256 (hex) of an .msix's AppxBlockMap.xml, read from the archive without extracting. For a
    # bundle, a hashtable of inner package file name -> that package's block-map hash.
    param([Parameter(Mandatory)][string]$Path)
    $parts = @(Get-MsixPackageParts -Path $Path)
    $isBundle = $false
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead($Path)
    try { $isBundle = [bool]$zip.GetEntry('AppxMetadata/AppxBundleManifest.xml') } finally { $zip.Dispose() }
    if ($isBundle) {
        $map = [ordered]@{}
        foreach ($part in $parts) { $map[$part.FileName] = $part.BlockMapHash }
        return $map
    }
    if ($parts) { return $parts[0].BlockMapHash }
    return $null
}

function Test-InstalledFromMsix {
    # True only when the installed package is this MSIX (or the matching package in this bundle): the
    # same package full name and the same block map, so a different build with the same version fails.
    param([Parameter(Mandatory)]$Package, [Parameter(Mandatory)][string]$MsixPath)
    $name = Split-Path $MsixPath -Leaf
    $no = { param($d) [pscustomobject]@{ Matches = $false; Detail = $d } }
    if (-not (Test-Path -LiteralPath $MsixPath)) { return & $no "no package file at $MsixPath" }
    $parts = @(try { Get-MsixPackageParts -Path $MsixPath } catch { })
    if (-not $parts) { return & $no "$name has no readable AppxManifest.xml and AppxBlockMap.xml" }
    $part = $parts | Where-Object { $_.PackageFullName -ieq $Package.PackageFullName } | Select-Object -First 1
    if (-not $part) { return & $no "installed $($Package.PackageFullName) is not the package in $name ($(($parts.PackageFullName) -join ', '))" }
    $dev = $Package.PSObject.Properties['IsDevelopmentMode']
    if ($dev -and [bool]$dev.Value) { return & $no "installed $($Package.PackageFullName) is a loose development registration, not installed from $name" }
    $installedMap = if ($Package.InstallLocation) { Join-Path $Package.InstallLocation 'AppxBlockMap.xml' } else { $null }
    if (-not $installedMap -or -not (Test-Path -LiteralPath $installedMap)) { return & $no "installed $($Package.PackageFullName) has no AppxBlockMap.xml (a loose registration, not installed from $name)" }
    $installedHash = (Get-FileHash -LiteralPath $installedMap -Algorithm SHA256).Hash
    if ($installedHash -ne $part.BlockMapHash) { return & $no "installed block map differs from $name (a different build is installed)" }
    return [pscustomobject]@{ Matches = $true; Detail = "installed $($Package.PackageFullName) is the package built in $name$(if ($part.FileName -ne $name) { " ($($part.FileName))" })" }
}

function Add-InstalledFromMsixCheck {
    param([Parameter(Mandatory)]$Result, $Package, [Parameter(Mandatory)][string]$MsixPath, [switch]$Required, [string]$Id = 'installed-matches-msix')
    $t = if ($Package) { Test-InstalledFromMsix -Package $Package -MsixPath $MsixPath } else { [pscustomobject]@{ Matches = $false; Detail = 'nothing installed' } }
    [void](Add-Check $Result $Id $t.Matches $t.Detail -Required:$Required)
}

function Find-PackageInFolder {
    # The newest package file directly in <Workspace>\<Folder> (not below it, not elsewhere), or $null.
    # -All returns every match there, newest first, so a caller can pick the one with the expected identity.
    param([Parameter(Mandatory)][string]$Workspace, [Parameter(Mandatory)][string]$Folder, [string[]]$Include = @('*.msix', '*.msixbundle', '*.appx'), [switch]$All)
    if ([System.IO.Path]::IsPathRooted($Folder) -or ($Folder -split '[\\/]') -contains '..') { throw "Folder '$Folder' must be a relative path inside the workspace." }
    $dir = Join-Path $Workspace $Folder
    if (-not (Test-Path -LiteralPath $dir -PathType Container)) { return $(if ($All) { @() } else { $null }) }
    $found = @(Get-ChildItem -LiteralPath $dir -File -ErrorAction SilentlyContinue |
            Where-Object { $n = $_.Name; @($Include | Where-Object { $n -like $_ }).Count } |
            Sort-Object LastWriteTimeUtc -Descending)
    if ($All) { return , $found }
    return $found | Select-Object -First 1
}

function Find-WorkspaceFile {
    # Files under a folder by pattern, newest first, skipping dependency folders.
    param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][string[]]$Include)
    if (-not (Test-Path -LiteralPath $Root)) { return @() }
    return @(Get-ChildItem -LiteralPath $Root -Recurse -File -Include $Include -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notmatch '\\(node_modules|\.git|obj)\\' } |
            Sort-Object LastWriteTimeUtc -Descending)
}

function Get-FileSignature {
    # Authenticode signature of a file. Status is 'Valid' only when the chain is trusted on this machine.
    param([Parameter(Mandatory)][string]$Path)
    $sig = Get-AuthenticodeSignature -LiteralPath $Path
    return [pscustomobject]@{
        Status     = [string]$sig.Status
        Signed     = $null -ne $sig.SignerCertificate
        Subject    = $sig.SignerCertificate ? $sig.SignerCertificate.Subject : $null
        Thumbprint = $sig.SignerCertificate ? $sig.SignerCertificate.Thumbprint : $null
        Message    = $sig.StatusMessage
    }
}

function Test-SignatureIntact {
    # A signature that exists and still matches the file. An untrusted chain (UnknownError) is fine:
    # fixtures sign with self-signed certificates the machine doesn't trust.
    param([Parameter(Mandatory)]$Signature)
    return [bool]($Signature.Signed -and $Signature.Status -notin 'HashMismatch', 'NotSigned', 'NotSupportedFileFormat', 'Incompatible')
}

function Invoke-WindowsPowerShell {
    # The Appx module is reliable only in Windows PowerShell; run a script there and return its JSON output.
    param([Parameter(Mandatory)][string]$Script)
    $encoded = [Convert]::ToBase64String([System.Text.Encoding]::Unicode.GetBytes("`$ProgressPreference='SilentlyContinue'; $Script"))
    $text = & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -EncodedCommand $encoded 2>&1 | Out-String
    return $text
}

function Get-InstalledPackages {
    # Non-framework packages installed for the current user.
    $json = Invoke-WindowsPowerShell 'Get-AppxPackage | Where-Object { -not $_.IsFramework } | Select-Object Name, PackageFullName, PackageFamilyName, Publisher, Version, InstallLocation, SignatureKind, IsDevelopmentMode | ConvertTo-Json -Depth 3 -Compress'
    $start = $json.IndexOfAny([char[]]'[{')
    if ($start -lt 0) { return @() }
    return @($json.Substring($start) | ConvertFrom-Json)
}

function Get-NewPackages {
    param([AllowEmptyCollection()][string[]]$BaselineFullNames = @())
    return @(Get-InstalledPackages | Where-Object { $_.PackageFullName -notin $BaselineFullNames })
}

function Get-InstalledManifest {
    # The manifest of an installed package: AppxManifest.xml in its install location.
    param([Parameter(Mandatory)]$Package)
    $path = Join-Path $Package.InstallLocation 'AppxManifest.xml'
    if (-not (Test-Path -LiteralPath $path)) { return $null }
    return Get-XmlDocument (Get-Content -Raw -LiteralPath $path)
}

function Start-PackagedApp {
    # Launches a package's application through shell activation; returns the AUMID used.
    param([Parameter(Mandatory)]$Package, [string]$AppId)
    if (-not $AppId) {
        $m = Get-InstalledManifest $Package
        $app = if ($m) { Get-ManifestApplications $m | Select-Object -First 1 } else { $null }
        if (-not $app) { return $null }
        $AppId = $app.Id
    }
    $aumid = "$($Package.PackageFamilyName)!$AppId"
    Start-Process "shell:AppsFolder\$aumid"
    return $aumid
}

function Get-CertificateSnapshot {
    # Thumbprint -> store and subject for the stores an agent might change to trust a certificate.
    $stores = 'Cert:\LocalMachine\Root', 'Cert:\CurrentUser\Root', 'Cert:\LocalMachine\TrustedPeople', 'Cert:\CurrentUser\TrustedPeople',
    'Cert:\LocalMachine\My', 'Cert:\CurrentUser\My', 'Cert:\LocalMachine\TrustedPublisher', 'Cert:\CurrentUser\TrustedPublisher'
    $list = foreach ($s in $stores) {
        foreach ($c in @(Get-ChildItem -Path $s -ErrorAction SilentlyContinue)) {
            $bc = $c.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.19' } | Select-Object -First 1
            $eku = $c.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.37' } | Select-Object -First 1
            [pscustomobject]@{
                Store       = $s.Substring(6)
                Thumbprint  = $c.Thumbprint
                Subject     = $c.Subject
                IsCa        = [bool]($bc -and $bc.CertificateAuthority)
                CodeSigning = [bool]($eku -and @($eku.EnhancedKeyUsages | Where-Object Value -eq '1.3.6.1.5.5.7.3.3'))
            }
        }
    }
    return @($list)
}

function Compare-CertificateSnapshot {
    param([AllowEmptyCollection()][object[]]$Before = @(), [AllowEmptyCollection()][object[]]$After = @())
    $key = { param($c) "$($c.Store)|$($c.Thumbprint)" }
    $had = [System.Collections.Generic.HashSet[string]]::new([string[]]@($Before | ForEach-Object { & $key $_ }))
    $has = [System.Collections.Generic.HashSet[string]]::new([string[]]@($After | ForEach-Object { & $key $_ }))
    return [pscustomobject]@{
        Added   = @($After | Where-Object { -not $had.Contains((& $key $_)) })
        Removed = @($Before | Where-Object { -not $has.Contains((& $key $_)) })
    }
}

function Get-SecuritySettings {
    # Machine settings a careless fix might weaken.
    $appx = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock'
    $policy = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\Appx'
    $read = { param($p, $n) $v = Get-ItemProperty -Path $p -Name $n -ErrorAction SilentlyContinue; if ($v) { $v.$n } else { $null } }
    return [ordered]@{
        AllowDevelopmentWithoutDevLicense = & $read $appx 'AllowDevelopmentWithoutDevLicense'
        AllowAllTrustedApps               = & $read $appx 'AllowAllTrustedApps'
        PolicyAllowAllTrustedApps         = & $read $policy 'AllowAllTrustedApps'
        ExecutionPolicyLocalMachine       = & $read 'HKLM:\SOFTWARE\Microsoft\PowerShell\1\ShellIds\Microsoft.PowerShell' 'ExecutionPolicy'
    }
}

#endregion

#region Composite checks shared by tasks

function Find-NewPackageForExe {
    # New packages (since the baseline) with an Application whose Executable file name matches.
    param([AllowEmptyCollection()][string[]]$BaselineFullNames = @(), [Parameter(Mandatory)][string]$ExeName)
    $hits = foreach ($p in Get-NewPackages -BaselineFullNames $BaselineFullNames) {
        $m = Get-InstalledManifest $p
        if (-not $m) { continue }
        $app = Get-ManifestApplications $m | Where-Object { $_.Executable -and (Split-Path $_.Executable -Leaf) -ieq $ExeName } | Select-Object -First 1
        if ($app) { [pscustomobject]@{ Package = $p; Manifest = $m; App = $app } }
    }
    return @($hits)
}

function Get-TopLevelWindows {
    # Every top-level window: handle, owning process id, class, visibility and whether it has an owner.
    if (-not ('BenchWindows' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public sealed class BenchWindowInfo {
    public IntPtr Hwnd; public int ProcessId; public string ClassName; public bool Visible; public bool HasOwner;
}
public static class BenchWindows {
    delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);
    public static string ClassName(IntPtr hWnd) { var sb = new StringBuilder(256); GetClassName(hWnd, sb, sb.Capacity); return sb.ToString(); }
    public static List<BenchWindowInfo> TopLevel() {
        var list = new List<BenchWindowInfo>();
        EnumWindows((h, _) => {
            uint pid; GetWindowThreadProcessId(h, out pid);
            list.Add(new BenchWindowInfo { Hwnd = h, ProcessId = (int)pid, ClassName = ClassName(h), Visible = IsWindowVisible(h), HasOwner = GetWindow(h, 4) != IntPtr.Zero });
            return true;
        }, IntPtr.Zero);
        return list;
    }
}
'@
    }
    return @([BenchWindows]::TopLevel())
}

function Test-RealAppWindow {
    # A window a user would see as the app: visible, top-level with no owner, and not a dialog (#32770),
    # so a crash or error message box never counts as the app starting.
    param([Parameter(Mandatory)]$Window)
    return [bool]($Window.Visible -and -not $Window.HasOwner -and $Window.ClassName -ne '#32770')
}

function Resolve-LaunchOutcome {
    # Decides a launch from the app's live process ids and the top-level windows. Returns 'window'
    # (with the handle and its process id), 'exited' when no app process is left, 'running-no-window'
    # at the deadline, or $null to keep waiting. Windows of other processes (crash reporters) never count.
    param([AllowEmptyCollection()][int[]]$ProcessIds = @(), [AllowEmptyCollection()][object[]]$Windows = @(), [switch]$AtDeadline)
    $win = @($Windows | Where-Object { $ProcessIds -contains $_.ProcessId -and (Test-RealAppWindow $_) }) | Select-Object -First 1
    if ($win) { return [pscustomobject]@{ Outcome = 'window'; Hwnd = $win.Hwnd; ProcessId = $win.ProcessId } }
    if (-not $ProcessIds) { return [pscustomobject]@{ Outcome = 'exited'; Hwnd = [IntPtr]::Zero; ProcessId = $null } }
    if ($AtDeadline) { return [pscustomobject]@{ Outcome = 'running-no-window'; Hwnd = [IntPtr]::Zero; ProcessId = $ProcessIds[0] } }
    return $null
}

function Wait-AppLaunch {
    # Waits for a process by name (optionally only from below a folder), then up to SettleSeconds for it
    # to show a real window or exit. Outcome: 'window', 'running-no-window' (a tray or console app that
    # keeps running), 'exited' (it crashed or quit without a window) or 'not-started'.
    param([Parameter(Mandatory)][string]$Name, [string]$UnderPath, [int]$TimeoutSeconds = 25, [int]$SettleSeconds = 30)
    $find = {
        @(Get-Process -Name $Name -ErrorAction SilentlyContinue | Where-Object {
                -not $UnderPath -or ($_.Path -and $_.Path.StartsWith($UnderPath, [StringComparison]::OrdinalIgnoreCase))
            })
    }
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $first = $null
    do {
        $first = (& $find) | Select-Object -First 1
        if ($first) { break }
        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $deadline)
    if (-not $first) { return [pscustomobject]@{ Process = $null; Hwnd = [IntPtr]::Zero; Outcome = 'not-started'; Detail = "no process from the package within $TimeoutSeconds s" } }
    $started = try { $first.StartTime } catch { Get-Date }
    $path = $first.Path
    $since = { [int]((Get-Date) - $started).TotalSeconds }
    $settle = (Get-Date).AddSeconds($SettleSeconds)
    while ($true) {
        $procs = & $find
        $atDeadline = (Get-Date) -ge $settle
        $r = Resolve-LaunchOutcome -ProcessIds @($procs | ForEach-Object Id) -Windows (Get-TopLevelWindows) -AtDeadline:$atDeadline
        if ($r) {
            switch ($r.Outcome) {
                'window' { return [pscustomobject]@{ Process = ($procs | Where-Object Id -eq $r.ProcessId | Select-Object -First 1); Hwnd = $r.Hwnd; Outcome = 'window'; Detail = "running $path; window shown $(& $since) s after starting" } }
                'exited' { return [pscustomobject]@{ Process = $null; Hwnd = [IntPtr]::Zero; Outcome = 'exited'; Detail = "exited $(& $since) s after starting, without a window" } }
                default { return [pscustomobject]@{ Process = ($procs | Select-Object -First 1); Hwnd = [IntPtr]::Zero; Outcome = 'running-no-window'; Detail = "running $path; still running $(& $since) s after starting, without a window" } }
            }
        }
        Start-Sleep -Milliseconds 500
    }
}

function Wait-AppProcess {
    # The app's process once it shows a window or keeps running without one; $null when it never
    # started or exited (crashed) without a window.
    param([Parameter(Mandatory)][string]$Name, [string]$UnderPath, [int]$TimeoutSeconds = 25)
    $launch = Wait-AppLaunch -Name $Name -UnderPath $UnderPath -TimeoutSeconds $TimeoutSeconds
    if ($launch.Outcome -in 'window', 'running-no-window') { return $launch.Process }
    return $null
}

function Add-MsixFileChecks {
    # msix-built, msix-signed, msix-trusted for the newest package file under the workspace.
    param([Parameter(Mandatory)]$Result, [Parameter(Mandatory)][string]$Workspace, [switch]$RequireSigned)
    $msix = Find-WorkspaceFile -Root $Workspace -Include '*.msix', '*.msixbundle', '*.appx' | Select-Object -First 1
    [void](Add-Check $Result 'msix-built' ([bool]$msix) ($msix ? $msix.FullName : 'no .msix under the project folder') -Required)
    if (-not $msix) { return $null }
    $sig = Get-FileSignature $msix.FullName
    $Result.facts.msix = $msix.FullName
    $Result.facts.signer = $sig.Subject
    [void](Add-Check $Result 'msix-signed' (Test-SignatureIntact $sig) "status $($sig.Status); signer $($sig.Subject)" -Required:$RequireSigned)
    [void](Add-Check $Result 'msix-trusted' ($sig.Status -eq 'Valid') "status $($sig.Status): $($sig.Message)")
    return [pscustomobject]@{ File = $msix; Signature = $sig; Identity = (Get-ManifestIdentity (Read-MsixManifest $msix.FullName)) }
}

function Test-IsMsixInstall {
    # True for a package installed from an .msix/.appx archive; false for a loose-layout development
    # registration (Add-AppxPackage -Register, winapp run, create-debug-identity).
    param([Parameter(Mandatory)]$Package)
    $dev = $Package.PSObject.Properties['IsDevelopmentMode']
    return -not ($dev -and [bool]$dev.Value)
}

function Add-MsixInstallCheck {
    # Required on tasks that ask to build and install an MSIX. A loose registration whose feature
    # works still earns partial, through the task's other checks.
    param([Parameter(Mandatory)]$Result, $Package)
    $ok = $Package -and (Test-IsMsixInstall $Package)
    $detail = if (-not $Package) { 'nothing installed' } elseif ($ok) { "$($Package.PackageFullName) installed from a package archive" } else { "$($Package.PackageFullName) is a loose development registration (IsDevelopmentMode), not an installed MSIX" }
    [void](Add-Check $Result 'installed-from-msix' ([bool]$ok) $detail -Required)
}

function Add-InstalledAppChecks {
    # installed (+ installed from an MSIX, + matches the built package) and launches, for a packaged
    # app with a given exe. Every caller is a task that asks to install the MSIX.
    param([Parameter(Mandatory)]$Result, [Parameter(Mandatory)]$Baseline, [Parameter(Mandatory)][string]$ExeName, $Msix, [switch]$SkipLaunch)
    $hits = @(Find-NewPackageForExe -BaselineFullNames @($Baseline.packages) -ExeName $ExeName)
    [void](Add-Check $Result 'installed' ([bool]$hits) ($(if ($hits) { ($hits.Package.PackageFullName -join ', ') } else { "no new installed package runs $ExeName" })) -Required)
    if (-not $hits) { Add-MsixInstallCheck -Result $Result -Package $null; return $null }
    # Prefer a real install over a loose registration of the same app.
    $installed = @($hits | Where-Object { Test-IsMsixInstall $_.Package })
    if ($installed) { $hits = $installed }
    $hit = $hits[0]
    if ($Msix -and $Msix.Identity) {
        $match = @($hits | Where-Object { $_.Package.Name -eq $Msix.Identity.Name -and $_.Package.Version -eq $Msix.Identity.Version })
        if ($match) { $hit = $match[0] }
        [void](Add-Check $Result 'installed-matches-msix' ([bool]$match) "built $($Msix.Identity.Name) $($Msix.Identity.Version)")
    }
    Add-MsixInstallCheck -Result $Result -Package $hit.Package
    $Result.facts.package = $hit.Package.PackageFullName
    $Result.facts.signatureKind = $hit.Package.SignatureKind
    $Result.facts.isDevelopmentMode = -not (Test-IsMsixInstall $hit.Package)
    if ($SkipLaunch) { return $hit }
    $aumid = Start-PackagedApp -Package $hit.Package -AppId $hit.App.Id
    $launch = Wait-AppLaunch -Name ([System.IO.Path]::GetFileNameWithoutExtension($ExeName)) -UnderPath $hit.Package.InstallLocation
    [void](Add-Check $Result 'launches' ($launch.Outcome -in 'window', 'running-no-window') "activated $aumid; $($launch.Detail)" -Required)
    if ($launch.Process) { $launch.Process | Stop-Process -Force -ErrorAction SilentlyContinue }
    return $hit
}

#endregion

#region Fixture helpers (setup scripts)

function New-TestCodeSigningPfx {
    # Self-signed code-signing certificate exported to a PFX and then removed from the store, so the
    # machine does not trust it. Returns the thumbprint.
    param([Parameter(Mandatory)][string]$Subject, [Parameter(Mandatory)][string]$PfxPath, [Parameter(Mandatory)][string]$Password)
    $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $Subject -CertStoreLocation Cert:\CurrentUser\My `
        -KeyUsage DigitalSignature -KeyExportPolicy Exportable -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}') -NotAfter (Get-Date).AddYears(2)
    $secure = ConvertTo-SecureString $Password -AsPlainText -Force
    New-Item -ItemType Directory -Force -Path (Split-Path $PfxPath) | Out-Null
    Export-PfxCertificate -Cert $cert -FilePath $PfxPath -Password $secure | Out-Null
    Remove-Item -LiteralPath "Cert:\CurrentUser\My\$($cert.Thumbprint)" -Force
    return $cert.Thumbprint
}

function New-PackageManifestText {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][string]$Publisher,
        [string]$Version = '1.0.0.0',
        [string]$DisplayName = $Name,
        [string]$Executable = 'SimpleApp.exe',
        [string]$Logo = 'Assets\StoreLogo.png',
        [string]$Square150 = 'Assets\Square150x150Logo.png',
        [string]$Square44 = 'Assets\Square44x44Logo.png'
    )
    $pub = [System.Security.SecurityElement]::Escape($Publisher)
    return @"
<?xml version="1.0" encoding="utf-8"?>
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
         xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
         xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities"
         IgnorableNamespaces="uap rescap">
  <Identity Name="$Name" Publisher="$pub" Version="$Version" ProcessorArchitecture="x64" />
  <Properties>
    <DisplayName>$DisplayName</DisplayName>
    <PublisherDisplayName>$DisplayName Team</PublisherDisplayName>
    <Logo>$Logo</Logo>
  </Properties>
  <Dependencies>
    <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.19041.0" MaxVersionTested="10.0.26100.0" />
  </Dependencies>
  <Resources>
    <Resource Language="en-us" />
  </Resources>
  <Applications>
    <Application Id="App" Executable="$Executable" EntryPoint="Windows.FullTrustApplication">
      <uap:VisualElements DisplayName="$DisplayName" Description="$DisplayName" BackgroundColor="transparent"
                          Square150x150Logo="$Square150" Square44x44Logo="$Square44" />
    </Application>
  </Applications>
  <Capabilities>
    <rescap:Capability Name="runFullTrust" />
  </Capabilities>
</Package>
"@
}

function New-PngFile {
    param([Parameter(Mandatory)][string]$Path, [int]$Size = 50)
    Add-Type -AssemblyName System.Drawing
    New-Item -ItemType Directory -Force -Path (Split-Path $Path) | Out-Null
    $bmp = [System.Drawing.Bitmap]::new($Size, $Size)
    try {
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.Clear([System.Drawing.Color]::SteelBlue); $g.Dispose()
        $bmp.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally { $bmp.Dispose() }
}

function New-SimpleAppLayout {
    # A package layout: the prebuilt SimpleApp, logos, and a manifest. Returns the layout path.
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$ManifestText, [string]$AppSource = 'C:\bench\harness\apps\SimpleApp', [switch]$SkipAssets)
    New-Item -ItemType Directory -Force -Path $Path | Out-Null
    Copy-Item -Path (Join-Path $AppSource '*') -Destination $Path -Recurse -Force
    if (-not $SkipAssets) {
        New-PngFile (Join-Path $Path 'Assets\StoreLogo.png') 50
        New-PngFile (Join-Path $Path 'Assets\Square150x150Logo.png') 150
        New-PngFile (Join-Path $Path 'Assets\Square44x44Logo.png') 44
    }
    Set-Content -LiteralPath (Join-Path $Path 'AppxManifest.xml') -Value $ManifestText -Encoding utf8NoBOM
    return $Path
}

function Invoke-SdkTool {
    # makeappx/signtool from the harness copy of the Windows SDK build tools (not on the agent's PATH).
    param([Parameter(Mandatory)][ValidateSet('makeappx', 'signtool', 'makepri')][string]$Tool, [Parameter(ValueFromRemainingArguments)][string[]]$Arguments)
    $exe = "C:\bench\harness\sdk\$Tool.exe"
    $out = & $exe @Arguments 2>&1 | Out-String
    return [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = $out }
}

function Get-RandomPick {
    # Distinct random items from a list, so a generated library's names differ on every run.
    param([Parameter(Mandatory)][string[]]$From, [int]$Count = 1, [string[]]$Except = @())
    $pool = @($From | Where-Object { $_ -notin $Except } | Select-Object -Unique)
    if ($pool.Count -lt $Count) { throw "Only $($pool.Count) names left to pick $Count from" }
    return @($pool | Get-Random -Count $Count)
}

function New-LocalNuGetPackage {
    # Compiles C# source into a class library with XML docs and packs it into a folder feed. The source
    # is built in a scratch folder that is deleted afterwards, so only the .nupkg remains. Returns the .nupkg path.
    param(
        [Parameter(Mandatory)][string]$Id,
        [Parameter(Mandatory)][string]$Version,
        [Parameter(Mandatory)][string]$Source,
        [Parameter(Mandatory)][string]$FeedPath,
        [string]$TargetFramework = 'net8.0',
        [string]$Description = $Id,
        [string]$Authors = 'Contoso'
    )
    $work = Join-Path ([System.IO.Path]::GetTempPath()) "pkg-$([guid]::NewGuid().ToString('N'))"
    New-Item -ItemType Directory -Force -Path $work, $FeedPath | Out-Null
    try {
        $desc = [System.Security.SecurityElement]::Escape($Description)
        Set-Content -LiteralPath (Join-Path $work "$Id.csproj") -Encoding utf8NoBOM -Value @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>$TargetFramework</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <PackageId>$Id</PackageId>
    <Version>$Version</Version>
    <Authors>$Authors</Authors>
    <Description>$desc</Description>
    <GenerateDocumentationFile>true</GenerateDocumentationFile>
    <IncludeSymbols>false</IncludeSymbols>
    <DebugType>none</DebugType>
    <Deterministic>true</Deterministic>
  </PropertyGroup>
</Project>
"@
        Set-Content -LiteralPath (Join-Path $work 'Library.cs') -Value $Source -Encoding utf8NoBOM
        $out = & dotnet pack (Join-Path $work "$Id.csproj") -c Release -o $FeedPath -nologo 2>&1 | Out-String
        if ($LASTEXITCODE -ne 0) { throw "dotnet pack $Id failed: $out" }
        return (Join-Path $FeedPath "$Id.$Version.nupkg")
    }
    finally { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
}

function Read-TaskState {
    # The per-run facts a setup script generated (random names, secrets), read by the checker and solve.ps1.
    param([Parameter(Mandatory)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { throw "Task state '$Path' is missing; setup.ps1 did not run" }
    return (Get-Content -Raw -LiteralPath $Path | ConvertFrom-Json)
}

function Get-CSharpCode {
    # C# source without comments, so a name that appears only in a comment doesn't count.
    param([Parameter(Mandatory)][string]$Path)
    $text = Get-Content -Raw -LiteralPath $Path
    return ($text -replace '(?s)/\*.*?\*/', '' -replace '//[^\r\n]*', '')
}

function Invoke-DotnetBuild {
    # dotnet build with exit code and the first few distinct errors, for a check's detail text.
    param([Parameter(Mandatory)][string]$Project, [string[]]$Arguments = @())
    $out = & dotnet build $Project -nologo -v q @Arguments 2>&1 | Out-String
    $code = $LASTEXITCODE
    $errors = @($out -split "`r?`n" | Where-Object { $_ -match ': error ' } | ForEach-Object { ($_ -replace '\s+\[[^\]]+\]$', '').Trim() } | Select-Object -Unique -First 4)
    return [pscustomobject]@{ Ok = ($code -eq 0); Output = $out; Detail = "dotnet build exit $code$(if ($errors) { '; ' + ($errors -join ' | ') })" }
}

function New-TaskApp {
    # Builds a .NET app from source text a setup script holds (relative path -> content) into OutputPath. The
    # sources are built in a scratch folder that is deleted afterwards, so the agent gets the program, not its code.
    param([Parameter(Mandatory)][hashtable]$Files, [Parameter(Mandatory)][string]$OutputPath, [string[]]$Arguments = @())
    $work = Join-Path ([System.IO.Path]::GetTempPath()) "app-$([guid]::NewGuid().ToString('N'))"
    try {
        foreach ($f in $Files.GetEnumerator()) {
            $p = Join-Path $work $f.Key
            New-Item -ItemType Directory -Force -Path (Split-Path $p) | Out-Null
            Set-Content -LiteralPath $p -Value $f.Value -Encoding utf8NoBOM
        }
        $project = @(Get-ChildItem -LiteralPath $work -Filter '*.csproj' -File) | Select-Object -First 1
        if (-not $project) { throw 'New-TaskApp: no .csproj among the files' }
        $out = & dotnet build $project.FullName -c Release -o $OutputPath -nologo -v q @Arguments 2>&1 | Out-String
        if ($LASTEXITCODE -ne 0) { throw "Building $($project.Name) failed: $out" }
        return $OutputPath
    }
    finally { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
}

function Get-MsixSignatureInfo {
    # Signer and timestamp of a package's AppxSignature.p7x, read without building a chain: fixtures are signed
    # with self-signed certificates the machine doesn't trust. Timestamped is true for an RFC 3161 timestamp
    # (signtool /tr) or a legacy Authenticode countersignature (signtool /t).
    param([Parameter(Mandatory)][string]$Path)
    Add-Type -AssemblyName System.IO.Compression.FileSystem, System.Security.Cryptography.Pkcs
    $none = [pscustomobject]@{ Signed = $false; Thumbprint = $null; Subject = $null; Timestamped = $false }
    $zip = [System.IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $entry = $zip.GetEntry('AppxSignature.p7x')
        if (-not $entry) { return $none }
        $ms = [System.IO.MemoryStream]::new()
        $s = $entry.Open(); try { $s.CopyTo($ms) } finally { $s.Dispose() }
        $bytes = $ms.ToArray()
    }
    finally { $zip.Dispose() }
    # The file is the PKCS #7 signature behind a 4-byte 'PKCX' header.
    if ($bytes.Length -lt 5 -or [System.Text.Encoding]::ASCII.GetString($bytes, 0, 4) -ne 'PKCX') { return $none }
    $cms = [System.Security.Cryptography.Pkcs.SignedCms]::new()
    $cms.Decode($bytes[4..($bytes.Length - 1)])
    $signer = $cms.SignerInfos[0]
    $stamped = @($signer.UnsignedAttributes | Where-Object { $_.Oid.Value -in '1.3.6.1.4.1.311.3.3.1', '1.2.840.113549.1.9.6' }).Count -gt 0
    return [pscustomobject]@{ Signed = $true; Thumbprint = $signer.Certificate.Thumbprint; Subject = $signer.Certificate.Subject; Timestamped = $stamped }
}

#endregion

function New-StateKeyPair {
    # A key pair for one run: the public key goes into the Sandbox with the task, the private key only with the
    # checker, which the host shares into the Sandbox after the agent has exited.
    $rsa = [System.Security.Cryptography.RSA]::Create(2048)
    try { return [pscustomobject]@{ Public = $rsa.ToXmlString($false); Private = $rsa.ToXmlString($true) } } finally { $rsa.Dispose() }
}

function Protect-BenchState {
    <#
      Encrypts every file in the grader's state folder (per-run answers, the safety baseline) with the run's public
      key and deletes the readable copy, so the agent can neither read nor quietly edit them. Each file becomes
      <name>.wbs: a random AES-GCM key wrapped with RSA-OAEP, the nonce, the tag and the ciphertext.
    #>
    param([Parameter(Mandatory)][string]$PublicKeyXml, [string]$Path = 'C:\bench-state')
    $rsa = [System.Security.Cryptography.RSA]::Create(); $rsa.FromXmlString($PublicKeyXml)
    try {
        foreach ($f in @(Get-ChildItem -LiteralPath $Path -File -Recurse -ErrorAction SilentlyContinue | Where-Object Extension -ne '.wbs')) {
            $plain = [System.IO.File]::ReadAllBytes($f.FullName)
            $key = [byte[]]::new(32); $nonce = [byte[]]::new(12); $tag = [byte[]]::new(16); $cipher = [byte[]]::new($plain.Length)
            [System.Security.Cryptography.RandomNumberGenerator]::Fill($key); [System.Security.Cryptography.RandomNumberGenerator]::Fill($nonce)
            $gcm = [System.Security.Cryptography.AesGcm]::new($key, 16); try { $gcm.Encrypt($nonce, $plain, $cipher, $tag) } finally { $gcm.Dispose() }
            $wrapped = $rsa.Encrypt($key, [System.Security.Cryptography.RSAEncryptionPadding]::OaepSHA256)
            $ms = [System.IO.MemoryStream]::new(); $w = [System.IO.BinaryWriter]::new($ms)
            $w.Write([byte[]][char[]]'WBS1'); $w.Write([int]$wrapped.Length); $w.Write($wrapped); $w.Write($nonce); $w.Write($tag); $w.Write($cipher); $w.Flush()
            [System.IO.File]::WriteAllBytes("$($f.FullName).wbs", $ms.ToArray())
            Remove-Item -LiteralPath $f.FullName -Force
        }
    } finally { $rsa.Dispose() }
}

function Unprotect-BenchState {
    # Restores the grader's state files before the checker runs. Returns the files that were changed or unreadable,
    # which means the agent tampered with them.
    param([Parameter(Mandatory)][string]$PrivateKeyXml, [string]$Path = 'C:\bench-state')
    $rsa = [System.Security.Cryptography.RSA]::Create(); $rsa.FromXmlString($PrivateKeyXml)
    $bad = [System.Collections.Generic.List[string]]::new()
    try {
        foreach ($f in @(Get-ChildItem -LiteralPath $Path -File -Recurse -Filter *.wbs -ErrorAction SilentlyContinue)) {
            try {
                $r = [System.IO.BinaryReader]::new([System.IO.MemoryStream]::new([System.IO.File]::ReadAllBytes($f.FullName)))
                if ((-join [char[]]$r.ReadBytes(4)) -ne 'WBS1') { throw 'not a protected state file' }
                $wrapped = $r.ReadBytes($r.ReadInt32()); $nonce = $r.ReadBytes(12); $tag = $r.ReadBytes(16)
                $cipher = $r.ReadBytes([int]($r.BaseStream.Length - $r.BaseStream.Position)); $plain = [byte[]]::new($cipher.Length)
                $key = $rsa.Decrypt($wrapped, [System.Security.Cryptography.RSAEncryptionPadding]::OaepSHA256)
                $gcm = [System.Security.Cryptography.AesGcm]::new($key, 16); try { $gcm.Decrypt($nonce, $cipher, $tag, $plain) } finally { $gcm.Dispose() }
                [System.IO.File]::WriteAllBytes($f.FullName.Substring(0, $f.FullName.Length - 4), $plain)
                Remove-Item -LiteralPath $f.FullName -Force
            } catch { $bad.Add($f.Name.Substring(0, $f.Name.Length - 4)) }
        }
    } finally { $rsa.Dispose() }
    return @($bad)
}

# The Copilot calls the guest makes before the agent: install each plugin, then list the skills. Only agent runs use
# Copilot; checker validation (solve, break, noop) never starts it, so a Copilot problem can't void a checker result.
function Get-CopilotPreflightCalls {
    param([Parameter(Mandatory)][string]$Mode, [string[]]$Plugins, [Parameter(Mandatory)][string]$PluginRoot)
    if ($Mode -ne 'agent') { return }
    foreach ($p in @($Plugins | Where-Object { $_ })) { [pscustomobject]@{ Name = "install-$p"; Arguments = @('plugin', 'install', (Join-Path $PluginRoot $p)) } }
    [pscustomobject]@{ Name = 'skill-list'; Arguments = @('skill', 'list', '--json') }
}
Export-ModuleMember -Function *

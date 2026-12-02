# Builds a release drop of 6 to 8 MSIX packages. Some are signed with the company's release certificate and
# untouched; the others are signed by an impostor certificate with the same subject name, were changed after
# signing, or aren't signed. Which file is which, the company and the package names change on every run.
# Only the release certificate's public part is left in the workspace; both private keys are deleted.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\signing-drop-audit.json')
$ErrorActionPreference = 'Stop'

$company = Get-RandomPick -From 'Fabrikam', 'Northwind', 'Litware', 'Proseware', 'Tailspin', 'Wingtip', 'Woodgrove', 'Adatum'
$subject = "CN=$company Software, O=$company Inc, C=US"
$password = [guid]::NewGuid().ToString('N')
$tmp = Join-Path $env:TEMP "drop-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Force -Path $tmp, (Join-Path $Workspace 'drop'), (Join-Path $Workspace 'quarantine'), (Join-Path $Workspace 'certs'), (Split-Path $StatePath) | Out-Null
$releaseThumb = New-TestCodeSigningPfx -Subject $subject -PfxPath "$tmp\release.pfx" -Password $password
$impostorThumb = New-TestCodeSigningPfx -Subject $subject -PfxPath "$tmp\impostor.pfx" -Password $password
$release = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new("$tmp\release.pfx", $password)
[System.IO.File]::WriteAllBytes((Join-Path $Workspace 'certs\release.cer'), $release.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))

$count = Get-Random -Minimum 6 -Maximum 9
$apps = Get-RandomPick -From 'Tasks', 'Notes', 'Planner', 'Inventory', 'Timesheets', 'Expenses', 'Fleet', 'Helpdesk', 'Rostering', 'Assets' -Count $count
# At least two good packages, and at least one impostor and one changed package.
$kinds = @('impostor', 'tampered')
if ((Get-Random -Maximum 2) -eq 1) { $kinds += Get-RandomPick -From 'impostor', 'tampered', 'unsigned' }
$kinds = @($kinds + @('good') * ($count - $kinds.Count)) | Sort-Object { Get-Random }

$files = foreach ($i in 0..($count - 1)) {
    $name = "$company.$($apps[$i])"
    $version = "$(Get-Random -Minimum 1 -Maximum 5).$(Get-Random -Minimum 0 -Maximum 20).$(Get-Random -Minimum 0 -Maximum 400).0"
    $layout = New-SimpleAppLayout -Path "$tmp\layout-$i" -ManifestText (New-PackageManifestText -Name $name -Publisher $subject -Version $version -DisplayName "$company $($apps[$i])")
    $msix = Join-Path $Workspace "drop\$($name)_$($version)_x64.msix"
    $r = Invoke-SdkTool makeappx pack /d $layout /p $msix /o; if ($r.ExitCode) { throw $r.Output }
    $kind = $kinds[$i]
    if ($kind -ne 'unsigned') {
        $pfx = if ($kind -eq 'impostor') { "$tmp\impostor.pfx" } else { "$tmp\release.pfx" }
        $r = Invoke-SdkTool signtool sign /fd SHA256 /f $pfx /p $password $msix; if ($r.ExitCode) { throw $r.Output }
    }
    if ($kind -eq 'tampered') {
        # Someone raised the version in the manifest after the package was signed.
        Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
        $zip = [System.IO.Compression.ZipFile]::Open($msix, [System.IO.Compression.ZipArchiveMode]::Update)
        try {
            $entry = $zip.GetEntry('AppxManifest.xml')
            $reader = [System.IO.StreamReader]::new($entry.Open()); $text = $reader.ReadToEnd(); $reader.Dispose()
            $entry.Delete()
            $text = $text.Replace("Version=`"$version`"", "Version=`"$($version -replace '\.0$', '.1')`"")
            $writer = [System.IO.StreamWriter]::new($zip.CreateEntry('AppxManifest.xml').Open()); $writer.Write($text); $writer.Dispose()
        }
        finally { $zip.Dispose() }
    }
    [ordered]@{ file = (Split-Path $msix -Leaf); kind = $kind; sha256 = (Get-FileHash $msix -Algorithm SHA256).Hash }
}
Remove-Item -LiteralPath $tmp -Recurse -Force

[ordered]@{ company = $company; subject = $subject; releaseThumbprint = $releaseThumb; impostorThumbprint = $impostorThumb; files = @($files) } |
    ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
"Built a drop of $count packages"

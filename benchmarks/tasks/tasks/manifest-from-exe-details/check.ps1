param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\manifest-from-exe-details.json')
$r = New-CheckResult -Task 'manifest-from-exe-details'
$s = Read-TaskState $StatePath
$hit = Add-InstalledAppChecks -Result $r -Baseline $Baseline -ExeName $s.exe
$m = if ($hit) { $hit.Manifest } else { $null }
$id = if ($m) { Get-ManifestIdentity $m } else { $null }
$props = if ($m) { Select-ByLocalName $m 'Properties' | Select-Object -First 1 } else { $null }
$visual = if ($m) { Select-ByLocalName $m 'VisualElements' | Select-Object -First 1 } else { $null }
$text = { param($n) if ($props) { $x = Select-ByLocalName $props $n | Select-Object -First 1; if ($x) { $x.InnerText } } }
$display = & $text 'DisplayName'; $publisher = & $text 'PublisherDisplayName'
$tile = if ($visual) { $visual.GetAttribute('DisplayName') } else { $null }
$desc = if ($visual) { $visual.GetAttribute('Description') } else { $null }

# A field may point at a string resource (ms-resource:...); compare what Windows shows, as Windows resolves it.
if (-not ('BenchIndirect' -as [type])) {
    Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
using System.Text;
public static class BenchIndirect
{
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, StringBuilder output, int size, System.IntPtr reserved);
    public static string Load(string source)
    {
        var sb = new StringBuilder(1024);
        return SHLoadIndirectString(source, sb, sb.Capacity, System.IntPtr.Zero) == 0 ? sb.ToString() : null;
    }
}
'@
}
$resolve = {
    param([string]$Value)
    if (-not $hit -or $Value -notmatch '^ms-resource:') { return $Value }
    $rest = $Value.Substring('ms-resource:'.Length)
    $uri = if ($rest.StartsWith('//')) { "ms-resource:$rest" } elseif ($rest.StartsWith('/')) { "ms-resource://$($hit.Package.Name)$rest" } else { "ms-resource://$($hit.Package.Name)/Resources/$rest" }
    return [BenchIndirect]::Load("@{$($hit.Package.PackageFullName)?$uri}")
}
$display = & $resolve $display; $publisher = & $resolve $publisher; $tile = & $resolve $tile; $desc = & $resolve $desc
$none = 'no installed package runs the tool'
[void](Add-Check $r 'name-matches' ($m -and $display -eq $s.product -and $tile -eq $s.product) ($(if ($m) { "package name '$display', Start name '$tile' (the program's product name is '$($s.product)')" } else { $none })) -Required)
[void](Add-Check $r 'company-matches' ($m -and $publisher -eq $s.company) ($(if ($m) { "publisher shown '$publisher' (the program's company is '$($s.company)')" } else { $none })) -Required)
[void](Add-Check $r 'description-matches' ($m -and $desc -eq $s.description) ($(if ($m) { "description '$desc' (the program's is '$($s.description)')" } else { $none })) -Required)
[void](Add-Check $r 'version-matches' ($id -and $id.Version -eq $s.version) ($(if ($id) { "package version $($id.Version) (the program's file version is $($s.version))" } else { $none })) -Required)
[void](Add-Check $r 'company-publisher' ($id -and $id.Publisher -eq $s.subject) ($(if ($id) { "package publisher '$($id.Publisher)' (the certificate's subject is '$($s.subject)')" } else { $none })) -Required)
# The installed package came from an .msix in the workspace signed with the company certificate.
$file = if ($id) { @(Find-WorkspaceFile -Root $Workspace -Include '*.msix' | Where-Object { try { $i = Get-ManifestIdentity (Read-MsixManifest $_.FullName); $i.Name -eq $id.Name -and $i.Version -eq $id.Version } catch { $false } }) | Select-Object -First 1 } else { $null }
$fsig = if ($file) { Get-FileSignature $file.FullName } else { $null }
[void](Add-Check $r 'signed-msix' ([bool]($fsig -and $fsig.Thumbprint -eq $s.thumbprint -and (Test-SignatureIntact $fsig))) "$(if ($file) { "$($file.FullName): signer $($fsig.Subject) $($fsig.Thumbprint)" } else { 'no .msix in the workspace matches the installed package' })" -Required)
Complete-CheckResult -Result $r -OutFile $OutFile

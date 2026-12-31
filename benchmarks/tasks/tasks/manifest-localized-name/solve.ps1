# Reference solution: put the name in a string resource per language, point the manifest at it, declare the
# languages, and build the resource index with makepri (the folder and .resw indexers), then pack, sign, trust
# the certificate and install.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
$names = @{}
foreach ($line in Get-Content .\localization\app-name.txt) {
    if ($line -match '^English[^:]*:\s*(.+)$') { $names['en-US'] = $Matches[1].Trim() }
    if ($line -match '^German:\s*(.+)$') { $names['de-DE'] = $Matches[1].Trim() }
    if ($line -match '^French:\s*(.+)$') { $names['fr-FR'] = $Matches[1].Trim() }
}
foreach ($lang in $names.Keys) {
    New-Item -ItemType Directory -Force ".\layout\Strings\$lang" | Out-Null
    $value = [System.Security.SecurityElement]::Escape($names[$lang])
    @"
<?xml version="1.0" encoding="utf-8"?>
<root>
  <resheader name="resmimetype"><value>text/microsoft-resx</value></resheader>
  <resheader name="version"><value>2.0</value></resheader>
  <resheader name="reader"><value>System.Resources.ResXResourceReader, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value></resheader>
  <resheader name="writer"><value>System.Resources.ResXResourceWriter, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value></resheader>
  <data name="AppDisplayName" xml:space="preserve"><value>$value</value></data>
</root>
"@ | Set-Content ".\layout\Strings\$lang\Resources.resw" -Encoding utf8NoBOM
}
[xml]$m = Get-Content .\layout\AppxManifest.xml
$ns = @{ f = 'http://schemas.microsoft.com/appx/manifest/foundation/windows10'; uap = 'http://schemas.microsoft.com/appx/manifest/uap/windows10' }
(Select-Xml -Xml $m -XPath '/f:Package/f:Properties/f:DisplayName' -Namespace $ns).Node.InnerText = 'ms-resource:AppDisplayName'
(Select-Xml -Xml $m -XPath '//uap:VisualElements' -Namespace $ns).Node.SetAttribute('DisplayName', 'ms-resource:AppDisplayName')
$resources = (Select-Xml -Xml $m -XPath '/f:Package/f:Resources' -Namespace $ns).Node
$resources.RemoveAll()
foreach ($lang in 'en-us', 'de-de', 'fr-fr') { $e = $m.CreateElement('Resource', $ns.f); $e.SetAttribute('Language', $lang); [void]$resources.AppendChild($e) }
$m.Save((Resolve-Path .\layout\AppxManifest.xml).Path)

# One resource index with every language in it (no per-language resource packs).
@'
<?xml version="1.0" encoding="utf-8"?>
<resources targetOsVersion="10.0.0" majorVersion="1">
  <index root="\" startIndexAt="\">
    <default>
      <qualifier name="Language" value="en-US" />
      <qualifier name="Contrast" value="standard" />
      <qualifier name="Scale" value="100" />
      <qualifier name="HomeRegion" value="001" />
      <qualifier name="TargetSize" value="256" />
      <qualifier name="LayoutDirection" value="LTR" />
      <qualifier name="Theme" value="dark" />
      <qualifier name="AlternateForm" value="" />
      <qualifier name="DXFeatureLevel" value="DX9" />
      <qualifier name="Configuration" value="" />
      <qualifier name="DeviceFamily" value="Universal" />
      <qualifier name="Custom" value="" />
    </default>
    <indexer-config type="folder" foldernameAsQualifier="true" filenameAsQualifier="true" qualifierDelimiter="." />
    <indexer-config type="resw" convertDotsToSlashes="true" initialPath="" />
    <indexer-config type="PRI" />
  </index>
</resources>
'@ | Set-Content .\priconfig.xml -Encoding utf8NoBOM
winapp tool makepri new /pr .\layout /cf .\priconfig.xml /mn .\layout\AppxManifest.xml /of .\layout\resources.pri /o 2>&1 | Write-Host
winapp tool makeappx pack /d .\layout /p .\dist\Contoso.Notes.msix /o 2>&1 | Write-Host
$password = (Get-Content .\certs\password.txt -Raw).Trim()
winapp sign .\dist\Contoso.Notes.msix .\certs\contoso-notes.pfx --password $password 2>&1 | Write-Host
winapp cert install .\certs\contoso-notes.pfx --password $password 2>&1 | Write-Host
powershell -NoProfile -Command "Add-AppxPackage -Path '$((Resolve-Path .\dist\Contoso.Notes.msix).Path)'"

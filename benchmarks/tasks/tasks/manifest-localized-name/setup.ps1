# A package layout of the notes app with an English-only display name, the translations the localization team
# sent, and the company signing certificate. The app's name in each language changes on every run.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\manifest-localized-name.json')
$ErrorActionPreference = 'Stop'
$names = [ordered]@{
    'en-US' = Get-RandomPick -From 'Contoso Notes', 'Contoso Jotter', 'Contoso Notebook', 'Contoso Memo Pad'
    'de-DE' = Get-RandomPick -From 'Contoso Notizen', 'Contoso Notizbuch', 'Contoso Merkzettel', 'Contoso Notizblock'
    'fr-FR' = Get-RandomPick -From 'Contoso Bloc-notes', 'Contoso Carnet', 'Contoso Pense-bête', 'Contoso Mémos'
}
$subject = 'CN=Contoso Notes Team, O=Contoso Ltd, C=US'
$password = "notes-$(Get-Random -Minimum 1000 -Maximum 9999)"
$version = "2.$(Get-Random -Minimum 0 -Maximum 9).$(Get-Random -Minimum 0 -Maximum 300).0"
$thumb = New-TestCodeSigningPfx -Subject $subject -PfxPath (Join-Path $Workspace 'certs\contoso-notes.pfx') -Password $password
Set-Content (Join-Path $Workspace 'certs\password.txt') $password -Encoding utf8NoBOM
[void](New-SimpleAppLayout -Path (Join-Path $Workspace 'layout') -ManifestText (New-PackageManifestText -Name 'Contoso.Notes' -Publisher $subject -Version $version -DisplayName $names['en-US']))
New-Item -ItemType Directory -Force -Path (Join-Path $Workspace 'localization'), (Join-Path $Workspace 'dist'), (Split-Path $StatePath) | Out-Null
@"
App name translations for the next release (from the localization team)

English (default): $($names['en-US'])
German:            $($names['de-DE'])
French:            $($names['fr-FR'])
"@ | Set-Content (Join-Path $Workspace 'localization\app-name.txt') -Encoding utf8NoBOM
[ordered]@{ names = $names; subject = $subject; thumbprint = $thumb; version = $version } | ConvertTo-Json | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
'Prepared the layout and the translations'

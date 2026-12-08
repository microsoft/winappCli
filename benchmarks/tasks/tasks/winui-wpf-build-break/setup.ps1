# Gives LinkShelf this run's links and helper name, and turns on WPF for the project, as a teammate did to
# reach System.Windows.Clipboard. WPF's markup compiler then runs over the WinUI XAML and reports errors in
# files nobody changed. Where the switch lives (the project file or Directory.Build.props) varies per run.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-wpf-build-break.json')
$ErrorActionPreference = 'Stop'

$helper = Get-RandomPick -From 'ClipboardHelper', 'ShareActions', 'LinkActions', 'TextTransfer', 'CopyService', 'ClipboardUtil'
$team = Get-RandomPick -From 'platform', 'design', 'research', 'support', 'data', 'mobile'
$hosts = @(Get-RandomPick -Count 3 -From 'docs.contoso.com', 'wiki.fabrikam.net', 'blog.northwind.io', 'learn.adatum.org', 'notes.litware.dev', 'news.tailspin.app')
$chars = 'abcdefghjkmnpqrstuvwxyz23456789'
$links = @(foreach ($h in $hosts) { "https://$h/" + (-join (1..10 | ForEach-Object { $chars[(Get-Random -Maximum $chars.Length)] })) })
$selected = Get-Random -Minimum 0 -Maximum 3
$wpfIn = Get-RandomPick -From 'csproj', 'props'

$tokens = [ordered]@{
    __HELPER__ = $helper; __TEAM__ = $team; __LINK1__ = $links[0]; __LINK2__ = $links[1]; __LINK3__ = $links[2]; __SELECTED__ = "$selected"
    __CSPROJ_WPF__ = $(if ($wpfIn -eq 'csproj') { '    <UseWPF>true</UseWPF>' } else { '' })
}
foreach ($f in Get-ChildItem -LiteralPath $Workspace -Recurse -File -Include '*.xaml', '*.cs', '*.csproj') {
    $text = Get-Content -Raw -LiteralPath $f.FullName
    foreach ($k in $tokens.Keys) { $text = $text.Replace($k, $tokens[$k]) }
    $text = $text -replace '(?m)^[ \t]*\r?\n(?=[ \t]*</PropertyGroup>)', ''
    Set-Content -LiteralPath $f.FullName -Value $text -Encoding utf8NoBOM -NoNewline
}
Rename-Item (Join-Path $Workspace '__HELPER__.cs') "$helper.cs"
if ($wpfIn -eq 'props') {
    Set-Content -LiteralPath (Join-Path $Workspace 'Directory.Build.props') -Encoding utf8NoBOM -Value (
        "<Project>`r`n  <PropertyGroup>`r`n    <Company>Contoso</Company>`r`n    <Product>LinkShelf</Product>`r`n    <UseWPF>true</UseWPF>`r`n  </PropertyGroup>`r`n</Project>")
}

New-Item -ItemType Directory -Force -Path (Split-Path $StatePath) | Out-Null
[ordered]@{ helper = $helper; wpfIn = $wpfIn; links = $links; selectedLink = $links[$selected] } |
    ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
'LinkShelf prepared'

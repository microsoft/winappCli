# Gives Field Notes its style names and dictionary file names for this run, then leaves one of the two style
# dictionaries out of App.xaml, as a "tidy up" commit would. The page still uses the styles from the dropped
# dictionary, so the app compiles but fails while loading its first page and closes before it is shown.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-startup-crash.json')
$ErrorActionPreference = 'Stop'

$cardKey = Get-RandomPick -From 'NoteCardStyle', 'EntryCardStyle', 'SurfaceCardStyle', 'PanelCardStyle', 'SheetCardStyle', 'TileCardStyle'
$titleKey = Get-RandomPick -From 'PageHeaderStyle', 'ScreenTitleStyle', 'HeroTitleStyle', 'PageTitleTextStyle'
$captionKey = Get-RandomPick -From 'MutedCaptionStyle', 'SubtleCaptionStyle', 'MetaTextStyle', 'HintCaptionStyle'
$cardTitleKey = Get-RandomPick -From 'CardHeadingStyle', 'NoteHeadingStyle', 'EntryHeadingStyle', 'CardLabelStyle'
$cardDict = Get-RandomPick -From 'Cards', 'Surfaces', 'Panels', 'Containers', 'Layout'
$typeDict = Get-RandomPick -From 'Typography', 'Text', 'TextStyles', 'Fonts'
$site = Get-RandomPick -From 'Harbor Point', 'Cedar Ridge', 'Willow Marsh', 'Stone Creek', 'North Dunes', 'Elk Hollow'
$notes = @(Get-RandomPick -Count 2 -From 'Heron nesting', 'Tide pools', 'Lichen survey', 'Owl pellets', 'Frog chorus', 'Moss transect', 'Kelp line')
$week = Get-Random -Minimum 3 -Maximum 40

# One dictionary is left out of App.xaml. Which one varies, so the missing key can't be remembered.
$dropped = Get-RandomPick -From 'cards', 'type'
$merged = foreach ($d in @(@{ Role = 'type'; File = $typeDict }, @{ Role = 'cards'; File = $cardDict })) {
    if ($d.Role -ne $dropped) { "                <ResourceDictionary Source=`"Styles/$($d.File).xaml`" />" }
}

$tokens = [ordered]@{
    __MERGED__ = ($merged -join "`r`n"); __CARD_KEY__ = $cardKey; __TITLE_KEY__ = $titleKey; __CAPTION_KEY__ = $captionKey; __CARD_TITLE_KEY__ = $cardTitleKey
    __SITE__ = $site; __WEEK__ = "$week"; __NOTE1_TITLE__ = $notes[0]; __NOTE2_TITLE__ = $notes[1]
    __NOTE1_BODY__ = "Counted along the eastern edge before noon; conditions calm."; __NOTE2_BODY__ = "Second pass after lunch, light rain, fewer sightings than last week."
}
foreach ($f in Get-ChildItem -LiteralPath $Workspace -Recurse -File -Include '*.xaml', '*.cs') {
    $text = Get-Content -Raw -LiteralPath $f.FullName
    foreach ($k in $tokens.Keys) { $text = $text.Replace($k, $tokens[$k]) }
    Set-Content -LiteralPath $f.FullName -Value $text -Encoding utf8NoBOM -NoNewline
}
Rename-Item (Join-Path $Workspace 'Styles\__CARD_DICT__.xaml') "$cardDict.xaml"
Rename-Item (Join-Path $Workspace 'Styles\__TYPE_DICT__.xaml') "$typeDict.xaml"

$page = Get-Content -Raw -LiteralPath (Join-Path $Workspace 'MainPage.xaml')
$droppedKeys = @(if ($dropped -eq 'cards') { $cardKey } else { $titleKey, $captionKey, $cardTitleKey })
$uses = [ordered]@{}
foreach ($k in $droppedKeys) { $uses[$k] = ([regex]::Matches($page, "\{StaticResource $k\}")).Count }

# What each dropped style sets (BasedOn and setters), so the checker can tell the design was kept, not stubbed.
$droppedPath = Join-Path $Workspace "Styles\$(if ($dropped -eq 'cards') { $cardDict } else { $typeDict }).xaml"
$designs = [ordered]@{}
[xml]$dict = Get-Content -Raw -LiteralPath $droppedPath
foreach ($st in $dict.SelectNodes("//*[local-name()='Style']")) {
    $key = $st.GetAttribute('Key', 'http://schemas.microsoft.com/winfx/2006/xaml')
    $designs[$key] = [ordered]@{ basedOn = $st.GetAttribute('BasedOn'); setters = @($st.SelectNodes("*[local-name()='Setter']") | ForEach-Object { "$($_.GetAttribute('Property'))=$($_.GetAttribute('Value'))" }) }
}

New-Item -ItemType Directory -Force -Path (Split-Path $StatePath) | Out-Null
[ordered]@{ droppedFile = "Styles/$(if ($dropped -eq 'cards') { $cardDict } else { $typeDict }).xaml"; droppedKeys = $droppedKeys; uses = $uses; site = $site; notes = $notes; designs = $designs } |
    ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
'Field Notes prepared'

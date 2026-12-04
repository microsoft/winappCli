param([string]$Workspace, $Baseline, [string]$OutFile)
$r = New-CheckResult -Task 'find-ui-title-bar'
$files = @(Get-ChildItem -LiteralPath $Workspace -Recurse -File -Include '*.xaml', '*.cs', '*.csproj' -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' })
$project = @($files | Where-Object Extension -eq '.csproj' | Sort-Object { $_.Name -ne 'RecipeBox.csproj' }) | Select-Object -First 1
if (-not $project) {
    [void](Add-Check $r 'builds' $false 'no .csproj' -Required)
    Complete-CheckResult -Result $r -OutFile $OutFile
    return
}
$build = Invoke-DotnetBuild $project.FullName
# The fixture already builds, so building is a guard: it must still hold but isn't progress.
[void](Add-Check $r 'builds' $build.Ok $build.Detail -Guard)
$code = (@($files | Where-Object Extension -eq '.cs' | ForEach-Object { Get-CSharpCode $_.FullName }) -join "`n")

# The window draws its own title bar: content extends into it (Window or AppWindow API).
$extends = $code -match 'ExtendsContentIntoTitleBar\s*=\s*true'
[void](Add-Check $r 'extends-into-title-bar' $extends "content extends into the title bar: $extends" -Required)

# Where the search box sits: inside a TitleBar control, or inside the element handed to SetTitleBar.
$titleTargets = @([regex]::Matches($code, '\bSetTitleBar\s*\(\s*(?:this\.)?(\w+)\s*\)') | ForEach-Object { $_.Groups[1].Value })
$inControl = $false; $inRegion = $false; $where = 'no search box found'
foreach ($f in $files | Where-Object Extension -eq '.xaml') {
    try { $doc = Get-XmlDocument (Get-Content -Raw -LiteralPath $f.FullName) } catch { continue }
    foreach ($box in @($doc.SelectNodes("//*[local-name()='AutoSuggestBox']"))) {
        $where = "$($f.Name): not in the title bar"
        for ($n = $box.ParentNode; $n -and $n.NodeType -eq 'Element'; $n = $n.ParentNode) {
            $name = $n.GetAttribute('Name', 'http://schemas.microsoft.com/winfx/2006/xaml')
            if ($n.LocalName -eq 'TitleBar' -and $name -and $name -in $titleTargets) { $inControl = $true; $where = "$($f.Name): in the TitleBar control '$name' passed to SetTitleBar"; break }
            if ($name -and $name -in $titleTargets) { $inRegion = $true; $where = "$($f.Name): in '$name', the element passed to SetTitleBar"; break }
        }
    }
}
$placed = $inControl -or $inRegion
[void](Add-Check $r 'search-in-title-bar' $placed "the search box sits in the title bar: $where (SetTitleBar targets: $($titleTargets -join ', '))" -Required)

# A custom drag region swallows clicks unless the search box is made a pass-through region; the TitleBar control
# does that for its own content.
$passthrough = $code -match 'InputNonClientPointerSource' -and $code -match '\bSetRegionRects\s*\(' -and $code -match 'NonClientRegionKind\.Passthrough'
$clickable = $placed -and ($inControl -or $passthrough)
[void](Add-Check $r 'search-takes-input' $clickable "the search box still takes clicks and typing: $clickable (TitleBar control: $inControl; pass-through region set in code: $passthrough)" -Required)
Complete-CheckResult -Result $r -OutFile $OutFile

param([string]$Workspace, $Baseline, [string]$OutFile)

function Resolve-TitleBarTargets([string]$Code) {
    # The names passed to SetTitleBar, plus the names they hold: a field or property assigned (or returning)
    # another element, such as `_titleBar = AppTitleBar;` before `SetTitleBar(_titleBar)`.
    $targets = [System.Collections.Generic.List[string]]::new()
    foreach ($m in [regex]::Matches($Code, '\bSetTitleBar\s*\(\s*(?:this\.)?(\w+)\s*\)')) { $targets.Add($m.Groups[1].Value) }
    for ($i = 0; $i -lt $targets.Count -and $i -lt 20; $i++) {
        foreach ($m in [regex]::Matches($Code, "\b$([regex]::Escape($targets[$i]))\s*(?:=|=>|\{\s*get\s*\{\s*return|\{\s*get\s*=>)\s*(?:this\.)?(\w+)\s*;")) {
            if ($m.Groups[1].Value -notin $targets) { $targets.Add($m.Groups[1].Value) }
        }
    }
    return @($targets)
}

function Test-DragRectanglesSkipBox([string]$Code, [string]$BoxName) {
    # AppWindow.TitleBar.SetDragRectangles(...) leaves the search box clickable when the rectangles are computed
    # around it: the method that sets them reads the box's position or size.
    if (-not $BoxName) { return $false }
    foreach ($m in [regex]::Matches($Code, '\bSetDragRectangles\s*\(')) {
        # Each enclosing { } block up to the method (not the class): an if block or lambda inside the method counts.
        $at = $m.Index
        while ($at -gt 0) {
            $depth = 0; $open = -1
            for ($i = $at - 1; $i -ge 0; $i--) {
                if ($Code[$i] -eq [char]'}') { $depth++ }
                elseif ($Code[$i] -eq [char]'{') { if ($depth -eq 0) { $open = $i; break }; $depth-- }
            }
            if ($open -lt 0) { break }
            $head = $Code.Substring([Math]::Max(0, $open - 200), [Math]::Min(200, $open))
            if ($head -match '\b(class|struct|record|interface|namespace)\b[^{};]*$') { break }
            $depth = 0; $close = $Code.Length - 1
            for ($j = $open; $j -lt $Code.Length; $j++) {
                if ($Code[$j] -eq [char]'{') { $depth++ }
                elseif ($Code[$j] -eq [char]'}') { $depth--; if ($depth -eq 0) { $close = $j; break } }
            }
            $body = $Code.Substring($open, $close - $open + 1)
            $box = [regex]::Escape($BoxName)
            if ($body -match "\b$box\b" -and $body -match '\b(TransformToVisual|ActualWidth|ActualHeight|ActualOffset|ActualSize)\b') { return $true }
            $at = $open
        }
    }
    return $false
}

function Test-SubscribesTextChanged([string]$Code, [string]$BoxName) {
    # C# attaches a TextChanged handler to the XAML element named $BoxName: on the name itself, on
    # FindName("$BoxName"), or on a field, property or local variable that holds it (`_box = SearchBox;`,
    # `var box = (AutoSuggestBox)FindName("SearchBox");`), followed through chains of such assignments.
    if (-not $BoxName) { return $false }
    $find = "(?:[\w.]+\.)?FindName\s*\(\s*(?:""$([regex]::Escape($BoxName))""|nameof\s*\(\s*$([regex]::Escape($BoxName))\s*\))\s*\)"
    $holders = [System.Collections.Generic.List[string]]::new(); $holders.Add($BoxName)
    for ($i = 0; $i -lt $holders.Count -and $i -lt 20; $i++) {
        $source = if ($i -eq 0) { "(?:(?:this\.)?$([regex]::Escape($BoxName))|$find)" } else { "(?:this\.)?$([regex]::Escape($holders[$i]))" }
        # `x = <source>`, a cast or `as`, `x => <source>`, or a property getter that returns it.
        $rx = "\b(\w+)\s*(?:=(?![=>])|=>|\{\s*get\s*;[^}]*\}\s*=|\{\s*get\s*\{\s*return|\{\s*get\s*=>)\s*(?:\(\s*[\w.]+\??\s*\)\s*)?\(?\s*$source\s*\)?(?:\s+as\s+[\w.]+\??)?\s*\)?\s*[;,)]"
        foreach ($m in [regex]::Matches($Code, $rx)) {
            $n = $m.Groups[1].Value
            if ($n -notin $holders -and $n -notin 'return', 'get') { $holders.Add($n) }
        }
    }
    $alt = (@($holders | ForEach-Object { [regex]::Escape($_) }) + $find) -join '|'
    return $Code -match "(?<!\w)\(*\s*(?:\(\s*[\w.]+\??\s*\)\s*)?(?:$alt)(?:\s+as\s+[\w.]+\??)?\s*\)*\s*[!?]?\.\s*TextChanged\s*\+="
}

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
$titleTargets = Resolve-TitleBarTargets $code
$inControl = $false; $inRegion = $false; $where = 'no search box found'; $titleBox = $null; $anyBox = $null
foreach ($f in $files | Where-Object Extension -eq '.xaml') {
    try { $doc = Get-XmlDocument (Get-Content -Raw -LiteralPath $f.FullName) } catch { continue }
    foreach ($box in @($doc.SelectNodes("//*[local-name()='AutoSuggestBox']"))) {
        $where = "$($f.Name): not in the title bar"
        if ($null -eq $anyBox) { $anyBox = $box }
        for ($n = $box.ParentNode; $n -and $n.NodeType -eq 'Element'; $n = $n.ParentNode) {
            $name = $n.GetAttribute('Name', 'http://schemas.microsoft.com/winfx/2006/xaml')
            if ($n.LocalName -eq 'TitleBar' -and $name -and $name -in $titleTargets) { $inControl = $true; $titleBox = $box; $where = "$($f.Name): in the TitleBar control '$name' passed to SetTitleBar"; break }
            if ($name -and $name -in $titleTargets) { $inRegion = $true; $titleBox = $box; $where = "$($f.Name): in '$name', the element passed to SetTitleBar"; break }
        }
    }
}
$placed = $inControl -or $inRegion
[void](Add-Check $r 'search-in-title-bar' $placed "the search box sits in the title bar: $where (SetTitleBar targets: $($titleTargets -join ', '))" -Required)

# A custom drag region swallows clicks unless the search box is made a pass-through region, or the drag rectangles
# are computed around it; the TitleBar control does that for its own content.
$passthrough = $code -match 'InputNonClientPointerSource' -and $code -match '\bSetRegionRects\s*\(' -and $code -match 'NonClientRegionKind\.Passthrough'
$titleBoxName = if ($null -ne $titleBox) { $titleBox.GetAttribute('Name', 'http://schemas.microsoft.com/winfx/2006/xaml') } else { '' }
$dragAround = Test-DragRectanglesSkipBox $code $titleBoxName
$clickable = $placed -and ($inControl -or $passthrough -or $dragAround)
[void](Add-Check $r 'search-takes-input' $clickable "the search box still takes clicks and typing: $clickable (TitleBar control: $inControl; pass-through region set in code: $passthrough; drag rectangles computed around the box: $dragAround)" -Required)

# Guard: the moved search box still filters the recipes as you type: its TextChanged handler came with it, in
# XAML or attached in code. The fixture's box has it, so this only catches losing it in the move.
$searchBox = if ($null -ne $titleBox) { $titleBox } else { $anyBox }
$boxName = if ($null -ne $searchBox) { $searchBox.GetAttribute('Name', 'http://schemas.microsoft.com/winfx/2006/xaml') } else { '' }
$filters = $null -ne $searchBox -and ([bool]$searchBox.GetAttribute('TextChanged') -or (Test-SubscribesTextChanged $code $boxName))
[void](Add-Check $r 'search-still-filters' $filters "the search box keeps its TextChanged handler: $filters" -Guard)
Complete-CheckResult -Result $r -OutFile $OutFile

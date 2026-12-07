param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\winui-startup-crash.json')
Import-Module (Join-Path (Split-Path (Get-Module TaskCheck).Path) 'WinUICheck.psm1') -Force
$r = New-CheckResult -Task 'winui-startup-crash'
$s = Read-TaskState $StatePath

$project = Find-AppProject -Workspace $Workspace -Name 'FieldNotes'
if (-not $project) {
    [void](Add-Check $r 'builds' $false 'no FieldNotes project in the workspace' -Guard)
    [void](Add-Check $r 'starts' $false 'nothing to start' -Required)
    Complete-CheckResult -Result $r -OutFile $OutFile
    return
}

$run = Start-ProjectApp -Project $project.FullName
# The fixture already builds, so building is a guard.
[void](Add-Check $r 'builds' $run.Build.Ok $run.Build.Detail -Guard)

# Starts: the window stays open and shows the notes page (its title), not an empty window.
$started = $false
$detail = if ($run.App) { $run.App.Detail } else { 'not started: the build failed' }
if ($run.App -and $run.App.Process) {
    $title = Find-UiaElement -ProcessId $run.App.Process.Id -AutomationId 'PageTitle' -TimeoutSeconds 20
    $texts = @(Get-UiaElements -ProcessId $run.App.Process.Id | ForEach-Object Name)
    $notesShown = @(@($s.notes) | Where-Object { $_ -in $texts }).Count -eq @($s.notes).Count
    $alive = Test-AppAlive -App $run.App -Seconds 3
    $started = [bool]$title -and $notesShown -and $alive
    $detail = "$detail; notes page title shown: $([bool]$title); both notes shown: $notesShown; still running 3 s later: $alive"
}
Stop-AppWindow $run.App
[void](Add-Check $r 'starts' $started $detail -Required)

# Guard: the page keeps the look it was designed with. Deleting the style references, or defining an empty style
# under the missing key, would also stop the crash. The checker works out, from the XAML, the look each element of
# the page gets (its built-in base style and its property values, from its Style, an implicit style or its own
# attributes, using only resources in its scope) and counts the elements that look as the dropped styles made them.
function Get-ResourceKey([string]$Text) {
    # '{StaticResource Name}' or '{ThemeResource Name}' -> 'Name'; anything else -> ''.
    if ($Text -match '^\s*\{\s*(StaticResource|ThemeResource)\s+(?:ResourceKey\s*=\s*)?([^\s}]+)\s*\}\s*$') { return $Matches[2] }
    return ''
}
function Get-ResourceOwner($Node) {
    # The element whose resources hold a node: the nearest ancestor that is neither a ResourceDictionary nor a
    # property element such as Page.Resources. $null for a node in a dictionary file.
    $n = $Node.ParentNode
    while ($n -is [System.Xml.XmlElement] -and ($n.LocalName -eq 'ResourceDictionary' -or $n.LocalName.Contains('.'))) { $n = $n.ParentNode }
    if ($n -is [System.Xml.XmlElement]) { return $n }
    return $null
}
function Test-AncestorOrSelf($Ancestor, $Node) {
    for ($n = $Node; $n; $n = $n.ParentNode) { if ($Ancestor.Equals($n)) { return $true } }
    return $false
}
function Get-NodeDepth($Node) { $d = 0; for ($n = $Node; $n; $n = $n.ParentNode) { $d++ }; return $d }
function Resolve-XamlSource([string]$Source, [string]$FromFile, [string]$Root) {
    $rel = ($Source -replace '^ms-appx:///', '' -replace '^/', '') -replace '/', '\'
    foreach ($base in (Split-Path $FromFile), $Root) {
        $p = [System.IO.Path]::GetFullPath((Join-Path $base $rel))
        if (Test-Path -LiteralPath $p) { return $p }
    }
    return $null
}
function ConvertTo-StyleDef($Node) {
    $setters = @{}
    foreach ($st in $Node.SelectNodes("*[local-name()='Setter']")) { $setters[$st.GetAttribute('Property')] = $st.GetAttribute('Value').Trim() }
    [pscustomobject]@{
        Key        = $Node.GetAttribute('Key', 'http://schemas.microsoft.com/winfx/2006/xaml')
        TargetType = $Node.GetAttribute('TargetType') -replace '^.*:', ''
        BasedOn    = Get-ResourceKey $Node.GetAttribute('BasedOn')
        Setters    = $setters
        Node       = $Node
    }
}
function Get-DictionaryStyles([string]$File, [hashtable]$Docs, [string]$Root, [hashtable]$Seen) {
    # The styles a dictionary file (or App.xaml) provides, in lookup order: its own, then its merged dictionaries,
    # the last merged first.
    if (-not $File -or $Seen.ContainsKey($File) -or -not $Docs.ContainsKey($File)) { return @() }
    $Seen[$File] = $true
    $doc = $Docs[$File]
    $own = @($doc.SelectNodes("//*[local-name()='Style']") | ForEach-Object { ConvertTo-StyleDef $_ })
    $refs = @($doc.SelectNodes("//*[local-name()='ResourceDictionary'][@Source]")); [array]::Reverse($refs)
    $merged = @(foreach ($ref in $refs) { Get-DictionaryStyles (Resolve-XamlSource $ref.GetAttribute('Source') $File $Root) $Docs $Root $Seen })
    return @($own) + @($merged)
}
function Get-StylesInScope($Element, [string]$File, [hashtable]$Docs, [string]$Root, [string]$AppFile) {
    # The styles an element of a page can use, nearest first: its own and its ancestors' resources, the
    # dictionaries those merge, then App.xaml's resources.
    $doc = $Element.OwnerDocument
    $inScope = { $o = Get-ResourceOwner $_; $o -and (Test-AncestorOrSelf $o $Element) }
    $local = @($doc.SelectNodes("//*[local-name()='Style']") | Where-Object $inScope | Sort-Object -Stable { -(Get-NodeDepth (Get-ResourceOwner $_)) } | ForEach-Object { ConvertTo-StyleDef $_ })
    $refs = @($doc.SelectNodes("//*[local-name()='ResourceDictionary'][@Source]") | Where-Object $inScope); [array]::Reverse($refs)
    $refs = @($refs | Sort-Object -Stable { -(Get-NodeDepth (Get-ResourceOwner $_)) })
    $seen = @{ $File = $true }
    $merged = @(foreach ($ref in $refs) { Get-DictionaryStyles (Resolve-XamlSource $ref.GetAttribute('Source') $File $Root) $Docs $Root $seen })
    return @($local) + @($merged) + @(Get-DictionaryStyles $AppFile $Docs $Root $seen)
}
function Find-StyleDef([object[]]$Scope, [string]$Key, [string]$TargetType, [object[]]$Exclude = @()) {
    foreach ($d in $Scope) {
        if (@($Exclude | Where-Object { $_.Node.Equals($d.Node) }).Count) { continue }
        if (($Key -and $d.Key -eq $Key) -or (-not $Key -and -not $d.Key -and $d.TargetType -eq $TargetType)) { return $d }
    }
    return $null
}
function Get-ElementLook($Element, [object[]]$Scope) {
    # The element's built-in base style (a key the app doesn't define, or '') and the property values its styles
    # and its own attributes give it.
    $attr = $Element.GetAttribute('Style')
    $def = $null; $base = ''
    if ($attr) { $base = Get-ResourceKey $attr; if ($base) { $def = Find-StyleDef $Scope -Key $base } else { $base = $attr } }
    else { $def = Find-StyleDef $Scope -TargetType $Element.LocalName }
    $chain = @()
    for ($d = $def; $d -and $chain.Count -lt 10) {
        $chain += $d; $base = $d.BasedOn
        $d = if ($base) { Find-StyleDef $Scope -Key $base -Exclude $chain } else { $null }
    }
    $props = @{}
    for ($i = $chain.Count - 1; $i -ge 0; $i--) { foreach ($p in $chain[$i].Setters.Keys) { $props[$p] = $chain[$i].Setters[$p] } }
    foreach ($a in $Element.Attributes) { if (-not $a.NamespaceURI -and -not $a.LocalName.Contains('.')) { $props[$a.LocalName] = $a.Value.Trim() } }
    return [pscustomobject]@{ Base = $base; Props = $props }
}
function ConvertTo-XamlValueKey([string]$Value) {
    # A XAML attribute value as the parser reads it, so equal looks compare equal however they are spelled:
    # '16', '16,16', '16 16' and '16,16,16,16' are the same Thickness (and '8' and '8,8,8,8' the same
    # CornerRadius); '16' and '16.0' the same number; '#112233' and '#FF112233' (or 'Red') the same color;
    # '{ThemeResource ResourceKey=X}' the same reference as '{ThemeResource X}'; keywords ignore case.
    $v = ([string]$Value).Trim()
    if ($v -match '^\{\s*(\w+)\s+(?:ResourceKey\s*=\s*)?([^\s}]+)\s*\}$') { return "{$($Matches[1].ToLowerInvariant()) $($Matches[2])}" }
    if ($v -match '^#([0-9a-fA-F]{3,4}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$') {
        $h = $Matches[1].ToUpperInvariant()
        if ($h.Length -le 4) { $h = -join ($h.ToCharArray() | ForEach-Object { "$_$_" }) }
        if ($h.Length -eq 6) { $h = "FF$h" }
        return "#$h"
    }
    if ($v -match '^[A-Za-z]+$') {
        $named = try { [System.Drawing.Color]::FromName($v) } catch { $null }
        if ($named -and $named.IsKnownColor -and -not $named.IsSystemColor) { return '#{0:X8}' -f $named.ToArgb() }
        return $v.ToLowerInvariant()
    }
    $inv = [System.Globalization.CultureInfo]::InvariantCulture
    $nums = [System.Collections.Generic.List[string]]::new()
    foreach ($part in ($v -split '\s*,\s*|\s+')) {
        $d = 0.0
        if (-not [double]::TryParse($part, [System.Globalization.NumberStyles]::Float, $inv, [ref]$d)) { $nums = $null; break }
        $nums.Add($d.ToString('R', $inv))
    }
    if ($nums -and $nums.Count) {
        # One value means all four sides or corners; two mean left/right and top/bottom.
        $all = switch ($nums.Count) { 1 { @($nums[0]) * 4 } 2 { $nums[0], $nums[1], $nums[0], $nums[1] } default { @($nums) } }
        return $all -join ','
    }
    return ($v -replace '\s+', ' ').ToLowerInvariant()
}
function Test-DesignLook($Look, $Design) {
    if ($Look.Base -ne (Get-ResourceKey $Design.basedOn)) { return $false }
    foreach ($setter in @($Design.setters | Where-Object { $_ })) {
        $p, $v = $setter -split '=', 2
        if (-not $Look.Props.ContainsKey($p) -or (ConvertTo-XamlValueKey $Look.Props[$p]) -cne (ConvertTo-XamlValueKey $v)) { return $false }
    }
    return $true
}
function Get-DesignCounts([string]$Root, $Designs, [string[]]$Keys) {
    # For each design key: how many elements of the app's pages look the way that style made them look.
    $docs = @{}
    foreach ($f in Get-ChildItem -LiteralPath $Root -Recurse -File -Filter '*.xaml' | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }) {
        try { $x = [xml]::new(); $x.Load($f.FullName); $docs[$f.FullName] = $x } catch { }
    }
    $app = @($docs.Keys | Where-Object { $docs[$_].DocumentElement.LocalName -eq 'Application' }) | Select-Object -First 1
    $counts = @{}; foreach ($k in $Keys) { $counts[$k] = 0 }
    foreach ($file in @($docs.Keys | Where-Object { $docs[$_].DocumentElement.LocalName -notin 'Application', 'ResourceDictionary' })) {
        foreach ($e in $docs[$file].SelectNodes("//*[not(contains(local-name(), '.'))][not(ancestor::*[contains(local-name(), '.Resources')])]")) {
            $look = Get-ElementLook $e (Get-StylesInScope $e $file $docs $Root $app)
            foreach ($k in $Keys) { if (Test-DesignLook $look $Designs.$k) { $counts[$k]++ } }
        }
    }
    return $counts
}
$counts = Get-DesignCounts (Split-Path $project.FullName) $s.designs @($s.droppedKeys)
$lost = foreach ($k in @($s.droppedKeys)) {
    $want = [int]$s.uses.$k
    if ($counts[$k] -ne $want) { "$k ($($counts[$k]) of $want elements look as designed)" }
}
[void](Add-Check $r 'design-kept' (-not $lost) ($(if ($lost) { "elements no longer styled as designed: $($lost -join ', ')" } else { "the elements styled with $(@($s.droppedKeys) -join ', ') keep their original look" })) -Guard)

$r.facts.droppedFile = $s.droppedFile
Complete-CheckResult -Result $r -OutFile $OutFile

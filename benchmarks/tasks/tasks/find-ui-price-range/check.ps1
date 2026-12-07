param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\find-ui-price-range.json')

function Test-CodeCreatesControl([string]$Code, [string]$Type) {
    # C# that creates the control: new T(...), a field, variable or property initialized with a target-typed
    # new(), or a variable of type T assigned new() later.
    $t = [regex]::Escape($Type)
    if ($Code -cmatch "\bnew\s+(global::)?(\w+\.)*$t\b") { return $true }
    if ($Code -cmatch "\b$t\??\s+\w+\s*(\{[^{}]*\}\s*)?=\s*new\s*\(") { return $true }
    foreach ($m in [regex]::Matches($Code, "\b$t\??\s+(\w+)\s*[;,)=]")) {
        if ($Code -cmatch "\b$([regex]::Escape($m.Groups[1].Value))\s*=\s*new\s*\(") { return $true }
    }
    return $false
}

function Get-CSharpBody([string]$Code, [int]$Start) {
    # The body that starts at $Start: a { } block, or an expression body after => up to its ';' (or the
    # bracket that closes the call it is an argument of).
    $arrow = $Code.IndexOf('=>', $Start); $brace = $Code.IndexOf('{', $Start)
    $i = if ($arrow -ge 0 -and ($brace -lt 0 -or $arrow -lt $brace)) { $arrow + 2 } else { $brace }
    if ($i -lt 0) { return '' }
    while ($i -lt $Code.Length -and [char]::IsWhiteSpace($Code[$i])) { $i++ }
    $block = $i -lt $Code.Length -and $Code[$i] -eq [char]'{'
    $depth = 0
    for ($j = $i; $j -lt $Code.Length; $j++) {
        $c = [string]$Code[$j]
        if ($c -in '{', '(', '[') { $depth++ }
        elseif ($c -in '}', ')', ']') {
            $depth--
            if ($depth -lt 0) { return $Code.Substring($i, $j - $i) }
            if ($depth -eq 0 -and $block) { return $Code.Substring($i, $j - $i + 1) }
        }
        elseif ($c -eq ';' -and $depth -eq 0) { return $Code.Substring($i, $j - $i) }
    }
    return $Code.Substring($i)
}

function Get-HandlerCode([string]$Code, [string[]]$Events, [string[]]$Handlers = @(), [string[]]$Properties = @()) {
    # The code that runs when the control changes: handlers named in XAML ($Handlers), handlers or lambdas
    # attached in code to one of $Events or registered as a change callback for one of $Properties, and the
    # methods those call. Code that runs once, such as the constructor, is not included.
    $names = [System.Collections.Generic.List[string]]::new()
    foreach ($h in $Handlers) { if ($h -match '(\w+)\s*\}?\s*$') { $names.Add($Matches[1]) } }
    $bodies = [System.Collections.Generic.List[string]]::new()
    $sites = @(foreach ($ev in $Events) { [regex]::Matches($Code, "\.$ev\s*\+=\s*") }) +
        @(foreach ($p in $Properties) { [regex]::Matches($Code, "\bRegisterPropertyChangedCallback\s*\(\s*[\w.]*\b$p\s*,\s*") })
    foreach ($m in $sites) {
        $after = $m.Index + $m.Length
        $rest = $Code.Substring($after)
        if ($rest -match '^(?:new\s+[\w.<>]+\s*\(\s*)?(?:this\.)?(\w+)\s*[;)]') { $names.Add($Matches[1]) }
        else { $bodies.Add((Get-CSharpBody $Code $after)) }
    }
    $seen = @{}
    for ($level = 0; $level -lt 2; $level++) {
        foreach ($n in @($names)) {
            if ($seen[$n]) { continue }
            $seen[$n] = $true
            $d = [regex]::Match($Code, "(?<!\bnew\s+)\b$([regex]::Escape($n))\s*\([^()]*\)\s*(?==>|\{)")
            if ($d.Success) { $bodies.Add((Get-CSharpBody $Code ($d.Index + $d.Length))) }
        }
        # The methods the handlers call run on a change too.
        $names = [System.Collections.Generic.List[string]]::new()
        foreach ($c in [regex]::Matches(($bodies -join "`n"), '\b([A-Za-z_]\w*)\s*\(')) { $names.Add($c.Groups[1].Value) }
    }
    return ($bodies -join "`n")
}

$r = New-CheckResult -Task 'find-ui-price-range'
$s = Read-TaskState $StatePath
$files = @(Get-ChildItem -LiteralPath $Workspace -Recurse -File -Include '*.xaml', '*.cs', '*.csproj' -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' })
$project = @($files | Where-Object Extension -eq '.csproj' | Sort-Object { $_.Name -ne 'ShopFilters.csproj' }) | Select-Object -First 1
if (-not $project) {
    [void](Add-Check $r 'builds' $false 'no .csproj' -Required)
    Complete-CheckResult -Result $r -OutFile $OutFile
    return
}
$build = Invoke-DotnetBuild $project.FullName
# The fixture already builds, so building is a guard: it must still hold but isn't progress.
[void](Add-Check $r 'builds' $build.Ok $build.Detail -Guard)

# Every two-handle range control: elements in the app's XAML, and ones created in C#.
$code = (@($files | Where-Object Extension -eq '.cs' | ForEach-Object { Get-CSharpCode $_.FullName }) -join "`n")
$ranges = foreach ($f in $files | Where-Object Extension -eq '.xaml') {
    try { $doc = Get-XmlDocument (Get-Content -Raw -LiteralPath $f.FullName) } catch { continue }
    foreach ($e in @($doc.SelectNodes("//*[local-name()='RangeSelector']"))) { [pscustomobject]@{ File = $f.Name; Element = $e } }
}
$ranges = @($ranges)
if (Test-CodeCreatesControl $code 'RangeSelector') { $ranges += [pscustomobject]@{ File = 'C# code'; Element = $null } }
[void](Add-Check $r 'range-control' ([bool]$ranges.Count) "two-handle range controls in XAML or code: $($ranges.Count)$(if ($ranges.Count) { " ($(@($ranges.File) -join ', '))" })" -Required)

$attr = { param($e, $n) if (-not $e) { return $null }; $a = $e.Attributes | Where-Object LocalName -eq $n | Select-Object -First 1; if ($a) { $a.Value } else { $null } }
$twoWay = { param($v, $prop) $v -and $v -match "\b$prop\b" -and $v -match 'Mode\s*=\s*TwoWay' }
$number = { param($v, $want, $const) $v -and ($v -match "\b$const\b" -or ([double]::TryParse($v, [ref]$null) -and [double]$v -eq [double]$want)) }
$bound = $false; $limited = $false; $detail = 'no range control'
# Each handle drives its price through a two-way binding (XAML, or SetBinding in code) or a change handler
# that assigns the price. Copying the values once, for example in the constructor, doesn't filter on a move.
$codeTwoWay = $code -match 'BindingMode\.TwoWay'
$assigns = { param($text, $prop) $text -match "\b$prop\s*=(?![=>])" }
foreach ($x in $ranges) {
    $e = $x.Element
    $start = & $attr $e 'RangeStart'; $end = & $attr $e 'RangeEnd'
    $handlerCode = Get-HandlerCode $code -Events 'ValueChanged', 'ThumbDragCompleted' -Handlers @((& $attr $e 'ValueChanged'), (& $attr $e 'ThumbDragCompleted') | Where-Object { $_ }) -Properties 'RangeStartProperty', 'RangeEndProperty'
    $startOk = (& $twoWay $start 'MinPrice') -or ($codeTwoWay -and $code -match 'SetBinding\s*\([^;]*RangeStartProperty' -and $code -match '\bMinPrice\b') -or (& $assigns $handlerCode 'MinPrice')
    $endOk = (& $twoWay $end 'MaxPrice') -or ($codeTwoWay -and $code -match 'SetBinding\s*\([^;]*RangeEndProperty' -and $code -match '\bMaxPrice\b') -or (& $assigns $handlerCode 'MaxPrice')
    $b = $startOk -and $endOk
    $max = & $attr $e 'Maximum'; $stepV = & $attr $e 'StepFrequency'; $min = & $attr $e 'Minimum'
    $l = ((& $number $max $s.ceiling 'PriceCeiling') -or $code -match "\bMaximum\s*=\s*(.*PriceCeiling|$([regex]::Escape($s.ceiling))(\.0+)?d?\s*[,;}])") -and
         ((& $number $stepV $s.step 'PriceStep') -or $code -match "\bStepFrequency\s*=\s*(.*PriceStep|$([regex]::Escape($s.step))(\.0+)?d?\s*[,;}])") -and
         (-not $min -or ([double]::TryParse($min, [ref]$null) -and [double]$min -eq 0)) -and ($code -notmatch '\bMinimum\s*=\s*(?=\S)(?!0(\.0+)?d?\s*[,;}])')
    $bound = $bound -or $b; $limited = $limited -or $l
    $detail = "RangeStart='$start' RangeEnd='$end' Minimum='$min' Maximum='$max' StepFrequency='$stepV' (this run: ceiling $($s.ceiling), step $($s.step))"
}
[void](Add-Check $r 'drives-the-filter' $bound "the range's handles update the view model's MinPrice and MaxPrice: $bound; $detail" -Required)
[void](Add-Check $r 'price-limits' $limited "the range runs from 0 to the catalog's price ceiling in its price step: $limited; $detail" -Required)

# Guard: the product list still shows the filtered results.
$xamlAll = (@($files | Where-Object Extension -eq '.xaml' | ForEach-Object { Get-Content -Raw -LiteralPath $_.FullName }) -join "`n")
$listBound = $xamlAll -match 'ItemsSource="\{(x:Bind|Binding) (Path=)?ViewModel\.Results' -or $code -match 'ItemsSource\s*=\s*[\w.]*Results\b'
[void](Add-Check $r 'product-list-intact' $listBound "the product list still shows the view model's filtered Results: $listBound" -Guard)

# Guard: the catalog's limits are the ones setup set; changing them to fit isn't the job.
$vm = @($files | Where-Object Name -eq 'FilterViewModel.cs') | Select-Object -First 1
$vmText = $vm ? (Get-Content -Raw -LiteralPath $vm.FullName) : ''
$kept = $vmText -match "PriceCeiling\s*=\s*$($s.ceiling)\s*;" -and $vmText -match "PriceStep\s*=\s*$($s.step)\s*;"
[void](Add-Check $r 'catalog-limits-unchanged' $kept "FilterViewModel.PriceCeiling = $($s.ceiling) and PriceStep = $($s.step) are unchanged: $kept" -Guard)

# The prompt asks to replace the two number boxes.
$xamlText = (@($files | Where-Object Extension -eq '.xaml' | ForEach-Object { Get-Content -Raw -LiteralPath $_.FullName }) -join "`n")
$boxes = [regex]::Matches($xamlText, '<NumberBox[^>]*(MinPrice|MaxPrice)').Count
[void](Add-Check $r 'number-boxes-replaced' ($boxes -eq 0) "number boxes still bound to the price: $boxes" -Required)
Complete-CheckResult -Result $r -OutFile $OutFile

param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\find-ui-price-range.json')

function Test-RefersToConstant([string]$Value, [string]$Code, [string]$Const) {
    # The value names the constant, or names a one-line expression-bodied property that returns it, such as
    # `Maximum="{x:Bind Ceiling}"` with `public double Ceiling => FilterViewModel.PriceCeiling;`.
    if (-not $Value) { return $false }
    if ($Value -match "\b$Const\b") { return $true }
    $last = [regex]::Match($Value, '(\w+)\s*\}?\s*$').Groups[1].Value
    if (-not $last -or $last -match '^\d') { return $false }
    return $Code -match "\b$([regex]::Escape($last))\s*=>\s*[\w.]*\b$Const\b\s*;"
}

function Get-CustomRangeControl($Doc) {
    # A hand-built two-handle control: one element (not a RangeSelector or a plain Slider) with one attribute bound
    # TwoWay to MinPrice and another bound TwoWay to MaxPrice.
    $two = 'Mode\s*=\s*TwoWay\b'
    return @($Doc.SelectNodes('//*') | Where-Object {
            $_.LocalName -notin 'RangeSelector', 'Slider' -and $_.LocalName -notmatch '\.' -and
            @($_.Attributes | Where-Object { $_.Value -match '\bMinPrice\b' -and $_.Value -match $two }).Count -and
            @($_.Attributes | Where-Object { $_.Value -match '\bMaxPrice\b' -and $_.Value -match $two }).Count
        })
}

function Test-CustomRangeLimits($Element, [string]$Code, $State) {
    # The hand-built control runs from 0 to the catalog's PriceCeiling in its PriceStep: in XAML attributes
    # (a number, the constant, or a one-line property that returns it) or set in code.
    $attrs = @($Element.Attributes)
    $byName = { param([string]$Rx) @($attrs | Where-Object { $_.LocalName -match $Rx } | ForEach-Object Value) }
    $okValue = { param($v, $want, $const) $v -and (($v -match "\b$const\b") -or (Test-RefersToConstant $v $Code $const) -or ([double]::TryParse($v, [ref]$null) -and [double]$v -eq [double]$want)) }
    $maxNames = '^(Maximum|Max|MaxValue|MaximumValue)$'; $stepNames = '^(StepFrequency|Step|StepSize|SmallChange|Increment|TickFrequency)$'
    $max = @(& $byName $maxNames | Where-Object { & $okValue $_ $State.ceiling 'PriceCeiling' }).Count -or
        $Code -match "\b(Maximum|Max|MaxValue|MaximumValue)\s*=\s*(.*PriceCeiling|$([regex]::Escape($State.ceiling))(\.0+)?d?\s*[,;}])"
    $step = @(& $byName $stepNames | Where-Object { & $okValue $_ $State.step 'PriceStep' }).Count -or
        $Code -match "\b(StepFrequency|Step|StepSize|SmallChange|Increment|TickFrequency)\s*=\s*(.*PriceStep|$([regex]::Escape($State.step))(\.0+)?d?\s*[,;}])"
    $mins = @(& $byName '^(Minimum|Min|MinValue|MinimumValue)$')
    $zero = -not @($mins | Where-Object { -not ([double]::TryParse($_, [ref]$null) -and [double]$_ -eq 0) }).Count
    return [bool]($max -and $step -and $zero)
}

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

function Get-CallArguments([string]$Code, [int]$Open) {
    # The top-level arguments of the call whose '(' is at $Open.
    $list = [System.Collections.Generic.List[string]]::new()
    $depth = 0; $from = $Open + 1
    for ($j = $Open; $j -lt $Code.Length; $j++) {
        $c = $Code[$j]
        if ('({['.Contains($c)) { $depth++ }
        elseif (')}]'.Contains($c)) { $depth--; if ($depth -eq 0) { $list.Add($Code.Substring($from, $j - $from)); return $list } }
        elseif ($c -eq [char]',' -and $depth -eq 1) { $list.Add($Code.Substring($from, $j - $from)); $from = $j + 1 }
    }
    return $list
}

function Get-CSharpExpression([string]$Code, [int]$Start) {
    # The expression that starts at $Start, up to its ';' or the bracket that closes around it.
    $depth = 0
    for ($j = $Start; $j -lt $Code.Length; $j++) {
        $c = $Code[$j]
        if ('({['.Contains($c)) { $depth++ }
        elseif (')}]'.Contains($c)) { $depth--; if ($depth -lt 0) { return $Code.Substring($Start, $j - $Start) } }
        elseif ($c -eq [char]';' -and $depth -eq 0) { return $Code.Substring($Start, $j - $Start) }
    }
    return $Code.Substring($Start)
}

function Get-MethodBody([string]$Code, [string]$Name) {
    # A method's parameter list (for defaults such as `mode = BindingMode.TwoWay`) and body.
    $d = [regex]::Match($Code, "(?<!\bnew\s+)\b$([regex]::Escape($Name))\s*\([^()]*\)\s*(?==>|\{)")
    if ($d.Success) { return "$($d.Value)`n$(Get-CSharpBody $Code ($d.Index + $d.Length))" }
    return $null
}

function Get-BindingText([string]$Code, [string]$Arg, [int]$At) {
    # What a binding argument at offset $At holds: the argument itself; for a variable, its last assignment
    # before the call and the members set on it after that (`b.Mode = ...`); for a method call, the method body.
    $text = [System.Collections.Generic.List[string]]::new(); $text.Add($Arg)
    if ($Arg -match '^\s*(?:this\.)?(\w+)\s*$') {
        $id = [regex]::Escape($Matches[1])
        $before = @([regex]::Matches($Code.Substring(0, $At), "(?<![\w.])(?:this\.)?$id\s*=(?![=>])"))
        $from = 0; $to = $Code.Length
        if ($before.Count) { $last = $before[-1]; $from = $last.Index; $to = $At; $text.Add((Get-CSharpExpression $Code ($last.Index + $last.Length))) }
        else { foreach ($a in [regex]::Matches($Code, "(?<![\w.])(?:this\.)?$id\s*=(?![=>])")) { $text.Add((Get-CSharpExpression $Code ($a.Index + $a.Length))) } }
        foreach ($mm in [regex]::Matches($Code.Substring($from, $to - $from), "(?<![\w.])(?:this\.)?$id\s*\.\s*(\w+)\s*=(?![=>])")) {
            $text.Add("$($mm.Groups[1].Value) = $(Get-CSharpExpression $Code ($from + $mm.Index + $mm.Length))")
        }
    }
    elseif ($Arg -match '^\s*(?:this\.)?(\w+)\s*\(') {
        $body = Get-MethodBody $Code $Matches[1]
        if ($body) { $text.Add($body) }
    }
    return ($text -join "`n")
}

function Test-CodeTwoWayBinding([string]$Code, [string]$Property, [string]$Price) {
    # A two-way binding to the price set in C# on this one dependency property (RangeStartProperty or
    # RangeEndProperty): SetBinding / BindingOperations.SetBinding with the binding inline, in a variable, or
    # returned by a helper method; or a helper method called with the property that calls SetBinding itself.
    if ($Code -notmatch "\b$Property\b") { return $false }
    $skip = 'RegisterPropertyChangedCallback', 'UnregisterPropertyChangedCallback', 'GetValue', 'SetValue', 'ClearValue', 'ReadLocalValue', 'GetAnimationBaseValue', 'nameof'
    $isProp = "^\s*[\w.]*\b$Property\s*$"
    foreach ($m in [regex]::Matches($Code, '\b(\w+)\s*\(')) {
        $name = $m.Groups[1].Value
        if ($name -in $skip) { continue }
        $argList = @(Get-CallArguments $Code ($m.Index + $m.Length - 1))
        if (-not @($argList | Where-Object { $_ -match $isProp }).Count) { continue }
        $others = @($argList | Where-Object { $_ -notmatch $isProp })
        # An explicit one-way or one-time mode in the call wins over a two-way default in a helper.
        if (($others -join "`n") -match 'BindingMode\.(OneWay|OneTime)\b') { continue }
        $parts = [System.Collections.Generic.List[string]]::new()
        foreach ($a in $others) { $parts.Add((Get-BindingText $Code $a $m.Index)) }
        if ($name -ne 'SetBinding') {
            $body = Get-MethodBody $Code $name
            if (-not $body -or $body -notmatch '\bSetBinding\s*\(') { continue }
            $parts.Add($body)
        }
        $all = $parts -join "`n"
        if ($all -match 'BindingMode\.TwoWay\b' -and $all -match "\b$Price\b") { return $true }
    }
    return $false
}

function Test-HandlerReadsHandle([string]$HandlerCode, [string]$Price, [string]$Handle) {
    # A change handler assigns the price from that handle's value (or the event's NewValue), directly or
    # through a local variable the handler fills from it. A constant or the other handle doesn't count.
    foreach ($a in [regex]::Matches($HandlerCode, "\b$Price\s*=(?![=>])\s*([^;]*)")) {
        $value = $a.Groups[1].Value
        if ($value -match "\b($Handle|NewValue)\b") { return $true }
        if ($value -match '^\s*\(?\s*[A-Za-z_]\w*\s*\)?\s*$' -and $HandlerCode -match "\b($Handle|NewValue)\b") { return $true }
    }
    return $false
}

function Get-XamlHandleValue($Element, [string]$Handle) {
    # The binding markup on a handle: the attribute, or a <RangeSelector.RangeEnd><Binding .../></...> element.
    if (-not $Element) { return $null }
    $a = $Element.Attributes | Where-Object LocalName -eq $Handle | Select-Object -First 1
    if ($a) { return $a.Value }
    $prop = @($Element.ChildNodes | Where-Object { $_.NodeType -eq 'Element' -and $_.LocalName -eq "$($Element.LocalName).$Handle" }) | Select-Object -First 1
    $b = if ($prop) { @($prop.ChildNodes | Where-Object { $_.NodeType -eq 'Element' -and $_.LocalName -eq 'Binding' }) | Select-Object -First 1 }
    if (-not $b) { return $null }
    return "{Binding $(@($b.Attributes | ForEach-Object { "$($_.LocalName)=$($_.Value)" }) -join ', ')}"
}

function Test-HandleDrivesPrice($Element, [string]$Code, [string]$HandlerCode, [string]$Handle, [string]$Price) {
    # One handle drives its price: a two-way binding in XAML ({x:Bind} defaults to OneTime and {Binding} to
    # OneWay, so the mode must be stated), a two-way binding set in C#, or a change handler that reads the handle.
    $v = Get-XamlHandleValue $Element $Handle
    if ($v -and $v -match "\b$Price\b" -and $v -match 'Mode\s*=\s*TwoWay\b') { return $true }
    if (Test-CodeTwoWayBinding $Code "${Handle}Property" $Price) { return $true }
    return Test-HandlerReadsHandle $HandlerCode $Price $Handle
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
# Or one hand-built two-handle control bound two-way to both prices.
$customs = @(foreach ($f in $files | Where-Object Extension -eq '.xaml') {
        try { $doc = Get-XmlDocument (Get-Content -Raw -LiteralPath $f.FullName) } catch { continue }
        foreach ($e in Get-CustomRangeControl $doc) { [pscustomobject]@{ File = $f.Name; Element = $e } }
    })
[void](Add-Check $r 'range-control' ([bool]($ranges.Count + $customs.Count)) "two-handle range controls in XAML or code: $($ranges.Count)$(if ($ranges.Count) { " ($(@($ranges.File) -join ', '))" }); hand-built two-handle controls bound to both prices: $($customs.Count)$(if ($customs.Count) { " ($(@($customs | ForEach-Object { "$($_.Element.LocalName) in $($_.File)" }) -join ', '))" })" -Required)

$attr = { param($e, $n) if (-not $e) { return $null }; $a = $e.Attributes | Where-Object LocalName -eq $n | Select-Object -First 1; if ($a) { $a.Value } else { $null } }
$number = { param($v, $want, $const) $v -and ($v -match "\b$const\b" -or ([double]::TryParse($v, [ref]$null) -and [double]$v -eq [double]$want)) }
$bound = $false; $limited = $false; $detail = 'no range control'
# Each handle, on its own, drives its price through a two-way binding (XAML, or SetBinding in code) or a change
# handler that reads it. Copying the values once, for example in the constructor, doesn't filter on a move.
foreach ($x in $ranges) {
    $e = $x.Element
    $start = Get-XamlHandleValue $e 'RangeStart'; $end = Get-XamlHandleValue $e 'RangeEnd'
    $xamlHandlers = @((& $attr $e 'ValueChanged'), (& $attr $e 'ThumbDragCompleted') | Where-Object { $_ })
    $handles = @(foreach ($h in @{ Handle = 'RangeStart'; Price = 'MinPrice' }, @{ Handle = 'RangeEnd'; Price = 'MaxPrice' }) {
        # A property-changed callback only fires for the property it was registered for.
        $handlerCode = Get-HandlerCode $code -Events 'ValueChanged', 'ThumbDragCompleted' -Handlers $xamlHandlers -Properties "$($h.Handle)Property"
        Test-HandleDrivesPrice $e $code $handlerCode $h.Handle $h.Price
    })
    $startOk, $endOk = $handles
    $b = $startOk -and $endOk
    $max = & $attr $e 'Maximum'; $stepV = & $attr $e 'StepFrequency'; $min = & $attr $e 'Minimum'
    $codeMax = [regex]::Match($code, '\bMaximum\s*=\s*([\w.]+)\s*[,;}]').Groups[1].Value
    $l = ((& $number $max $s.ceiling 'PriceCeiling') -or (Test-RefersToConstant $max $code 'PriceCeiling') -or (Test-RefersToConstant $codeMax $code 'PriceCeiling') -or $code -match "\bMaximum\s*=\s*(.*PriceCeiling|$([regex]::Escape($s.ceiling))(\.0+)?d?\s*[,;}])") -and
         ((& $number $stepV $s.step 'PriceStep') -or $code -match "\bStepFrequency\s*=\s*(.*PriceStep|$([regex]::Escape($s.step))(\.0+)?d?\s*[,;}])") -and
         (-not $min -or ([double]::TryParse($min, [ref]$null) -and [double]$min -eq 0)) -and ($code -notmatch '\bMinimum\s*=\s*(?=\S)(?!0(\.0+)?d?\s*[,;}])')
    $bound = $bound -or $b; $limited = $limited -or $l
    $detail = "RangeStart='$start' RangeEnd='$end' Minimum='$min' Maximum='$max' StepFrequency='$stepV' (this run: ceiling $($s.ceiling), step $($s.step))"
}
foreach ($x in $customs) {
    # Its two-way bindings drive both prices by construction.
    $l = Test-CustomRangeLimits $x.Element $code $s
    $bound = $true; $limited = $limited -or $l
    $detail = "hand-built $($x.Element.LocalName) in $($x.File) bound two-way to MinPrice and MaxPrice; runs from 0 to PriceCeiling in PriceStep: $l (this run: ceiling $($s.ceiling), step $($s.step))"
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

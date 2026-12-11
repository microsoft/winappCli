param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\find-ui-recipient-tokens.json')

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

$r = New-CheckResult -Task 'find-ui-recipient-tokens'
$s = Read-TaskState $StatePath
$files = @(Get-ChildItem -LiteralPath $Workspace -Recurse -File -Include '*.xaml', '*.cs', '*.csproj' -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' })
$project = @($files | Where-Object Extension -eq '.csproj' | Sort-Object { $_.Name -ne 'MailDraft.csproj' }) | Select-Object -First 1
if (-not $project) {
    [void](Add-Check $r 'builds' $false 'no .csproj' -Required)
    Complete-CheckResult -Result $r -OutFile $OutFile
    return
}
$build = Invoke-DotnetBuild $project.FullName
# The fixture already builds, so building is a guard: it must still hold but isn't progress.
[void](Add-Check $r 'builds' $build.Ok $build.Detail -Guard)

# All the app's C#, including the view model: an agent may put the add/remove logic in DraftViewModel.cs.
$code = (@($files | Where-Object Extension -eq '.cs' | ForEach-Object { Get-CSharpCode $_.FullName }) -join "`n")
$docs = @(foreach ($f in $files | Where-Object Extension -eq '.xaml') { try { Get-XmlDocument (Get-Content -Raw -LiteralPath $f.FullName) } catch { } })
$boxes = @(foreach ($doc in $docs) { @($doc.SelectNodes("//*[local-name()='TokenizingTextBox']")) })
# A token box created in code-behind has no XAML element; its settings are read from the code.
$codeBox = Test-CodeCreatesControl $code 'TokenizingTextBox'
$attr = { param($e, $n) if (-not $e) { return $null }; $a = $e.Attributes | Where-Object LocalName -eq $n | Select-Object -First 1; if ($a) { $a.Value } else { $null } }
$book = "\b$($s.addressBook)\b"
# Code that uses the address book, not the view model's declaration of it.
$bookCode = $code -replace "$book\s*\{\s*get\s*;\s*\}", ''
# A suggestion list filled in code only works when its handler is hooked up, in XAML or in code.
$hooked = { param($e) [bool](& $attr $e 'TextChanged') -or ($code -match '\.TextChanged\s*\+=') }

# The Toolkit's token box.
$chips = $false; $suggests = $false; $detail = 'no token box'
$tokenBoxes = [System.Collections.Generic.List[object]]::new()
foreach ($e in $boxes) { $tokenBoxes.Add($e) }
if ($codeBox) { $tokenBoxes.Add($null) }
foreach ($e in $tokenBoxes) {
    $items = & $attr $e 'ItemsSource'
    $suggested = & $attr $e 'SuggestedItemsSource'
    $delim = & $attr $e 'TokenDelimiter'
    $comma = ($delim -and $delim.Contains(',')) -or ($code -match 'TokenDelimiter\s*=\s*"[^"]*,')
    $chips = $chips -or ((($items -match '\bRecipients\b') -or ($code -match '(?<!Suggested)ItemsSource\s*=\s*[\w.]*Recipients\b') -or ($code -match 'SetBinding\s*\([^;]*\.ItemsSourceProperty\b' -and $code -match '\bRecipients\b')) -and $comma)
    $direct = ($suggested -match $book) -or ($code -match "SuggestedItemsSource\s*=\s*[\w.]*$book")
    $inCode = ($suggested -or ($code -match 'SuggestedItemsSource\s*=')) -and ($bookCode -match $book) -and (& $hooked $e)
    $suggests = $suggests -or $direct -or $inCode
    $detail = "token box: ItemsSource='$items' TokenDelimiter='$delim' SuggestedItemsSource='$suggested'; code refers to $($s.addressBook): $($bookCode -match $book); handler hooked up: $(& $hooked $e)"
}

# Or a hand-built chip field: a list of Recipients whose items have a remove button (an ItemsControl, ItemsRepeater,
# list or custom panel), plus an AutoSuggestBox, or a TextBox with a ListView of suggestions, and code that adds on
# a comma and removes on the button.
$suggestBoxes = @(foreach ($doc in $docs) { @($doc.SelectNodes("//*[local-name()='AutoSuggestBox']")) })
$textBoxes = @(foreach ($doc in $docs) { @($doc.SelectNodes("//*[local-name()='TextBox']")) })
$chipLists = @(foreach ($doc in $docs) {
        @($doc.SelectNodes("//*[@*[local-name()='ItemsSource']]") |
            Where-Object { (& $attr $_ 'ItemsSource') -match '\bRecipients\b' -and @($_.SelectNodes(".//*[local-name()='Button']")).Count })
    })
$suggestLists = @(foreach ($doc in $docs) {
        @($doc.SelectNodes("//*[local-name()='ListView']") | Where-Object { (& $attr $_ 'ItemsSource') -notmatch '\bRecipients\b' })
    })
$input = $suggestBoxes.Count -or ($textBoxes.Count -and $suggestLists.Count)
$custom = $chipLists.Count -and $input -and ($code -match 'Recipients\.Remove(At)?\s*\(') -and ($code -match 'Recipients\.(Add|Insert)\s*\(') -and ($code -match "','|`",`"")
if ($custom) {
    # Picking a suggestion has to add a chip too: a SuggestionChosen or QuerySubmitted handler, or the suggestion
    # list's ItemClick or SelectionChanged handler, adds to Recipients.
    $pickHandlers = @(@(foreach ($e in $suggestBoxes) { & $attr $e 'SuggestionChosen'; & $attr $e 'QuerySubmitted' }) +
        @(foreach ($e in $suggestLists) { & $attr $e 'ItemClick'; & $attr $e 'SelectionChanged' }) | Where-Object { $_ })
    $picks = (Get-HandlerCode $code -Events 'SuggestionChosen', 'QuerySubmitted', 'ItemClick', 'SelectionChanged' -Handlers $pickHandlers) -match 'Recipients\.(Add|Insert)\s*\('
    $chips = $chips -or $picks
    foreach ($e in $suggestBoxes + $suggestLists) { $suggests = $suggests -or ((& $attr $e 'ItemsSource') -match $book) }
    foreach ($e in $suggestBoxes + $textBoxes) { $suggests = $suggests -or (($bookCode -match $book) -and (& $hooked $e)) }
    $detail = "hand-built chip field: a Recipients list with remove buttons and $(if ($suggestBoxes.Count) { 'a suggestion box' } else { 'a text box with a suggestion list' }); picking a suggestion adds it to Recipients: $picks; code refers to $($s.addressBook): $($bookCode -match $book)"
}
[void](Add-Check $r 'token-control' ([bool]($boxes.Count -or $codeBox -or $custom)) "token fields (chips with remove buttons): Toolkit token boxes in XAML $($boxes.Count), created in code: $codeBox; hand-built chip field: $([bool]$custom)" -Required)
[void](Add-Check $r 'recipients-are-the-chips' $chips "the chips are the view model's Recipients and a comma ends one: $chips; $detail" -Required)
[void](Add-Check $r 'suggests-from-address-book' $suggests "suggestions come from the view model's $($s.addressBook), through a hooked-up handler or a binding: $suggests; $detail" -Required)

# The prompt asks to replace the plain To text box.
$xamlText = (@($files | Where-Object Extension -eq '.xaml' | ForEach-Object { Get-Content -Raw -LiteralPath $_.FullName }) -join "`n")
$old = $xamlText -match '<TextBox[^>]*x:Name="ToBox"'
[void](Add-Check $r 'old-to-box-replaced' (-not $old) "the comma-separated To text box is still there: $old" -Required)
Complete-CheckResult -Result $r -OutFile $OutFile

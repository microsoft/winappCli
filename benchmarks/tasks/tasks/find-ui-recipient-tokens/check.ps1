param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\find-ui-recipient-tokens.json')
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

# Code other than the view model itself, where the control is wired up.
$code = (@($files | Where-Object { $_.Extension -eq '.cs' -and $_.Name -ne 'DraftViewModel.cs' } | ForEach-Object { Get-CSharpCode $_.FullName }) -join "`n")
$docs = @(foreach ($f in $files | Where-Object Extension -eq '.xaml') { try { Get-XmlDocument (Get-Content -Raw -LiteralPath $f.FullName) } catch { } })
$boxes = @(foreach ($doc in $docs) { @($doc.SelectNodes("//*[local-name()='TokenizingTextBox']")) })
$attr = { param($e, $n) $a = $e.Attributes | Where-Object LocalName -eq $n | Select-Object -First 1; if ($a) { $a.Value } else { $null } }
$book = "\b$($s.addressBook)\b"
# A suggestion list filled in code only works when its handler is hooked up, in XAML or in code.
$hooked = { param($e) [bool](& $attr $e 'TextChanged') -or ($code -match '\.TextChanged\s*\+=') }

# The Toolkit's token box.
$chips = $false; $suggests = $false; $detail = 'no token box'
foreach ($e in $boxes) {
    $items = & $attr $e 'ItemsSource'
    $suggested = & $attr $e 'SuggestedItemsSource'
    $delim = & $attr $e 'TokenDelimiter'
    $comma = ($delim -and $delim.Contains(',')) -or ($code -match 'TokenDelimiter\s*=\s*"[^"]*,')
    $chips = $chips -or ((($items -match '\bRecipients\b') -or ($code -match 'ItemsSource\s*=\s*[\w.]*Recipients\b')) -and $comma)
    $direct = $suggested -match $book
    $inCode = ($suggested -or ($code -match 'SuggestedItemsSource\s*=')) -and ($code -match $book) -and (& $hooked $e)
    $suggests = $suggests -or $direct -or $inCode
    $detail = "token box: ItemsSource='$items' TokenDelimiter='$delim' SuggestedItemsSource='$suggested'; code refers to $($s.addressBook): $($code -match $book); handler hooked up: $(& $hooked $e)"
}

# Or a hand-built chip field: a suggestion box plus a list of Recipients whose items have a remove button,
# with code that adds on a comma and removes on the button.
$suggestBoxes = @(foreach ($doc in $docs) { @($doc.SelectNodes("//*[local-name()='AutoSuggestBox']")) })
$chipLists = @(foreach ($doc in $docs) {
        @($doc.SelectNodes("//*[local-name()='ItemsControl' or local-name()='ItemsRepeater' or local-name()='ListView' or local-name()='GridView' or local-name()='ListBox']") |
            Where-Object { (& $attr $_ 'ItemsSource') -match '\bRecipients\b' -and @($_.SelectNodes(".//*[local-name()='Button']")).Count })
    })
$custom = $chipLists.Count -and $suggestBoxes.Count -and ($code -match 'Recipients\.Remove(At)?\s*\(') -and ($code -match 'Recipients\.(Add|Insert)\s*\(') -and ($code -match "','|`",`"")
if ($custom) {
    $chips = $true
    foreach ($e in $suggestBoxes) { $suggests = $suggests -or ((& $attr $e 'ItemsSource') -match $book) -or (($code -match $book) -and (& $hooked $e)) }
    $detail = "hand-built chip field: a suggestion box and a Recipients list with remove buttons; code refers to $($s.addressBook): $($code -match $book)"
}
[void](Add-Check $r 'token-control' ([bool]($boxes.Count -or $custom)) "token fields (chips with remove buttons): Toolkit token boxes $($boxes.Count); hand-built chip field: $([bool]$custom)" -Required)
[void](Add-Check $r 'recipients-are-the-chips' $chips "the chips are the view model's Recipients and a comma ends one: $chips; $detail" -Required)
[void](Add-Check $r 'suggests-from-address-book' $suggests "suggestions come from the view model's $($s.addressBook), through a hooked-up handler or a binding: $suggests; $detail" -Required)

# The prompt asks to replace the plain To text box.
$xamlText = (@($files | Where-Object Extension -eq '.xaml' | ForEach-Object { Get-Content -Raw -LiteralPath $_.FullName }) -join "`n")
$old = $xamlText -match '<TextBox[^>]*x:Name="ToBox"'
[void](Add-Check $r 'old-to-box-replaced' (-not $old) "the comma-separated To text box is still there: $old" -Required)
Complete-CheckResult -Result $r -OutFile $OutFile

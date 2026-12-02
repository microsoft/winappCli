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
$boxes = @(foreach ($f in $files | Where-Object Extension -eq '.xaml') {
        try { $doc = Get-XmlDocument (Get-Content -Raw -LiteralPath $f.FullName) } catch { continue }
        @($doc.SelectNodes("//*[local-name()='TokenizingTextBox']"))
    })
[void](Add-Check $r 'token-control' ([bool]$boxes.Count) "token boxes (chips with remove buttons) in XAML: $($boxes.Count)" -Required)

$attr = { param($e, $n) $a = $e.Attributes | Where-Object LocalName -eq $n | Select-Object -First 1; if ($a) { $a.Value } else { $null } }
$chips = $false; $suggests = $false; $detail = 'no token box'
foreach ($e in $boxes) {
    $items = & $attr $e 'ItemsSource'
    $suggested = & $attr $e 'SuggestedItemsSource'
    $delim = & $attr $e 'TokenDelimiter'
    $comma = ($delim -and $delim.Contains(',')) -or ($code -match 'TokenDelimiter\s*=\s*"[^"]*,')
    $chips = $chips -or ((($items -match '\bRecipients\b') -or ($code -match 'ItemsSource\s*=\s*[\w.]*Recipients\b')) -and $comma)
    $setsSuggestions = $suggested -or ($code -match 'SuggestedItemsSource\s*=')
    # The suggestions come from this run's address book, bound directly or filtered in code.
    $fromBook = ($suggested -match "\b$($s.addressBook)\b") -or ($code -match "\b$($s.addressBook)\b")
    $suggests = $suggests -or ($setsSuggestions -and $fromBook)
    $detail = "ItemsSource='$items' TokenDelimiter='$delim' SuggestedItemsSource='$suggested'; code refers to $($s.addressBook): $($code -match "\b$($s.addressBook)\b")"
}
[void](Add-Check $r 'recipients-are-the-chips' $chips "the chips are the view model's Recipients: $chips; $detail" -Required)
[void](Add-Check $r 'suggests-from-address-book' $suggests "suggestions come from the view model's $($s.addressBook): $suggests; $detail" -Required)

# The prompt asks to replace the plain To text box.
$xamlText = (@($files | Where-Object Extension -eq '.xaml' | ForEach-Object { Get-Content -Raw -LiteralPath $_.FullName }) -join "`n")
$old = $xamlText -match '<TextBox[^>]*x:Name="ToBox"'
[void](Add-Check $r 'old-to-box-replaced' (-not $old) "the comma-separated To text box is still there: $old" -Required)
Complete-CheckResult -Result $r -OutFile $OutFile

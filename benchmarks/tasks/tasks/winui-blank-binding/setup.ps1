# Builds Customers' details page for this run. Three fields (name, email, phone) use runtime {Binding}s
# against the customer record loaded from data\customer.json; two of them, chosen at random, come out blank,
# each for one of two reasons that only show at run time:
#   renamed - a refactor renamed the model property (and the server's JSON key with it); the XAML path still
#             uses the old name, so the binding finds nothing;
#   nested  - the field's markup sits inside the address panel, whose DataContext is the Address object, so
#             the binding looks for the property on the address.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-blank-binding.json')
$ErrorActionPreference = 'Stop'

$renames = @{ FullName = @('DisplayName', 'CustomerName'); Email = @('EmailAddress', 'ContactEmail'); Phone = @('PhoneNumber', 'MobileNumber') }
$labels = [ordered]@{ FullName = 'Name'; Email = 'Email'; Phone = 'Phone' }
$broken = @(Get-RandomPick -From @($labels.Keys) -Count 2)
$fields = foreach ($path in $labels.Keys) {
    $mech = if ($path -in $broken) { Get-RandomPick -From 'renamed', 'nested' } else { $null }
    $prop = if ($mech -eq 'renamed') { Get-RandomPick -From $renames[$path] } else { $path }
    [pscustomobject]@{ Label = $labels[$path]; Path = $path; Prop = $prop; Json = $prop.Substring(0, 1).ToLowerInvariant() + $prop.Substring(1); Mechanism = $mech }
}

function Get-FieldXaml($f, [string]$Indent) {
    "$Indent<TextBlock Style=`"{StaticResource CaptionTextBlockStyle}`" Text=`"$($f.Label)`" />`r`n$Indent<TextBlock x:Name=`"$($f.Path)Text`" IsTextSelectionEnabled=`"True`" Text=`"{Binding $($f.Path)}`" />"
}
$top = foreach ($f in $fields) { if ($f.Mechanism -ne 'nested') { Get-FieldXaml $f '            ' } }
$inner = @(
    "                <TextBlock Style=`"{StaticResource CaptionTextBlockStyle}`" Text=`"Street`" />`r`n                <TextBlock x:Name=`"StreetText`" IsTextSelectionEnabled=`"True`" Text=`"{Binding Street}`" />"
    "                <TextBlock Style=`"{StaticResource CaptionTextBlockStyle}`" Text=`"City`" />`r`n                <TextBlock x:Name=`"CityText`" IsTextSelectionEnabled=`"True`" Text=`"{Binding City}`" />"
) + @(foreach ($f in $fields) { if ($f.Mechanism -eq 'nested') { Get-FieldXaml $f '                ' } })
$props = foreach ($f in $fields) { "    public string $($f.Prop) { get; set; } = `"`";" }

$first = Get-RandomPick -From 'Amara', 'Tomasz', 'Ines', 'Kenji', 'Priya', 'Mateo', 'Freya', 'Oluwaseun', 'Hana', 'Rafael'
$last = Get-RandomPick -From 'Okafor', 'Lindqvist', 'Moreau', 'Tanaka', 'Haddad', 'Novak', 'Ferreira', 'Brennan', 'Kowalczyk'
$record = [ordered]@{}
foreach ($f in $fields) {
    $record[$f.Json] = switch ($f.Path) {
        'FullName' { "$first $last" }
        'Email' { "$($first.ToLowerInvariant()).$($last.ToLowerInvariant())@$(Get-RandomPick -From 'contoso.com', 'fabrikam.net', 'adatum.org')" }
        'Phone' { '+1 ' + (Get-Random -Minimum 200 -Maximum 999) + ' 555 ' + (Get-Random -Minimum 1000 -Maximum 9999) }
    }
}
$record.address = [ordered]@{ street = "$(Get-Random -Minimum 10 -Maximum 990) $(Get-RandomPick -From 'Harbor', 'Maple', 'Station', 'Orchard', 'Quarry') Road"; city = (Get-RandomPick -From 'Portland', 'Leeds', 'Ghent', 'Wellington', 'Halifax') }

$tokens = [ordered]@{ __FIELDS__ = ($top -join "`r`n"); __ADDRESS_FIELDS__ = ($inner -join "`r`n"); __PROPS__ = ($props -join "`r`n") }
foreach ($file in Get-ChildItem -LiteralPath $Workspace -Recurse -File -Include '*.xaml', '*.cs') {
    $text = Get-Content -Raw -LiteralPath $file.FullName
    foreach ($k in $tokens.Keys) { $text = $text.Replace($k, $tokens[$k]) }
    Set-Content -LiteralPath $file.FullName -Value $text -Encoding utf8NoBOM -NoNewline
}
New-Item -ItemType Directory -Force (Join-Path $Workspace 'data') | Out-Null
$record | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $Workspace 'data\customer.json') -Encoding utf8NoBOM

New-Item -ItemType Directory -Force -Path (Split-Path $StatePath) | Out-Null
[ordered]@{ fields = @($fields | ForEach-Object { [ordered]@{ label = $_.Label; path = $_.Path; prop = $_.Prop; json = $_.Json; mechanism = $_.Mechanism } }) } |
    ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
"Customers prepared: blank fields $(@($fields | Where-Object Mechanism | ForEach-Object { "$($_.Label) ($($_.Mechanism))" }) -join ', ')"

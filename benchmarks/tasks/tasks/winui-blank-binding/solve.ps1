# Reference solution: fix each blank field where the problem is. A renamed property gets the binding path
# updated to the model's name (the JSON format belongs to the server, so the model stays as it is); a field
# that ended up inside the address panel moves back out, next to the other customer fields.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-blank-binding.json')
$ErrorActionPreference = 'Stop'
$s = Get-Content -Raw -LiteralPath $StatePath | ConvertFrom-Json
$path = Join-Path $Workspace 'MainWindow.xaml'
$xaml = Get-Content -Raw -LiteralPath $path
foreach ($f in @($s.fields | Where-Object mechanism)) {
    if ($f.mechanism -eq 'renamed') {
        $new = $xaml.Replace("Text=`"{Binding $($f.path)}`"", "Text=`"{Binding $($f.prop)}`"")
    }
    else {
        $block = "(?m)^[ \t]*<TextBlock Style=`"\{StaticResource CaptionTextBlockStyle\}`" Text=`"$($f.label)`" />\r?\n[ \t]*<TextBlock x:Name=`"$($f.path)Text`"[^\r\n]*\r?\n"
        $m = [regex]::Match($xaml, $block)
        if (-not $m.Success) { throw "field $($f.label) not found" }
        $moved = ($m.Value -replace '(?m)^[ \t]+', '            ')
        $new = $xaml.Remove($m.Index, $m.Length)
        $new = [regex]::Replace($new, '(?m)^([ \t]*)<StackPanel x:Name="AddressPanel"', { param($x) $moved + $x.Value })
    }
    if ($new -eq $xaml) { throw "nothing changed for $($f.label)" }
    $xaml = $new
}
Set-Content -LiteralPath $path -Value $xaml -Encoding utf8NoBOM -NoNewline
Set-Location $Workspace
dotnet build -nologo 2>&1 | Write-Host

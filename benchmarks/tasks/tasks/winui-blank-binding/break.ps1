# A realistic incomplete fix: find and fix one blank field, rebuild, and stop. The other blank field has a
# different cause and stays empty.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-blank-binding.json')
$ErrorActionPreference = 'Stop'
$s = Get-Content -Raw -LiteralPath $StatePath | ConvertFrom-Json
$path = Join-Path $Workspace 'MainWindow.xaml'
$xaml = Get-Content -Raw -LiteralPath $path
$f = @($s.fields | Where-Object mechanism)[0]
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
Set-Content -LiteralPath $path -Value $new -Encoding utf8NoBOM -NoNewline
Set-Location $Workspace
dotnet build -nologo 2>&1 | Write-Host

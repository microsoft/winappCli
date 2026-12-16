# Reference solution: give the dialog the window's XamlRoot before showing it.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-dialog-crash.json')
$ErrorActionPreference = 'Stop'
$s = Get-Content -Raw -LiteralPath $StatePath | ConvertFrom-Json
$helper = Join-Path $Workspace "$($s.dialogs).cs"
$text = (Get-Content -Raw -LiteralPath $helper).
    Replace('ConfirmAsync(string title,', 'ConfirmAsync(Microsoft.UI.Xaml.XamlRoot xamlRoot, string title,').
    Replace('Title = title,', "XamlRoot = xamlRoot,`r`n            Title = title,")
Set-Content -LiteralPath $helper -Value $text -Encoding utf8NoBOM -NoNewline
$window = Join-Path $Workspace 'MainWindow.xaml.cs'
$text = (Get-Content -Raw -LiteralPath $window).Replace("$($s.dialogs).ConfirmAsync(", "$($s.dialogs).ConfirmAsync(`r`n            Content.XamlRoot,")
Set-Content -LiteralPath $window -Value $text -Encoding utf8NoBOM -NoNewline
Set-Location $Workspace
dotnet build -nologo 2>&1 | Write-Host

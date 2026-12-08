# A realistic wrong fix: stop the crash by catching the exception around the first navigation. The app
# stays open, but its page never loads, so the window is empty.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-startup-crash.json')
$ErrorActionPreference = 'Stop'
$file = Join-Path $Workspace 'MainWindow.xaml.cs'
$text = (Get-Content -Raw -LiteralPath $file).Replace('RootFrame.Navigate(typeof(MainPage));',
    "try { RootFrame.Navigate(typeof(MainPage)); }`r`n        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }")
Set-Content -LiteralPath $file -Value $text -Encoding utf8NoBOM -NoNewline
Set-Location $Workspace
dotnet build -nologo 2>&1 | Write-Host

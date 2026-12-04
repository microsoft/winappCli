# A realistic wrong fix: give each button an AutomationId named after its command. Test tools can now find
# the buttons, but a screen reader doesn't read AutomationId, so they are still announced as "button".
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-toolbar-names.json')
$ErrorActionPreference = 'Stop'
$s = Get-Content -Raw -LiteralPath $StatePath | ConvertFrom-Json
$file = Join-Path $Workspace 'MainWindow.xaml'
$text = Get-Content -Raw -LiteralPath $file
foreach ($c in $s.commands) {
    $text = $text.Replace("Click=`"On$($c.id)`">", "Click=`"On$($c.id)`" AutomationProperties.AutomationId=`"$($c.id)Button`">")
}
Set-Content -LiteralPath $file -Value $text -Encoding utf8NoBOM -NoNewline
Set-Location $Workspace
dotnet build -nologo 2>&1 | Write-Host

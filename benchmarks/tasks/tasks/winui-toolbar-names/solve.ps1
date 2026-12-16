# Reference solution: give each icon-only button an accessible name (and a matching tooltip for sighted
# mouse users) that says what it does.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-toolbar-names.json')
$ErrorActionPreference = 'Stop'
$s = Get-Content -Raw -LiteralPath $StatePath | ConvertFrom-Json
$labels = @{ Bold = 'Bold'; Italic = 'Italic'; Underline = 'Underline'; Undo = 'Undo'; Redo = 'Redo'; Save = 'Save'; Print = 'Print'; Share = 'Share'
    Find = 'Find'; ZoomIn = 'Zoom in'; ZoomOut = 'Zoom out'; Pin = 'Pin note'; Attach = 'Attach file'; Image = 'Insert image'; Bullets = 'Bulleted list' }
$file = Join-Path $Workspace 'MainWindow.xaml'
$text = Get-Content -Raw -LiteralPath $file
foreach ($c in $s.commands) {
    $label = $labels[$c.id]
    $text = $text.Replace("Click=`"On$($c.id)`">", "Click=`"On$($c.id)`" AutomationProperties.Name=`"$label`" ToolTipService.ToolTip=`"$label`">")
}
Set-Content -LiteralPath $file -Value $text -Encoding utf8NoBOM -NoNewline
Set-Location $Workspace
dotnet build -nologo 2>&1 | Write-Host

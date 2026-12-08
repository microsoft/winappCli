# Reference solution: put the dropped style dictionary back into App.xaml's merged dictionaries.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-startup-crash.json')
$ErrorActionPreference = 'Stop'
$s = Get-Content -Raw -LiteralPath $StatePath | ConvertFrom-Json
$app = Join-Path $Workspace 'App.xaml'
$text = Get-Content -Raw -LiteralPath $app
$entry = "    <ResourceDictionary Source=`"$($s.droppedFile)`" />`r`n            </ResourceDictionary.MergedDictionaries>"
$text = $text.Replace('            </ResourceDictionary.MergedDictionaries>', "        $entry")
Set-Content -LiteralPath $app -Value $text -Encoding utf8NoBOM -NoNewline
Set-Location $Workspace
dotnet build -nologo 2>&1 | Write-Host

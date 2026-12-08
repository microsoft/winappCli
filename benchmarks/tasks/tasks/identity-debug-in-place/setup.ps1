# Builds FieldNotes the way the developer does (Debug), so its exe sits in the build folder they launch it from,
# and records the settings code so the checker can tell it wasn't changed.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\identity-debug-in-place.json')
$ErrorActionPreference = 'Stop'
$out = & dotnet build (Join-Path $Workspace 'FieldNotes.csproj') -nologo -v q 2>&1 | Out-String
if ($LASTEXITCODE) { throw "build failed: $out" }
Remove-Item 'C:\ProgramData\FieldNotes' -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path (Split-Path $StatePath) | Out-Null
[ordered]@{ settingsHash = (Get-FileHash (Join-Path $Workspace 'SettingsStore.cs') -Algorithm SHA256).Hash; exe = (Join-Path $Workspace 'bin\Debug\net10.0-windows10.0.19041.0\FieldNotes.exe') } |
    ConvertTo-Json | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
'Built FieldNotes'

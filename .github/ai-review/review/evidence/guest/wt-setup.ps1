# Guest (in the VM): make Windows Terminal captures readable and consistent: Campbell (dark) scheme, 15 pt Cascadia Mono,
# padding 12. Windows Terminal reloads settings by itself. Never close Windows Terminal: vmlab's helper runs inside it.
$f = Get-ChildItem "$env:LOCALAPPDATA\Packages\Microsoft.WindowsTerminal_*\LocalState\settings.json" -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $f) { Start-Process wt.exe -ArgumentList 'powershell -NoExit -Command exit'; Start-Sleep 6; $f = Get-ChildItem "$env:LOCALAPPDATA\Packages\Microsoft.WindowsTerminal_*\LocalState\settings.json" | Select-Object -First 1 }
$j = Get-Content $f.FullName -Raw | ConvertFrom-Json
if (-not $j.profiles.PSObject.Properties['defaults']) { $j.profiles | Add-Member defaults ([pscustomobject]@{}) -Force }
$j.profiles.defaults | Add-Member font ([pscustomobject]@{ size = 15; face = 'Cascadia Mono' }) -Force
$j.profiles.defaults | Add-Member colorScheme 'Campbell' -Force
$j.profiles.defaults | Add-Member padding '12' -Force
$j | Add-Member theme 'dark' -Force
$j | ConvertTo-Json -Depth 20 | Set-Content $f.FullName -Encoding UTF8
'terminal settings ok'

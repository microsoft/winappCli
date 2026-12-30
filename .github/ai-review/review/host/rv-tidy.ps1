# Actions lane: minimizes the runner's own windows (the hosted-compute agent's console, the System Properties dialog the
# image leaves open) so recordings and screenshots show only the apps under test. Never closes or kills anything.
#   & C:\rv\tools\host\rv-tidy.ps1
Add-Type -Namespace RvTidy -Name W -MemberDefinition '[DllImport("user32.dll")] public static extern bool ShowWindowAsync(System.IntPtr h, int n);' -ErrorAction SilentlyContinue
$me = [Environment]::UserName
Get-Process -IncludeUserName -ErrorAction SilentlyContinue |
  Where-Object { $_.MainWindowHandle -ne 0 -and $_.UserName -like "*\$me" -and ($_.MainWindowTitle -match 'hosted-compute-agent|System Properties' -or $_.ProcessName -eq 'SystemPropertiesPerformance') } |
  ForEach-Object { [void][RvTidy.W]::ShowWindowAsync($_.MainWindowHandle, 6); "minimized: $($_.ProcessName) '$($_.MainWindowTitle)'" }

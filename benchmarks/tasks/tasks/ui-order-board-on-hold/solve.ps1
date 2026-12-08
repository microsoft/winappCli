# Reference solution: read every row of the virtualized list through UI Automation's item container support (which
# reaches rows that aren't scrolled into view), and keep every order whose status is exactly "On hold". Scrolling and
# reading the visible rows stopped short of the list's end in Windows Sandbox, so this solution doesn't depend on it.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$ae = [System.Windows.Automation.AutomationElement]

$proc = Get-Process OrderBoard -ErrorAction Stop | Where-Object MainWindowHandle -ne 0 | Select-Object -First 1
if (-not $proc) { throw 'Order Board has no window' }
$window = $ae::FromHandle($proc.MainWindowHandle)
$byId = { param($id) [System.Windows.Automation.PropertyCondition]::new($ae::AutomationIdProperty, $id) }
$list = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (& $byId 'OrdersList'))
if (-not $list) { throw 'No OrdersList' }
$header = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.PropertyCondition]::new($ae::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)).Current.Name
$total = [int][regex]::Match($header, '\((\d+)\)').Groups[1].Value

$container = $list.GetCurrentPattern([System.Windows.Automation.ItemContainerPattern]::Pattern)
$seen = [System.Collections.Generic.HashSet[string]]::new()
$held = [System.Collections.Generic.HashSet[string]]::new()
$item = $null
while ($true) {
    $item = $container.FindItemByProperty($item, $null, $null)
    if (-not $item) { break }
    $name = [string]$item.Current.Name
    if ($name -notmatch 'SO-\d{6}') {
        $v = $null
        if ($item.TryGetCurrentPattern([System.Windows.Automation.VirtualizedItemPattern]::Pattern, [ref]$v)) { $v.Realize(); $name = [string]$item.Current.Name }
    }
    $number = [regex]::Match($name, 'SO-\d{6}').Value
    if (-not $number) { continue }
    [void]$seen.Add($number)
    # A row's name carries its status; "Hold released" must not count.
    if ($name -match '\bOn hold\b') { [void]$held.Add($number) }
}
Write-Host "rows seen: $($seen.Count) of $total; on hold: $($held.Count)"
Set-Content (Join-Path $Workspace 'on-hold.txt') (@($held) | Sort-Object) -Encoding utf8NoBOM
if ($total -and $seen.Count -lt $total) { throw "Read $($seen.Count) of $total rows" }
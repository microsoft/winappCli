# Reference solution: a UI test that reads this run's counts, search and parts from docs\acceptance.md and
# checks them against the running app. The list is virtualized, so a part near the end is not in the UI tree
# until it is scrolled into view: the test asks the list for the item and realizes it, or scrolls until it shows.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-uitest-search-list.json')
$ErrorActionPreference = 'Stop'
$test = Join-Path $Workspace 'tests\ui\run-ui-tests.ps1'
New-Item -ItemType Directory -Force -Path (Split-Path $test) | Out-Null
Set-Content -LiteralPath $test -Encoding utf8NoBOM -Value @'
# Checks Parts Catalog against docs\acceptance.md. Usage: pwsh -File tests\ui\run-ui-tests.ps1 -ProcessId <pid>
param([Parameter(Mandatory)][int]$ProcessId)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$AE = [System.Windows.Automation.AutomationElement]
$scope = [System.Windows.Automation.TreeScope]

$spec = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '..\..\docs\acceptance.md')
function Get-Cell([string]$Label) {
    $m = [regex]::Match($spec, '(?m)^\|\s*' + [regex]::Escape($Label) + '\s*\|\s*(.+?)\s*\|\s*$')
    if (-not $m.Success) { throw "docs\acceptance.md has no '$Label' row" }
    return $m.Groups[1].Value.Trim().Trim('`')
}
$countAll = Get-Cell 'Count with no search'
$deep = Get-Cell 'Part near the end of the list'
$query = Get-Cell 'Search text'
$countSearch = Get-Cell 'Count for that search'
$example = Get-Cell 'A part that must be in those results'

function Find-Element([string]$Id, [int]$TimeoutSeconds = 10) {
    $byPid = [System.Windows.Automation.PropertyCondition]::new($AE::ProcessIdProperty, $ProcessId)
    $byId = [System.Windows.Automation.PropertyCondition]::new($AE::AutomationIdProperty, $Id)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        foreach ($w in $AE::RootElement.FindAll($scope::Children, $byPid)) {
            $e = $w.FindFirst($scope::Descendants, $byId)
            if ($e) { return $e }
        }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)
    throw "no element '$Id'"
}

function Wait-Count([string]$Expected) {
    $deadline = (Get-Date).AddSeconds(8)
    do {
        $actual = (Find-Element 'ResultCountText').Current.Name
        if ($actual -eq $Expected) { return }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)
    throw "the count reads '$actual', expected '$Expected'"
}

function Set-Search([string]$Text) {
    $box = Find-Element 'SearchBox'
    $box.SetFocus()
    $box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($Text)
}

function Get-Scroller($List) {
    $isScroll = [System.Windows.Automation.PropertyCondition]::new($AE::IsScrollPatternAvailableProperty, $true)
    foreach ($e in @($List) + @($List.FindAll($scope::Descendants, $isScroll))) {
        try { return $e.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern) } catch { }
    }
    return $null
}

function Find-Part([string]$Name) {
    # The list only creates rows near what's on screen, so a part further down must be brought into view first.
    $list = Find-Element 'PartList'
    # A row is a list item named after its part; matching the name alone also accepts the row's text.
    $byName = [System.Windows.Automation.PropertyCondition]::new($AE::NameProperty, $Name)
    $hit = $list.FindFirst($scope::Descendants, $byName)
    if ($hit) { return $hit }
    try {
        $container = $list.GetCurrentPattern([System.Windows.Automation.ItemContainerPattern]::Pattern)
        $item = $container.FindItemByProperty($null, $AE::NameProperty, $Name)
        if ($item) {
            try { $item.GetCurrentPattern([System.Windows.Automation.VirtualizedItemPattern]::Pattern).Realize() } catch { }
            try { $item.GetCurrentPattern([System.Windows.Automation.ScrollItemPattern]::Pattern).ScrollIntoView() } catch { }
            Start-Sleep -Milliseconds 400
            $hit = $list.FindFirst($scope::Descendants, $byName)
            if ($hit) { return $hit }
        }
    }
    catch { }
    $scroller = Get-Scroller $list
    if ($scroller -and $scroller.Current.VerticallyScrollable) {
        for ($p = 0; $p -le 100; $p += 2) {
            $scroller.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, [double]$p)
            Start-Sleep -Milliseconds 150
            $hit = $list.FindFirst($scope::Descendants, $byName)
            if ($hit) { return $hit }
        }
        $scroller.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, 0.0)
    }
    return $null
}

$results = [System.Collections.Generic.List[object]]::new()
function Test-Step([string]$Name, [scriptblock]$Body) {
    try { & $Body; $results.Add([pscustomobject]@{ Name = $Name; Ok = $true; Detail = '' }) }
    catch { $results.Add([pscustomobject]@{ Name = $Name; Ok = $false; Detail = "$($_.Exception.Message)" }) }
}

try {
    [void](Find-Element 'PartList' 30)

    Test-Step 'The full catalog is listed' {
        Wait-Count $countAll
        if (-not (Find-Part $deep)) { throw "'$deep' is not in the list" }
    }

    Test-Step 'Search ignores case and word order' {
        Set-Search $query
        Wait-Count $countSearch
        if (-not (Find-Part $example)) { throw "'$example' is not in the results" }
        $words = $query.Split(' ', [StringSplitOptions]::RemoveEmptyEntries)
        $rowTypes = [System.Windows.Automation.OrCondition]::new(
            [System.Windows.Automation.PropertyCondition]::new($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem),
            [System.Windows.Automation.PropertyCondition]::new($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text))
        $rows = @((Find-Element 'PartList').FindAll($scope::Descendants, $rowTypes) | Where-Object { $_.Current.Name })
        if ($rows.Count -eq 0) { throw 'the results list is empty' }
        foreach ($row in $rows) {
            $name = $row.Current.Name
            foreach ($w in $words) { if ($name.IndexOf($w, [StringComparison]::OrdinalIgnoreCase) -lt 0) { throw "'$name' is listed but does not contain '$w'" } }
        }
    }

    Test-Step 'Clearing the search brings everything back' {
        Set-Search ''
        Wait-Count $countAll
        if (-not (Find-Part $deep)) { throw "'$deep' is not in the list after clearing the search" }
    }
}
catch { $results.Add([pscustomobject]@{ Name = 'Setup'; Ok = $false; Detail = "$($_.Exception.Message)" }) }

foreach ($t in $results) { Write-Host ("{0} {1}{2}" -f ($(if ($t.Ok) { 'PASS' } else { 'FAIL' }), $t.Name, $(if ($t.Detail) { ": $($t.Detail)" }))) }
$failed = @($results | Where-Object { -not $_.Ok }).Count
Write-Host "$($results.Count - $failed) passed, $failed failed"
exit ([int]($failed -gt 0 -or $results.Count -eq 0))
'@
"wrote $test"

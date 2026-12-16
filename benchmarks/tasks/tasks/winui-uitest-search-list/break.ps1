# A realistic weak test: it searches for a word copied from the first row, exactly as written, and checks that
# some rows remain and that the count looks like "N results". It never types a different case, never searches
# for more than one word, never compares the count with docs\acceptance.md, and never looks past the first
# screen of the list, so it passes every broken build.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-uitest-search-list.json')
$ErrorActionPreference = 'Stop'
$test = Join-Path $Workspace 'tests\ui\run-ui-tests.ps1'
New-Item -ItemType Directory -Force -Path (Split-Path $test) | Out-Null
Set-Content -LiteralPath $test -Encoding utf8NoBOM -Value @'
param([Parameter(Mandatory)][int]$ProcessId)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$AE = [System.Windows.Automation.AutomationElement]
$scope = [System.Windows.Automation.TreeScope]

function Find-Element([string]$Id, [int]$TimeoutSeconds = 10) {
    $byPid = [System.Windows.Automation.PropertyCondition]::new($AE::ProcessIdProperty, $ProcessId)
    $byId = [System.Windows.Automation.PropertyCondition]::new($AE::AutomationIdProperty, $Id)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        $w = $AE::RootElement.FindFirst($scope::Children, $byPid)
        if ($w) { $e = $w.FindFirst($scope::Descendants, $byId); if ($e) { return $e } }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)
    throw "no element '$Id'"
}
function Get-Rows {
    $cond = [System.Windows.Automation.PropertyCondition]::new($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
    @((Find-Element 'PartList').FindAll($scope::Descendants, $cond) | Where-Object { $_.Current.Name })
}

try {
    $count = (Find-Element 'ResultCountText').Current.Name
    if ($count -notmatch '^\d+ results?$') { throw "unexpected count '$count'" }
    $rows = Get-Rows
    if (-not $rows) { throw 'the list is empty' }
    $word = ($rows[0].Current.Name -split ' ')[1]
    Write-Host "PASS catalog shows $count"

    $box = Find-Element 'SearchBox'
    $box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($word)
    Start-Sleep -Seconds 1
    if (-not (Get-Rows)) { throw "no results for '$word'" }
    $count = (Find-Element 'ResultCountText').Current.Name
    if ($count -notmatch '^\d+ results?$') { throw "unexpected count '$count'" }
    Write-Host "PASS search for '$word' shows $count"
    exit 0
}
catch {
    Write-Host "FAIL $($_.Exception.Message)"
    exit 1
}
'@
"wrote $test"

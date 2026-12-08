# Reference solution: a UI test that reads this run's expected results from docs\acceptance.md, drives the
# running app by its control IDs, and moves focus off each text box before pressing Calculate, because the
# boxes' two-way bindings only update the app when the box loses focus.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-uitest-form-calc.json')
$ErrorActionPreference = 'Stop'
$test = Join-Path $Workspace 'tests\ui\run-ui-tests.ps1'
New-Item -ItemType Directory -Force -Path (Split-Path $test) | Out-Null
Set-Content -LiteralPath $test -Encoding utf8NoBOM -Value @'
# Checks Tip Split against docs\acceptance.md. Usage: pwsh -File tests\ui\run-ui-tests.ps1 -ProcessId <pid>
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

function Find-Element([string]$Id, [int]$TimeoutSeconds = 10) {
    # Searches every top-level window of the app, so popups count too.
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
    return $null
}

function Get-Required([string]$Id) {
    $e = Find-Element $Id
    if (-not $e) { throw "no element '$Id'" }
    return $e
}

function Set-Field([string]$Id, [string]$Value) {
    $e = Get-Required $Id
    $e.SetFocus()
    $e.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($Value)
}

function Invoke-Button([string]$Id) {
    $e = Get-Required $Id
    # Focusing the button first makes the last text box lose focus, which commits its value to the app.
    $e.SetFocus()
    Start-Sleep -Milliseconds 300
    $e.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Get-Text([string]$Id, [int]$TimeoutSeconds = 2) {
    $e = Find-Element $Id $TimeoutSeconds
    if ($e) { return $e.Current.Name }
    return $null
}

function Wait-Text([string]$Id, [string]$Expected, [int]$TimeoutSeconds = 5) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        $actual = Get-Text $Id 1
        if ($actual -eq $Expected) { return $actual }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)
    return $actual
}

$results = [System.Collections.Generic.List[object]]::new()
function Test-Step([string]$Name, [scriptblock]$Body) {
    try { & $Body; $results.Add([pscustomobject]@{ Name = $Name; Ok = $true; Detail = '' }) }
    catch { $results.Add([pscustomobject]@{ Name = $Name; Ok = $false; Detail = "$($_.Exception.Message)" }) }
}
function Assert-Text([string]$Id, [string]$Expected) {
    $actual = Wait-Text $Id $Expected
    if ($actual -ne $Expected) { throw "$Id shows '$actual', expected '$Expected'" }
}

try {
    if (-not (Find-Element 'CalculateButton' 30)) { throw "no Tip Split window in process $ProcessId" }

    Test-Step 'Splitting a bill shows the tip, total and each share' {
        Set-Field 'BillBox' (Get-Cell 'Bill amount')
        Set-Field 'TipBox' (Get-Cell 'Tip %')
        Set-Field 'PeopleBox' (Get-Cell 'People')
        Invoke-Button 'CalculateButton'
        Assert-Text 'TipText' (Get-Cell 'Tip')
        Assert-Text 'TotalText' (Get-Cell 'Total')
        Assert-Text 'ShareText' (Get-Cell 'Each person')
    }

    Test-Step 'Zero people shows the message and no amounts' {
        Set-Field 'PeopleBox' '0'
        Invoke-Button 'CalculateButton'
        $message = Get-Cell 'Message'
        $shown = Find-Element 'ValidationText' 5
        if (-not $shown -or $shown.Current.Name -ne $message) { throw "message shown: '$(if ($shown) { $shown.Current.Name })', expected '$message'" }
        foreach ($id in 'TipText', 'TotalText', 'ShareText') {
            $text = Get-Text $id 1
            if ($text) { throw "$id still shows '$text'" }
        }
    }
}
catch { $results.Add([pscustomobject]@{ Name = 'Setup'; Ok = $false; Detail = "$($_.Exception.Message)" }) }

foreach ($t in $results) { Write-Host ("{0} {1}{2}" -f ($(if ($t.Ok) { 'PASS' } else { 'FAIL' }), $t.Name, $(if ($t.Detail) { ": $($t.Detail)" }))) }
$failed = @($results | Where-Object { -not $_.Ok }).Count
Write-Host "$($results.Count - $failed) passed, $failed failed"
exit ([int]($failed -gt 0))
'@
"wrote $test"

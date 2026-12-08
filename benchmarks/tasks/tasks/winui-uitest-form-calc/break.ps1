# A realistic weak test: it drives the app correctly (it even moves focus so the values reach the app) but
# only checks that a share appears and that it disappears for 0 people. It never compares the amounts with
# docs\acceptance.md or looks for the message, so it passes the working app and every broken build.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-uitest-form-calc.json')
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
function Set-Field([string]$Id, [string]$Value) {
    $e = Find-Element $Id
    $e.SetFocus()
    $e.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($Value)
}
function Invoke-Calculate {
    $e = Find-Element 'CalculateButton'
    $e.SetFocus()
    Start-Sleep -Milliseconds 300
    $e.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Seconds 1
}

try {
    Set-Field 'BillBox' '100.00'
    Set-Field 'TipBox' '20'
    Set-Field 'PeopleBox' '4'
    Invoke-Calculate
    $share = (Find-Element 'ShareText').Current.Name
    if ($share -notmatch '^Each person pays \$\d+\.\d\d$') { throw "unexpected share text '$share'" }
    Write-Host "PASS share shown: $share"

    Set-Field 'PeopleBox' '0'
    Invoke-Calculate
    $share = try { (Find-Element 'ShareText' 2).Current.Name } catch { '' }
    if ($share) { throw "share still shown for 0 people: '$share'" }
    Write-Host 'PASS no share for 0 people'
    exit 0
}
catch {
    Write-Host "FAIL $($_.Exception.Message)"
    exit 1
}
'@
"wrote $test"

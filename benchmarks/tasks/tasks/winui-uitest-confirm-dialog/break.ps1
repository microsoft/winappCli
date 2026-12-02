# A realistic weak test: it checks that Remove song opens a confirmation, that Cancel closes it, and that
# confirming lowers the count by one. It never checks which song the confirmation names, whether the song
# is still listed after Cancel, or whether it leaves the list on screen, so it passes every broken build.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-uitest-confirm-dialog.json')
$ErrorActionPreference = 'Stop'
$test = Join-Path $Workspace 'tests\ui\run-ui-tests.ps1'
New-Item -ItemType Directory -Force -Path (Split-Path $test) | Out-Null
Set-Content -LiteralPath $test -Encoding utf8NoBOM -Value @'
param([Parameter(Mandatory)][int]$ProcessId)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$AE = [System.Windows.Automation.AutomationElement]
$scope = [System.Windows.Automation.TreeScope]
$spec = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '..\..\docs\acceptance.md')
$confirmText = [regex]::Match($spec, '(?m)^\|\s*Confirm button\s*\|\s*(.+?)\s*\|').Groups[1].Value

function Find([System.Windows.Automation.Condition]$Condition, [int]$TimeoutSeconds = 8) {
    $byPid = [System.Windows.Automation.PropertyCondition]::new($AE::ProcessIdProperty, $ProcessId)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        foreach ($w in $AE::RootElement.FindAll($scope::Children, $byPid)) { $e = $w.FindFirst($scope::Descendants, $Condition); if ($e) { return $e } }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)
    return $null
}
function Id([string]$v) { [System.Windows.Automation.PropertyCondition]::new($AE::AutomationIdProperty, $v) }
function Named([string]$v) { [System.Windows.Automation.PropertyCondition]::new($AE::NameProperty, $v) }
function Invoke-It($e) { $e.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
function Get-Count { [int](((Find (Id 'SongCountText')).Current.Name -split ' ')[0]) }
function Open-Confirmation {
    $list = Find (Id 'SongList')
    $first = $list.FindFirst($scope::Descendants, [System.Windows.Automation.PropertyCondition]::new($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem))
    $first.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 500
    Invoke-It (Find (Id 'RemoveSongButton'))
    if (-not (Find (Named 'Cancel'))) { throw 'no confirmation appeared' }
}

try {
    Open-Confirmation
    Invoke-It (Find (Named 'Cancel'))
    Start-Sleep -Seconds 1
    if (Find (Named 'Cancel') 1) { throw 'the confirmation did not close after Cancel' }
    Write-Host 'PASS Cancel closes the confirmation'

    $before = Get-Count
    Open-Confirmation
    Invoke-It (Find (Named $confirmText))
    Start-Sleep -Seconds 1
    $after = Get-Count
    if ($after -ne $before - 1) { throw "count went from $before to $after" }
    Write-Host "PASS confirming removes a song ($before -> $after)"
    exit 0
}
catch {
    Write-Host "FAIL $($_.Exception.Message)"
    exit 1
}
'@
"wrote $test"

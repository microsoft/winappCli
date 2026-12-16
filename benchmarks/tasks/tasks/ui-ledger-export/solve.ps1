# Reference solution: File > Export..., pick CSV, clear "Include paid invoices", Next, then type the path into
# the standard Save As dialog and save.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
$app = 'FabrikamLedger'
$target = 'C:\src\ledger-exports\unpaid-invoices.csv'

function Get-WindowHandle([string]$Title) {
    foreach ($i in 1..40) {
        $w = @(winapp ui list-windows -a $app --json 2>$null | ConvertFrom-Json) | Where-Object title -eq $Title | Select-Object -First 1
        if ($w) { return $w.hwnd }
        Start-Sleep -Milliseconds 500
    }
    throw "No '$Title' window"
}

winapp ui invoke FileMenu -a $app --action expand 2>&1 | Write-Host
winapp ui invoke ExportMenuItem -a $app 2>&1 | Write-Host
$dialog = Get-WindowHandle 'Export invoices'
winapp ui invoke FormatCsv -w $dialog --action select 2>&1 | Write-Host
winapp ui invoke IncludePaid -w $dialog --action toggle-off 2>&1 | Write-Host
winapp ui invoke NextButton -w $dialog 2>&1 | Write-Host
$save = Get-WindowHandle 'Save export'
# The Save dialog keeps its own copy of the file name and updates it only from typing: setting the box's text through
# UI Automation shows the new name but saves under the default one. So clear the box, type the path, and confirm it.
$named = $false
foreach ($via in 'post-message', 'post-message', 'send-input', 'send-input') {
    winapp ui set-value 1001 '' -w $save 2>&1 | Out-Null
    winapp ui send-keys $target --target 1001 -w $save --verbatim --via $via 2>&1 | Write-Host
    Start-Sleep -Milliseconds 500
    if (((winapp ui get-value 1001 -w $save 2>$null | Out-String).Trim()) -eq $target) { $named = $true; break }
}
if (-not $named) { throw "The Save dialog's file name never read back as $target" }
winapp ui invoke 1 -w $save --action invoke 2>&1 | Write-Host
foreach ($i in 1..10) { if (Test-Path $target) { break }; Start-Sleep -Milliseconds 500 }
# If the dialog is still open, press Enter in the file name box, as a user would.
if (-not (Test-Path $target) -and @(winapp ui list-windows -a $app --json 2>$null | ConvertFrom-Json | Where-Object title -eq 'Save export').Count) {
    winapp ui send-keys enter --target 1001 -w $save 2>&1 | Write-Host
    foreach ($i in 1..10) { if (Test-Path $target) { break }; Start-Sleep -Milliseconds 500 }
}
winapp ui yield 2>&1 | Out-Null
if (-not (Test-Path $target)) { throw "The export did not write $target" }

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
# The dialog fills in its default file name just after it opens and can overwrite a name set too early, so set it
# until it reads back, typing it if setting the value doesn't stick.
$named = $false
foreach ($i in 1..10) {
    if ($i -le 5) { winapp ui set-value 1001 $target -w $save 2>&1 | Write-Host }
    else { winapp ui send-keys $target --target 1001 -w $save --verbatim --via send-input 2>&1 | Write-Host }
    Start-Sleep -Milliseconds 500
    if (((winapp ui get-value 1001 -w $save 2>$null | Out-String).Trim()) -eq $target) { $named = $true; break }
    if ($i -gt 5) { winapp ui send-keys 'ctrl+a delete' --target 1001 -w $save --via send-input 2>&1 | Out-Null }
}
if (-not $named) { throw "The Save dialog's file name never read back as $target" }
winapp ui invoke 1 -w $save --action invoke 2>&1 | Write-Host
foreach ($i in 1..20) { if (Test-Path $target) { break }; Start-Sleep -Milliseconds 500 }
winapp ui yield 2>&1 | Out-Null
if (-not (Test-Path $target)) { throw "The export did not write $target" }

# Realistic wrong solution: a step skipped. It drives the whole export through both dialogs, picks CSV and saves
# to the right path, but leaves "Include paid invoices" ticked, so the file holds every invoice, not only the
# unpaid ones the user asked for.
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
winapp ui invoke NextButton -w $dialog 2>&1 | Write-Host
$save = Get-WindowHandle 'Save export'
winapp ui set-value 1001 $target -w $save 2>&1 | Write-Host
winapp ui invoke 1 -w $save --action invoke 2>&1 | Write-Host
foreach ($i in 1..20) { if (Test-Path $target) { break }; Start-Sleep -Milliseconds 500 }
winapp ui yield 2>&1 | Out-Null

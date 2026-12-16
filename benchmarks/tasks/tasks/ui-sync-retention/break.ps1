# Realistic wrong solution: a step skipped. It finds the archive retention page and sets both values on screen,
# but never presses Apply, so nothing is saved and the servers keep the old policy.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
$app = 'ContosoSyncAdmin'

$paths = @(
    @{ expand = @('Storage', 'Archive'); leaf = 'Retention'; root = 'Archive' }
    @{ expand = @('Data', 'Lifecycle'); leaf = 'Archived files'; root = 'Lifecycle' }
    @{ expand = @('Policies', 'Retention'); leaf = 'Archive'; root = 'Retention' }
)
foreach ($p in $paths) {
    foreach ($node in $p.expand) { winapp ui invoke $node -a $app --type TreeItem --action expand 2>&1 | Out-Null }
    winapp ui invoke $p.leaf -a $app --type TreeItem --action select 2>&1 | Out-Null
    winapp ui wait-for ArchiveKeepDays -a $app --timeout 2000 2>&1 | Out-Null
    if ($LASTEXITCODE -eq 0) { break }
}
winapp ui set-value ArchiveKeepDays 45 -a $app 2>&1 | Write-Host
winapp ui invoke ArchiveOnExpiry -a $app --action expand 2>&1 | Write-Host
winapp ui invoke 'Delete permanently' -a $app --type ListItem --action select 2>&1 | Write-Host
winapp ui invoke ArchiveOnExpiry -a $app --action collapse 2>&1 | Out-Null
winapp ui yield 2>&1 | Out-Null

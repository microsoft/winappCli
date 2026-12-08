# Reference solution: find the archive retention page in the category tree (its place changes per launch),
# set the days slider and the expiry choice, then Apply.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
$app = 'ContosoSyncAdmin'

$paths = @(
    @{ expand = @('Storage', 'Archive'); leaf = 'Retention'; root = 'Archive' }
    @{ expand = @('Data', 'Lifecycle'); leaf = 'Archived files'; root = 'Lifecycle' }
    @{ expand = @('Policies', 'Retention'); leaf = 'Archive'; root = 'Retention' }
)
$found = $false
foreach ($p in $paths) {
    foreach ($node in $p.expand) { winapp ui invoke $node -a $app --type TreeItem --action expand 2>&1 | Out-Null }
    winapp ui invoke $p.leaf -a $app --type TreeItem --action select 2>&1 | Out-Null
    winapp ui wait-for ArchiveKeepDays -a $app --timeout 2000 2>&1 | Out-Null
    if ($LASTEXITCODE -eq 0) { $found = $true; break }
}
if (-not $found) { throw 'Could not find the archive retention page' }

winapp ui set-value ArchiveKeepDays 45 -a $app 2>&1 | Write-Host
winapp ui invoke ArchiveOnExpiry -a $app --action expand 2>&1 | Write-Host
# Both expiry lists have a 'Delete permanently' item, so pick it inside this one.
winapp ui invoke 'Delete permanently' -a $app --type ListItem --root ArchiveOnExpiry --action select 2>&1 | Write-Host
winapp ui invoke ArchiveOnExpiry -a $app --action collapse 2>&1 | Out-Null
winapp ui invoke ApplyButton -a $app 2>&1 | Write-Host
Start-Sleep -Seconds 1
winapp ui yield 2>&1 | Out-Null
$saved = Get-Content -Raw 'C:\ProgramData\ContosoSync\settings.json'
Write-Host $saved
$s = $saved | ConvertFrom-Json
if ($s.'archive.keepDays' -ne '45' -or $s.'archive.onExpiry' -ne 'Delete permanently') { throw 'The archive retention settings were not saved' }

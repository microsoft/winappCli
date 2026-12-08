#Requires -Version 7.4
<#
.SYNOPSIS
    Which package versions each app actually restored: the Windows App SDK, the Windows SDK Build Tools and the package
    sources restore used, read from every obj\project.assets.json under -Path. Read-only. Prints markdown and writes
    -Json when given.
.EXAMPLE
    pwsh benchmarks\actions\restored-packages.ps1 -Path C:\winapp-bench\runs\dev-pilot-a-box -Label box-4 -Json box-packages.json
#>
param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Label, [string]$Json)
$ErrorActionPreference = 'Stop'
$rows = foreach ($a in Get-ChildItem $Path -Recurse -Filter project.assets.json -File | Where-Object { $_.FullName -notmatch '[\\/]nuget-packages[\\/]' }) {
    $j = Get-Content -Raw $a.FullName | ConvertFrom-Json
    $libs = @($j.libraries.PSObject.Properties | Where-Object { $_.Value.type -eq 'package' } | ForEach-Object Name)
    $pick = { param($rx) (@($libs | Where-Object { $_ -match $rx } | ForEach-Object { ($_ -split '/')[1] }) | Sort-Object { [version](($_ -split '-')[0]) } -Unique) -join ', ' }
    $proj = Split-Path (Split-Path $a.DirectoryName) -Leaf
    # The trial an app belongs to: the attempt folder (row-N-A) or the replay's app folder name.
    $trial = if ($a.FullName -match '[\\/](row-\d+-\d+)[\\/]') { $Matches[1] } else { $proj }
    [pscustomobject]@{
        lane = $Label; trial = $trial; project = $j.project.restore.projectName
        targetFrameworks = (@($j.project.frameworks.PSObject.Properties.Name) -join ', ')
        windowsAppSdk = & $pick '^Microsoft\.WindowsAppSDK/'
        buildTools = & $pick '^Microsoft\.Windows\.SDK\.BuildTools/'
        sources = (@($j.project.restore.sources.PSObject.Properties.Name) -join ', ')
    }
}
$rows = @($rows | Sort-Object trial)
if ($Json) { $rows | ConvertTo-Json -Depth 4 | Set-Content $Json -Encoding utf8 }
"| Lane | Trial | Target framework | Windows App SDK | Windows SDK Build Tools | Package sources |"
"|---|---|---|---|---|---|"
foreach ($r in $rows) { "| $($r.lane) | $($r.trial) | $($r.targetFrameworks) | $($r.windowsAppSdk) | $($r.buildTools) | $($r.sources) |" }

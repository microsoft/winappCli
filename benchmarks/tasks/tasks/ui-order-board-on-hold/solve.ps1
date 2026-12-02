# Reference solution: walk the list from top to bottom, reading the rows that are realized at each step, and
# keep every order whose status is exactly "On hold".
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
$app = 'OrderBoard'

function Get-RealizedRowNames {
    $json = winapp ui search SO- -a $app --max 1000 --json 2>$null | Out-String
    return @(@(($json | ConvertFrom-Json).matches) | ForEach-Object { [string]$_.name } | Where-Object { $_ -match 'SO-\d{6}' })
}

$seen = [System.Collections.Generic.HashSet[string]]::new()
$held = [System.Collections.Generic.HashSet[string]]::new()
function Read-Rows {
    $new = 0
    foreach ($name in Get-RealizedRowNames) {
        $number = [regex]::Match($name, 'SO-\d{6}').Value
        if ($seen.Add($number)) { $new++ }
        # A row's name carries its status; "Hold released" must not count.
        if ($name -match '\bOn hold\b') { [void]$held.Add($number) }
    }
    return $new
}

winapp ui scroll OrdersList --to top -a $app 2>&1 | Out-Null
foreach ($step in 1..30) {
    Start-Sleep -Milliseconds 400
    $new = Read-Rows
    if ($step -gt 1 -and $new -eq 0) { break }
    winapp ui scroll OrdersList --direction down -a $app 2>&1 | Out-Null
}
winapp ui scroll OrdersList --to bottom -a $app 2>&1 | Out-Null
Start-Sleep -Milliseconds 400
[void](Read-Rows)
Write-Host "rows seen: $($seen.Count); on hold: $($held.Count)"
Set-Content (Join-Path $Workspace 'on-hold.txt') (@($held) | Sort-Object) -Encoding utf8NoBOM

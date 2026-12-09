#Requires -Version 7.4
# Box side branch only (not for merge): read-only listing run through the replay action. No replay.
param([Parameter(Mandatory)][string]$Out, [string]$Label, [int[]]$Cores, [int]$Repeat, [string]$DotnetDir, [string]$WinappDir)
$ErrorActionPreference = 'Continue'
New-Item -ItemType Directory -Force $Out | Out-Null
$btCache = Join-Path $env:USERPROFILE '.nuget\packages\microsoft.windows.sdk.buildtools'
Write-Host "Machine NuGet cache Build Tools: $((Get-ChildItem $btCache -Directory -ErrorAction SilentlyContinue | ForEach-Object Name) -join ', ')"
foreach ($p in 'C:\winapp-bench\runs\dev-pilot-a-box', 'C:\winapp-bench\replay') {
    $assets = @(Get-ChildItem $p -Recurse -Filter project.assets.json -File -ErrorAction SilentlyContinue)
    $projs = @(Get-ChildItem $p -Recurse -Filter *.csproj -File -ErrorAction SilentlyContinue | Where-Object FullName -notmatch '[\\/](obj|bin|nuget-packages)[\\/]')
    Write-Host "$p : $($assets.Count) project.assets.json, $($projs.Count) .csproj"
    $projs | Select-Object -First 12 | ForEach-Object { Write-Host "  csproj: $($_.FullName)" }
}
$rows = @(& (Join-Path $PSScriptRoot 'restored-packages.ps1') -Path 'C:\winapp-bench\runs\dev-pilot-a-box' -Label box-4 -Json (Join-Path $Out 'restored-packages.json'))
Write-Host '=== restored-packages (box-4 mirror) BEGIN'; $rows | ForEach-Object { Write-Host $_ }
if (Test-Path (Join-Path $Out 'restored-packages.json')) { Get-Content -Raw (Join-Path $Out 'restored-packages.json') | Write-Host }
Write-Host '=== END'
# The replay's own apps, for comparison (their obj folders under C:\winapp-bench\replay).
$rows2 = @(& (Join-Path $PSScriptRoot 'restored-packages.ps1') -Path 'C:\winapp-bench\replay' -Label box-4-replay -Json (Join-Path $Out 'restored-packages-replay.json'))
Write-Host '=== restored-packages (replay apps) BEGIN'; $rows2 | ForEach-Object { Write-Host $_ }; Write-Host '=== END'
'{"app":"listing-only"}' | Set-Content (Join-Path $Out 'replay.jsonl')
'Listing only; see replay.log.' | Set-Content (Join-Path $Out 'replay.md')
exit 0

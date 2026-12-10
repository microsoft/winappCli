#Requires -Version 7.4
<#
.SYNOPSIS
    Replays the apps benchmark's UI checks (Q0, Q1 Tab traversal, L2) and a keyboard arithmetic check on apps a pilot
    already built, with no agent and no credits. Runs the same way on a GitHub-hosted runner and on a Dev Box, so the
    same apps can be compared across machines. Writes replay.jsonl and replay.md to -Out.
.DESCRIPTION
    Needs: an unlocked desktop (it sends keystrokes to each app; don't use the machine while it runs), the benchmark's
    own .NET (setup-runner.ps1 on a box, prepare-runner.ps1 on a runner), the winapp CLI, and npm ci in benchmarks\apps.
.EXAMPLE
    pwsh benchmarks\actions\replay-ui-checks.ps1 -Out C:\winapp-bench\replay -Label box-4 -Cores 0,4
#>
param(
    [Parameter(Mandatory)][string]$Out,
    [Parameter(Mandatory)][string]$Label,
    # The apps to replay: a zip of app folders. Default: markdown-editor and native-aot apps from the Dec 9-10 rehearsals.
    [string]$AppsUrl = 'https://github.com/Jaylyn-Barbee/winapp-actions-probe/releases/download/replay-apps-2/crash-apps.zip',
    [int]$Repeat = 3,
    # One replay per value: 0 is no limit; 4 pins each app to 4 cores.
    [int[]]$Cores = @(0),
    # A zip of .nupkg files the apps need, added as an extra package source (for machines whose feed lacks new packages).
    [string]$PackagesUrl = 'https://github.com/Jaylyn-Barbee/winapp-actions-probe/releases/download/replay-apps-2/crash-apps-packages.zip',
    # After building, zip every package the apps restored into this file, for -PackagesUrl elsewhere.
    [string]$ExportPackagesTo,
    [string]$DotnetDir = 'C:\winapp-bench\dotnet',
    [string]$WinappDir
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$apps = Join-Path $repo 'benchmarks\apps'
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path

if (-not $WinappDir) {
    $WinappDir = Join-Path $env:TEMP 'replay-winapp'
    if (-not (Test-Path (Join-Path $WinappDir 'winapp.exe'))) {
        $arch = $env:PROCESSOR_ARCHITECTURE -eq 'ARM64' ? 'arm64' : 'x64'
        Invoke-WebRequest "https://github.com/microsoft/winappCli/releases/download/v0.8.0/winappcli-$arch.zip" -OutFile "$WinappDir.zip"
        Expand-Archive "$WinappDir.zip" $WinappDir -Force
    }
}
if (-not (Test-Path (Join-Path $DotnetDir 'dotnet.exe'))) { throw "No benchmark .NET at $DotnetDir. Run setup-runner.ps1 (box) or prepare-runner.ps1 (runner) first." }
# The harness builds and launches apps with the benchmark's .NET first on PATH (it sets DOTNET_ROOT from it).
$env:PATH = "$DotnetDir;$WinappDir;" + (($env:PATH -split ';' | Where-Object { $_ -and $_.TrimEnd('\') -notmatch '\\dotnet$' }) -join ';')
$env:DOTNET_ROOT = $DotnetDir; $env:DOTNET_MULTILEVEL_LOOKUP = '0'
# Restore into a folder of the replay's own, so the machine's NuGet cache (whose newest Windows SDK Build Tools is a pin)
# never gets the packages these apps pull in.
$env:NUGET_PACKAGES = Join-Path $Out 'nuget-packages'
Write-Host "dotnet: $(& dotnet --version); winapp: $(& winapp --version | Select-Object -Last 1)"

if (-not (Test-Path (Join-Path $apps 'node_modules\tsx'))) {
    Push-Location $apps; try { & npm ci --allow-remote=all --no-audit --no-fund | Out-Null } finally { Pop-Location }
    if ($LASTEXITCODE) { throw "npm ci in benchmarks\apps failed (exit $LASTEXITCODE)." }
}

$zip = Join-Path $Out 'apps.zip'; $appRoot = Join-Path $Out 'apps'
Invoke-WebRequest $AppsUrl -OutFile $zip
if (Test-Path $appRoot) { Remove-Item $appRoot -Recurse -Force }
Expand-Archive $zip $appRoot -Force
$dirs = @(Get-ChildItem $appRoot -Directory | Sort-Object Name | ForEach-Object FullName)
if ($PackagesUrl) {
    # The packages the apps restored elsewhere, as an extra source next to this machine's own (a nuget.config above the apps).
    $pkgDir = Join-Path $Out 'packages'
    Invoke-WebRequest $PackagesUrl -OutFile "$pkgDir.zip"
    if (Test-Path $pkgDir) { Remove-Item $pkgDir -Recurse -Force }
    Expand-Archive "$pkgDir.zip" $pkgDir -Force
    "<?xml version=`"1.0`" encoding=`"utf-8`"?><configuration><packageSources><add key=`"replay-packages`" value=`"$pkgDir`" /></packageSources></configuration>" | Set-Content (Join-Path $appRoot 'nuget.config') -Encoding utf8
    Write-Host "Added $(@(Get-ChildItem $pkgDir -Filter *.nupkg).Count) packages from $PackagesUrl as a package source."
}
Write-Host "Replaying $($dirs.Count) apps, $Repeat times each, cores: $($Cores -join ', ')"

$jsonl = Join-Path $Out 'replay.jsonl'
Remove-Item $jsonl -ErrorAction SilentlyContinue
foreach ($c in $Cores) {
    Push-Location $apps
    try { & node --import tsx ../actions/replay-ui-checks.mts @dirs --repeat $Repeat --label "$Label$(if ($c) { "-$($c)cores" })" --cores $c | Tee-Object -FilePath $jsonl -Append }
    finally { Pop-Location }
}

if ($ExportPackagesTo) {
    # Every package in the apps' restore results, copied from the global packages folder as .nupkg files.
    $global = $env:NUGET_PACKAGES ? $env:NUGET_PACKAGES : (Join-Path $env:USERPROFILE '.nuget\packages')
    $stage = Join-Path $Out 'export-packages'; New-Item -ItemType Directory -Force $stage | Out-Null
    foreach ($assets in Get-ChildItem $appRoot -Recurse -Filter project.assets.json) {
        $libs = (Get-Content -Raw $assets.FullName | ConvertFrom-Json).libraries.PSObject.Properties | Where-Object { $_.Value.type -eq 'package' }
        foreach ($l in $libs) {
            $id, $ver = $l.Name -split '/'
            $nupkg = Join-Path $global "$($id.ToLowerInvariant())\$($ver.ToLowerInvariant())\$($id.ToLowerInvariant()).$($ver.ToLowerInvariant()).nupkg"
            if (Test-Path $nupkg) { Copy-Item $nupkg $stage -Force } else { Write-Warning "Not in the global packages folder: $($l.Name)" }
        }
    }
    Compress-Archive (Join-Path $stage '*') $ExportPackagesTo -Force
    Write-Host "Exported $(@(Get-ChildItem $stage).Count) packages to $ExportPackagesTo ($([Math]::Round((Get-Item $ExportPackagesTo).Length / 1MB)) MB)."
}
$rows = @(Get-Content $jsonl | Where-Object { $_ -like '{*' } | ForEach-Object { $_ | ConvertFrom-Json })
$md = [System.Text.StringBuilder]::new()
[void]$md.AppendLine("| Machine | App | Repeat | Window | Still running after 20 s | Crash (first event) | Error |")
[void]$md.AppendLine('|---|---|---|---|---|---|---|')
foreach ($r in $rows) {
    $who, $app = ($r.app -split '/', 2)
    $crash = @($r.PSObject.Properties['crash'] ? $r.crash : @()) | Select-Object -First 1
    $crash = if ($crash) { ("$crash" -replace '\|', '/' -replace '\s+', ' ').Substring(0, [Math]::Min(260, "$crash".Length)) } else { '' }
    $alive = $r.PSObject.Properties['alive20s'] ? $r.alive20s : ''
    $launch = $r.PSObject.Properties['launch'] ? $r.launch : ''
    [void]$md.AppendLine("| $who | $app | $($r.PSObject.Properties['repeat']?.Value) | $launch | $alive | $crash | $(("$($r.PSObject.Properties['error']?.Value)" -replace '\|', '/' -replace '\s+', ' ').Substring(0, [Math]::Min(200, "$($r.PSObject.Properties['error']?.Value)".Length))) |")
}
$md.ToString() | Set-Content (Join-Path $Out 'replay.md') -Encoding utf8
if ($env:GITHUB_STEP_SUMMARY) { $md.ToString() | Add-Content $env:GITHUB_STEP_SUMMARY }
$md.ToString()
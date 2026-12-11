#Requires -Version 7.4
<#
.SYNOPSIS
    Prepares a fresh GitHub-hosted Windows runner to run benchmark trials with run.ps1. It stands in for
    setup-runner.ps1, which sets up a Dev Box (Azure sign-in, automatic sign-in, scheduled tasks) and has nothing
    to do on a runner that exists for one job.
.DESCRIPTION
    - Refuses a runner whose image differs from -ExpectedImageVersion, before anything is installed or any credit is spent.
    - Installs the benchmark's own .NET with exactly the SDKs runner-profile.json pins (the image has many others).
    - Puts the pinned Windows SDK Build Tools in the NuGet cache.
    - Turns on Developer Mode, which `winapp run` needs to register an app from a folder.
    - Makes the Copilot token visible to trials (see the note on WINAPP_BENCH_COPILOT_TOKEN below).
    - Writes C:\winapp-bench\box.json with a lane id that names the runner image, so every trial file records which
      image ran it (machine.box) and summarize-run.ps1 can refuse a run that mixes images.
    The Copilot CLI itself is installed by run.ps1 (npm ci in benchmarks\apps, pinned to the version runner-profile.json names).
.EXAMPLE
    pwsh benchmarks\actions\prepare-runner.ps1 -ExpectedImageVersion 20261129.326.1
#>
param(
    # The image version the run's plan job recorded (dev runs). Empty: record this runner's image and don't compare.
    [string]$ExpectedImageVersion,
    # The Windows build and Visual Studio version the run's plan job recorded (release runs): the parts of the runner
    # image a trial's version fingerprint depends on. A runner on a newer image with the same ones may run.
    [string]$ExpectedToolchain,
    # Only record this runner's image and toolchain (GITHUB_OUTPUT image_version, toolchain); change nothing.
    [switch]$RecordOnly,
    # A paid run: stop here, naming the secret, when the token is missing (a dry run has none on purpose).
    [switch]$RequireToken,
    [string]$StateDir = 'C:\winapp-bench'
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$runnerProfile = Get-Content -Raw (Join-Path $repo 'benchmarks\runner-profile.json') | ConvertFrom-Json

if (-not $env:GITHUB_ACTIONS) { throw 'prepare-runner.ps1 changes machine settings and is only for throwaway GitHub-hosted runners. On a Dev Box, use setup-runner.ps1.' }

# --- The runner image ------------------------------------------------------------------------------------------
$image = [ordered]@{ os = $env:ImageOS; version = $env:ImageVersion; build = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' | ForEach-Object { "$($_.CurrentBuild).$($_.UBR)" }) }
if (-not $image.os -or -not $image.version) { throw 'This runner reports no ImageOS or ImageVersion, so the trial could not record which image ran it.' }
Write-Host "Runner image: $($image.os) $($image.version), Windows build $($image.build)"
# Visual Studio's version, read as the trial fingerprint reads it (msbuild).
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = (Test-Path $vswhere) ? "$(@(& $vswhere -latest -products * -requires Microsoft.Component.MSBuild -property catalog_productDisplayVersion)[-1])".Trim() : ''
$toolchain = "Windows $($image.build), Visual Studio $($vs ? $vs : 'none')"
Write-Host "Toolchain: $toolchain"
if ($ExpectedImageVersion -and $image.version -ne $ExpectedImageVersion) {
    # GitHub rolls a new image out over several days, so jobs of one run can land on different images. One run must
    # use one image; this job stops before spending credits. Rerun the whole run once the rollout has finished.
    throw "This runner has image $($image.version), but this run started on $ExpectedImageVersion. One run never mixes runner images; start a new run."
}
if ($ExpectedToolchain -and $toolchain -ne $ExpectedToolchain) {
    # A release outlasts GitHub's weekly image rollout, so its jobs may land on two images. They may, as long as the
    # Windows build and Visual Studio are the ones the run started with; this job stops before spending credits.
    throw "This runner has $toolchain (image $($image.version)), but this run started on $ExpectedToolchain. One run never mixes Windows builds or Visual Studio versions; start a new run."
}
if ($env:GITHUB_OUTPUT) { "image_version=$($image.version)", "toolchain=$toolchain" | Add-Content $env:GITHUB_OUTPUT }
if ($RecordOnly) { exit 0 }

New-Item -ItemType Directory -Force $StateDir | Out-Null
# Free space on each drive, so a shard's disk use can be compared with runner-profile.json hosted.minFreeDiskGb.
Write-Host "Free space: $((Get-PSDrive -PSProvider FileSystem | Where-Object { $_.Used -or $_.Free } | ForEach-Object { '{0}: {1:N1} of {2:N1} GB' -f $_.Name, ($_.Free / 1GB), (($_.Used + $_.Free) / 1GB) }) -join '; ')"

# --- The benchmark's own .NET ----------------------------------------------------------------------------------
$dotnetRoot = Join-Path $StateDir 'dotnet'
$installer = Join-Path $env:RUNNER_TEMP 'dotnet-install.ps1'
Invoke-WebRequest 'https://dot.net/v1/dotnet-install.ps1' -OutFile $installer
foreach ($sdk in @($runnerProfile.pins.dotnetSdks)) {
    # dotnet-install.ps1 throws when it fails; the pin check below confirms the exact SDK list.
    & $installer -Version $sdk -InstallDir $dotnetRoot -NoPath
}
# For each .NET version runner-profile.json pins: the base runtime (Microsoft.NETCore.App) and the Windows desktop runtime
# (Microsoft.WindowsDesktop.App), installed and checked by the same rule setup-runner.ps1 uses on a box (DevBox.psm1), so
# an app built for .NET 8, 9 or 10 without a bundled runtime can launch.
Import-Module (Join-Path $repo 'benchmarks\runner\lib\DevBox.psm1') -Force
$arch = $env:PROCESSOR_ARCHITECTURE -eq 'ARM64' ? 'arm64' : 'x64'
$runtimePins = @($runnerProfile.pins.PSObject.Properties['dotnetRuntimes']?.Value | Where-Object { $_ })
$have = Get-BenchDotnet -StateDir $StateDir
foreach ($rt in $runtimePins) {
    if ($rt -notin @($have.coreRuntimes)) { & $installer -Runtime dotnet -Version $rt -InstallDir $dotnetRoot -Architecture $arch -NoPath }
    if ($rt -notin @($have.runtimes)) { & $installer -Runtime windowsdesktop -Version $rt -InstallDir $dotnetRoot -Architecture $arch -NoPath }
}

# --- Windows SDK Build Tools in the NuGet cache (what winapp and the tasks harness use) --------------------------
$buildTools = $runnerProfile.pins.windowsSdkBuildTools
if ($buildTools) {
    $fetch = Join-Path $env:RUNNER_TEMP 'buildtools-fetch'
    New-Item -ItemType Directory -Force $fetch | Out-Null
    "<Project Sdk=`"Microsoft.NET.Sdk`"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageDownload Include=`"Microsoft.Windows.SDK.BuildTools`" Version=`"[$buildTools]`" /></ItemGroup></Project>" |
        Set-Content (Join-Path $fetch 'fetch.csproj') -Encoding utf8NoBOM
    & (Join-Path $dotnetRoot 'dotnet.exe') restore (Join-Path $fetch 'fetch.csproj') --nologo -v q
    if ($LASTEXITCODE) { throw "Microsoft.Windows.SDK.BuildTools $buildTools did not download (exit $LASTEXITCODE)." }
    # winapp and the tasks harness use the newest version in the cache, so a newer one the image cached must go
    # (this runner is thrown away after the job).
    $cache = Join-Path ($env:NUGET_PACKAGES ? $env:NUGET_PACKAGES : (Join-Path $env:USERPROFILE '.nuget\packages')) 'microsoft.windows.sdk.buildtools'
    foreach ($d in @(Get-ChildItem $cache -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '^\d+(\.\d+){1,3}$' -and [version]$_.Name -gt [version]$buildTools })) {
        Write-Host "Removing newer cached Build Tools $($d.Name)"; Remove-Item $d.FullName -Recurse -Force
    }
    $newest = @(Get-ChildItem $cache -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '^\d+(\.\d+){1,3}$' } | Sort-Object { [version]$_.Name } -Descending)[0].Name
    if ($newest -ne $buildTools) { throw "The newest cached Build Tools is $newest, not the pinned $buildTools." }
}

# --- Every pin this job controls, checked before any credit is spent --------------------------------------------------
$sdks = @(& (Join-Path $dotnetRoot 'dotnet.exe') --list-sdks | ForEach-Object { ($_ -split ' ')[0] })
if ((($sdks | Sort-Object) -join ',') -ne ((@($runnerProfile.pins.dotnetSdks) | Sort-Object) -join ',')) { throw "The benchmark's .NET has SDKs $($sdks -join ', '); runner-profile.json pins $($runnerProfile.pins.dotnetSdks -join ', ')." }
$bench = Get-BenchDotnet -StateDir $StateDir
$runtimeGap = Get-DotnetRuntimeMismatch -Desktop $bench.runtimes -Core $bench.coreRuntimes -Pins $runtimePins -Root $dotnetRoot
if ($runtimeGap) { throw $runtimeGap }
$copilotPin = (Get-Content -Raw (Join-Path $repo 'benchmarks\apps\package.json') | ConvertFrom-Json).overrides.'@github/copilot'
if ($copilotPin -ne $runnerProfile.pins.copilotCli) { throw "benchmarks\apps\package.json pins Copilot CLI $copilotPin; runner-profile.json pins $($runnerProfile.pins.copilotCli)." }
Write-Host "Pins: .NET SDK $($sdks -join ', '), runtimes $($runtimePins -join ', ') (base and desktop), Build Tools $buildTools, Copilot CLI $copilotPin (run.ps1 refuses a copilot.exe that reports another version)."

# --- Developer Mode, as the repo's own UI test job sets it --------------------------------------------------------
reg add 'HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock' /t REG_DWORD /v AllowDevelopmentWithoutDevLicense /d 1 /f | Out-Null

# --- Keys every Windows 11 user has ---------------------------------------------------------------------------------
# Some hosted runners of one image lack the user's Run key (seen in the probe). An app that registers itself to start
# at sign-in by opening that key would then fail the sign-in check (G7) for a reason a real PC never has.
if (-not (Test-Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run')) { New-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Force | Out-Null }

# --- The Copilot token ---------------------------------------------------------------------------------------------
# run.ps1 starts trials from the environment a fresh sign-in gets (the registry's user and machine variables), so a
# token in this job's environment never reaches them. On a Dev Box the token comes from Copilot CLI's own sign-in.
# Here it comes from the workflow secret, saved as this throwaway runner's user variable. The agent can read it, as it
# can on a Dev Box, so the secret must be a fine-grained token with only the Copilot Requests permission.
if ($env:WINAPP_BENCH_COPILOT_TOKEN) {
    # Fail here, before any credits are spent, if the token has expired or been revoked. Only the expiry date is printed.
    try {
        $resp = Invoke-WebRequest -Uri 'https://api.github.com/user' -Headers @{ Authorization = "Bearer $env:WINAPP_BENCH_COPILOT_TOKEN"; 'User-Agent' = 'winapp-benchmark' } -UseBasicParsing -SkipHttpErrorCheck
    }
    catch { throw "Couldn't reach api.github.com to check the Copilot token: $($_.Exception.Message)" }
    if ($resp.StatusCode -eq 401) {
        throw 'The BENCHMARK_COPILOT_TOKEN secret is expired or revoked (GitHub answered 401). Create a new fine-grained token with only the Copilot Requests permission at https://github.com/settings/personal-access-tokens/new, then a repository admin runs: gh secret set BENCHMARK_COPILOT_TOKEN --env benchmark-run --repo <owner>/<repo>'
    }
    if ($resp.StatusCode -ne 200) { throw "Checking the Copilot token returned HTTP $($resp.StatusCode)." }
    $expires = "$($resp.Headers['github-authentication-token-expiration'])"
    Write-Host "Copilot token is valid$(if ($expires) { "; it expires $expires" } else { '; no expiry reported' })."
    [Environment]::SetEnvironmentVariable('COPILOT_GITHUB_TOKEN', $env:WINAPP_BENCH_COPILOT_TOKEN, 'User')
} elseif ($RequireToken) {
    throw 'This paid run has no Copilot token: the benchmark-run environment has no BENCHMARK_COPILOT_TOKEN secret. Create a fine-grained token with only the Copilot Requests permission at https://github.com/settings/personal-access-tokens/new, then a repository admin runs: gh secret set BENCHMARK_COPILOT_TOKEN --env benchmark-run --repo <owner>/<repo>'
} else { Write-Warning 'No WINAPP_BENCH_COPILOT_TOKEN: trials will have no Copilot sign-in. Fine for dry runs and checker validation only.' }

# --- The lane id every trial records -------------------------------------------------------------------------------
# The trial schema allows only lowercase letters, digits and hyphens in a lane id.
$lane = ("actions-$($image.os)-$($image.version)" -replace '[^a-z0-9-]', '-').ToLowerInvariant()
# Recorded, not pinned: tools from the image an agent may use, so a reviewer can see whether they changed between images.
$image.visualStudio = $vs ? $vs : $null
$image.node = "$(& node --version 2>$null)".Trim()
$image.git = "$(& git --version 2>$null)".Trim() -replace '^git version ', ''
[ordered]@{ box = $lane; setupHash = $null; hostedImage = $image; preparedAt = (Get-Date).ToUniversalTime().ToString('o') } |
    ConvertTo-Json | Set-Content (Join-Path $StateDir 'box.json') -Encoding utf8NoBOM
Write-Host "Prepared lane $lane."

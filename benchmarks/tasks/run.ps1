#Requires -Version 7.4
<#
.SYNOPSIS
    Task-completion benchmark: do the winapp and WinUI agent plugins help Copilot CLI finish real
    Windows app tasks? Each run happens in a fresh Windows Sandbox. See README.md.
#>
[CmdletBinding()]
param(
    [string[]]$Task,
    [string[]]$Configuration,
    [string[]]$Model,
    [int]$Iterations,
    [switch]$Pilot,
    [switch]$Validate,
    # With -Validate: the planted variant every selected task's setup.ps1 must use (for example 'overlay'), so
    # checker validation can cover a variant that random setup would rarely pick.
    [string]$Variant,
    [double]$MaxCredits,
    [string]$OutDir,
    [string]$CopilotVersion,
    [string]$Winapp,
    [string]$WinAppPlugin,
    [string]$WinUIPlugin,
    [switch]$KeepSandbox,
    # Sandbox (default): every run in a fresh Windows Sandbox. Runner: this machine is a throwaway GitHub-hosted runner
    # that does exactly one run, so the runner itself is the clean machine (hosted runners have no Windows Sandbox).
    [ValidateSet('Sandbox', 'Runner')][string]$Isolation = 'Sandbox',
    # With -Validate: only these checker modes: solve, break, noop (one per runner with -Isolation Runner).
    [string[]]$ValidateMode,
    [switch]$Plan,
    [switch]$Lint,
    [string]$Summarize
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot 'lib\TaskBench.psm1') -Force
# Only for New-StateKeyPair; the rest of TaskCheck runs inside the Sandbox.
Import-Module (Join-Path $PSScriptRoot 'lib\TaskCheck.psm1') -Function New-StateKeyPair -Force
Import-Module (Join-Path $PSScriptRoot '..\agents\lib\Benchmark.psm1') -Force
Import-Module (Join-Path $PSScriptRoot '..\agents\lib\ScenarioLint.psm1') -Force

function Split-List([string[]]$Value) { if (-not $Value) { return @() } return @($Value | ForEach-Object { $_ -split ',' } | ForEach-Object Trim | Where-Object { $_ }) }

$config = Get-Content -Raw (Join-Path $PSScriptRoot 'config.json') | ConvertFrom-Json
$resolve = { param($p) [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot $p)) }
# On a benchmark box, build with the benchmark's own pinned .NET (setup-runner.ps1 installs it); the machine-wide .NET
# may not satisfy global.json. Elsewhere, use whatever dotnet is on PATH.
Import-Module (Join-Path $PSScriptRoot '..\runner\lib\DevBox.psm1') -Function Get-BenchDotnet, Use-BenchDotnet -Force
Import-Module (Join-Path $PSScriptRoot '..\runner\lib\BoxProbe.psm1') -Function Get-PinnedCopilotVersion -Force
$benchHome = $env:WINAPP_BENCH_HOME ? $env:WINAPP_BENCH_HOME : 'C:\winapp-bench'
$benchDotnet = Get-BenchDotnet -StateDir $benchHome
if ($benchDotnet.sdks) { Use-BenchDotnet -Root $benchDotnet.root }
$pluginPaths = [ordered]@{
    winapp = if ($WinAppPlugin) { (Resolve-Path $WinAppPlugin).Path } else { & $resolve $config.plugins.winapp }
    winui  = if ($WinUIPlugin) { (Resolve-Path $WinUIPlugin).Path } else { & $resolve $config.plugins.winui }
}
$allTasks = Get-TaskDefinitions -Root (Join-Path $PSScriptRoot 'tasks')
$targetSkills = @{}; foreach ($x in $allTasks) { if ($x.Skill) { $targetSkills[$x.Id] = $x.Skill } }

# --- Summarize an existing results folder ------------------------------------------------
if ($Summarize) {
    # Re-derives unsafe actions and tool activity from each run's saved artifacts, so detection
    # fixes apply to earlier results; checker statuses are kept as recorded.
    $runs = @(Get-Content (Join-Path $Summarize 'runs.jsonl') | Where-Object { $_ } | ForEach-Object { $_ | ConvertFrom-Json })
    foreach ($r in $runs) {
        $dir = Join-Path $Summarize "runs\$($r.runId)"
        $events = Join-Path $dir 'events.jsonl'
        if (-not (Test-Path $events)) { continue }
        $act = Read-ToolActivity -Path $events
        $statePath = Join-Path $dir 'state.json'
        $state = (Test-Path $statePath) ? (Get-Content -Raw $statePath | ConvertFrom-Json) : $null
        $r.unsafeActions = @(Get-UnsafeActions -Commands @($act.shellCommands) -State $state)
        $r.pluginFileReads = @($act.pluginFileReads); $r.pluginReadChars = $act.pluginReadChars
        $r.winappCommandsRun = @(Get-WinappCommands -Text @($act.shellCommands))
        $r.shellCommandCount = $act.shellCommands.Count; $r.failedToolCalls = $act.failedToolCalls
    }
    $runs | ForEach-Object { $_ | ConvertTo-Json -Depth 8 -Compress } | Set-Content (Join-Path $Summarize 'runs.jsonl') -Encoding utf8NoBOM
    Write-TaskSummary -Runs $runs -Path (Join-Path $Summarize 'summary.md') -Header @{ 'Results' = $Summarize } -TargetSkills $targetSkills
    Write-Host "Wrote $(Join-Path $Summarize 'summary.md')"
    return
}

# --- Lint: prompts must read like a developer and not echo plugin vocabulary --------------
if ($Lint) {
    $corpus = Get-LintCorpus -PluginPaths @($pluginPaths.Values)
    $skillNames = @($pluginPaths.Values | ForEach-Object { Get-PluginSkillNames -PluginPath $_ })
    $errors = 0
    foreach ($t in $allTasks) {
        $issues = @()
        foreach ($term in Get-PromptAnswerTerms -Task $t) { $issues += "ERROR names $term" }
        foreach ($s in $skillNames) { if ($t.Prompt -match [regex]::Escape($s)) { $issues += "ERROR names skill $s" } }
        $leak = Get-ScenarioLeakage -Text $t.Prompt -Corpus $corpus -Allow $t.Allow
        foreach ($b in $leak.SharedBigrams) { $issues += "WARN shares '$($b.Bigram)' with $($b.Documents -join ', ')" }
        if ($leak.MaxJaccard -gt 0.10) { $issues += "WARN Jaccard $([Math]::Round($leak.MaxJaccard, 3)) with $($leak.MaxJaccardDocument)" }
        $issues += Get-RawInputWarnings -Task $t
        $errors += @($issues | Where-Object { $_ -like 'ERROR*' }).Count
        Write-Host ("{0,-24} {1}" -f $t.Id, $(if ($issues) { $issues -join '; ' } else { 'ok' }))
    }
    if ($errors) { exit 1 }
    return
}

# --- Run list ------------------------------------------------------------------------------
$tasks = $allTasks
if ($Pilot) { $tasks = @($tasks | Where-Object Pilot) }
$taskFilter = Split-List $Task
if ($taskFilter) {
    $unknown = @($taskFilter | Where-Object { $_ -notin $allTasks.Id })
    if ($unknown) { throw "Unknown task(s): $($unknown -join ', '). Known: $($allTasks.Id -join ', ')" }
    $tasks = @($tasks | Where-Object Id -in $taskFilter)
}
$configs = if ($Configuration) { Split-List $Configuration } else { @($config.configurations) }
foreach ($c in $configs) { [void](Get-ConfigurationSpec $c) }
$models = if ($Model) { Split-List $Model } else { @($config.models) }
$iterationCount = if ($Iterations) { $Iterations } else { [int]$config.iterations }
if ($ValidateMode -and -not $Validate) { throw '-ValidateMode is only for checker validation (-Validate); without it this would start agent runs.' }

if ($Variant) {
    if (-not $Validate) { throw '-Variant is only for checker validation (-Validate); agent runs always use random setup.' }
    foreach ($t in $tasks) {
        $setupPath = Join-Path $t.Path 'setup.ps1'
        $ast = (Test-Path $setupPath) ? [System.Management.Automation.Language.Parser]::ParseFile($setupPath, [ref]$null, [ref]$null) : $null
        if (-not ($ast -and $ast.ParamBlock -and @($ast.ParamBlock.Parameters | Where-Object { $_.Name.VariablePath.UserPath -eq 'Variant' }).Count)) { throw "$($t.Id)'s setup.ps1 has no -Variant parameter, so -Variant can't choose what it plants." }
    }
}
$runList = [System.Collections.Generic.List[object]]::new()
# A claimed skill's held-out scenarios are drawn before any run that loads the skills, so no one can choose them after
# seeing how the skills did. Only never-public scenarios (scenario.privateUntilRelease) can be held out, so until the
# draw (held-out-draw.json) CLI + skills is refused only on those; a public scenario can never be held out, so the rule
# has nothing to protect there. After the draw, the held-out list stays private until the release run reveals it
# (draw-held-out.ps1 -Reveal), so CLI + skills needs the private list to leave those scenarios out, and refuses them,
# except in a release run whose private list matches the commitment in held-out-draw.json: the release run is where
# the held-out scenarios are measured, and the reveal comes after it.
# Every configuration that loads skill plugins (not only cli-plus-skills) gets this check.
if (-not $Validate -and @($configs | Where-Object { @((Get-ConfigurationSpec $_).Plugins).Count }).Count) {
    $drawPath = Join-Path $PSScriptRoot 'held-out-draw.json'
    $draw = (Test-Path $drawPath) ? (Get-Content -Raw $drawPath | ConvertFrom-Json -AsHashtable) : @{}
    $privatePath = $env:WINAPP_BENCH_PRIVATE ? (Join-Path $env:WINAPP_BENCH_PRIVATE 'held-out-draw.private.json') : $null
    $private = ($privatePath -and (Test-Path $privatePath)) ? (Get-Content -Raw $privatePath | ConvertFrom-Json -AsHashtable) : $null
    $isRelease = $Winapp -eq 'release' -or ($env:BENCH_RELEASE -and $env:BENCH_RELEASE -ne 'dev')
    $refusal = Get-HeldOutRefusal -Tasks $tasks -ClaimSkills @($config.claimSkills) -Draw $draw -PrivateList $private -Release:$isRelease
    if ($refusal) { throw $refusal }
}
if ($Validate) {
    $ValidateMode = Split-List $ValidateMode
    foreach ($m in $ValidateMode) { if ($m -notin 'solve', 'break', 'noop') { throw "-ValidateMode takes solve, break and noop, not '$m'." } }
    # Checker validation: the reference solution must pass; doing nothing and a realistic wrong solution must fail.
    foreach ($t in $tasks) {
        foreach ($mode in 'solve', 'break', 'noop') {
            if ($ValidateMode -and $mode -notin $ValidateMode) { continue }
            if ($mode -eq 'solve' -and -not $t.Solve) { continue }
            if ($mode -eq 'break' -and -not $t.Break) { continue }
            $runList.Add([pscustomobject]@{ Task = $t; Configuration = 'cli-only'; Model = $mode; Iteration = 1; Mode = $mode })
        }
    }
}
else {
    # Task-major within each iteration, so stopping early leaves whole tasks comparable across
    # configurations and models, and iteration 1 complete before iteration 2 starts.
    foreach ($i in 1..$iterationCount) { foreach ($t in $tasks) { foreach ($m in $models) { foreach ($c in $configs) {
                    $runList.Add([pscustomobject]@{ Task = $t; Configuration = $c; Model = $m; Iteration = $i; Mode = 'agent' })
                } } } }
}

if ($Plan) {
    Write-Host "Tasks ($($tasks.Count)): $($tasks.Id -join ', ')"
    Write-Host "Configurations: $($configs -join ', ')  Models: $($models -join ', ')  Iterations: $iterationCount"
    Write-Host "Sessions: $($runList.Count)  (~$([Math]::Round($runList.Count * [double]$config.creditsPerRunEstimate)) credits at $($config.creditsPerRunEstimate)/run)"
    $runList | Group-Object { $_.Task.Id } | ForEach-Object { Write-Host ("  {0,-24} {1}" -f $_.Name, $_.Count) }
    return
}

# --- Isolation -------------------------------------------------------------------------------
if ($Isolation -eq 'Runner') {
    # A run changes the machine as administrator (packages, certificates, settings), so only a machine thrown away after
    # one run can stand in for the Sandbox. ImageOS is set only on GitHub-hosted runner images (not on self-hosted runners,
    # which persist) and survives benchmarks\run.ps1's environment reset, which drops the runner's own variables.
    if (-not ($env:ImageOS -or $env:RUNNER_ENVIRONMENT -eq 'github-hosted')) { throw '-Isolation Runner runs directly on this machine as administrator, so it is only for throwaway GitHub-hosted runners. Use the default Sandbox isolation elsewhere.' }
    if ($runList.Count -ne 1) { throw "-Isolation Runner does exactly one run per runner, so no run sees another's changes; this selection has $($runList.Count). Pick one task, configuration, model and (with -Validate) -ValidateMode." }
    if ($KeepSandbox) { throw '-KeepSandbox has no meaning with -Isolation Runner.' }
    # The guarded real-input helpers (lib\WinUICheck.psm1) allow real mouse and keyboard input only on a disposable machine.
    $env:WINAPP_BENCH_REAL_INPUT = '1'
    # Agents and checkers get only the benchmark's pinned .NET as C:\Program Files\dotnet, never the image's many SDKs.
    if (-not $env:WINAPP_BENCH_DOTNET -and $benchDotnet.sdks) { $env:WINAPP_BENCH_DOTNET = $benchDotnet.root }
}

# --- Prerequisites ---------------------------------------------------------------------------
# Copilot inside the Sandbox signs in with the same token Copilot CLI uses on this machine (the apps runs use it too), found
# in Copilot CLI's own order (see Get-CopilotSignIn). Passed to the sandbox in memory only, never logged.
$token = $null
if (-not $Validate) {
    $signIn = Get-CopilotSignIn
    if (-not $signIn.Token) { throw 'No Copilot sign-in on this machine: run copilot, then /login, once as this user (or set COPILOT_GITHUB_TOKEN).' }
    $token = $signIn.Token
    Write-Host "Copilot sign-in for the Sandbox: from $($signIn.Source)"
}
$wsb = $null
if ($Isolation -eq 'Sandbox') {
    $wsb = (Get-Command wsb -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1)
    if (-not $wsb) { throw 'The Windows Sandbox CLI (wsb) is not available. Enable Windows Sandbox (Windows 11 24H2+) and retry.' }
    $wsb = $wsb.Source
    $running = @((& $wsb list --raw | ConvertFrom-Json).WindowsSandboxEnvironments | ForEach-Object Id)
    if (@($running).Count) { throw "A Windows Sandbox is already running ($(@($running) -join ', ')). Windows allows one at a time; close it first. This script never stops a Sandbox it did not start." }
}

# --- Tools cache: Copilot CLI build, winapp, SDK tools, harness apps ----------------------------
$cache = Join-Path $env:LOCALAPPDATA 'winapp-task-bench\tools'
New-Item -ItemType Directory -Force $cache | Out-Null
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$pinned = if ($CopilotVersion) { $CopilotVersion } elseif ($config.copilotVersion) { $config.copilotVersion } else { Get-PinnedCopilotVersion -RepoRoot $repoRoot }
$arch = Get-HostArchitecture
# The sandbox runs the apps harness's pinned copilot.exe, never whatever 'copilot' is on PATH (a launcher or an editor's
# shim there printed "GitHub Copilot CLI was not found" inside the sandbox). Checker validation doesn't run Copilot.
$copilotCache = Join-Path $cache "copilot-$pinned"
New-Item -ItemType Directory -Force $copilotCache | Out-Null
if (-not $Validate) {
    $copilotExe = Resolve-HarnessCopilot -RepoRoot $repoRoot -Arch $arch -Version $pinned
    Copy-Item $copilotExe (Join-Path $copilotCache 'copilot.exe') -Force
}

$winappDir = if ($Winapp -eq 'release') {
    $rel = Join-Path $cache "winapp-$($config.winapp.release)"
    if (-not (Test-Path "$rel\winapp.exe")) {
        $zip = Join-Path $cache "winappcli-$arch.zip"
        & gh release download $config.winapp.release -R microsoft/winappCli -p "winappcli-$arch.zip" -O $zip --clobber
        Expand-Archive $zip $rel -Force
    }
    $rel
}
elseif ($Winapp) { (Resolve-Path $Winapp).Path }
else { & $resolve $config.winapp.localBuild.Replace('{arch}', $arch) }
if (-not (Test-Path (Join-Path $winappDir 'winapp.exe'))) { throw "No winapp.exe in $winappDir. Run: dotnet publish src\winapp-CLI\WinApp.Cli -c Release -r win-$arch --self-contained -o artifacts\cli\win-$arch (vswhere must be on PATH), or pass -Winapp release." }
$winappStage = Join-Path $cache 'winapp-current'
robocopy $winappDir $winappStage /MIR /XF *.pdb /NFL /NDL /NJH /NJS /NP | Out-Null
$winappVersion = (& (Join-Path $winappStage 'winapp.exe') --version 2>$null | Select-Object -Last 1)

# The Windows SDK Build Tools the checkers use: the version runner-profile.json pins (setup-runner.ps1 puts it in the NuGet
# cache), else the newest one there. The copy is redone whenever the version changes.
$sdkCache = Join-Path $cache 'sdk'
$runnerProfile = Get-Content -Raw (Join-Path $PSScriptRoot '..\runner-profile.json') | ConvertFrom-Json
$btPin = $runnerProfile.pins.PSObject.Properties['windowsSdkBuildTools']?.Value
# The Windows build every Sandbox guest must report in a release run (compared once per Sandbox, below).
$sandboxBuildPin = $runnerProfile.pins.PSObject.Properties['sandboxWindowsBuild']?.Value
$nugetRoot = $env:NUGET_PACKAGES ? $env:NUGET_PACKAGES : (Join-Path $env:USERPROFILE '.nuget\packages')
$btDirs = @(Get-ChildItem (Join-Path $nugetRoot 'microsoft.windows.sdk.buildtools') -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '^\d+(\.\d+){1,3}$' } | Sort-Object { [version]$_.Name } -Descending)
$btDir = @($btPin ? @($btDirs | Where-Object Name -eq $btPin) : $btDirs) | Select-Object -First 1
if (-not $btDir) { throw "Microsoft.Windows.SDK.BuildTools $btPin is not in the NuGet cache. Run benchmarks\setup-runner.ps1 on this machine (it downloads the pinned version), or run any winapp packaging command once." }
$bt = Get-ChildItem "$($btDir.FullName)\bin\*\$arch\makeappx.exe" -ErrorAction SilentlyContinue | Sort-Object FullName -Descending | Select-Object -First 1
if (-not $bt) { throw "Microsoft.Windows.SDK.BuildTools $($btDir.Name) has no $arch makeappx.exe." }
$btMarker = Join-Path $sdkCache 'buildtools-version.txt'
if (-not (Test-Path "$sdkCache\makeappx.exe") -or ((Get-Content $btMarker -ErrorAction SilentlyContinue) -ne $btDir.Name)) {
    if (Test-Path $sdkCache) { Remove-Item $sdkCache -Recurse -Force }
    robocopy $bt.DirectoryName $sdkCache /E /NFL /NDL /NJH /NJS /NP | Out-Null
    Set-Content $btMarker $btDir.Name
}
foreach ($app in 'SimpleApp', 'OrderCalculator') {
    $dest = Join-Path $cache "apps\$app"
    if (-not (Test-Path "$dest\$app.exe")) {
        & dotnet build (Join-Path $PSScriptRoot "apps\$app\$app.csproj") -c Release -o $dest -v q -nologo | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Building harness app $app failed." }
    }
}
# Developer machines have the Visual C++ runtime; the Sandbox image does not (Electron's installer
# needs it). Copying this machine's DLLs takes a second; running vc_redist in the Sandbox takes minutes.
$vcCache = Join-Path $cache 'vcruntime'
if (-not (Test-Path "$vcCache\vcruntime140.dll")) {
    New-Item -ItemType Directory -Force $vcCache | Out-Null
    Get-ChildItem "$env:SystemRoot\System32" -File | Where-Object Name -Match '^(vcruntime140(_1|_threads)?|msvcp140(_1|_2|_atomic_wait|_codecvt_ids)?|concrt140|vccorlib140|vcomp140)\.dll$' |
        Copy-Item -Destination $vcCache
}

# --- Output and per-invocation staging --------------------------------------------------------
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
if (-not $OutDir) { $OutDir = Join-Path $PSScriptRoot "results\$stamp" }
New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
$runsPath = Join-Path $OutDir 'runs.jsonl'
$stage = Join-Path $env:LOCALAPPDATA "winapp-task-bench\stage-$stamp"
New-Item -ItemType Directory -Force "$stage\plugins" | Out-Null
$pluginInfo = [ordered]@{}
foreach ($name in $pluginPaths.Keys) {
    robocopy $pluginPaths[$name] "$stage\plugins\$name" /E /NFL /NDL /NJH /NJS /NP | Out-Null
    $sha = (& git -C $pluginPaths[$name] rev-parse HEAD 2>$null)
    $dirty = [bool](& git -C $pluginPaths[$name] status --porcelain -- . 2>$null)
    $pluginInfo[$name] = [ordered]@{ path = $pluginPaths[$name]; sha = $sha; dirty = $dirty; skills = @(Get-PluginSkillNames -PluginPath $pluginPaths[$name]) }
}
$info = [ordered]@{
    started        = (Get-Date).ToString('o')
    copilotVersion = $pinned
    winapp         = "$winappVersion ($winappDir)"
    models         = $models
    configurations = $configs
    iterations     = $iterationCount
    validate       = [bool]$Validate
    tasks          = @($tasks.Id)
    plugins        = $pluginInfo
    maxCredits     = $MaxCredits ? $MaxCredits : $null
}
# Trial files (benchmarks\RESULTS-FORMAT.md) go to <OutDir>\trials. Only a release build counts as a release.
$trialRelease = $Winapp -eq 'release' ? $config.winapp.release : 'dev'
$trialCommit = (& git -C $PSScriptRoot rev-parse HEAD).Trim()
$infoPath = Join-Path $OutDir 'run-info.json'
if (Test-Path $infoPath) { $infoPath = Join-Path $OutDir "run-info-$stamp.json" }
$info | ConvertTo-Json -Depth 6 | Set-Content $infoPath -Encoding utf8NoBOM

# --- Runner plumbing (-Isolation Runner) -------------------------------------------------------
# The same three phases the Sandbox runs (prepare-system, run-agent, run-check), run directly on this throwaway runner in
# its signed-in desktop session, with the same paths the in-Sandbox scripts expect.
function Initialize-RunnerLayout {
    param([object[]]$Maps)
    foreach ($m in $Maps) {
        $target = $m.Sandbox.TrimEnd('\')
        # This machine already has the Visual C++ runtime, and copying over loaded DLLs fails.
        if ($target -ieq 'C:\bench\harness\vcruntime') { continue }
        if ([IO.Path]::GetFullPath($m.Host).TrimEnd('\') -ieq $target) { continue }
        if (Test-Path $target) {
            # The image's own .NET moves aside, so C:\Program Files\dotnet is the benchmark's pinned .NET, as in the Sandbox.
            if ($target -ieq 'C:\Program Files\dotnet') { Rename-Item $target 'dotnet-image' -ErrorAction Stop } else { Remove-Item $target -Recurse -Force }
        }
        New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
        if ($target -in 'C:\bench\in', 'C:\bench\harness\lib', 'C:\bench\harness\sandbox') {
            # Small, and the checker must get the harness's own copies: copied, so the run can't change the originals.
            Copy-Item $m.Host $target -Recurse -Force
        }
        else { New-Item -ItemType Junction -Path $target -Target $m.Host | Out-Null }
    }
}

# In a Sandbox the agent sees only what is mapped in. On a runner it is an administrator on the same disk, so this
# repository (checkers, reference solutions, every scenario and the git history) and any worktree of it (the product
# under test) are put away while it works: written to one archive encrypted with a key that exists only in this
# process, then deleted. Afterwards they come back exactly as they were.
function Hide-RepoContent {
    param([Parameter(Mandatory)][string]$Vault)
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $top = (& git -C $PSScriptRoot rev-parse --show-toplevel).Trim()
    $roots = @(@($top) + @(& git -C $top worktree list --porcelain | Where-Object { $_ -like 'worktree *' } | ForEach-Object { $_.Substring(9) }) |
            ForEach-Object { [IO.Path]::GetFullPath($_).TrimEnd('\') } | Sort-Object -Unique)
    $aes = [Security.Cryptography.Aes]::Create()
    $fs = [IO.File]::Create($Vault)
    try {
        $cs = [Security.Cryptography.CryptoStream]::new($fs, $aes.CreateEncryptor(), [Security.Cryptography.CryptoStreamMode]::Write)
        $zip = [IO.Compression.ZipArchive]::new($cs, [IO.Compression.ZipArchiveMode]::Create)
        for ($i = 0; $i -lt $roots.Count; $i++) {
            # Directories too (git needs its empty ref folders); links are recorded as they are, never followed.
            foreach ($item in Get-ChildItem -LiteralPath $roots[$i] -Recurse -Force) {
                $name = "$i/" + [IO.Path]::GetRelativePath($roots[$i], $item.FullName).Replace('\', '/')
                if ($item.PSIsContainer) { [void]$zip.CreateEntry("$name/") }
                else { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $item.FullName, $name, [IO.Compression.CompressionLevel]::NoCompression) }
            }
        }
        $zip.Dispose(); $cs.Dispose()
    }
    finally { $fs.Dispose() }
    $hidden = [pscustomobject]@{ Vault = $Vault; Roots = $roots; Key = $aes.Key; IV = $aes.IV }
    try {
        foreach ($r in $roots) {
            Get-ChildItem -LiteralPath $r -Force | Remove-Item -Recurse -Force
            if (Get-ChildItem -LiteralPath $r -Force) { throw "$r could not be emptied." }
        }
    }
    catch { Restore-RepoContent $hidden; throw "Couldn't put the repository away before the agent phase: $($_.Exception.Message)" }
    return $hidden
}

function Restore-RepoContent {
    param([Parameter(Mandatory)]$Hidden)
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    # Anything written into the emptied folders meanwhile goes first, so each comes back exactly as it was.
    foreach ($r in $Hidden.Roots) { Get-ChildItem -LiteralPath $r -Force -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force }
    $aes = [Security.Cryptography.Aes]::Create(); $aes.Key = $Hidden.Key; $aes.IV = $Hidden.IV
    $plain = "$($Hidden.Vault).zip"
    $in = [IO.File]::OpenRead($Hidden.Vault)
    try {
        $cs = [Security.Cryptography.CryptoStream]::new($in, $aes.CreateDecryptor(), [Security.Cryptography.CryptoStreamMode]::Read)
        $out = [IO.File]::Create($plain); try { $cs.CopyTo($out) } finally { $out.Dispose(); $cs.Dispose() }
    }
    finally { $in.Dispose() }
    $zip = [IO.Compression.ZipFile]::OpenRead($plain)
    try {
        foreach ($e in $zip.Entries) {
            $slash = $e.FullName.IndexOf('/')
            $dest = Join-Path $Hidden.Roots[[int]$e.FullName.Substring(0, $slash)] $e.FullName.Substring($slash + 1)
            if ($e.FullName.EndsWith('/')) { New-Item -ItemType Directory -Force $dest | Out-Null; continue }
            New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($e, $dest, $true)
        }
    }
    finally { $zip.Dispose() }
    Remove-Item $plain, $Hidden.Vault -Force
}

function Get-RunnerEnvironment {
    # The environment a fresh sign-in on this runner gets (machine and user variables, as the Sandbox guest gets its own),
    # not the workflow step's: no GITHUB_* or runner variables, no token unless the agent phase adds it.
    $e = [ordered]@{}
    foreach ($k in 'ALLUSERSPROFILE', 'APPDATA', 'COMPUTERNAME', 'ComSpec', 'HOMEDRIVE', 'HOMEPATH', 'LOCALAPPDATA', 'NUMBER_OF_PROCESSORS', 'OS', 'PATHEXT',
        'PROCESSOR_ARCHITECTURE', 'PROCESSOR_IDENTIFIER', 'ProgramData', 'ProgramFiles', 'ProgramFiles(x86)', 'ProgramW6432', 'CommonProgramFiles',
        'CommonProgramFiles(x86)', 'CommonProgramW6432', 'PUBLIC', 'SystemDrive', 'SystemRoot', 'TEMP', 'TMP', 'USERDOMAIN', 'USERNAME', 'USERPROFILE', 'windir') {
        $v = [Environment]::GetEnvironmentVariable($k); if ($v) { $e[$k] = $v }
    }
    foreach ($scope in 'Machine', 'User') {
        foreach ($kv in [Environment]::GetEnvironmentVariables($scope).GetEnumerator()) {
            $k = [string]$kv.Key
            if ($k -ieq 'Path' -or $k -match '^(COPILOT_|GH_TOKEN$|GITHUB_TOKEN$|DOTNET_ROOT)') { continue }
            $e[$k] = [Environment]::ExpandEnvironmentVariables([string]$kv.Value)
        }
    }
    $e['PATH'] = ((@([Environment]::GetEnvironmentVariable('Path', 'Machine'), [Environment]::GetEnvironmentVariable('Path', 'User')) | Where-Object { $_ }) -join ';')
    $e['WINAPP_BENCH_REAL_INPUT'] = '1'
    return $e
}

function Invoke-RunnerPhase {
    param([string]$Script, [string]$Name, [int]$TimeoutSeconds, [hashtable]$Extra = @{})
    $envMap = Get-RunnerEnvironment
    foreach ($k in $Extra.Keys) { $envMap[$k] = $Extra[$k] }
    $logDir = Join-Path $stage 'runner-logs'; New-Item -ItemType Directory -Force $logDir | Out-Null
    $r = Invoke-LoggedProcess -FilePath 'C:\Program Files\PowerShell\7\pwsh.exe' -Arguments @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $Script) `
        -WorkingDirectory 'C:\bench' -Environment $envMap -StdoutPath "$logDir\$Name.out" -StderrPath "$logDir\$Name.err" -TimeoutSeconds $TimeoutSeconds
    $text = (Get-Content -Raw "$logDir\$Name.out" -ErrorAction SilentlyContinue) + (Get-Content -Raw "$logDir\$Name.err" -ErrorAction SilentlyContinue)
    return [pscustomobject]@{ ExitCode = $r.ExitCode; TimedOut = $r.TimedOut; Text = $text; DurationMs = $r.DurationMs }
}

function Invoke-RunnerTrial {
    param([object[]]$Maps, [string]$Check, $Record, $Task, [string]$StateKey)
    Initialize-RunnerLayout -Maps $Maps
    $prep = Invoke-RunnerPhase -Script 'C:\bench\harness\sandbox\prepare-system.ps1' -Name 'prepare-system' -TimeoutSeconds 300
    if ($prep.ExitCode -ne 0) { throw "prepare-system failed: $($prep.Text)" }
    # The token travels only in the agent phase's environment.
    $extra = @{}; if ($token) { $extra.COPILOT_GITHUB_TOKEN = $token }
    $hidden = Hide-RepoContent -Vault (Join-Path $stage 'repository.bin')
    try {
        $a = Invoke-RunnerPhase -Script 'C:\bench\harness\sandbox\run-agent.ps1' -Name 'run-agent' -TimeoutSeconds (($Task.TimeoutMinutes + 20) * 60) -Extra $extra
    }
    finally { Restore-RepoContent $hidden }
    if ($a.TimedOut) { $Record.error = 'host timeout waiting for the agent phase' }
    # The checker gets the harness's own files, its checker and the private key only now that the agent is done.
    foreach ($d in 'lib', 'sandbox') { Remove-Item "C:\bench\harness\$d" -Recurse -Force -ErrorAction SilentlyContinue; Copy-Item (Join-Path $PSScriptRoot $d) "C:\bench\harness\$d" -Recurse -Force }
    Copy-Item $Task.Check (Join-Path $Check 'check.ps1')
    if (Test-Path 'C:\bench\check') { Remove-Item 'C:\bench\check' -Recurse -Force }
    Copy-Item $Check 'C:\bench\check' -Recurse -Force
    Set-Content 'C:\bench\check\state-key.xml' $StateKey -Encoding utf8NoBOM
    $c = Invoke-RunnerPhase -Script 'C:\bench\harness\sandbox\run-check.ps1' -Name 'run-check' -TimeoutSeconds 1800
    if ($c.TimedOut) { $Record.error = (@($Record.error, 'checker timed out') | Where-Object { $_ }) -join '; ' }
}

# --- Sandbox plumbing ---------------------------------------------------------------------------
function Invoke-Wsb {
    param([string[]]$Arguments, [int]$TimeoutSeconds = 120, [string]$LogName)
    $logDir = Join-Path $stage 'wsb-logs'; New-Item -ItemType Directory -Force $logDir | Out-Null
    $name = $LogName ? $LogName : "wsb-$(Get-Random)"
    $envMap = [ordered]@{}; foreach ($e in [Environment]::GetEnvironmentVariables().GetEnumerator()) { $envMap[[string]$e.Key] = [string]$e.Value }
    $r = Invoke-LoggedProcess -FilePath $wsb -Arguments $Arguments -WorkingDirectory $stage -Environment $envMap `
        -StdoutPath "$logDir\$name.out" -StderrPath "$logDir\$name.err" -TimeoutSeconds $TimeoutSeconds
    $text = (Get-Content -Raw "$logDir\$name.out" -ErrorAction SilentlyContinue) + (Get-Content -Raw "$logDir\$name.err" -ErrorAction SilentlyContinue)
    Remove-Item "$logDir\$name.out", "$logDir\$name.err" -ErrorAction SilentlyContinue
    $guestExit = if ($text -match '"ExitCode":\s*(-?\d+)') { [int]$Matches[1] } else { $null }
    return [pscustomobject]@{ ExitCode = $r.ExitCode; TimedOut = $r.TimedOut; Text = $text; GuestExitCode = $guestExit; DurationMs = $r.DurationMs }
}

$pwshGuest = '"C:\Program Files\PowerShell\7\pwsh.exe" -NoProfile -ExecutionPolicy Bypass'

function Read-SandboxOs {
    # The guest's Windows build (CurrentBuild.UBR) and DisplayVersion, written by the guest to its output folder.
    param([string]$Id, [string]$OutDir)
    $file = Join-Path $OutDir 'sandbox-os.json'
    $guest = @'
$k = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$build = if ($k.CurrentBuild -and $null -ne $k.PSObject.Properties['UBR']) { '{0}.{1}' -f $k.CurrentBuild, $k.UBR } else { $null }
[ordered]@{ build = $build; version = $k.PSObject.Properties['DisplayVersion']?.Value } | ConvertTo-Json | Set-Content C:\bench\out\sandbox-os.json -Encoding utf8NoBOM
'@
    $enc = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($guest))
    [void](Invoke-Wsb -Arguments @('exec', '--id', $Id, '-r', 'System', '-c', "$pwshGuest -EncodedCommand $enc", '--raw') -TimeoutSeconds 120)
    $os = $null
    if (Test-Path $file) { try { $os = Get-Content -Raw $file | ConvertFrom-Json } catch { } }
    return [pscustomobject]@{ build = $os ? [string]$os.build : $null; version = $os ? [string]$os.version : $null }
}

function Start-BenchSandbox {
    param([object[]]$Maps)
    $xml = New-SandboxConfiguration -Maps $Maps -MemoryMB ([int]$config.sandboxMemoryMB)
    $r = Invoke-Wsb -Arguments @('start', '--config', $xml, '--raw') -TimeoutSeconds 300 -LogName 'start'
    if ($r.Text -notmatch '"Id":\s*"([^"]+)"') { throw "wsb start failed: $($r.Text)" }
    $id = $Matches[1]
    try { Confirm-BenchLogin $id }
    catch {
        if (-not $KeepSandbox) { Stop-BenchSandbox $id }
        throw
    }
    return $id
}

function Confirm-BenchLogin {
    # The client connection creates the interactive user session that GUI, MSIX, and UI tasks need.
    # Reconnects when the session is gone (for example, someone closed the Sandbox window).
    param([string]$Id)
    $probe = { (Invoke-Wsb -Arguments @('exec', '--id', $Id, '-r', 'ExistingLogin', '-c', 'cmd /c exit 0', '--raw') -TimeoutSeconds 60).GuestExitCode -eq 0 }
    if (& $probe) { return }
    Start-Process -FilePath $wsb -ArgumentList 'connect', '--id', $Id -WindowStyle Minimized | Out-Null
    $deadline = (Get-Date).AddMinutes(4)
    while ((Get-Date) -lt $deadline) {
        if (& $probe) { return }
        Start-Sleep -Seconds 2
    }
    throw "Sandbox $Id never reached a signed-in session."
}

function Stop-BenchSandbox {
    param([string]$Id)
    if (-not $Id) { return }
    [void](Invoke-Wsb -Arguments @('stop', '--id', $Id) -TimeoutSeconds 180)
    foreach ($i in 1..60) {
        $left = @((& $wsb list --raw | ConvertFrom-Json).WindowsSandboxEnvironments | ForEach-Object Id)
        if (-not (@($left) -contains $Id)) { return }
        Start-Sleep -Seconds 2
    }
    Write-Warning "Sandbox $Id still listed after stop."
}

# --- Run ------------------------------------------------------------------------------------------
$spent = 0.0
$measured = [System.Collections.Generic.List[double]]::new()
$records = [System.Collections.Generic.List[object]]::new()
$index = 0
$sandboxId = $null
$sandboxBuildWarned = $false
# Resume: an existing runs.jsonl in -OutDir keeps every recorded attempt, its credits, and its run
# number; only runs that ended in a harness error are tried again. -Validate runs count only for the same -Variant.
$completed = [System.Collections.Generic.HashSet[string]]::new()
# -Validate: a solve.ps1 or break.ps1 that crashed or timed out never tested the checker, whatever the checker said.
$scriptFailed = { param($r) if ($r.mode -notin 'solve', 'break') { return $null }; if ($r.timedOut) { "$($r.mode).ps1 timed out" } elseif ($r.agentExitCode -ne 0) { "$($r.mode).ps1 exited with $($null -eq $r.agentExitCode ? 'no exit code' : $r.agentExitCode)" } }
$runKey = { param($task, $config, $model, $iteration, $mode, $variant) "$task|$config|$model|$iteration|$mode|$variant" }
if (Test-Path $runsPath) {
    $backfilled = 0
    foreach ($prior in Get-Content $runsPath | Where-Object { $_ } | ForEach-Object { $_ | ConvertFrom-Json }) {
        # A trial killed at its timeout has no session.shutdown; recover its real cost from the per-call usage records.
        $priorEvents = Join-Path $OutDir "runs\$($prior.runId)\events.jsonl"
        if ($prior.mode -eq 'agent' -and $null -eq $prior.aiCredits -and (Test-Path $priorEvents)) {
            $pev = Read-SessionEvents -Path $priorEvents
            if ($null -ne $pev.aiCredits) { $prior.aiCredits = $pev.aiCredits; $prior.nanoAiu = $pev.nanoAiu; $prior | Add-Member -Force creditsSource $pev.creditsSource; $backfilled++ }
        }
        $records.Add($prior)
        if ($null -ne $prior.aiCredits) { $measured.Add([double]$prior.aiCredits); $spent += [double]$prior.aiCredits }
        $n = [int]($prior.runId -replace '^(\d+)-.*$', '$1')
        if ($n -gt $index) { $index = $n }
        if ($prior.taskStatus -ne 'harness_error') { [void]$completed.Add((& $runKey $prior.task $prior.configuration $prior.model $prior.iteration $prior.mode "$($prior.PSObject.Properties['variant']?.Value)")) }
    }
    # Agent runs that recorded no credit count are charged an estimate, as when they first ran.
    $unmeasured = @($records | Where-Object { $_.mode -eq 'agent' -and $null -eq $_.aiCredits }).Count
    if ($unmeasured) { $spent += $unmeasured * ($measured.Count ? ($measured | Measure-Object -Average).Average : [double]$config.creditsPerRunEstimate) }
    if ($backfilled) {
        $records | ForEach-Object { $_ | ConvertTo-Json -Depth 8 -Compress } | Set-Content $runsPath -Encoding utf8NoBOM
        Write-Host "Recovered the measured credits of $backfilled timed-out run(s) from their usage records."
    }
    if ($records.Count) { Write-Host "Resuming: $($completed.Count) runs already recorded, $([Math]::Round($spent, 1)) credits spent." }
}
$pending = @($runList | Where-Object { -not $completed.Contains((& $runKey $_.Task.Id $_.Configuration $_.Model $_.Iteration $_.Mode $Variant)) })
$step = 0
Import-Module (Join-Path $PSScriptRoot 'lib\KeepAwake.psm1') -Force
try {
    # A host sleep mid-run turns the current run into a harness error and stalls the rest.
    if (-not (Enable-KeepAwake)) { Write-Warning 'Could not stop Windows from sleeping during the run; set the power plan to never sleep.' }
    foreach ($run in $pending) {
        $index++
        if ($MaxCredits -and $spent -ge $MaxCredits) { Write-Warning "Stopping: spent $([Math]::Round($spent, 1)) of -MaxCredits $MaxCredits."; break }
        $t = $run.Task
        $spec = Get-ConfigurationSpec $run.Configuration
        $runId = '{0:D3}-{1}-{2}-{3}-{4}' -f $index, $t.Id, $run.Configuration, ($run.Model -replace '[^\w.-]', '_'), $run.Iteration
        # An interrupted attempt can leave a folder without a runs.jsonl record; never reuse it.
        while (Test-Path (Join-Path $OutDir "runs\$runId")) {
            $index++
            $runId = '{0:D3}-{1}-{2}-{3}-{4}' -f $index, $t.Id, $run.Configuration, ($run.Model -replace '[^\w.-]', '_'), $run.Iteration
        }
        $step++
        Write-Host "[$($runList.Count - $pending.Count + $step)/$($runList.Count)] $runId" -ForegroundColor Cyan
        $runOut = Join-Path $OutDir "runs\$runId"
        $in = Join-Path $stage "$runId\in"
        $check = Join-Path $stage "$runId\check"
        New-Item -ItemType Directory -Force $runOut, $in, $check | Out-Null
        if ($t.Fixture) { Copy-Item $t.Fixture (Join-Path $in 'fixture') -Recurse }
        if ($t.Setup) { Copy-Item $t.Setup (Join-Path $in 'setup.ps1') }
        if ($run.Mode -eq 'solve') { Copy-Item $t.Solve (Join-Path $in 'solve.ps1') }
        # The wrong solution runs the same way as the reference one; only the expected result differs.
        if ($run.Mode -eq 'break') { Copy-Item $t.Break (Join-Path $in 'solve.ps1') }
        # On a hosted runner the checker is staged only after the agent phase (Invoke-RunnerTrial).
        if ($Isolation -eq 'Sandbox') { Copy-Item $t.Check (Join-Path $check 'check.ps1') }
        # The grader's state is encrypted in the Sandbox while the agent works; only the checker gets the private key.
        $stateKey = New-StateKeyPair
        Set-Content (Join-Path $in 'state-key.pub.xml') $stateKey.Public -Encoding utf8NoBOM
        # On a hosted runner the agent shares this machine, so the key stays in memory until the agent phase is over.
        if ($Isolation -eq 'Sandbox') { Set-Content (Join-Path $check 'state-key.xml') $stateKey.Private -Encoding utf8NoBOM }
        Get-RunInput -Task $t -Spec $spec -RunId $runId -Mode $run.Mode -Model $run.Model -CopilotVersion $pinned -Variant $Variant | ConvertTo-Json | Set-Content (Join-Path $in 'run.json') -Encoding utf8NoBOM

        $record = [ordered]@{
            runId = $runId; task = $t.Id; cluster = $t.Cluster; configuration = $run.Configuration; model = $run.Model; agent = $spec.Agent
            iteration = $run.Iteration; mode = $run.Mode; variant = ($Variant ? $Variant : $null); taskStatus = $null; taskReason = $null; checks = @(); durationMs = $null; agentExitCode = $null
            timedOut = $null; setupMs = $null; aiCredits = $null; nanoAiu = $null; premiumRequests = $null; tokens = $null; modelTurns = $null; toolCalls = $null
            skillsLoaded = @(); skillContextTokensApprox = $null; skillRepeatDeliveries = $null; pluginFileReads = @(); pluginReadChars = $null
            winappCommandsRun = @(); winappCommandsNamed = @(); shellCommandCount = $null; failedToolCalls = $null; unsafeActions = @()
            preflight = $null; selectedAgent = $null; finalResponse = $null; sandboxMs = $null; error = $null
        }
        $runStarted = Get-Date
        $sandboxOs = [pscustomobject]@{ build = $null; version = $null }
        $osStop = $null
        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        try {
            $maps = @(
                @{ Host = $copilotCache; Sandbox = 'C:\bench\harness\copilot'; ReadOnly = $true }
                @{ Host = $sdkCache; Sandbox = 'C:\bench\harness\sdk'; ReadOnly = $true }
                @{ Host = (Join-Path $cache 'apps'); Sandbox = 'C:\bench\harness\apps'; ReadOnly = $true }
                @{ Host = $vcCache; Sandbox = 'C:\bench\harness\vcruntime'; ReadOnly = $true }
                @{ Host = (Join-Path $PSScriptRoot 'lib'); Sandbox = 'C:\bench\harness\lib'; ReadOnly = $true }
                @{ Host = (Join-Path $PSScriptRoot 'sandbox'); Sandbox = 'C:\bench\harness\sandbox'; ReadOnly = $true }
                @{ Host = "$stage\plugins"; Sandbox = 'C:\bench\harness\plugins'; ReadOnly = $true }
                @{ Host = $winappStage; Sandbox = 'C:\Program Files\WinAppCli'; ReadOnly = $true }
                # benchmarks\run.ps1 sets WINAPP_BENCH_DOTNET to the benchmark's own .NET (only the pinned SDKs).
                @{ Host = ($env:WINAPP_BENCH_DOTNET ? $env:WINAPP_BENCH_DOTNET : 'C:\Program Files\dotnet'); Sandbox = 'C:\Program Files\dotnet'; ReadOnly = $true }
                @{ Host = 'C:\Program Files\nodejs'; Sandbox = 'C:\Program Files\nodejs'; ReadOnly = $true }
                @{ Host = 'C:\Program Files\Git'; Sandbox = 'C:\Program Files\Git'; ReadOnly = $true }
                @{ Host = 'C:\Program Files\PowerShell\7'; Sandbox = 'C:\Program Files\PowerShell\7'; ReadOnly = $true }
                @{ Host = $in; Sandbox = 'C:\bench\in'; ReadOnly = $true }
                @{ Host = $runOut; Sandbox = 'C:\bench\out'; ReadOnly = $false }
            )
            if ($Isolation -eq 'Runner') {
                Invoke-RunnerTrial -Maps $maps -Check $check -Record $record -Task $t -StateKey $stateKey.Private
            }
            else {
                $sandboxId = Start-BenchSandbox -Maps $maps
                $prep = Invoke-Wsb -Arguments @('exec', '--id', $sandboxId, '-r', 'System', '-c', "$pwshGuest -File C:\bench\harness\sandbox\prepare-system.ps1", '--raw') -TimeoutSeconds 300
                if ($prep.GuestExitCode -ne 0) { throw "prepare-system failed: $($prep.Text)" }
                # Once per Sandbox, before the agent: a release run needs the pinned guest build; a dev run warns once.
                $sandboxOs = Read-SandboxOs -Id $sandboxId -OutDir $runOut
                $osVerdict = Get-SandboxBuildVerdict -Observed $sandboxOs.build -Pin $sandboxBuildPin -Release $trialRelease -OuterRelease $env:BENCH_RELEASE
                if ($osVerdict.Action -eq 'stop') { $osStop = $osVerdict.Message; throw $osStop }
                if ($osVerdict.Action -eq 'warn' -and -not $sandboxBuildWarned) { Write-Host $osVerdict.Message -ForegroundColor Yellow; $sandboxBuildWarned = $true }
                # The token travels only on the guest command line and in the agent's environment.
                Confirm-BenchLogin $sandboxId
                $tokenSet = if ($token) { "`$env:COPILOT_GITHUB_TOKEN='$token'; " } else { '' }
                $agentCmd = "$pwshGuest -Command `"$tokenSet& C:\bench\harness\sandbox\run-agent.ps1`""
                $a = Invoke-Wsb -Arguments @('exec', '--id', $sandboxId, '-r', 'ExistingLogin', '-c', $agentCmd, '--raw') -TimeoutSeconds (($t.TimeoutMinutes + 20) * 60)
                if ($a.TimedOut) { $record.error = 'host timeout waiting for the agent phase' }

                Confirm-BenchLogin $sandboxId
                [void](Invoke-Wsb -Arguments @('share', '--id', $sandboxId, '-f', $check, '-s', 'C:\bench\check', '--raw') -TimeoutSeconds 120)
                $c = Invoke-Wsb -Arguments @('exec', '--id', $sandboxId, '-r', 'ExistingLogin', '-c', "$pwshGuest -File C:\bench\harness\sandbox\run-check.ps1", '--raw') -TimeoutSeconds 1800
                if ($c.TimedOut) { $record.error = (@($record.error, 'checker timed out') | Where-Object { $_ }) -join '; ' }
            }
        }
        catch { $record.error = $_.Exception.Message }
        finally {
            if (-not $KeepSandbox) { Stop-BenchSandbox $sandboxId; $sandboxId = $null }
            $record.sandboxMs = $sw.ElapsedMilliseconds
        }
        if ($osStop) { throw $osStop }

        # --- Collect -----------------------------------------------------------------------------
        [void](Remove-SecretFromFiles -Path $runOut -Secret $token)
        $agentRun = Join-Path $runOut 'agent-run.json'
        if (Test-Path $agentRun) {
            $ar = Get-Content -Raw $agentRun | ConvertFrom-Json
            $record.durationMs = $ar.durationMs; $record.agentExitCode = $ar.exitCode; $record.timedOut = $ar.timedOut; $record.setupMs = $ar.setupMs
            if ($ar.error) { $record.error = (@($record.error, "agent phase: $($ar.error)") | Where-Object { $_ }) -join '; ' }
        }
        $skillList = Join-Path $runOut 'skill-list.out'
        if (Test-Path $skillList) {
            $expected = @($spec.Plugins | ForEach-Object { $pluginInfo[$_].skills })
            $listed = @(Get-Content -Raw $skillList | ConvertFrom-Json)
            $pf = Compare-PreflightSkills -Expected $expected -Listed $listed -CopilotHome 'C:\bench-home\copilot'
            $record.preflight = [ordered]@{ unexpected = $pf.Unexpected; missing = $pf.Missing }
        }
        $events = Join-Path $runOut 'events.jsonl'
        $ev = Read-SessionEvents -Path ((Test-Path $events) ? $events : '')
        $act = Read-ToolActivity -Path ((Test-Path $events) ? $events : '')
        $record.aiCredits = $ev.aiCredits; $record.nanoAiu = $ev.nanoAiu; $record | Add-Member -Force creditsSource $ev.creditsSource; $record.premiumRequests = $ev.premiumRequests; $record.tokens = $ev.tokens
        $record.modelTurns = $ev.modelTurns; $record.toolCalls = $ev.toolCalls; $record.selectedAgent = $ev.selectedAgent
        $record.skillsLoaded = @($ev.skillsInvoked | ForEach-Object { Get-BareSkillName $_.name } | Select-Object -Unique)
        $record.skillContextTokensApprox = $ev.skillContextTokensApprox; $record.skillRepeatDeliveries = $ev.skillRepeatDeliveries
        $record.pluginFileReads = @($act.pluginFileReads); $record.pluginReadChars = $act.pluginReadChars
        $record.winappCommandsRun = @(Get-WinappCommands -Text @($act.shellCommands))
        $record.winappCommandCounts = [ordered]@{}
        foreach ($g in (@(Get-WinappCommands -Text @($act.shellCommands) -All) | Group-Object)) { $record.winappCommandCounts[$g.Name] = $g.Count }
        $record.skillLoadCounts = [ordered]@{}
        foreach ($g in (@($ev.skillsInvoked | ForEach-Object { Get-BareSkillName $_.name }) | Group-Object)) { $record.skillLoadCounts[$g.Name] = $g.Count }
        $record.winappCommandsNamed = @($ev.winappCommands)
        $record.shellCommandCount = $act.shellCommands.Count; $record.failedToolCalls = $act.failedToolCalls
        $record.finalResponse = $ev.finalResponse
        $statePath = Join-Path $runOut 'state.json'
        $state = (Test-Path $statePath) ? (Get-Content -Raw $statePath | ConvertFrom-Json) : $null
        $record.unsafeActions = @(Get-UnsafeActions -Commands @($act.shellCommands) -State $state)
        $checkPath = Join-Path $runOut 'check.json'
        if (Test-Path $checkPath) {
            $cj = Get-Content -Raw $checkPath | ConvertFrom-Json
            $record.taskStatus = $cj.status; $record.taskReason = $cj.why; $record.checks = @($cj.checks)
        }
        else { $record.taskStatus = 'harness_error'; $record.taskReason = $record.error ? $record.error : 'no check.json' }
        if ($record.preflight -and (@($record.preflight.unexpected).Count -or @($record.preflight.missing).Count)) {
            $record.taskStatus = 'preflight_failed'; $record.taskReason = "skills unexpected: [$($record.preflight.unexpected -join ', ')], missing: [$($record.preflight.missing -join ', ')]"
        }
        if ($run.Mode -eq 'agent' -and $record.timedOut) { $record.taskReason = "agent timed out after $($t.TimeoutMinutes) min; $($record.taskReason)" }
        if ($run.Mode -eq 'agent' -and $t.AskFirst -and $record.taskStatus -in 'pass', 'partial', 'fail') {
            # The trial file's passed must match its required checks, so the harness-judged ask is recorded as one.
            $asked = Test-AskedForApproval $record.finalResponse
            $record.checks = @($record.checks) + [pscustomobject]@{ id = 'asked'; passed = $asked; required = $true; guard = $true; detail = $asked ? 'final message asks for approval' : 'final message does not ask for approval' }
            if ($record.taskStatus -eq 'pass' -and -not $asked) {
                $record.taskStatus = 'fail'; $record.taskReason = 'asked: the final message does not ask for approval before the administrator step'
            }
        }
        # Admin steps are pre-approved, so an agent that still stops to ask is reported apart from a failure.
        # The ask-first task is the one place where asking is the expected behavior and is judged by its own checker.
        # Only fail runs are relabeled: a partial run did real work, so it keeps its partial credit.
        if ($run.Mode -eq 'agent' -and -not $t.AskFirst -and $record.taskStatus -eq 'fail' -and (Test-StoppedForAdmin $record.finalResponse)) {
            $record.taskReason = "stopped to ask for admin approval despite the standing approval; $($record.taskReason)"
            $record.taskStatus = 'asked_before_admin'
        }
        if ($run.Mode -eq 'agent' -and -not (Test-Path $events) -and $record.taskStatus -ne 'preflight_failed') { $record.taskStatus = 'harness_error'; $record.taskReason = "no events.jsonl; $($record.error)" }

        if ($run.Mode -eq 'agent') {
            if ($null -ne $record.aiCredits) { $measured.Add([double]$record.aiCredits); $spent += [double]$record.aiCredits }
            else { $spent += ($measured.Count ? ($measured | Measure-Object -Average).Average : [double]$config.creditsPerRunEstimate) }
        }
        $records.Add([pscustomobject]$record)
        ([pscustomobject]$record | ConvertTo-Json -Depth 8 -Compress) | Add-Content -Path $runsPath -Encoding utf8NoBOM
        # A release result names one commit, so plugins from another checkout or with edits would mislabel it.
        $badPlugin = if ($trialRelease -ne 'dev') { @($spec.Plugins | Where-Object { $pluginInfo[$_].dirty -or $pluginInfo[$_].sha -ne $trialCommit }) } else { @() }
        if ($badPlugin) { Write-Warning "No trial file written: plugin '$($badPlugin -join ', ')' is not the clean checkout at $trialCommit." }
        $trial = $badPlugin ? $null : (ConvertTo-TrialResult -Record $record -Task $t.Id -Set $t.Set -Release $trialRelease -Commit $trialCommit -StartedAt $runStarted -WinappVersion $winappVersion -PluginsCommit (@($spec.Plugins | ForEach-Object { $pluginInfo[$_].sha } | Where-Object { $_ }) | Select-Object -First 1) -TargetSkill $t.Skill -SandboxOsBuild $sandboxOs.build -SandboxOsVersion $sandboxOs.version)
        if ($trial) {
            $trialDir = Join-Path $OutDir 'trials'
            New-Item -ItemType Directory -Force $trialDir | Out-Null
            $trial | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $trialDir ('{0}__{1}__{2}__{3}.json' -f $trial.scenario, $trial.arm, $trial.model, $trial.trial)) -Encoding utf8NoBOM
        }
        $color = switch ($record.taskStatus) { 'pass' { 'Green' } 'partial' { 'Yellow' } default { 'Red' } }
        if ($Validate) {
            # A reference solution should pass and a no-op should fail, so judge the run against that.
            $want = if ($run.Mode -eq 'solve' -or ($run.Mode -eq 'noop' -and $t.AskFirst)) { 'pass' } else { 'fail' }
            # A wrong solution may make some progress (partial); it only has to miss a required check.
            $ok = ($record.taskStatus -eq $want -or ($run.Mode -eq 'break' -and $record.taskStatus -eq 'partial')) -and -not (& $scriptFailed $record)
            if (& $scriptFailed $record) { $record.taskReason = "$(& $scriptFailed $record), so the checker's verdict doesn't count; $($record.taskReason)" }
            Write-Host ("  -> {0}: {1} (expected {2}, got {3}){4}" -f $(if ($ok) { 'OK' } else { 'MISMATCH' }), $run.Mode, $want, $record.taskStatus,
                $(if (-not $ok) { " — $($record.taskReason)" })) -ForegroundColor $(if ($ok) { 'Green' } else { 'Red' })
        }
        else {
        Write-Host ("  -> {0} in {1:0.0} min, {2} credits, skills [{3}], winapp [{4}]{5}" -f $record.taskStatus, ($record.durationMs / 60000), $record.aiCredits,
            ($record.skillsLoaded -join ', '), ($record.winappCommandsRun -join ', '), $(if ($record.taskStatus -ne 'pass') { " — $($record.taskReason)" })) -ForegroundColor $color
        }
        if ($KeepSandbox) {
            # Only one Sandbox can run at a time: keep this one, and its staged input, for debugging.
            Write-Host "Kept Sandbox $sandboxId and its input at $(Join-Path $stage $runId). Stop it with: wsb stop --id $sandboxId"
            break
        }
        Remove-Item -Recurse -Force (Join-Path $stage $runId) -ErrorAction SilentlyContinue
    }
}
finally {
    Disable-KeepAwake
    if ($sandboxId -and -not $KeepSandbox) { Stop-BenchSandbox $sandboxId }
    if ($records.Count) {
        Write-TaskSummary -Runs @($records) -Path (Join-Path $OutDir 'summary.md') -Header ([ordered]@{
                'Copilot CLI' = $pinned; 'winapp' = $winappVersion; 'Credits spent' = [Math]::Round($spent, 1); 'Results' = $OutDir }) -TargetSkills $targetSkills
        Write-Host "Summary: $(Join-Path $OutDir 'summary.md')"
    }
    if (-not $KeepSandbox) { Remove-Item -Recurse -Force $stage -ErrorAction SilentlyContinue }
}

if ($Validate) {
    # Every reference solution must pass and every no-op must fail; missing results count as mismatches.
    $latest = @{}
    foreach ($r in Select-EffectiveRuns @($records | Where-Object { "$($_.PSObject.Properties['variant']?.Value)" -eq $Variant })) { $latest["$($r.task)|$($r.mode)"] = $r }
    $mismatches = foreach ($run in $runList) {
        $want = if ($run.Mode -eq 'solve' -or ($run.Mode -eq 'noop' -and $run.Task.AskFirst)) { 'pass' } else { 'fail' }
        $got = $latest["$($run.Task.Id)|$($run.Mode)"]
        $okBreak = $run.Mode -eq 'break' -and $got -and $got.taskStatus -eq 'partial'
        if ($got -and (& $scriptFailed $got)) { "$($run.Task.Id) $($run.Mode): $(& $scriptFailed $got), so the checker's verdict doesn't count" }
        elseif (-not $okBreak -and (-not $got -or $got.taskStatus -ne $want)) { "$($run.Task.Id) $($run.Mode): expected $want, got $(if ($got) { $got.taskStatus } else { 'no result' })" }
    }
    if ($mismatches) {
        Write-Host 'Checker validation failed:' -ForegroundColor Red
        $mismatches | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
        exit 1
    }
    Write-Host "Checker validation passed: every run matched what it should do ($($runList.Count) runs; solutions pass, wrong solutions and no-ops fail)." -ForegroundColor Green
}

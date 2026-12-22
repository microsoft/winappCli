# Copyright (c) Microsoft Corporation.
# Licensed under the MIT License.
<#
.SYNOPSIS
  Runs 'winapp run --watch' journeys and scores every save against its expected outcome.
.DESCRIPTION
  For each journey: copies its app to a fresh folder, starts 'winapp run <app> --watch', makes each step's edits as one
  save, reads what the save did from the watch output (applied, unchanged, not-applied, waiting, error, restart, ...), runs the step's
  UI checks against the live app and, at steps marked "parity", compares the app with a clean build of the same source
  (ParityGate.psm1). Every step is scored against its v1 expectation and today's recorded outcome (see README.md), and
  the run writes scoreboard.md.
.EXAMPLE
  .\Run-WatchJourney.ps1 -Journey e2-libs,plain-rude2 -DotnetRoot C:\dotnet11 -DesktopLock C:\hr-shared\desktop.lock
#>
[CmdletBinding()]
param(
    # Journey names (files in journeys\); default: all of them.
    [string[]]$Journey,
    [string]$Winapp = (Join-Path $PSScriptRoot '..\..\artifacts\cli\win-x64\winapp.exe'),
    # A .NET install to run with instead of the one on PATH (for example a side-by-side SDK 11 in C:\dotnet11).
    [string]$DotnetRoot,
    [string]$OutputRoot = (Join-Path ([IO.Path]::GetTempPath()) 'winapp-watch-journeys'),
    # A lock file shared by sessions that drive UI on this desktop; each journey runs while holding it.
    [string]$DesktopLock,
    # The build-of-record run: goes ahead while desktop.priority (next to the lock file) exists; other runs wait for it.
    [switch]$Priority,
    # A folder with a Microsoft.WindowsAppSDK.WinUI .nupkg built with XAML hot reload support (a WinUI fork build). The
    # app then uses it (self-contained), and steps are scored against expect.today; without it, against expect.stock.
    [string]$WinUI,
    # Where packages restore; a fresh folder per WinUI build, so a package of the same version isn't mixed up with another.
    [string]$NuGetPackages,
    [int]$SaveTimeoutSeconds = 90,
    [switch]$NoParity,
    # Apps that aren't in apps\ (a real app's checkout, set up to build), by the name journeys use: @{ 'winui-gallery' = 'C:\src\WinUI-Gallery' }.
    [hashtable]$AppSource
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'WatchJourney.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'ParityGate.psm1') -Force
$Winapp = (Resolve-Path $Winapp).Path
if ($DotnetRoot) {
    $env:PATH = "$DotnetRoot;$env:PATH"; $env:DOTNET_ROOT = $DotnetRoot; $env:DOTNET_MULTILEVEL_LOOKUP = '0'
}
# A reused MSBuild node keeps the XAML compiler it loaded first, so a build could run an older WinUI package's compiler.
$env:MSBUILDDISABLENODEREUSE = '1'
# dotnet watch's messages are read in English.
$env:DOTNET_CLI_UI_LANGUAGE = 'en'
# The SDK winapp's 'dotnet' resolves to from a folder: the version and the dotnet.exe it comes from.
function Get-DotnetSdk([string]$Directory) {
    Push-Location $Directory
    try { $version = @(& dotnet --version | Where-Object { $_ -match '^\d+\.\d+\.\d+' })[0] } finally { Pop-Location }
    return [pscustomobject]@{ Version = $version; Dotnet = (Get-Command dotnet).Source }
}
# Where the apps build: outside this repository (whose global.json pins its own SDK), so a global.json in -OutputRoot
# picks the SDK (for example 10.0.404 when SDK 11 is installed too).
New-Item -ItemType Directory -Path $OutputRoot -Force | Out-Null
$dotnet = Get-DotnetSdk $OutputRoot
if ($DotnetRoot -and -not $dotnet.Dotnet.StartsWith($DotnetRoot, [StringComparison]::OrdinalIgnoreCase)) { throw "dotnet resolves to $($dotnet.Dotnet), not $DotnetRoot." }
$sdk = $dotnet.Version
if ($WinUI) {
    $WinUI = (Resolve-Path $WinUI).Path
    $env:NUGET_PACKAGES = if ($NuGetPackages) { $NuGetPackages } else { Join-Path $OutputRoot ('nuget-' + (Split-Path $WinUI -Leaf)) }
    $winuiVersion = ([IO.Path]::GetFileNameWithoutExtension((Get-ChildItem $WinUI -Filter 'Microsoft.WindowsAppSDK.WinUI.*.nupkg' | Select-Object -First 1).Name)) -replace '^Microsoft\.WindowsAppSDK\.WinUI\.', ''
}
if (-not $Journey) { $Journey = @(Get-ChildItem (Join-Path $PSScriptRoot 'journeys') -Filter *.json | ForEach-Object BaseName) }
$runRoot = Join-Path $OutputRoot "$(Get-Date -Format 'yyyyMMdd-HHmmss')-sdk$sdk"
New-Item -ItemType Directory -Path $runRoot -Force | Out-Null
Write-Host "SDK $sdk ($($dotnet.Dotnet)), WinUI $(if ($WinUI) { $WinUI } else { 'stock (the app''s own package)' }), winapp $Winapp, results in $runRoot"

function Invoke-Ui([string[]]$Arguments) {
    $output = & $Winapp ui @Arguments 2>&1 | Out-String
    return [pscustomobject]@{ Ok = ($LASTEXITCODE -eq 0); Output = (Remove-Ansi $output).Trim() }
}

function Test-UiCheck($Check, [int]$ProcessId) {
    $target = [string]$Check.target; $value = [string]$Check.value; $app = @('-a', "$ProcessId")
    switch ([string]$Check.assert) {
        'invoke' { return Invoke-Ui (@('invoke', $target) + $app) }
        'set-value' { return Invoke-Ui (@('set-value', $target, $value) + $app) }
        # The element's text moves on (a ticking counter): the UI thread is alive.
        'text-changes' {
            $first = Invoke-Ui (@('get-value', $target) + $app); Start-Sleep -Seconds 2; $second = Invoke-Ui (@('get-value', $target) + $app)
            return [pscustomobject]@{ Ok = ($first.Ok -and $second.Ok -and $first.Output -ne $second.Output); Output = "'$($first.Output)' then '$($second.Output)'" }
        }
        # The element's text holds still (nothing keeps rebuilding it).
        'text-stays' {
            $first = Invoke-Ui (@('get-value', $target) + $app); Start-Sleep -Seconds 2; $second = Invoke-Ui (@('get-value', $target) + $app)
            return [pscustomobject]@{ Ok = ($first.Ok -and $second.Ok -and $first.Output -eq $second.Output); Output = "'$($first.Output)' then '$($second.Output)'" }
        }
        'exists' { return Invoke-Ui (@('wait-for', $target) + $app + @('-t', '5000')) }
        'absent' { return Invoke-Ui (@('wait-for', $target, '--gone') + $app + @('-t', '5000')) }
        'text-equals' { return Invoke-Ui (@('wait-for', $target, '--value', $value) + $app + @('-t', '5000')) }
        'text-contains' { return Invoke-Ui (@('wait-for', $target, '--value', $value, '--contains') + $app + @('-t', '5000')) }
        'property-equals' {
            # "Property=Value", read from the XAML tree (properties UI Automation doesn't expose).
            $property, $expected = $value -split '=', 2
            $output = Remove-Ansi (& $Winapp devtools get-property $target $property @app 2>&1 | Out-String)
            $ok = $output -match "(?m)^\s*$([regex]::Escape($property)):\s*(.*?)\s*(\[\w+\])?\s*$" -and $Matches[1] -eq $expected
            return [pscustomobject]@{ Ok = $ok; Output = $output.Trim() }
        }
        'xaml-text' {
            # Text in the XAML tree, such as a list item's template content that UI Automation may not expose.
            $output = Remove-Ansi (& $Winapp devtools search $target @app 2>&1 | Out-String)
            return [pscustomobject]@{ Ok = $LASTEXITCODE -eq 0; Output = $output.Trim() }
        }
        # How many update files (Page.u7.xbf) hot reload keeps in the app's folder for one XAML file.
        'update-files' {
            $folder = Split-Path (Get-Process -Id $ProcessId).Path
            $files = @(Get-ChildItem $folder -Recurse -File -Filter "$target.u*.xbf" | Where-Object Name -Match "^$([regex]::Escape($target))\.u\d+\.xbf$")
            return [pscustomobject]@{ Ok = $files.Count -eq [int]$value; Output = "$($files.Count) update file(s): $(($files | ForEach-Object Name) -join ', ')" }
        }
        # PROTOTYPE: the app's window as a PNG next to the journey's log (its size is in the output).
        'screenshot' {
            $output = Remove-Ansi (& $Winapp ui screenshot @app -o (Join-Path $dir "$target.png") --json 2>&1 | Out-String)
            return [pscustomobject]@{ Ok = $LASTEXITCODE -eq 0; Output = $output.Trim() }
        }
        # PROTOTYPE: the app's top-level windows: how many there are, and (with target) that one's title contains it.
        'windows' {
            $windows = @(& $Winapp ui list-windows @app --json 2>$null | ConvertFrom-Json | Where-Object { $_.ownerHwnd -eq 0 })
            $text = ($windows | ForEach-Object { "$($_.hwnd) '$($_.title)' $($_.width)x$($_.height)" }) -join '; '
            return [pscustomobject]@{ Ok = $windows.Count -eq [int]$value -and (-not $target -or @($windows | Where-Object title -eq $target).Count); Output = "$($windows.Count) window(s): $text" }
        }        # PROTOTYPE: records the screen where the app's window is, for <value> seconds, in the background (the next save's look).
        'record' {
            # The whole screen (the desktop window): the app's window may be replaced while it records.
            $hwnd = (@(& $Winapp ui list-windows -a explorer --json 2>$null | ConvertFrom-Json | Where-Object className -eq 'Progman') | Select-Object -First 1).hwnd
            Start-Process $Winapp -ArgumentList 'ui', 'record', '-w', "$hwnd", '--capture-screen', '--duration-sec', $value, '--fps', '30', '--frames', '-o', "`"$(Join-Path $dir "$target.mp4")`"" -WindowStyle Hidden
            Start-Sleep -Seconds 2
            return [pscustomobject]@{ Ok = $true; Output = "recording window $hwnd" }
        }
        # PROTOTYPE: another app takes the focus, as the developer's editor would have it while they save.
        'launch' {
            Start-Process $target
            Start-Sleep -Seconds 4
            $output = Remove-Ansi (& $Winapp ui focus -a $target 2>&1 | Out-String)
            return [pscustomobject]@{ Ok = $LASTEXITCODE -eq 0; Output = $output.Trim() }
        }
        # PROTOTYPE: the app named <target> has the focus.
        'foreground' {
            $windows = @(& $Winapp ui list-windows -a $target --json 2>$null | ConvertFrom-Json)
            return [pscustomobject]@{ Ok = @($windows | Where-Object isForeground).Count -gt 0; Output = ($windows | ForEach-Object { "$($_.title) foreground=$($_.isForeground)" }) -join '; ' }
        }
        default { throw "Unknown check '$($Check.assert)'." }
    }
}

# A check that the save's change is on screen, retried until it passes or the time is up.
function Wait-UiCheck($Check, [int]$ProcessId, [int]$TimeoutSeconds = 15) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        $result = Test-UiCheck $Check $ProcessId
        if ($result.Ok -or $Check.assert -in 'invoke', 'set-value') { return $result }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $deadline)
    return $result
}

function Use-DesktopLock([string]$Owner, [scriptblock]$Script) {
    if (-not $DesktopLock) { return & $Script }
    # Give other sessions a turn: wait 60 s after this machine user's runs last released the lock.
    $releasedFile = Join-Path ([IO.Path]::GetTempPath()) 'winapp-watch-journeys-lock-released.txt'
    if (Test-Path $releasedFile) {
        $since = (Get-Date) - [datetime](Get-Content $releasedFile -Raw).Trim()
        if ($since.TotalSeconds -lt 60) { Start-Sleep -Seconds ([int][Math]::Ceiling(60 - $since.TotalSeconds)) }
    }
    $said = $false
    $priorityFile = Join-Path (Split-Path $DesktopLock) 'desktop.priority'
    while ($true) {
        if (-not $Priority -and (Test-Path $priorityFile)) {
            if (-not $said) { Write-Host "[lock] $priorityFile is set ($((Get-Content $priorityFile -Raw).Trim())); waiting"; $said = $true }
            Start-Sleep -Seconds 10; continue
        }
        if (Test-Path $DesktopLock) {
            $age = (Get-Date) - (Get-Item $DesktopLock).LastWriteTime
            if ($age.TotalMinutes -lt 45) {
                if (-not $said) { Write-Host "[lock] held by $((Get-Content $DesktopLock -Raw).Trim()); waiting"; $said = $true }
                Start-Sleep -Seconds 2; continue
            }
            Write-Host "[lock] stale ($([int]$age.TotalMinutes) min); taking it"
            Remove-Item $DesktopLock -Force -ErrorAction SilentlyContinue
        }
        try { $stream = [IO.File]::Open($DesktopLock, 'CreateNew'); $bytes = [Text.Encoding]::UTF8.GetBytes("$Owner $(Get-Date -Format s)"); $stream.Write($bytes, 0, $bytes.Length); $stream.Dispose(); break }
        catch [IO.IOException] { Start-Sleep -Milliseconds 500 }
    }
    try { & $Script } finally { Remove-Item $DesktopLock -Force -ErrorAction SilentlyContinue; Set-Content $releasedFile (Get-Date -Format o) }
}

function Invoke-Journey([string]$Name) {
    $journey = Get-Content (Join-Path $PSScriptRoot "journeys\$Name.json") -Raw | ConvertFrom-Json
    $dir = Join-Path $runRoot $Name
    $src = Join-Path $dir 'src'
    $appFolder = if ($AppSource -and $AppSource[$journey.app]) { $AppSource[$journey.app] } else { Join-Path $PSScriptRoot "apps\$($journey.app)" }
    if (-not (Test-Path $appFolder)) { throw "The app '$($journey.app)' isn't in apps\: pass -AppSource @{ '$($journey.app)' = '<checkout>' }." }
    $null = robocopy $appFolder $src /E /XD bin obj .git /NFL /NDL /NJH /NJS /NP
    $global:LASTEXITCODE = 0
    $projectDir = Join-Path $src $journey.project
    if ($journey.app -eq 'winui') {
        Copy-Item (Join-Path $PSScriptRoot '..\..\samples\winui-app\Assets') (Join-Path $projectDir 'Assets') -Recurse
        $props = @(if (-not $journey.packaged) { '<WindowsPackageType>None</WindowsPackageType>' })
        if ($WinUI) {
            # The WinUI build carries its runtime: self-contained, and only for the app (class libraries reject it).
            $props += "<WindowsAppSDKSelfContained Condition=`"'`$(MSBuildProjectFile)' == '$((Get-ChildItem $projectDir -Filter *.csproj | Select-Object -First 1).Name)'`">true</WindowsAppSDKSelfContained>"
            Set-Content (Join-Path $src 'Directory.Build.targets') "<Project><ItemGroup Condition=`"'`$(UseWinUI)' == 'true'`"><PackageReference Update=`"Microsoft.WindowsAppSDK.WinUI`" Version=`"$winuiVersion`" /><PackageReference Remove=`"Microsoft.WindowsAppSDK.Runtime`" /></ItemGroup></Project>"
            Set-Content (Join-Path $src 'nuget.config') "<?xml version=`"1.0`" encoding=`"utf-8`"?><configuration><packageSources><add key=`"winui-local`" value=`"$WinUI`" /></packageSources></configuration>"
        }
        if ($props) { Set-Content (Join-Path $src 'Directory.Build.props') "<Project><PropertyGroup>$($props -join '')</PropertyGroup></Project>" }
    }
    foreach ($edit in @($journey.setup | Where-Object { $_ })) { Invoke-JourneyEdit -Root $src -Step $edit }
    $log = Join-Path $dir 'watch.log'
    $arguments = @('run', "`"$projectDir`"", '--watch') + $(if ($journey.packaged) { @('--unique-identity') } else { @() }) + @($journey.runArguments | Where-Object { $_ })
    # A journey that presses keys ("op": "key") gives winapp its input through a pipe: Ctrl+R is the 0x12 character.
    $keys = $null; $stdin = ''
    if (@($journey.steps | Where-Object op -eq 'key').Count) {
        $keys = [System.IO.Pipes.NamedPipeServerStream]::new("winapp-journey-$PID", [System.IO.Pipes.PipeDirection]::Out)
        $stdin = " < \\.\pipe\winapp-journey-$PID"
    }
    # The SDK this journey's builds use: winapp runs 'dotnet' from PATH in the project folder.
    $journeySdk = Get-DotnetSdk $projectDir
    Write-Host "[$Name] SDK $($journeySdk.Version) ($($journeySdk.Dotnet))"
    if ($journey.incrementalLaunch) {
        # A developer's next session: one watch session to build, then a page changes, so the journey's launch build is
        # incremental (it orders the app's XAML members differently from a full compile).
        $firstLog = Join-Path $dir 'first-launch.log'
        $first = Start-Process cmd.exe -ArgumentList '/d', '/c', "`"`"$Winapp`" $($arguments -join ' ') > `"$firstLog`" 2>&1`"" -WorkingDirectory $projectDir -PassThru -WindowStyle Hidden
        $started = { (Test-Path $firstLog) -and (Select-String $firstLog -Pattern 'DevTools attached to the app \(PID' -Quiet) }
        $deadline = (Get-Date).AddMinutes(10)
        while ((Get-Date) -lt $deadline -and -not $first.HasExited -and -not (& $started)) { Start-Sleep -Milliseconds 500 }
        Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -and $_.CommandLine.Contains($dir) -and $_.ProcessId -ne $PID } |
            ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
        Get-Process $journey.process -ErrorAction SilentlyContinue | Where-Object { ($runningPath = $_.Path) -and $runningPath.StartsWith($src, [StringComparison]::OrdinalIgnoreCase) } | Stop-Process -Force -ErrorAction SilentlyContinue
        if (-not (& $started)) { throw "incrementalLaunch: the first session never started (see $firstLog)." }
        Start-Sleep -Seconds 2
        (Get-Item (Join-Path $src $journey.incrementalLaunch)).LastWriteTime = Get-Date
    }
    # One file for winapp's and dotnet watch's output, in the order they wrote it.
    $process = Start-Process cmd.exe -ArgumentList '/d', '/c', "`"`"$Winapp`" $($arguments -join ' ') > `"$log`" 2>&1$stdin`"" -WorkingDirectory $projectDir -PassThru -WindowStyle Hidden
    if ($keys -and -not $keys.WaitForConnectionAsync().Wait(30000)) { throw 'winapp never opened its input pipe.' }
    $script:offset = 0
    # Whole lines only: a line still being written is read once it ends.
    function Read-NewLines {
        if (-not (Test-Path $log)) { return @() }
        $raw = Get-Content $log -Raw -Encoding utf8
        $end = if ($raw) { $raw.LastIndexOf("`n") } else { -1 }
        if ($end -lt $script:offset) { return @() }
        $chunk = $raw.Substring($script:offset, $end + 1 - $script:offset)
        $script:offset = $end + 1
        return @($chunk -split "`r?`n" | Select-Object -SkipLast 1)
    }
    function Get-AppPid { (Get-Process $journey.process -ErrorAction SilentlyContinue | Where-Object { ($runningPath = $_.Path) -and $runningPath.StartsWith($src, [StringComparison]::OrdinalIgnoreCase) } | Sort-Object StartTime -Descending | Select-Object -First 1).Id }
    # This journey's XAML compiler services (XamlCompiler.exe --serve), found under its winapp process.
    function Get-JourneyCompilers {
        $tree = @(Get-CimInstance Win32_Process -Property ProcessId, ParentProcessId, Name, PrivatePageCount, WorkingSetSize, HandleCount)
        $ids = [System.Collections.Generic.HashSet[uint32]]@([uint32]$process.Id)
        do { $added = 0; foreach ($p in $tree) { if ($ids.Contains($p.ParentProcessId) -and $ids.Add($p.ProcessId)) { $added++ } } } while ($added)
        $tree | Where-Object { $_.Name -eq 'XamlCompiler.exe' -and $ids.Contains($_.ProcessId) }
    }
    function Invoke-Before([int]$ProcessId) { foreach ($check in @($journey.before | Where-Object { $_ })) { $null = Wait-UiCheck $check $ProcessId } }
    # The build an editor runs for IntelliSense: the XAML compiler's first pass only, into the app's obj folder.
    function Invoke-DesignTimeBuild([switch]$Background) {
        $csproj = (Get-ChildItem $projectDir -Filter *.csproj | Select-Object -First 1).FullName
        $msbuild = @('msbuild', "`"$csproj`"", '-nologo', '-v:q', '-t:Compile', '-p:DesignTimeBuild=true', '-p:BuildingProject=false',
            '-p:SkipCompilerExecution=true', '-p:ProvideCommandLineArgs=true', '-p:BuildingInsideVisualStudio=true')
        $started = Start-Process dotnet -ArgumentList $msbuild -WorkingDirectory $projectDir -WindowStyle Hidden -PassThru `
            -RedirectStandardOutput (Join-Path $dir 'design-time.log')
        if (-not $Background) { $started.WaitForExit() }
        return $started
    }

    $rows = [System.Collections.Generic.List[object]]::new()
    try {
        $deadline = (Get-Date).AddMinutes(10)
        $seen = [System.Collections.Generic.List[string]]::new()
        $launchDesignTime = $null
        while ((Get-Date) -lt $deadline -and -not $process.HasExited -and -not ($seen -match 'DevTools attached to the app \(PID|DevTools unavailable')) {
            foreach ($line in Read-NewLines) { $seen.Add($line) }
            # An editor's design-time build right after winapp's launch build, before the helper reads anything.
            if ($journey.designTimeBuildAfterLaunch -and -not $launchDesignTime -and ($seen -match '^✅ Built ')) { $launchDesignTime = Invoke-DesignTimeBuild -Background }
            Start-Sleep -Milliseconds 250
        }
        if ($launchDesignTime) { $launchDesignTime.WaitForExit() }
        $appPid = Get-AppPid
        if (-not $appPid) { throw "The app never started (see $log)." }
        # DevTools couldn't read the visual tree: in the first new-URI build this came before the app crashed (a
        # thread-pool thread had touched WinUI while it started). No WinUI should ever print it.
        if ($seen -match 'did not report a valid visual tree count') { throw "DevTools didn't get the app's visual tree at start (see $log)." }
        Write-Host "[$Name] app ready (PID $appPid)"
        if ($WinUI) {
            # Fork packages share one version, so a reused NUGET_PACKAGES could hold an older one.
            $source = (Get-Content (Join-Path $env:NUGET_PACKAGES "microsoft.windowsappsdk.winui\$winuiVersion\.nupkg.metadata") -Raw | ConvertFrom-Json).source
            if ($source.TrimEnd('\') -ne $WinUI.TrimEnd('\')) { throw "NUGET_PACKAGES holds WinUI $winuiVersion from $source, not $WinUI; use a fresh folder." }
            Write-Host "[$Name] WinUI $winuiVersion restored from $source"
        }
        Invoke-Before $appPid
        $launchPid = $appPid
        foreach ($step in @($journey.steps)) {
            $row = [ordered]@{ Row = $step.row; Step = $step.id; Title = $step.title; V1 = $step.expect.v1; Today = $step.expect.today; Observed = ''; Reason = ''; Status = ''; Checks = @(); Ms = $null; SameProcess = $null; Note = $step.note }
            $pending = if ($step.pending) { $step.pending } elseif ($WinUI -and $step.stockOnly) { 'checks stock WinUI; run without -WinUI' }
                elseif (-not $WinUI -and $step.killCompiler) { 'stops the XAML compiler service, which stock WinUI does not have; run with -WinUI' }
            if ($pending) {
                $row.Status = 'pending'; $row.Reason = $pending
                $rows.Add([pscustomobject]$row); Write-Host ("[{0}] {1,-28} pending: {2}" -f $Name, $step.id, $pending); continue
            }
            $null = Read-NewLines
            # An editor's design-time build (VS Code C# Dev Kit, Visual Studio) into the same obj folder.
            $designTime = $null
            if ($step.designTimeBuild -eq 'before') { $null = Invoke-DesignTimeBuild; $null = Read-NewLines }
            if ($step.killCompiler) {
                # The XAML compiler service ends during the session (a crash, or winapp stopping it after a compiler
                # failure): only this journey's.
                $compilers = @(Get-JourneyCompilers)
                if (-not $compilers) { throw 'killCompiler: no XAML compiler service is running under this journey.' }
                $compilers | ForEach-Object { Stop-Process -Id $_.ProcessId -Force }
            }
            # A build the developer runs by hand while the watch runs (the app keeps its files open, so copying to bin
            # can fail; obj is what matters).
            if ($step.buildBefore) {
                $csproj = (Get-ChildItem $projectDir -Filter *.csproj | Select-Object -First 1).FullName
                $buildArgs = @('build', "`"$csproj`"", '-nologo', '-v:q') + $(if ($step.buildBefore -eq 'hotreload') { @('-p:EnableXamlUpdatableCodegen=true') } else { @() })
                Start-Process dotnet -ArgumentList $buildArgs -WorkingDirectory $projectDir -WindowStyle Hidden -Wait -RedirectStandardOutput (Join-Path $dir "build-$($step.id).log")
                $null = Read-NewLines
            }
            $saveStart = Get-Date
            $ctrlC = $null
            if ($step.op -eq 'key') {
                if ($step.key -ne 'ctrl+r') { throw "Unknown key '$($step.key)'." }
                $keys.WriteByte(0x12); $keys.Flush()
            }
            elseif ($step.op -eq 'ctrl-c') {
                # Ctrl+C in winapp's console (from another process: attaching to it detaches this one's), then the
                # developer's next 'winapp run --watch'. The following steps run in that new session.
                $send = "Add-Type -Name C -Namespace W -MemberDefinition '[DllImport(`"kernel32.dll`")] public static extern bool FreeConsole(); [DllImport(`"kernel32.dll`")] public static extern bool AttachConsole(uint p); [DllImport(`"kernel32.dll`")] public static extern bool SetConsoleCtrlHandler(System.IntPtr h, bool a); [DllImport(`"kernel32.dll`")] public static extern bool GenerateConsoleCtrlEvent(uint e, uint g);'; " +
                    "[W.C]::FreeConsole() | Out-Null; if ([W.C]::AttachConsole($($process.Id))) { [W.C]::SetConsoleCtrlHandler([IntPtr]::Zero, `$true) | Out-Null; [W.C]::GenerateConsoleCtrlEvent(0, 0) | Out-Null; Start-Sleep -Milliseconds 500 }"
                # The watch's own folder under %TEMP%\winapp-hotreload is named after its winapp process (RW-020).
                $winappPid = (Get-CimInstance Win32_Process -Filter "ParentProcessId=$($process.Id) and Name='winapp.exe'").ProcessId
                $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($send))
                Start-Process pwsh -ArgumentList '-NoProfile', '-EncodedCommand', $encoded -WindowStyle Hidden -Wait
                $stopped = $process.WaitForExit(30000)
                Start-Sleep -Seconds 5
                $left = Get-AppPid
                $log = Join-Path $dir "watch-$($step.id).log"; $script:offset = 0
                $process = Start-Process cmd.exe -ArgumentList '/d', '/c', "`"`"$Winapp`" $($arguments -join ' ') > `"$log`" 2>&1`"" -WorkingDirectory $projectDir -PassThru -WindowStyle Hidden
                $next = [System.Collections.Generic.List[string]]::new()
                $deadline = (Get-Date).AddMinutes(10)
                while ((Get-Date) -lt $deadline -and -not $process.HasExited -and -not ($next -match 'DevTools attached to the app \(PID')) { Start-Sleep -Milliseconds 500; foreach ($line in Read-NewLines) { $next.Add($line) } }
                $ready = [bool]($next -match 'DevTools attached to the app \(PID')
                $why = @(if (-not $stopped) { 'winapp kept running after Ctrl+C' }; if ($left) { "the app (PID $left) kept running after Ctrl+C" }
                    if ($winappPid -and (Get-ChildItem (Join-Path ([IO.Path]::GetTempPath()) 'winapp-hotreload') -Directory -Filter "$winappPid-*" -EA SilentlyContinue)) { "winapp's %TEMP%\winapp-hotreload folder was left behind" }
                    if (-not $ready) { "the next run didn't start: $((@($next -match '\berror\b|failed') | Select-Object -First 1) -replace '^\s+', '')" })
                $ctrlC = [pscustomobject]@{ Lines = $next; Result = [pscustomobject]@{ Outcome = $(if ($why) { 'stuck' } else { 'restart' }); Reason = ($(if ($why) { $why } else { 'stopped with Ctrl+C, then winapp run --watch started it again' }) -join '; '); Note = $false; Ready = $ready } }
            }
            else { Invoke-JourneyEdit -Root $src -Step $step }
            if ($step.designTimeBuild -eq 'during') { $designTime = Invoke-DesignTimeBuild -Background }
            $lines = [System.Collections.Generic.List[string]]::new()
            $edited = $false
            $deadline = (Get-Date).AddSeconds($SaveTimeoutSeconds)
            $restartDeadline = $null
            $lastLine = Get-Date
            if ($ctrlC) { $result = $ctrlC.Result; $ctrlC.Lines | ForEach-Object { $lines.Add($_) } }
            while (-not $ctrlC) {
                Start-Sleep -Milliseconds 250
                foreach ($line in Read-NewLines) { $lines.Add($line); $lastLine = Get-Date }
                if ($step.designTimeBuild -eq 'afterBuild' -and -not $designTime -and ($lines -match '^✅ Built ')) { $designTime = Invoke-DesignTimeBuild -Background }
                # A key step's edits are saved once its rebuild has built: after the XAML compiler read the files, before the app is back.
                if ($step.op -eq 'key' -and $step.edits -and -not $edited -and ($lines -match '^✅ Built ')) { Invoke-JourneyEdit -Root $src -Step $step; $edited = $true }
                # A step's "duringCheck" edits are saved while a restart's build check runs, as a developer saving again would.
                if ($step.duringCheck -and -not $edited -and ($lines -match '^\[watch\] checking')) { Invoke-JourneyEdit -Root $src -Step @{ edits = $step.duringCheck }; $edited = $true }
                $result = Get-WatchOutcome -Lines $lines -Exited $process.HasExited -Last:([bool]($step.edits -and $step.delayMs))
                # An outcome counts once the output has been quiet for a moment: one save can arrive in several batches.
                $settled = ((Get-Date) - $lastLine).TotalSeconds -ge 1.5
                if ($result -and $settled -and ($result.Outcome -notin 'restart', 'restart-no-reason', 'stuck' -or $result.Ready)) { break }
                # A restart is decided once the app is back, or when no app came back in the time a build takes. A
                # failed rebuild can still recover when a later file in the same save fixes it.
                if ($result -and -not $restartDeadline) { $restartDeadline = (Get-Date).AddSeconds(300) }
                if ((Get-Date) -ge $(if ($restartDeadline) { $restartDeadline } else { $deadline })) { break }
            }
            if ($designTime) { $designTime.WaitForExit() }
            if ($result -and $result.Outcome -in 'restart', 'restart-no-reason' -and -not $result.Ready) {
                $result = [pscustomobject]@{ Outcome = 'stuck'; Reason = 'the app did not come back'; Note = $false; Ready = $false }
            }
            # Save to the last line it printed (the time a developer waited), not counting the quiet period.
            $row.Ms = [int](($(if ($lines.Count) { $lastLine } else { Get-Date }) - $saveStart).TotalMilliseconds)
            # The compiler services after the save (to see them grow, leak handles or start again).
            $row.Compilers = @(Get-JourneyCompilers | ForEach-Object { [pscustomobject]@{ Pid = $_.ProcessId; PrivateMB = [int]($_.PrivatePageCount / 1MB); WorkingSetMB = [int]($_.WorkingSetSize / 1MB); Handles = $_.HandleCount } })
            $row.Observed = if ($result) { $result.Outcome } elseif (@($lines | Where-Object { $_.Trim() }).Count -eq 0) { 'ignored' } else { 'timeout' }
            $row.Reason = if ($result) { $result.Reason } else { '' }
            if ($row.Observed -in 'restart', 'restart-no-reason') { Start-Sleep -Seconds 2; $appPid = Get-AppPid; if ($appPid) { Invoke-Before $appPid } }
            $row.SameProcess = ($appPid -eq $launchPid)
            # The checks show whether the change is on screen (after a save that reached the app), or that the app is
            # untouched (after one that didn't).
            $checksOk = $true
            if ($row.Observed -notin 'crash', 'ignored', 'stuck' -and $appPid) {
                $row.Checks = @(foreach ($check in @($step.checks | Where-Object { $_ })) {
                    $r = Wait-UiCheck $check $appPid
                    if (-not $r.Ok) { $checksOk = $false }
                    [pscustomobject]@{ Check = "$($check.assert) $($check.target) $($check.value)".Trim(); Ok = $r.Ok; Output = $r.Output }
                })
                if ($step.parity -and -not $NoParity) {
                    $parity = Invoke-ParityCheck -Winapp $Winapp -ProcessId $appPid -SourceRoot $src -Project $journey.project -WorkDir (Join-Path $dir "parity-$($step.id)") `
                        -InvokeProbe { param($c, [int]$p) Test-UiCheck $c $p } -Config $journey.parity -Packaged:([bool]$journey.packaged)
                    $row.Checks += [pscustomobject]@{ Check = 'parity'; Ok = $parity.Ok; Output = $parity.Output }
                    if (-not $parity.Ok) { $checksOk = $false }
                }
            }
            # A step about what winapp says: one line it printed for the save matches this regular expression.
            if ($step.printed) {
                $printed = [bool]@($lines | Where-Object { (Remove-Ansi $_).Trim() -match $step.printed }).Count
                $row.Checks += [pscustomobject]@{ Check = "printed $($step.printed)"; Ok = $printed; Output = '' }
                if (-not $printed) { $checksOk = $false }
            }
            $row.Status = Get-StepStatus -Step $step -Stock:(-not $WinUI) -Observed $row.Observed -Note ([bool]$result.Note) -ChecksOk $checksOk -Reason $row.Reason
            # A failed save never sticks: an error must be about the files as saved, so a name it quotes is in the file it names.
            # A known stale error ("knownStale" says why) is recorded as a gap until its fix lands.
            if ($row.Observed -eq 'error' -and ($stale = Test-StaleError -Reason $row.Reason -ProjectDir $projectDir)) { $row.Status = if ($step.expect.knownStale) { 'gap' } else { 'fail' }; $row.Reason += " [stale error: $stale]" }
            # A message that must not appear (a wrong note) is a fail whatever the outcome: never silently wrong.
            if ($step.expect.notReason -and $row.Reason -match $step.expect.notReason) { $row.Status = 'fail'; $row.Reason += " [should not say: $($Matches[0])]" }
            $row.Detail = (@($lines | Where-Object { $_ -match '^\[watch\]|^\s+note:|^dotnet watch|DevTools attached|app restarted|\berror\b' }) | Select-Object -First 15) -join "`n"
            $rows.Add([pscustomobject]$row)
            $failed = @($row.Checks | Where-Object { -not $_.Ok } | ForEach-Object Check)
            Write-Host ("[{0}] {1,-28} {2,-17} v1 {3,-9} today {4,-17} {5,-8} {6,6} ms{7}{8}" -f $Name, $step.id, $row.Observed, $row.V1, $row.Today, $row.Status, $row.Ms,
                $(if ($row.Reason) { " - $($row.Reason)" }), $(if ($failed) { " FAILED: $($failed -join ', ')" }))
            if ($process.HasExited) { break }
        }
    }
    finally {
        Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -and $_.CommandLine.Contains($dir) -and $_.ProcessId -ne $PID } |
            ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
        Get-Process $journey.process -ErrorAction SilentlyContinue | Where-Object { ($runningPath = $_.Path) -and $runningPath.StartsWith($src, [StringComparison]::OrdinalIgnoreCase) } | Stop-Process -Force -ErrorAction SilentlyContinue
        if ($journey.packaged) { Start-Sleep -Milliseconds 500; $null = & $Winapp unregister $projectDir --quiet 2>&1 }
        if ($keys) { $keys.Dispose() }
        $rows | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $dir 'results.json')
    }
    return [pscustomobject]@{ Journey = $journey; Rows = $rows; Sdk = "$($journeySdk.Version) ($($journeySdk.Dotnet))" }
}

$results = foreach ($name in $Journey) {
    try { Use-DesktopLock "Run-WatchJourney $name (pid $PID)" { Invoke-Journey $name } }
    catch {
        Write-Warning "[$name] $($_.Exception.Message)`n$($_.ScriptStackTrace)"
        # Counted as a fail, so a journey that didn't start (a crash at launch) can't drop out of the scoreboard.
        $start = [pscustomobject]@{ Row = ''; Step = 'start'; Title = 'The journey starts'; V1 = 'live'; Today = 'applied'; Observed = 'crash'; Reason = $_.Exception.Message; Status = 'fail'; Checks = @(); Ms = $null; SameProcess = $null; Note = $null; Detail = '' }
        [pscustomobject]@{ Journey = [pscustomobject]@{ id = $name; title = "did not run: $($_.Exception.Message)" }; Rows = @($start) }
    }
}

# The scoreboard: every step, its v1 expectation, today's recorded outcome and what this run observed.
$md = [System.Collections.Generic.List[string]]::new()
$all = @($results | ForEach-Object { $_.Rows })
$md.Add("# Watch journeys: SDK $sdk, WinUI $(if ($WinUI) { Split-Path $WinUI -Leaf } else { 'stock' }), $(Get-Date -Format 'yyyy-MM-dd HH:mm')")
$md.Add('')
$md.Add("SDK used by the journeys: $((@($results | ForEach-Object Sdk | Where-Object { $_ }) | Sort-Object -Unique) -join ' and ')")
$md.Add('')
$md.Add("pass $(@($all | Where-Object Status -eq 'pass').Count) · gap $(@($all | Where-Object Status -eq 'gap').Count) · fail $(@($all | Where-Object Status -eq 'fail').Count) · untested $(@($all | Where-Object Status -eq 'untested').Count) · pending $(@($all | Where-Object Status -eq 'pending').Count)")
foreach ($result in $results) {
    $md.Add(''); $md.Add("## $($result.Journey.id): $($result.Journey.title)"); $md.Add('')
    $md.Add('| Row | Step | v1 | Today | Observed | Status | Reason or failed checks |'); $md.Add('|---|---|---|---|---|---|---|')
    foreach ($row in $result.Rows) {
        $why = (@($row.Reason) + @($row.Checks | Where-Object { -not $_.Ok } | ForEach-Object { "check failed: $($_.Check) -> $(([string]$_.Output -replace '\s+', ' ').Substring(0, [Math]::Min(160, ([string]$_.Output -replace '\s+', ' ').Length)))" }) + @($row.Note) | Where-Object { $_ }) -join '; '
        $md.Add("| $($row.Row) | $($row.Step) | $($row.V1) | $($row.Today) | $($row.Observed) | $($row.Status) | $($why -replace '\|', '/') |")
    }
}
$md | Set-Content (Join-Path $runRoot 'scoreboard.md')
Write-Host ($md -join "`n")
Write-Host "Results: $runRoot"

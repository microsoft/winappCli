<#
.SYNOPSIS
Owned two-page regression for the shared UI explorer.
.DESCRIPTION
Collects UI trees and optional fixture-only images using the native CLI.
#>
param(
    [Parameter(Mandatory)][string]$FixturePath,
    [Parameter(Mandatory)][string]$WinAppPath,
    [Parameter(Mandatory)][string]$ProbePath,
    [Parameter(Mandatory)][string]$OutputPath,
    [switch]$IncludeScreenshot,
    [switch]$Automatic
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
. "$PSScriptRoot\UiExploration.ps1"
Initialize-UiExplorationGuard
foreach ($name in @('FixturePath', 'WinAppPath', 'ProbePath')) {
    Set-Variable $name (Resolve-Path -LiteralPath (Get-Variable $name -ValueOnly)).Path
}
if ([IO.Path]::GetFileName($FixturePath) -ne 'WinUiFixture.exe') { throw 'Owned fixture executable required.' }
if (Test-Path -LiteralPath $OutputPath) { throw 'Use a new OutputPath.' }
$null = New-Item -ItemType Directory -Path $OutputPath
$OutputPath = (Resolve-Path -LiteralPath $OutputPath).Path
$previousWorkflow = $env:WINAPP_UI_WORKFLOW_ID
$env:WINAPP_UI_WORKFLOW_ID = [guid]::NewGuid().ToString('N')
$events = [Collections.Generic.List[object]]::new()
$clock = [Diagnostics.Stopwatch]::StartNew()
$app = $null
$hwnd = 0L
$status = 'failed'
$failure = $null
$tabRestoration = 'not_attempted'
$collection = $null
$foreground = [UiExplorationNative]::GetForegroundRoot().ToInt64()
$fixtureContext = @{ sequence = 0; foreground = $foreground; clock = $clock; app = $null; windowHandle = 0L; startedTicks = 0L }
$pages = @{
    A = @{ Id = 'A'; TabSelector = 'FixtureTabA'; ReadySelector = 'FixturePageAReady'; ReadyName = 'Page A ready' }
    B = @{ Id = 'B'; TabSelector = 'FixtureTabB'; ReadySelector = 'FixturePageBReady'; ReadyName = 'Page B ready' }
}
function Confirm-Fixture([bool]$MayActivate = $false) {
    if ($fixtureContext.clock.Elapsed.TotalSeconds -gt 240) { throw 'batch_deadline' }
    $owned = $fixtureContext.app
    if ($null -ne $owned) {
        $owned.Refresh()
        if ($owned.HasExited -or $owned.StartTime.ToUniversalTime().Ticks -ne $fixtureContext.startedTicks -or $owned.Path -ne $FixturePath) { throw 'target_changed' }
        if ($fixtureContext.windowHandle) {
            [uint32]$owner = 0
            $null = [UiExplorationNative]::GetWindowThreadProcessId([IntPtr]$fixtureContext.windowHandle, [ref]$owner)
            if ($owner -ne $owned.Id) { throw 'window_owner_changed' }
        }
    }
    $current = [UiExplorationNative]::GetForegroundRoot().ToInt64()
    if ($MayActivate -and $current -eq $fixtureContext.windowHandle -and $current -ne $fixtureContext.foreground) {
        $events.Add(@{ outcome = 'authorized_target_activation'; before = $fixtureContext.foreground; after = $current })
        $fixtureContext.foreground = $current
    }
    if ($current -ne $fixtureContext.foreground) { throw 'foreground_changed' }
}
function Invoke-Checked([string[]]$Arguments, [bool]$MayActivate = $false) {
    $fixtureContext.sequence++
    $prefix = Join-Path $OutputPath ('phase-{0:D3}' -f $fixtureContext.sequence)
    $event = [ordered]@{ arguments = $Arguments; prefix = $prefix; outcome = 'unknown'; exitCode = $null }
    $events.Add($event)
    Invoke-UiExplorationProcess -File $WinAppPath -Arguments $Arguments -Prefix $prefix -Seconds 12 `
        -Guard { param($allowed) Confirm-Fixture $allowed } -MayActivateTarget:$MayActivate -Event $event
}
function Read-FixturePage($Page) {
    Get-UiPageState $Page 'A11yFixtureTabs' $hwnd { param($arguments, $allowed) Invoke-Checked $arguments $allowed }
}
function Confirm-FixturePage($Page) {
    Confirm-UiStablePage $Page { param($specification) Read-FixturePage $specification }
}
function Get-TreeElements($Nodes) {
    foreach ($node in $Nodes) {
        if ($null -ne $node) { $node; Get-TreeElements $node.children }
    }
}
try {
    if ($foreground -eq 0) { throw 'foreground_unavailable' }
    $readyFile = Join-Path $OutputPath 'ready.json'
    $start = [Diagnostics.ProcessStartInfo]::new($FixturePath)
    $start.UseShellExecute = $false
    $start.WorkingDirectory = Split-Path $FixturePath -Parent
    foreach ($argument in @('--mode', 'tab-scroll', '--ready-file', $readyFile)) { $start.ArgumentList.Add($argument) }
    $app = [Diagnostics.Process]::Start($start)
    $startedTicks = $app.StartTime.ToUniversalTime().Ticks
    $fixtureContext.app = $app
    $fixtureContext.startedTicks = $startedTicks
    $deadline = [datetime]::UtcNow.AddSeconds(25)
    while (-not (Test-Path -LiteralPath $readyFile)) {
        Confirm-Fixture
        if ([datetime]::UtcNow -gt $deadline) { throw 'fixture_startup_failed' }
        Start-Sleep -Milliseconds 100
    }
    $ready = Get-Content -LiteralPath $readyFile -Raw | ConvertFrom-Json
    if ($ready.ProcessId -ne $app.Id) { throw 'unexpected_fixture_identity' }
    $hwnd = [long]$ready.WindowHandle
    $fixtureContext.windowHandle = $hwnd
    Confirm-Fixture
    $rootSelector = if ($Automatic) { $null } else { 'A11yFixtureTabs' }
    $consumers = @(New-UiTreeStateConsumer -WinAppPath $WinAppPath -RootSelector $rootSelector)
    if ($IncludeScreenshot) {
        $consumers += @{
            Name = 'window-image'
            Prepare = {
                param($context)
                $null = New-Item -ItemType Directory -Path $context.directory
                @{ Executable = $WinAppPath; ExitCodes = @(0); StdoutFile = 'capture.json'
                    Arguments = @('ui', 'screenshot', '--output', (Join-Path $context.directory 'window.png'), '-w', [string]$context.target.windowHandle, '--json') }
            }
            Validate = {
                param($context, $result)
                if ((Get-Item -LiteralPath (Join-Path $context.directory 'window.png')).Length -eq 0) { throw 'empty_window_image' }
                @{ Artifacts = @('window.png', 'capture.json'); Data = @{ kind = 'owned-window-image' } }
            }
        }
    }
    if ($Automatic) {
        $collection = & "$PSScriptRoot\collect-ui-exploration.ps1" -ProbePath $ProbePath -OutputPath (Join-Path $OutputPath 'automatic') `
            -WindowHandle $hwnd -ProcessId $app.Id -ProcessStartedUtc $app.StartTime.ToUniversalTime() -Consumers $consumers
        Confirm-Fixture $true
        $automaticSession = Get-Content -LiteralPath (Join-Path $OutputPath 'automatic\exploration.json') -Raw | ConvertFrom-Json
        if ($automaticSession.stopReason -ne 'permitted_routes_exhausted' -or $automaticSession.pages.Count -ne 2 -or
            $automaticSession.actions -ne 4 -or $automaticSession.states -ne 5 -or
            $automaticSession.restoration.status -ne 'original_tab_verified' -or $automaticSession.tabActions.Count -ne 2 -or
            @($automaticSession.tabActions | Where-Object status -NE 'applied').Count -ne 0 -or
            @($automaticSession.pages | Where-Object status -NE 'collected').Count -ne 0 -or
            $automaticSession.pages[0].observation.scrollContainers.Count -ne 0 -or
            $automaticSession.pages[1].scrolls.Count -ne 1) { throw 'invalid_automatic_exploration' }
        $session = $automaticSession.pages[1].scrolls[0].result
        $scrollDirectory = $automaticSession.pages[1].scrolls[0].directory
        $pageA = Get-Content -LiteralPath (Join-Path $OutputPath 'automatic\page-000\ui-tree\tree.json') -Raw | ConvertFrom-Json
        if (@(Get-TreeElements $pageA.windows[0].elements | Where-Object automationId -EQ 'FixturePageAReady').Count -ne 1) {
            throw 'initial_page_not_collected'
        }
    } else {
        $pageA = Confirm-FixturePage $pages.A
        $beforeTree = Invoke-Checked @('ui', 'inspect', 'A11yFixtureTabs', '--depth', '12', '-w', "$hwnd", '--json')
        [IO.File]::WriteAllText((Join-Path $OutputPath 'page-a.json'), $beforeTree)
        $pageB = Select-UiExplorationPage $pages.A $pages.B 'A11yFixtureTabs' $hwnd `
            { param($page) Confirm-FixturePage $page } { param($arguments, $allowed) Invoke-Checked $arguments $allowed }
        $guard = {
            param($allowed)
            Confirm-Fixture $allowed
            $current = Read-FixturePage $pages.B
            Confirm-UiPageState $current $pages.B
            if ($current.tab.element.selector -ne $pageB.tab.element.selector -or
                $current.ready.element.selector -ne $pageB.ready.element.selector) { throw 'page_identity_changed' }
        }
        $collection = & "$PSScriptRoot\collect-ui-scroll.ps1" -ProbePath $ProbePath -OutputPath (Join-Path $OutputPath 'scroll') `
            -WindowHandle $hwnd -ProcessId $app.Id -ProcessStartedUtc $app.StartTime.ToUniversalTime() `
            -ContainerSelector 'A11yFixtureScrollContainer' -Consumers $consumers -StateGuard $guard -TimeoutSeconds 120 -CaptureTimeoutSeconds 20
        Confirm-Fixture $true
        $scrollDirectory = Join-Path $OutputPath 'scroll'
        $session = Get-Content -LiteralPath (Join-Path $scrollDirectory 'exploration.json') -Raw | ConvertFrom-Json
    }
    if ($session.stopReason -ne 'reached_bottom' -or $session.actions.Count -ne 3 -or $session.states.Count -ne 4 -or
        $session.restoration.status -ne 'restored_scroll_position' -or $session.restoration.after.percent -ne 0 -or
        @($session.actions | Where-Object status -NE 'applied').Count -ne 0) { throw 'invalid_exploration_session' }
    foreach ($state in $session.states) {
        if (-not $state.positionStable -or $state.captures.Count -ne $consumers.Count -or
            @($state.captures | Where-Object status -NE 'completed').Count -ne 0) { throw 'unverified_state' }
    }
    $firstTree = Get-Content -LiteralPath (Join-Path $scrollDirectory 'state-000\ui-tree\tree.json') -Raw | ConvertFrom-Json
    $lastTree = Get-Content -LiteralPath (Join-Path $scrollDirectory 'state-003\ui-tree\tree.json') -Raw | ConvertFrom-Json
    $firstElements = @(Get-TreeElements $firstTree.windows[0].elements)
    $lastElements = @(Get-TreeElements $lastTree.windows[0].elements)
    $bottom = @($lastElements | Where-Object automationId -EQ 'FixturePageBDefect')
    if (@($firstElements | Where-Object automationId -EQ 'FixturePageBDefect').Count -ne 0 -or $bottom.Count -ne 1 -or
        $bottom[0].isOffscreen -ne $false -or $bottom[0].width -le 0 -or $bottom[0].height -le 0) { throw 'lazy_bottom_content_not_demonstrated' }
    if ($Automatic) {
        $null = Confirm-FixturePage $pages.A
    } else {
        $restored = Select-UiExplorationPage $pages.B $pages.A 'A11yFixtureTabs' $hwnd `
            { param($page) Confirm-FixturePage $page } { param($arguments, $allowed) Invoke-Checked $arguments $allowed }
        if ($restored.tab.element.selector -ne $pageA.tab.element.selector -or
            $restored.ready.element.selector -ne $pageA.ready.element.selector) { throw 'original_page_identity_changed' }
    }
    $tabRestoration = 'original_tab_and_ready_content_verified'
    Confirm-Fixture
    $status = 'passed'
} catch {
    $failure = $_.Exception.Message
    if ($failure -eq 'foreground_unavailable') { $status = 'blocked_before_launch' }
} finally {
    if ($null -ne $app) {
        $app.Refresh()
        if (-not $app.HasExited -and $app.StartTime.ToUniversalTime().Ticks -eq $startedTicks -and $app.Path -eq $FixturePath) {
            Stop-Process -Id $app.Id -Force
        }
        $app.Dispose()
    }
    try { $null = Invoke-UiExplorationProcess -File $WinAppPath -Arguments @('ui', 'yield', '--json') -Seconds 12 } catch {
        $status = 'failed'; $failure = "yield_failed; $failure"
    }
    $env:WINAPP_UI_WORKFLOW_ID = $previousWorkflow
    [ordered]@{
        status = $status; failure = $failure; target = 'local'; automatic = [bool]$Automatic; elapsedSeconds = $clock.Elapsed.TotalSeconds
        tabRestoration = $tabRestoration; collection = $collection
        phases = $events.ToArray()
        identities = @($FixturePath, $WinAppPath, $ProbePath, $PSCommandPath,
            (Join-Path $PSScriptRoot 'UiExploration.ps1'), (Join-Path $PSScriptRoot 'collect-ui-scroll.ps1'),
            (Join-Path $PSScriptRoot 'collect-ui-exploration.ps1')) | ForEach-Object {
                @{ path = $_; sha256 = (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash }
            }
        screenshots = @(Get-ChildItem -LiteralPath $OutputPath -Filter '*.png' -Recurse | ForEach-Object FullName)
        limitations = @('Owned two-page fixture. Automatic mode receives no page recipes; known fixture IDs are test oracles only.',
            'No arbitrary navigation, nested-scroll or whole-app coverage; geometry and page identity are sampled.',
            'Native UI-tree output uses the existing inspect contract, not accessibility metadata privacy filtering.',
            'Optional images compose fixture-owned related windows, including tooltips; they are not single-root accessibility evidence.')
    } | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath (Join-Path $OutputPath 'result.json') -Encoding utf8
}
Write-Output "Status: $status; evidence: $OutputPath"
if ($status -ne 'passed') { throw $failure }

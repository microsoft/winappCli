# Copyright (c) Microsoft Corporation.
# Licensed under the MIT License.
<#
.SYNOPSIS
E2E: verify compiler-generated binding owners in a unique, no-activate WinUI fixture.
.DESCRIPTION
PrepareOnly builds without registration or an app actor. Run the prepared receipt only
with an approved exclusive runtime lane. Default modes use no input, overlay, property
writes or existing app access. Closing one owned window tests lifetime scoping; cleanup requests normal exit.
VerifyComments also writes comments and edits only the unique staged fixture's XAML,
then reads historical/current source matches without rebuilding the running fixture.
ProbeOverlay uses one window and records current-head UIA and screenshot observations.
Its runtime phase requires a disposable GitHub-hosted runner or ExclusiveDesktop.
.PARAMETER ExclusiveDesktop
Explicitly reserve the local desktop for ProbeOverlay. Do not use the mouse or keyboard
or run other desktop tests until it finishes. Fixture ownership and cleanup guards remain active.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Cli,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [switch]$PrepareOnly,
    [switch]$ExpectWindowUnavailable,
    [switch]$VerifyComments,
    [switch]$LargeCommentTree,
    [switch]$ProbeOverlay,
    [switch]$ExclusiveDesktop
)
$ErrorActionPreference = 'Stop'
$Cli = (Resolve-Path -LiteralPath $Cli).Path
$evidence = (New-Item -ItemType Directory -Path $EvidenceDirectory -Force).FullName
$receipt = Join-Path $evidence 'prepared.json'
if ($VerifyComments -and $ExpectWindowUnavailable) { throw 'Comment acceptance requires the corrected current payload.' }
if ($LargeCommentTree -and -not $VerifyComments) { throw 'LargeCommentTree requires VerifyComments.' }
if ($ProbeOverlay -and ($VerifyComments -or $LargeCommentTree -or $ExpectWindowUnavailable)) {
    throw 'ProbeOverlay is a separate one-window acceptance mode.'
}
if ($ExclusiveDesktop -and -not $ProbeOverlay) { throw 'ExclusiveDesktop requires ProbeOverlay.' }
if ($PrepareOnly) {
    if (Test-Path -LiteralPath $receipt) { throw 'Use a fresh evidence directory for preparation.' }
    $name = 'WinApp.DevTools.Bind.' + [Guid]::NewGuid().ToString('N').Substring(0, 12)
    $stage = Join-Path ([IO.Path]::GetTempPath()) ('wb-' + [Guid]::NewGuid().ToString('N').Substring(0, 12))
    $fixture = (New-Item -ItemType Directory -Path (Join-Path $stage 'fixture')).FullName
    New-Item -ItemType Directory -Path (Join-Path $fixture '.git') | Out-Null
    $source = Join-Path $PSScriptRoot '..\src\winapp-CLI\WinApp.Cli.Tests\TestApps\devtools-binding-owners'
    Get-ChildItem -LiteralPath $source -File | Copy-Item -Destination $fixture
    $project = Join-Path $fixture 'BindingOwnersFixture.csproj'
    $xml = [System.Xml.Linq.XDocument]::Load($project)
    $xml.Root.Element('PropertyGroup').Element('AssemblyName').Value = $name
    $xml.Save($project)
    $manifest = Join-Path $fixture 'Package.appxmanifest'
    $xml = [System.Xml.Linq.XDocument]::Load($manifest)
    $xml.Root.Element($xml.Root.Name.Namespace + 'Identity').SetAttributeValue('Name', $name)
    $xml.Save($manifest)
    $assets = (New-Item -ItemType Directory -Path (Join-Path $stage 'winui-crash-app\Assets')).FullName
    foreach ($file in @('Square150x150Logo.scale-200.png', 'Square44x44Logo.scale-200.png', 'StoreLogo.png')) {
        Copy-Item -LiteralPath (Join-Path $source "..\winui-crash-app\Assets\$file") -Destination $assets
    }
    dotnet build $project -p:Platform=x64 -p:RuntimeIdentifier=win-x64 --verbosity minimal *> (Join-Path $evidence 'fixture-build.log')
    if ($LASTEXITCODE) { throw "Fixture build failed; see $evidence\fixture-build.log. Stage retained: $stage" }
    [ordered]@{ package = $name; stage = $stage; project = $project; cli = $Cli;
        verifyComments = [bool]$VerifyComments;
        largeCommentTree = [bool]$LargeCommentTree;
        probeOverlay = [bool]$ProbeOverlay;
        exclusiveDesktop = [bool]$ExclusiveDesktop;
        hashes = @(Get-FileHash -LiteralPath $Cli, (Join-Path (Split-Path $Cli) 'WinApp.DevTools.Native.dll'),
            (Join-Path (Split-Path $Cli) 'WinApp.DevTools.Managed.dll') | Select-Object Path, Hash) } |
        ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $receipt
    Write-Host "Prepared without launching: $receipt"
    return
}

if ($ProbeOverlay -and -not $ExclusiveDesktop -and
    ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted')) {
    throw 'Overlay probing needs a disposable GitHub-hosted runner or an explicitly reserved local desktop (-ExclusiveDesktop).'
}
$prepared = Get-Content -LiteralPath $receipt -Raw | ConvertFrom-Json
$stage = (Resolve-Path -LiteralPath $prepared.stage).Path
$project = (Resolve-Path -LiteralPath $prepared.project).Path
$name = $prepared.package
if ($name -notmatch '^WinApp\.DevTools\.Bind\.[a-f0-9]{12}$' -or
    (Split-Path -Leaf $stage) -notmatch '^wb-[a-f0-9]{12}$' -or
    (Split-Path -Parent $stage) -ne [IO.Path]::GetTempPath().TrimEnd('\') -or
    -not $project.StartsWith($stage + '\', [StringComparison]::OrdinalIgnoreCase) -or
    $prepared.cli -ne $Cli -or [bool]$prepared.verifyComments -ne [bool]$VerifyComments -or
    [bool]$prepared.probeOverlay -ne [bool]$ProbeOverlay -or
    [bool]$prepared.exclusiveDesktop -ne [bool]$ExclusiveDesktop -or
    [bool]$prepared.largeCommentTree -ne [bool]$LargeCommentTree) { throw 'Invalid prepared fixture identity.' }
foreach ($file in $prepared.hashes) {
    if ((Get-FileHash -LiteralPath $file.Path).Hash -ne $file.Hash) { throw "Prepared payload changed: $($file.Path)" }
}
if (@(Get-AppxPackage -Name $name).Count -or @(Get-Process | Where-Object ProcessName -eq $name).Count) {
    throw 'Fixture identity is already in use. Refusing to adopt an existing actor/package.'
}
$report = Join-Path $evidence 'windows.json'
if (Test-Path -LiteralPath $report) { throw 'This fixture receipt has already been run.' }
Add-Type @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
public static class BindingOwnersGuard {
    [StructLayout(LayoutKind.Sequential)] struct Input { public uint size, tick; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref Input input);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int left, top, right, bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr window, IntPtr hdc, uint flags);
    // Physical pixels, like the UIA bounds and the PrintWindow image, whatever this process's DPI awareness is.
    public static Rect PhysicalWindowRect(IntPtr window) {
        var previous = SetThreadDpiAwarenessContext(new IntPtr(-4));
        try { Rect rect; if (!GetWindowRect(window, out rect)) throw new Win32Exception(); return rect; }
        finally { SetThreadDpiAwarenessContext(previous); }
    }
    public static uint InputTick() {
        var input = new Input { size = 8 };
        if (!GetLastInputInfo(ref input)) throw new Win32Exception();
        return input.tick;
    }
}
'@
$foreground = [BindingOwnersGuard]::GetForegroundWindow()
$inputTick = [BindingOwnersGuard]::InputTick()
$owned = $null
$sequence = 0
$checks = 0
$started = $null
$executable = $null
$launchStarted = [DateTime]::UtcNow
function Guard([switch]$AllowOwnedExit) {
    $currentForeground = [BindingOwnersGuard]::GetForegroundWindow()
    [uint32]$foregroundPid = 0
    if ($ProbeOverlay -and $owned -and $currentForeground -ne $foreground) {
        $null = [BindingOwnersGuard]::GetWindowThreadProcessId($currentForeground, [ref]$foregroundPid)
    }
    if (($currentForeground -ne $foreground -and (-not $ProbeOverlay -or -not $owned -or $foregroundPid -ne $owned.Id)) -or
        (-not $ProbeOverlay -and [BindingOwnersGuard]::InputTick() -ne $inputTick)) {
        throw 'Desktop activity changed; aborting reads and cleaning only the owned fixture.'
    }
    if ($owned -and -not ($AllowOwnedExit -and $owned.HasExited)) {
        $current = Get-Process -Id $owned.Id -ErrorAction Stop
        if ($current.StartTime.ToUniversalTime() -ne $started -or $current.Path -ne $executable) {
            throw 'Fixture lifetime changed; refusing further calls.'
        }
    }
}
function Invoke-Cli([string[]]$Arguments, [bool]$Success = $true, [bool]$MayExit = $false, [string]$AllowedError = '') {
    Guard
    $script:sequence++
    $stdout = Join-Path $evidence "$script:sequence-stdout.json"
    $stderr = Join-Path $evidence "$script:sequence-stderr.txt"
    $clock = [Diagnostics.Stopwatch]::StartNew()
    & $Cli @Arguments --json 1> $stdout 2> $stderr
    $exit = $LASTEXITCODE
    $clock.Stop()
    [ordered]@{ arguments = $Arguments; milliseconds = $clock.ElapsedMilliseconds; exitCode = $exit } |
        ConvertTo-Json -Depth 4 | Set-Content (Join-Path $evidence "$script:sequence-call.json")
    $result = Get-Content -LiteralPath $stdout -Raw | ConvertFrom-Json
    $allowed = $AllowedError -and $exit -ne 0 -and (Get-Content -LiteralPath $stderr -Raw) -match "`"code`":`"$AllowedError`""
    if (($exit -eq 0) -ne $Success -and -not $allowed) {
        throw "Unexpected exit $exit from $($Arguments -join ' '): $(Get-Content -LiteralPath $stdout -Raw)"
    }
    Guard -AllowOwnedExit:$MayExit
    return $result
}
function Check([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
    $script:checks++
    Write-Host "PASS $Message"
}
function Wait-Focused([string]$Expected) {
    $deadline = [DateTime]::UtcNow.AddSeconds(3)
    do {
        $current = Invoke-Cli @('ui', 'get-focused', '-a', $app)
        if ($current.element.automationId -eq $Expected) { break }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    return [string]$current.element.automationId
}
function Wait-CommentStatus([string]$App, [string]$Expected) {
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $status = Invoke-Cli @('ui', 'get-property', 'DevToolsGuestCommentStatus', '-a', $App, '-p', 'Name')
        if ($status.properties.Name -like $Expected) { return $status.properties.Name }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Comment status did not become '$Expected': $($status.properties.Name)"
}
function Nodes($Items) { foreach ($item in $Items) { $item; Nodes $item.children } }
# A whole-window `winapp ui inspect` leaves DevTools' own chrome out; these checks need the app and the chrome, so the
# chrome pane is inspected too. Without a pane, an element-rooted inspect falls back to the window, so keep only a
# result rooted at the pane.
function Inspect-WithChrome {
    $tree = Invoke-Cli @('ui', 'inspect', '-a', $app, '--depth', '40')
    $chrome = Invoke-Cli @('ui', 'inspect', 'DevToolsOverlay', '-a', $app, '--depth', '40')
    [pscustomobject]@{ windows = @($tree.windows) + @($chrome.windows | Where-Object { $_.elements -and $_.elements[0].automationId -eq 'DevToolsOverlay' }) }
}
# The collapsed toolbar's visible label and its UI Automation name.
function Chip-State {
    for ($i = 0; $i -lt 15; $i++) {
        $nodes = @((Inspect-WithChrome).windows | ForEach-Object { Nodes $_.elements } | Where-Object { -not $_.isOffscreen })
        $state = [pscustomobject]@{
            label = @($nodes | Where-Object automationId -eq 'DevToolsChipLabel')[0].name
            name = @($nodes | Where-Object automationId -eq 'DevToolsToolbarExpand')[0].name
        }
        if ($state.label) { return $state }
        Start-Sleep -Milliseconds 200
    }
    $state
}
# Turns on the toolbar's comment mode. A collapsed toolbar opens under the pointer and collapses again once the next
# click moves the pointer away.
function Enter-CommentMode {
    $shown = @((Inspect-WithChrome).windows | ForEach-Object { Nodes $_.elements } |
        Where-Object { $_.automationId -eq 'DevToolsToolbarComments' -and -not $_.isOffscreen })
    if ($shown.Count -eq 0) {
        $null = Invoke-Cli @('ui', 'hover', 'DevToolsToolbarExpand', '-a', $app)
        $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsToolbarComments', '-a', $app, '-t', '5000')
        # The bar opened under a still pointer; moving onto it lets the next click's move away collapse it.
        $null = Invoke-Cli @('ui', 'hover', 'DevToolsToolbarComments', '-a', $app)
    }
    $state = Invoke-Cli @('ui', 'get-property', 'DevToolsToolbarComments', '-a', $app, '-p', 'ToggleState')
    if ($state.properties.ToggleState -ne 'On') { $null = Invoke-Cli @('ui', 'invoke', 'DevToolsToolbarComments', '-a', $app, '--action', 'toggle') }
}
function Open-ToolbarMenu([ValidateSet('Comments', 'More')][string]$Menu) {
    $anchor = if ($Menu -eq 'Comments') { 'DevToolsToolbarComments' } else { 'DevToolsToolbarMore' }
    $shown = @((Inspect-WithChrome).windows | ForEach-Object { Nodes $_.elements } |
        Where-Object { $_.automationId -eq $anchor -and -not $_.isOffscreen })
    if ($shown.Count -eq 0) {
        $null = Invoke-Cli @('ui', 'hover', 'DevToolsToolbarExpand', '-a', $app)
        $null = Invoke-Cli @('ui', 'wait-for', $anchor, '-a', $app, '-t', '5000')
    }
    $null = Invoke-Cli @('ui', 'hover', $anchor, '-a', $app)
    if ($Menu -eq 'Comments') {
        $null = Invoke-Cli @('ui', 'invoke', $anchor, '-a', $app, '--action', 'expand')
        $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsCommentsMenuOpenList', '-a', $app, '-t', '5000')
    } else {
        $null = Invoke-Cli @('ui', 'invoke', $anchor, '-a', $app)
        $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsMenuHideToolbar', '-a', $app, '-t', '5000')
    }
}
function Overlaps($A, $B) { $A.x -lt $B.x + $B.width -and $B.x -lt $A.x + $A.width -and $A.y -lt $B.y + $B.height -and $B.y -lt $A.y + $A.height }
function Control([string]$Command) {
    Set-Content -LiteralPath ($report + '.pending') -Value $Command -NoNewline
    Move-Item -LiteralPath ($report + '.pending') -Destination ($report + '.command') -Force
}
function Window-Guard([string]$Window) {
    Guard
    [uint32]$ownerPid = 0
    $null = [BindingOwnersGuard]::GetWindowThreadProcessId([IntPtr][long]$Window, [ref]$ownerPid)
    Check ($ownerPid -eq $owned.Id) 'HWND belongs to the owned lifetime'
}
function Diagnose([string]$Handle, [string]$Window, [string]$Expected) {
    Window-Guard $Window
    $baselineWindow = $ExpectWindowUnavailable -and $Expected -in @('Alpha', 'Beta')
    $diagnosis = Invoke-Cli @('devtools', 'diagnose-binding', $Handle, 'Text', '-w', $Window) (-not $baselineWindow)
    if ($baselineWindow) {
        Check ($diagnosis.error.token -eq 'binding-unavailable' -and $diagnosis.result.state -eq 'unavailable') 'baseline cannot establish Window source'
    }
    else { Check ($diagnosis.ok -eq $true -and $diagnosis.result.sourceValue -ceq $Expected) "exact source value: $Expected" }
}
$localSettings = @()
try {
    if ($ExclusiveDesktop) {
        $settings = Join-Path ([Environment]::GetFolderPath('UserProfile')) '.winapp\state'
        $backup = (New-Item -ItemType Directory -Path (Join-Path $evidence 'settings-backup')).FullName
        foreach ($key in @('ToolbarPinned', 'ToolbarCorner', 'LayoutAdorners', 'CommentMarkersHidden', 'InspectorSizeSpacingOpen', 'DefaultMode')) {
            $path = Join-Path $settings "devtools-$key.setting"
            $saved = Join-Path $backup "devtools-$key.setting"
            $exists = Test-Path -LiteralPath $path
            if ($exists) { Move-Item -LiteralPath $path -Destination $saved }
            $localSettings += [pscustomobject]@{ path = $path; saved = $saved; existed = $exists }
        }
    }
    $launchArguments = '"' + $report + '"' + $(if ($LargeCommentTree) { ' large' } elseif ($ProbeOverlay) { ' single' } else { '' })
    if ($ProbeOverlay) { $env:WINAPP_DEVTOOLS_LOG = '1' }
    $launch = Invoke-Cli @('run', $project, '--devtools', 'headless', '--detach', '--args', $launchArguments)
    $candidate = Get-Process -Id $launch.processId -ErrorAction Stop
    $executable = $candidate.Path
    $started = $candidate.StartTime.ToUniversalTime()
    if ($candidate.ProcessName -ne $name -or $started -lt $launchStarted -or
        -not $executable.StartsWith($stage + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Launch did not identify the newly staged fixture.'
    }
    $owned = $candidate
    $null = $owned.Handle
    [ordered]@{ pid = $owned.Id; startTimeUtc = $started; executable = $executable; package = $name } |
        ConvertTo-Json | Set-Content (Join-Path $evidence 'target-identity.json')
    Check (-not $launch.sourceError -and @($launch.sourceWarnings | Where-Object { $null -ne $_ }).Count -eq 0) 'all fixture source files admitted'
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    while (-not (Test-Path -LiteralPath $report) -and [DateTime]::UtcNow -lt $deadline) {
        Guard
        Start-Sleep -Milliseconds 100
    }
    $windows = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    Check ($windows.pid -eq $owned.Id) 'fixture self-report matches launch'
    if ($ProbeOverlay) {
        Window-Guard ([string]$windows.alpha)
        Check ($windows.beta -eq 0 -and $windows.unsupported -eq 0) 'probe fixture owns one application window'
        $app = [string]$owned.Id
        $window = [string]$windows.alpha
        $baseline = Inspect-WithChrome
        $baseline | ConvertTo-Json -Depth 100 | Set-Content (Join-Path $evidence 'overlay-baseline-uia.json')
        $sameNames = Invoke-Cli @('ui', 'search', 'Alpha', '-a', $app)
        Check (-not $sameNames.hasMore -and @($sameNames.matches | Where-Object { $_.type -eq 'Text' -and $_.name -eq 'Alpha' }).Count -eq 2) 'distinct same-named fixture controls remain separate'
        $null = Invoke-Cli @('devtools', 'call', 'Overlay.show', '-a', $app)
        $overlayState = Invoke-Cli @('devtools', 'call', 'Overlay.getState', '-a', $app)
        Check ($overlayState.result.host -eq 'uiLayer') 'overlay chrome is hosted in the XAML diagnostics UI layer'
        $chip = Chip-State
        Check ($chip.label -eq 'DevTools' -and $chip.name -eq 'DevTools (open toolbar)') 'with no comments the collapsed toolbar says DevTools'
        $null = Invoke-Cli @('devtools', 'call', 'Selection.arm', '-w', $window)
        $chip = Chip-State
        Check ($chip.label -eq 'Picking' -and $chip.name -eq 'DevTools (open toolbar), Picking') 'pick mode shows Picking on the collapsed toolbar'
        $null = Invoke-Cli @('devtools', 'call', 'Selection.disarm', '-a', $app)
        $chip = Chip-State
        Check ($chip.label -eq 'DevTools' -and $chip.name -eq 'DevTools (open toolbar)') 'leaving pick mode puts DevTools back on the collapsed toolbar'
        $plain = @((Invoke-Cli @('ui', 'inspect', '-a', $app, '--depth', '40')).windows |
            Where-Object { [string]$_.hwnd -eq $window } | ForEach-Object { Nodes $_.elements })
        Check ($plain.Count -gt 0 -and @($plain | Where-Object { $_.automationId -like 'DevTools*' -or $_.className -eq 'Popup' }).Count -eq 0) 'a plain winapp ui inspect shows the app without DevTools chrome or its host popup'
        $surfaces = Invoke-Cli @('devtools', 'call', 'Surface.list', '-a', $app)
        $surfaceTree = Invoke-Cli @('devtools', 'inspect', [string]$surfaces.result.surfaces[0].rootHandle, '-a', $app, '--all', '--depth', '30')
        Check (@(Nodes $surfaceTree.elements | Where-Object name -eq 'WindowHeading').Count -eq 1) 'the surface root is the window content, not its popup layer'
        $tree = Invoke-Cli @('devtools', 'inspect', '-w', $window, '--all', '--depth', '30')
        Check (-not $tree.truncated -and $tree.depthLimitedElements -eq 0) 'overlay probe has a complete owned source tree'
        $heading = @(Nodes $tree.elements | Where-Object name -eq 'WindowHeading')
        Check ($heading.Count -eq 1) 'overlay probe selects one exact authored heading'
        # Reading another element's references must not write AutomationProperties onto this one.
        $other = @(Nodes $tree.elements | Where-Object { $_.handle -ne $heading[0].handle -and $_.type -like '*TextBlock' }) | Select-Object -First 1
        $describedBefore = Invoke-Cli @('devtools', 'get-property', [string]$heading[0].handle, 'AutomationProperties.DescribedBy', '-w', $window)
        $null = Invoke-Cli @('devtools', 'call', 'Property.references', "handle=$($other.handle)", '-a', $app)
        $null = Invoke-Cli @('devtools', 'call', 'Property.references', "handle=$($heading[0].handle)", '-a', $app)
        $describedAfter = Invoke-Cli @('devtools', 'get-property', [string]$heading[0].handle, 'AutomationProperties.DescribedBy', '-w', $window)
        Check ($null -ne $other -and $describedBefore.properties[0].isSet -eq $false -and $describedAfter.properties[0].isSet -eq $false -and
            $describedAfter.properties[0].valueSource -ne 'Local') 'reading references leaves an unset DescribedBy unset'
        $null = Invoke-Cli @('ui', 'focus', 'ShortcutOther', '-a', $app)
        Enter-CommentMode
        $null = Invoke-Cli @('ui', 'focus', 'ShortcutOther', '-a', $app)
        Check ((Wait-Focused 'ShortcutOther') -eq 'ShortcutOther') 'a non-first app control has focus before picking the heading'
        $null = Invoke-Cli @('ui', 'click', 'WindowHeading', '-w', $window)
        $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsSelComment', '-a', $app, '-t', '5000')
        $selection = Invoke-Cli @('devtools', 'call', 'Selection.poll', '-a', $app)
        Check ($selection.result.handle -eq [string]$heading[0].handle) 'pick settled on the exact owned authored heading'
        $openFocus = Invoke-Cli @('ui', 'get-focused', '-a', $app)
        Check ($openFocus.element.automationId -eq 'DevToolsSelComment') 'an in-app pick puts keyboard focus in the comment box'
        $null = Invoke-Cli @('ui', 'send-keys', 'text=Picked comment', '-a', $app, '--via', 'send-input')
        # SendInput queues keys; wait for the editor to process them without refocusing or retyping.
        $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsSelComment', '-a', $app, '--value', 'Picked comment', '-t', '5000')
        $typedAfterPick = Invoke-Cli @('ui', 'get-property', 'DevToolsSelComment', '-a', $app, '-p', 'Value')
        Check ($typedAfterPick.properties.Value -ceq 'Picked comment') 'typing immediately after a pick enters the comment without an extra focus action'
        $null = Invoke-Cli @('ui', 'set-value', 'DevToolsSelComment', '', '-a', $app)
        $null = Invoke-Cli @('ui', 'send-keys', 'esc', '-a', $app, '--via', 'send-input')
        $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsSelComment', '-a', $app, '--gone', '-t', '5000')
        Check ((Wait-Focused 'ShortcutOther') -eq 'ShortcutOther') 'closing the comment returns focus to the original non-first app control'
        $null = Invoke-Cli @('ui', 'click', 'WindowHeading', '-w', $window)
        $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsSelComment', '-a', $app, '-t', '5000')
        $peek = Inspect-WithChrome
        $chip = Chip-State
        Check ($chip.label -eq 'Commenting' -and $chip.name -eq 'DevTools (open toolbar), Commenting') 'comment mode shows Commenting on the collapsed toolbar'
        $peek | ConvertTo-Json -Depth 100 | Set-Content (Join-Path $evidence 'overlay-peek-uia.json')
        $all = @($peek.windows | ForEach-Object { Nodes $_.elements })
        Check (@($all | Where-Object hasMoreChildren -eq $true).Count -eq 0) 'flyout UIA observation is not depth-limited'
        Check (@($all | Where-Object { $_.automationId -eq 'DevToolsSelComment' -and -not $_.isOffscreen }).Count -gt 0) 'flyout comment editor is visible'
        $sourceLine = @($all | Where-Object { $_.automationId -eq 'DevToolsSelSource' -and -not $_.isOffscreen })
        Check ($sourceLine.Count -eq 1 -and $sourceLine[0].name -match 'MainWindow\.xaml:\d+') 'the comment flyout names the picked element''s source line'
        Check (@($all | Where-Object { $_.automationId -match '^DevToolsSel(Row|Edit|Status|Reveal)' }).Count -eq 0) 'the comment flyout has no property rows'
        $saveCandidates = @($all | Where-Object {
            -not $_.isOffscreen -and $_.type -eq 'Button' -and ($_.name -match '(?i)save|commit' -or $_.automationId -match '(?i)save|commit')
        })
        Check ($saveCandidates.Count -eq 1 -and $saveCandidates[0].automationId -eq 'DevToolsSelCommentSave') 'one visible inline Save action is available'
        $peekPanel = @($all | Where-Object { $_.automationId -eq 'DevToolsSelPanel' -and -not $_.isOffscreen })
        $peekToolbar = @($all | Where-Object { $_.automationId -in @('DevToolsToolbarExpand', 'DevToolsToolbar') -and -not $_.isOffscreen })
        Check ($peekPanel.Count -eq 1 -and $peekToolbar.Count -eq 1 -and -not (Overlaps $peekPanel[0] $peekToolbar[0])) 'the flyout opens clear of the toolbar'
        $popupBounds = @($all | Where-Object { $_.type -eq 'Window' -or $_.className -match 'Popup' } |
            Select-Object selector, name, className, isOffscreen, x, y, width, height)
        # CLI screenshots hide DevTools; PrintWindow captures only the owned window, including its chrome.
        Add-Type -AssemblyName System.Drawing
        function Capture-Window([string]$Name, [string]$Handle = $window) {
            Window-Guard $Handle
            $path = Join-Path $evidence $Name
            $rect = [BindingOwnersGuard]::PhysicalWindowRect([IntPtr][long]$Handle)
            $bitmap = [Drawing.Bitmap]::new($rect.right - $rect.left, $rect.bottom - $rect.top)
            try {
                $graphics = [Drawing.Graphics]::FromImage($bitmap)
                $hdc = $graphics.GetHdc()
                try {
                    if (-not [BindingOwnersGuard]::PrintWindow([IntPtr][long]$Handle, $hdc, 2)) {
                        throw "Owned window capture failed: $Handle"
                    }
                }
                finally { $graphics.ReleaseHdc($hdc); $graphics.Dispose() }
                $bitmap.Save($path, [Drawing.Imaging.ImageFormat]::Png)
            }
            finally { $bitmap.Dispose() }
            return $path
        }
        $null = Capture-Window 'overlay-peek.png'
        $popupWindows = @($peek.windows | Where-Object className -eq 'Microsoft.UI.Content.PopupWindowSiteBridge')
        Check ($popupWindows.Count -eq 1) 'one owned flyout popup is available for bounded capture'
        $popupWindow = [string]$popupWindows[0].hwnd
        Window-Guard $popupWindow
        $null = Capture-Window 'overlay-comment-panel.png' $popupWindow
        $windowRoots = @($peek.windows | ForEach-Object { $_.elements[0] })
        $maximumWidth = ($windowRoots | Measure-Object width -Maximum).Maximum
        $maximumHeight = ($windowRoots | Measure-Object height -Maximum).Maximum
        Check ($maximumWidth -gt 0 -and $maximumHeight -gt 0 -and
            @($popupBounds | Where-Object { $_.width -gt $maximumWidth -or $_.height -gt $maximumHeight }).Count -eq 0) 'popup peers stay within measured owned-window extents without negative parking'
        Check (@($all | Where-Object { $_.automationId -eq 'DevToolsToolbarExpand' -and -not $_.isOffscreen }).Count -eq 1 -and
            @($all | Where-Object { $_.automationId -eq 'DevToolsToolbar' -and -not $_.isOffscreen }).Count -eq 0) 'collapsed toolbar exposes only the reachable pill'
        # The rail hands keyboard focus to the toolbar's first action, so `ui focus` may observe the handoff
        # instead of focus on the rail itself; where focus lands is asserted next.
        $null = Invoke-Cli @('ui', 'focus', 'DevToolsToolbarExpand', '-a', $app) -AllowedError 'focus_not_acquired'
        $focused = Invoke-Cli @('ui', 'get-focused', '-a', $app)
        Check ($focused.hasFocus -and $focused.element.automationId -eq 'DevToolsToolbarPick') 'keyboard focus opens the toolbar and reaches its first action'
        $expanded = Inspect-WithChrome
        $expanded | ConvertTo-Json -Depth 100 | Set-Content (Join-Path $evidence 'overlay-expanded-uia.json')
        $expandedNodes = @($expanded.windows | ForEach-Object { Nodes $_.elements })
        Check (@($expandedNodes | Where-Object { $_.automationId -eq 'DevToolsToolbar' -and -not $_.isOffscreen }).Count -eq 1 -and
            @($expandedNodes | Where-Object { $_.automationId -eq 'DevToolsToolbarExpand' -and -not $_.isOffscreen }).Count -eq 0) 'keyboard expansion exposes the bar without a second visible pill'
        $null = Invoke-Cli @('devtools', 'call', 'Overlay.hide', '-a', $app)
        Start-Sleep -Milliseconds 400
        $hidden = Inspect-WithChrome
        $hiddenNodes = @($hidden.windows | ForEach-Object { Nodes $_.elements })
        Check (@($hiddenNodes | Where-Object {
            -not $_.isOffscreen -and $_.automationId -match '^DevTools(ProtoPill|ProtoRailL|Snap)'
        }).Count -eq 0) 'explicit hide removes toolbar halves and snap targets'
        $null = Invoke-Cli @('devtools', 'call', 'Overlay.show', '-a', $app)
        $restored = Inspect-WithChrome
        $restoredNodes = @($restored.windows | ForEach-Object { Nodes $_.elements })
        Check (@($restoredNodes | Where-Object { $_.automationId -eq 'DevToolsToolbar' -and -not $_.isOffscreen }).Count -eq 1 -and
            @($restoredNodes | Where-Object { $_.automationId -eq 'DevToolsToolbarExpand' -and -not $_.isOffscreen }).Count -eq 0) 'show restores the previously expanded toolbar state'
        # Launch preferences live in the native popout, not the toolbar menu.
        $defaultBefore = Invoke-Cli @('config', 'get', 'run.devtools')
        $null = Invoke-Cli @('ui', 'hover', 'DevToolsToolbarMore', '-a', $app)
        try {
            foreach ($mode in @(@('headless', 'On', 'Off'), @('off', 'Off', $null), @('on', 'On', 'On'))) {
                $null = Invoke-Cli @('config', 'set', 'run.devtools', $mode[0])
                Open-ToolbarMenu More
                $null = Invoke-Cli @('ui', 'invoke', 'DevToolsMenuSettings', '-a', $app)
                $deadline = [DateTime]::UtcNow.AddSeconds(5)
                do {
                    $inspectorWindows = @((Invoke-Cli @('ui', 'list-windows', '-a', $app)) |
                        Where-Object title -Like 'WinApp DevTools*')
                    if ($inspectorWindows.Count -eq 1) { break }
                    Start-Sleep -Milliseconds 100
                } while ([DateTime]::UtcNow -lt $deadline)
                Check ($inspectorWindows.Count -eq 1) 'Settings opens one owned inspector window'
                $settingsWindow = [string]$inspectorWindows[0].hwnd
                # App targeting excludes the inspector; read its controls through its own window.
                $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsStartEnabled', '-w', $settingsWindow, '-t', '5000')
                Check ((Invoke-Cli @('ui', 'get-property', 'ViewTabSettings', '-w', $settingsWindow, '-p', 'IsSelected')).properties.IsSelected -eq $true) 'Settings remains selected after the inspector rail loads'
                $enabled = Invoke-Cli @('ui', 'get-property', 'DevToolsStartEnabled', '-w', $settingsWindow, '-p', 'ToggleState')
                Check ($enabled.properties.ToggleState -eq $mode[1]) "Settings reports Start DevTools as $($mode[1]) for the CLI default $($mode[0])"
                if ($mode[2]) {
                    $shownState = (Invoke-Cli @('ui', 'get-property', 'DevToolsStartShown', '-w', $settingsWindow, '-p', 'ToggleState')).properties.ToggleState
                    Check ($shownState -eq $mode[2]) "Settings reports Show toolbar as $($mode[2]) for the CLI default $($mode[0])"
                } else {
                    # Invoke-Cli fails the run if the toolbar preference is still visible.
                    $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsStartShown', '-w', $settingsWindow, '--gone', '-t', '3000')
                    Check $true 'the launch toolbar preference is hidden while DevTools is off'
                }
                $unchanged = Invoke-Cli @('config', 'get', 'run.devtools')
                Check ($unchanged.value -eq $mode[0]) 'opening Settings does not change the startup setting'
                $null = Invoke-Cli @('devtools', 'call', 'Window.close', '-a', $app)
                $null = Invoke-Cli @('ui', 'focus', '-w', $window)
            }
            Open-ToolbarMenu More
            $null = Invoke-Cli @('ui', 'invoke', 'DevToolsMenuSettings', '-a', $app)
            $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsStartShown', '-w', $settingsWindow, '-t', '5000')
            Check ((Invoke-Cli @('ui', 'get-property', 'ViewTabSettings', '-w', $settingsWindow, '-p', 'IsSelected')).properties.IsSelected -eq $true) 'More opens the reused popout directly on Settings'
            $null = Invoke-Cli @('ui', 'invoke', 'DevToolsStartShown', '-w', $settingsWindow)
            $chosen = Invoke-Cli @('config', 'get', 'run.devtools')
            Check ($chosen.value -eq 'headless' -and $chosen.source -eq 'setting') 'winapp config reads the default chosen in Settings'
            $shownAfter = (Invoke-Cli @('ui', 'get-property', 'DevToolsStartShown', '-w', $settingsWindow, '-p', 'ToggleState')).properties.ToggleState
            Check ($shownAfter -eq 'Off') 'Settings stays open and shows the new toolbar preference'
            $null = Invoke-Cli @('ui', 'invoke', 'DevToolsStartEnabled', '-w', $settingsWindow)
            $off = Invoke-Cli @('config', 'get', 'run.devtools')
            Check ($off.value -eq 'off') 'unchecking Start DevTools turns DevTools off for the next run'
            $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsStartShown', '-w', $settingsWindow, '--gone', '-t', '3000')
            $null = Invoke-Cli @('ui', 'invoke', 'DevToolsStartEnabled', '-w', $settingsWindow)
            Check ((Invoke-Cli @('config', 'get', 'run.devtools')).value -eq 'headless') 'reenabling DevTools remembers the toolbar choice'
            $null = Invoke-Cli @('ui', 'invoke', 'ViewTabTree', '-w', $settingsWindow, '--action', 'select')
            $null = Invoke-Cli @('ui', 'set-value', 'TreeFilter', 'NarrowCommentProbe', '-w', $settingsWindow)
            $null = Invoke-Cli @('ui', 'invoke', 'ViewTabSettings', '-w', $settingsWindow, '--action', 'select')
            $null = Invoke-Cli @('ui', 'wait-for', 'TreeFilter', '-w', $settingsWindow, '--gone', '-t', '3000')
            $null = Invoke-Cli @('ui', 'invoke', 'ViewTabComments', '-w', $settingsWindow, '--action', 'select')
            $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsStartEnabled', '-w', $settingsWindow, '--gone', '-t', '3000')
            $null = Invoke-Cli @('ui', 'invoke', 'ViewTabTree', '-w', $settingsWindow, '--action', 'select')
            $filter = Invoke-Cli @('ui', 'get-value', 'TreeFilter', '-w', $settingsWindow)
            Check ($filter.text -eq 'NarrowCommentProbe') 'Settings and Comments navigation preserve the tree filter'
            $null = Invoke-Cli @('ui', 'set-value', 'TreeFilter', '', '-w', $settingsWindow)
            # An inspector already showing Visual tree must switch too. Using the rail first leaves focus on its
            # Visual tree item, which the window gives back when More > Settings brings it forward.
            $null = Invoke-Cli @('ui', 'invoke', 'ViewTabTree', '-w', $settingsWindow, '--action', 'select')
            $null = Invoke-Cli @('ui', 'focus', '-w', $window)
            Open-ToolbarMenu More
            $null = Invoke-Cli @('ui', 'invoke', 'DevToolsMenuSettings', '-a', $app)
            Start-Sleep -Milliseconds 1500
            Check ((Invoke-Cli @('ui', 'get-property', 'ViewTabSettings', '-w', $settingsWindow, '-p', 'IsSelected')).properties.IsSelected -eq $true) 'More > Settings switches a visible Visual tree inspector to Settings'
            # Selecting an element from Settings shows it in Visual tree, and bringing the inspector forward keeps it there.
            $null = Invoke-Cli @('devtools', 'call', 'Selection.select', "handle=$($other.handle)", '-a', $app)
            $null = Invoke-Cli @('ui', 'wait-for', 'ViewTabTree', '-w', $settingsWindow, '-p', 'IsSelected', '--value', 'True', '-t', '3000')
            $null = Invoke-Cli @('ui', 'focus', '-w', $settingsWindow)
            Start-Sleep -Milliseconds 1000
            Check ((Invoke-Cli @('ui', 'get-property', 'ViewTabTree', '-w', $settingsWindow, '-p', 'IsSelected')).properties.IsSelected -eq $true) 'an element selected from Settings stays in Visual tree when the inspector is activated'
            $null = Invoke-Cli @('devtools', 'call', 'Window.close', '-a', $app)
            $null = Invoke-Cli @('ui', 'focus', '-w', $window)
            $toolbarNodes = @((Inspect-WithChrome).windows | ForEach-Object { Nodes $_.elements } | Where-Object { -not $_.isOffscreen })
            Check (@($toolbarNodes | Where-Object automationId -In @('DevToolsToolbar', 'DevToolsToolbarExpand')).Count -eq 1) 'changing launch preferences does not hide the current toolbar'
            if (@($toolbarNodes | Where-Object automationId -EQ 'DevToolsToolbarComments').Count -eq 0) {
                $null = Invoke-Cli @('ui', 'hover', 'DevToolsToolbarExpand', '-a', $app)
                $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsToolbarComments', '-a', $app, '-t', '3000')
            }
            $commentState = (Invoke-Cli @('ui', 'get-property', 'DevToolsToolbarComments', '-a', $app, '-p', 'ToggleState')).properties.ToggleState
            Open-ToolbarMenu Comments
            $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsToolbarComments', '-a', $app, '-p', 'ExpandCollapseState', '--value', 'Expanded', '-t', '3000')
            Check ((Invoke-Cli @('ui', 'get-property', 'DevToolsToolbarComments', '-a', $app, '-p', 'ToggleState')).properties.ToggleState -eq $commentState) 'the split secondary action does not change comment mode'
            $listAction = Invoke-Cli @('ui', 'get-property', 'DevToolsCommentsMenuOpenList', '-a', $app, '-p', 'Name')
            Check ($listAction.properties.Name -match '^Open comments list \(\d+\)$') 'the standard comments menu includes the current count'
            $null = Invoke-Cli @('ui', 'invoke', 'DevToolsToolbarComments', '-a', $app, '--action', 'collapse')
            $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsCommentsMenuOpenList', '-a', $app, '--gone', '-t', '3000')
        }
        finally {
            if ($defaultBefore.source -eq 'setting') { $null = Invoke-Cli @('config', 'set', 'run.devtools', [string]$defaultBefore.value) }
            else { $null = Invoke-Cli @('config', 'unset', 'run.devtools') }
        }
        Enter-CommentMode
        $null = Invoke-Cli @('ui', 'click', 'WindowHeading', '-w', $window)
        $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsSelComment', '-a', $app, '-t', '5000')
        $blockedStore = Join-Path (Split-Path -Parent $project) '.winapp\ui-comments.json'
        Check (-not (Test-Path -LiteralPath $blockedStore)) 'comment failure probe has no existing store to overwrite'
        New-Item -ItemType Directory -Path $blockedStore -Force | Out-Null
        try {
            $storeFailure = Invoke-Cli @('devtools', 'comments', 'add', '--id', 'blocked-store-control',
                '--text', 'Owned storage failure control', '--file', 'MainWindow.xaml',
                '--source-root', (Split-Path -Parent $project)) $false
            # The panel is a non-activating popup, so `ui focus` (which activates the control's own window)
            # correctly refuses it; the explicit Save action exercises the same writer path.
            $null = Invoke-Cli @('ui', 'set-value', 'DevToolsSelComment', 'Owned comment failure probe', '-a', $app)
            $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsSelComment', '-a', $app, '--value', 'Owned comment failure probe', '-t', '5000')
            $null = Invoke-Cli @('ui', 'invoke', 'DevToolsSelCommentSave', '-a', $app)
            $failureStatus = Wait-CommentStatus $app 'Save not confirmed (stage: writer-exit, code: 1)*'
            $writerDeadline = [DateTime]::UtcNow.AddSeconds(20)
            do {
                Guard
                $writers = @(Get-CimInstance Win32_Process -Filter "ParentProcessId = $($owned.Id)")
                if ($writers.Count -eq 0) { break }
                Start-Sleep -Milliseconds 200
            } while ([DateTime]::UtcNow -lt $writerDeadline)
            Check ($writers.Count -eq 0) 'owned comment writer finished before failure observation and normal cleanup'
            $failedSave = Inspect-WithChrome
            $failedSave | ConvertTo-Json -Depth 100 | Set-Content (Join-Path $evidence 'comment-failure-uia.json')
            $failedSaveNodes = @($failedSave.windows | ForEach-Object { Nodes $_.elements })
            $draft = Invoke-Cli @('ui', 'get-property', 'DevToolsSelComment', '-a', $app, '-p', 'Value')
            Check ($draft.properties.Value -ceq 'Owned comment failure probe') 'failed write preserves the exact editor draft'
            Check (@($failedSaveNodes | Where-Object {
                -not $_.isOffscreen -and $_.automationId -eq 'DevToolsSelCommentDelete'
            }).Count -eq 0) 'failed write does not claim a persisted comment through the delete affordance'
            [ordered]@{
                failureVerified = $true
                status = $failureStatus
                storeFailure = $storeFailure
                storeIsDirectory = Test-Path -LiteralPath $blockedStore -PathType Container
                storeIsFile = Test-Path -LiteralPath $blockedStore -PathType Leaf
                commentEditor = @($failedSaveNodes | Where-Object automationId -eq 'DevToolsSelComment')
                visibleStatus = @($failedSaveNodes | Where-Object {
                    -not $_.isOffscreen -and $_.automationId -in @('DevToolsSelOperationStatus', 'DevToolsGuestCommentStatus')
                })
                visibleDeleteControls = @($failedSaveNodes | Where-Object {
                    -not $_.isOffscreen -and $_.automationId -eq 'DevToolsSelCommentDelete'
                }).Count
            } | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $evidence 'comment-failure-observation.json')
        }
        finally {
            Remove-Item -LiteralPath $blockedStore
        }
        $null = Invoke-Cli @('ui', 'invoke', 'DevToolsSelCommentSave', '-a', $app)
        $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsSelComment', '-a', $app, '--gone', '-t', '10000')
        Check $true 'a saved comment closes the flyout'
        $stored = Get-Content -LiteralPath $blockedStore -Raw | ConvertFrom-Json
        $savedComment = @($stored.comments | Where-Object text -CEQ 'Owned comment failure probe')
        Check ($savedComment.Count -eq 1) 'retry through Save actually persists the retained draft to the owned store'
        Enter-CommentMode
        $null = Invoke-Cli @('ui', 'click', 'WindowHeading', '-w', $window)
        $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsSelComment', '-a', $app, '-t', '5000')
        $null = Invoke-Cli @('ui', 'send-keys', '!', '-a', $app, '--via', 'send-input')
        $typed = Invoke-Cli @('ui', 'get-property', 'DevToolsSelComment', '-a', $app, '-p', 'Value')
        Check ($typed.properties.Value -ceq 'Owned comment failure probe!') 'typing after a pick continues the existing comment'

        $mutexHash = [Security.Cryptography.SHA256]::HashData(
            [Text.Encoding]::UTF8.GetBytes([IO.Path]::GetFullPath($blockedStore).ToLowerInvariant()))
        $mutex = [Threading.Mutex]::new($false, 'winapp-ui-comments-' + [Convert]::ToHexString($mutexHash, 0, 8))
        $held = $false
        try {
            $held = $mutex.WaitOne(0)
            Check $held 'owned store lock is available for the bounded active-draft control'
            # Save reads the box, so wait until the set value is the box's text. Once, Save ran while the box still
            # held the typed '!' text (no blur, no commit of the set text), and the wrong text was submitted.
            $null = Invoke-Cli @('ui', 'set-value', 'DevToolsSelComment', 'Owned submitted text', '-a', $app)
            $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsSelComment', '-a', $app, '--value', 'Owned submitted text', '-t', '5000')
            $dirty = Invoke-Cli @('ui', 'get-property', 'DevToolsGuestCommentStatus', '-a', $app, '-p', 'Name')
            Check ($dirty.properties.Name -ceq 'Unsaved changes.') 'editing after acknowledgement removes the stale Saved status'
            $null = Invoke-Cli @('ui', 'invoke', 'DevToolsSelCommentSave', '-a', $app)
            $pending = Invoke-Cli @('ui', 'get-property', 'DevToolsGuestCommentStatus', '-a', $app, '-p', 'Name')
            Check ($pending.properties.Name -ceq 'Saving...') 'blocked writer reports pending rather than persisted'
            $null = Invoke-Cli @('ui', 'set-value', 'DevToolsSelComment', 'Owned newer draft', '-a', $app)
            $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsSelComment', '-a', $app, '--value', 'Owned newer draft', '-t', '5000')
        }
        finally {
            if ($held) { $mutex.ReleaseMutex() }
            $mutex.Dispose()
        }
        $null = Wait-CommentStatus $app 'Submitted text was saved. Your newer draft is not saved yet.'
        $draft = Invoke-Cli @('ui', 'get-property', 'DevToolsSelComment', '-a', $app, '-p', 'Value')
        $stored = Get-Content -LiteralPath $blockedStore -Raw | ConvertFrom-Json
        Check ($draft.properties.Value -ceq 'Owned newer draft' -and
            @($stored.comments | Where-Object text -CEQ 'Owned submitted text').Count -eq 1) 'actual store push and completion preserve newer editor text'
        $null = Invoke-Cli @('ui', 'invoke', 'DevToolsSelCommentSave', '-a', $app)
        $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsSelComment', '-a', $app, '--gone', '-t', '10000')
        $stored = Get-Content -LiteralPath $blockedStore -Raw | ConvertFrom-Json
        Check (@($stored.comments | Where-Object text -CEQ 'Owned newer draft').Count -eq 1) 'second explicit Save persists the newer draft'

        # Comment status also shows on a second element.
        Enter-CommentMode
        $null = Invoke-Cli @('ui', 'click', 'NarrowCommentProbe', '-w', $window)
        $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsSelComment', '-a', $app, '-t', '5000')
        $null = Invoke-Cli @('ui', 'set-value', 'DevToolsSelComment', 'Owned unbound draft', '-a', $app)
        $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsSelComment', '-a', $app, '--value', 'Owned unbound draft', '-t', '5000')
        $null = Wait-CommentStatus $app 'Unsaved changes.'
        $null = Invoke-Cli @('ui', 'set-value', 'DevToolsSelComment', '', '-a', $app)
        $null = Invoke-Cli @('ui', 'invoke', 'DevToolsSelClose', '-a', $app)
        $probeName = 'CommentAndTreeProbeWithAnIntentionallyLongAuthoredNameToExerciseHorizontalScrollingAtTheNormalInspectorPaneWidth'
        $narrow = @(Nodes $tree.elements | Where-Object name -EQ $probeName)
        Check ($narrow.Count -eq 1) 'one authored narrow control is available for conditional observations'
        $null = Invoke-Cli @('devtools', 'comments', 'add', '--app', $app, '--from-element',
            [string]$narrow[0].handle, '--id', 'owned-narrow-pin', '--text', 'Owned narrow pin observation')
        $pins = Inspect-WithChrome
        $pins | ConvertTo-Json -Depth 100 | Set-Content (Join-Path $evidence 'narrow-pin-uia.json')
        $pinNodes = @($pins.windows | ForEach-Object { Nodes $_.elements })
        $narrowBox = @($pinNodes | Where-Object { $_.automationId -eq 'NarrowCommentProbe' -and -not $_.isOffscreen })
        Check ($narrowBox.Count -eq 1 -and $narrowBox[0].width -gt 0) 'narrow control has actual visible UIA bounds'
        # Markers are drawn for sight only; the Comments pane and toolbar menu carry them for UI Automation.
        Check (@($pinNodes | Where-Object automationId -eq 'WinAppDevToolsCommentPin').Count -eq 0 -and
            @((Invoke-Cli @('ui', 'inspect', '-a', $app, '-i')).windows | ForEach-Object { Nodes $_.elements } |
                Where-Object name -eq 'Comment on this element').Count -eq 0) 'comment markers stay out of the UI Automation tree'
        $windowBox = @($pins.windows | Where-Object { [string]$_.hwnd -eq $window })[0].elements[0]
        $windowRect = [BindingOwnersGuard]::PhysicalWindowRect([IntPtr][long]$window)
        function Toggle-Markers {
            Open-ToolbarMenu Comments
            $before = (Invoke-Cli @('ui', 'get-property', 'DevToolsCommentsMenuShowMarkers', '-a', $app, '-p', 'ToggleState')).properties.ToggleState
            $null = Invoke-Cli @('ui', 'invoke', 'DevToolsCommentsMenuShowMarkers', '-a', $app, '--action', 'toggle')
            $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsCommentsMenuShowMarkers', '-a', $app, '--gone', '-t', '3000')
            Open-ToolbarMenu Comments
            $after = (Invoke-Cli @('ui', 'get-property', 'DevToolsCommentsMenuShowMarkers', '-a', $app, '-p', 'ToggleState')).properties.ToggleState
            Check ($before -ne $after) 'the standard marker item reports the persisted marker state'
            $null = Invoke-Cli @('ui', 'invoke', 'DevToolsToolbarComments', '-a', $app, '--action', 'collapse')
            Start-Sleep -Milliseconds 300
        }
        $shown = Capture-Window 'narrow-pin.png'
        Toggle-Markers
        try { $hiddenShot = Capture-Window 'narrow-pin-hidden.png' } finally { Toggle-Markers }
        $a = [Drawing.Bitmap]::new($shown); $b = [Drawing.Bitmap]::new($hiddenShot)
        try {
            $sameSize = $a.Width -eq $b.Width -and $a.Height -eq $b.Height
            $markerPixels = 0; $labelPixels = 0
            $left = [int]($narrowBox[0].x - $windowRect.left); $top = [int]($narrowBox[0].y - $windowRect.top)
            for ($y = 0; $sameSize -and $y -lt $a.Height; $y += 2) {
                for ($x = 0; $x -lt $a.Width; $x += 2) {
                    if ($a.GetPixel($x, $y) -ne $b.GetPixel($x, $y)) {
                        $markerPixels++
                        if ($x -ge $left -and $x -lt $left + $narrowBox[0].width -and $y -ge $top -and $y -lt $top + $narrowBox[0].height) { $labelPixels++ }
                    }
                }
            }
        }
        finally { $a.Dispose(); $b.Dispose() }
        [ordered]@{ observationOnly = $false; dpi = [BindingOwnersGuard]::GetDpiForWindow([IntPtr][long]$window);
            target = $narrowBox[0]; window = $windowBox; markerPixels = $markerPixels; labelPixels = $labelPixels } | ConvertTo-Json -Depth 20 |
            Set-Content (Join-Path $evidence 'narrow-pin-observation.json')
        Check ($sameSize -and $markerPixels -gt 0 -and $labelPixels -eq 0) 'visible comment markers leave the narrow label unobscured'

        # Pick mode selects the clicked element in the inspector and opens no comment flyout.
        $null = Invoke-Cli @('devtools', 'call', 'Selection.arm', '-w', $window)
        Check ((Invoke-Cli @('ui', 'get-property', 'DevToolsToolbarPick', '-a', $app, '-p', 'ToggleState')).properties.ToggleState -eq 'On') 'Select element reports its On state to UI Automation'
        $null = Invoke-Cli @('ui', 'click', 'WindowHeading', '-w', $window)
        $null = Invoke-Cli @('ui', 'wait-for', 'WinAppDevToolsAddComment', '-w', $settingsWindow, '-t', '10000')
        $picked = Invoke-Cli @('devtools', 'call', 'Selection.poll', '-a', $app)
        Check ($picked.result.handle -eq [string]$heading[0].handle -and
            @((Invoke-Cli @('ui', 'list-windows', '-a', $app)) | Where-Object title -like 'WinApp DevTools*').Count -eq 1) 'pick mode opens the inspector on the picked element'
        Check (@((Inspect-WithChrome).windows | ForEach-Object { Nodes $_.elements } |
            Where-Object automationId -eq 'DevToolsSelComment').Count -eq 0) 'pick mode opens no comment flyout'
        $null = Invoke-Cli @('devtools', 'call', 'Selection.disarm', '-a', $app)
        # Picking opens the inspector and leaves the toolbar collapsed; its buttons are not in the UIA tree.
        $null = Invoke-Cli @('ui', 'hover', 'DevToolsToolbarExpand', '-w', $window)
        $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsToolbarPick', '-w', $window, '-t', '5000')
        Check ((Invoke-Cli @('ui', 'get-property', 'DevToolsToolbarPick', '-a', $app, '-p', 'ToggleState')).properties.ToggleState -eq 'Off') 'Select element reports its Off state to UI Automation'
        $null = Invoke-Cli @('devtools', 'call', 'Window.close', '-a', $app)

        $null = Invoke-Cli @('devtools', 'call', 'Window.open', '-a', $app)
        try {
            $null = Invoke-Cli @('ui', 'wait-for', 'WinAppDevToolsTree', '-w', $settingsWindow, '-t', '5000')
            $inspector = @((Invoke-Cli @('ui', 'list-windows', '-a', $app)) | Where-Object title -like 'WinApp DevTools*')
            Check ($inspector.Count -eq 1 -and @(0, 1 | Where-Object {
                [BindingOwnersGuard]::SendMessage([IntPtr][long]$inspector[0].hwnd, 0x7F, [IntPtr]$_, [IntPtr]::Zero) -eq [IntPtr]::Zero
            }).Count -eq 0) 'inspector window has its own small and large icon'
            $null = Invoke-Cli @('devtools', 'call', 'Selection.select', "handle=$($heading[0].handle)", '-a', $app)
            $baseline = Invoke-Cli @('devtools', 'call', 'Selection.poll', '-a', $app)
            Check ($baseline.result.handle -eq [string]$heading[0].handle -and
                $heading[0].handle -ne $narrow[0].handle) 'tree-scroll baseline selects a different exact element'
            $null = Invoke-Cli @('devtools', 'call', 'Selection.select', "handle=$($narrow[0].handle)", '-a', $app)
            $selected = Invoke-Cli @('devtools', 'call', 'Selection.poll', '-a', $app)
            Check ($selected.result.handle -eq [string]$narrow[0].handle) 'tree-scroll observation selected the exact owned narrow element'
            Start-Sleep -Milliseconds 250
            # A label wider than the pane ends in an ellipsis (its tooltip has the full text), so the tree never scrolls sideways.
            $scroll = Invoke-Cli @('ui', 'get-property', 'WinAppDevToolsTree', '-w', $settingsWindow)
            Check ([double]$scroll.properties.ScrollHorizontalPercent -eq -1) 'a long tree label does not make the tree scroll horizontally'
            [ordered]@{ scroll = $scroll.properties; selectedHandle = [string]$narrow[0].handle } | ConvertTo-Json -Depth 20 |
                Set-Content (Join-Path $evidence 'tree-scroll-observation.json')

            # A property has one header target; editors are outside its toggle area.
            $inspectorWindow = [string]$inspector[0].hwnd
            $null = Invoke-Cli @('ui', 'set-value', 'PropFilter', 'Opacity', '-w', $inspectorWindow)
            $null = Invoke-Cli @('ui', 'wait-for', 'Opacity value', '-w', $inspectorWindow, '-t', '5000')
            function Property-State {
                (Invoke-Cli @('ui', 'get-property', 'Opacity value', '-w', $inspectorWindow)).properties
            }
            function Check-PropertyState([string]$Expected) {
                $null = Invoke-Cli @('ui', 'wait-for', 'Opacity value', '-w', $inspectorWindow,
                    '-p', 'ExpandCollapseState', '--value', $Expected, '-t', '5000')
                Check ((Property-State).ExpandCollapseState -eq $Expected) "property header reports $Expected through ExpandCollapse"
            }
            $property = Property-State
            Check ($property.Name -eq 'Opacity, 1') 'the property header names the property and its displayed value'
            Check-PropertyState 'Collapsed'
            $null = Invoke-Cli @('ui', 'screenshot', '-w', $inspectorWindow, '-o', (Join-Path $evidence 'property-header-collapsed.png'))
            $scale = [BindingOwnersGuard]::GetDpiForWindow([IntPtr][long]$inspectorWindow) / 96.0
            $initialHeader = @(Nodes (Invoke-Cli @('ui', 'inspect', '-w', $inspectorWindow, '--depth', '40')).windows[0].elements |
                Where-Object automationId -eq 'Opacity value')
            # The 32-DIP chevron and each one-DIP border round separately to physical pixels.
            $maxHeaderHeight = [Math]::Ceiling(32 * $scale) + 2 * [Math]::Ceiling($scale)
            Check ($initialHeader.Count -eq 1 -and $initialHeader[0].height -le $maxHeaderHeight) 'single-line property headers fit the platform chevron and border'
            foreach ($part in @('name', 'value', 'empty space', 'chevron')) {
                $pane = Invoke-Cli @('ui', 'inspect', '-w', $inspectorWindow, '--depth', '40')
                $headers = @(Nodes $pane.windows[0].elements | Where-Object automationId -eq 'Opacity value')
                Check ($headers.Count -eq 1) 'one accessible header represents the property'
                $header = $headers[0]
                # A collapsed Expander's UIA bounds can include clipped content above its visible header.
                $headerHeight = $initialHeader[0].height
                $offset = switch ($part) {
                    'name' { 24 * $scale }
                    'value' { 150 * $scale }
                    'empty space' { $header.width - 48 * $scale }
                    'chevron' { $header.width - 16 * $scale }
                }
                $point = '{0},{1}' -f [int]($header.x + $offset), [int]($header.y + $header.height - $headerHeight / 2)
                $null = Invoke-Cli @('ui', 'click', '--at', $point, '-w', $inspectorWindow)
                Check-PropertyState 'Expanded'
                $null = Invoke-Cli @('ui', 'click', '--at', $point, '-w', $inspectorWindow)
                Check-PropertyState 'Collapsed'
                Start-Sleep -Milliseconds 400
            }
            $null = Invoke-Cli @('ui', 'send-keys', 'tab', '-w', $inspectorWindow, '--via', 'send-input')
            $null = Invoke-Cli @('ui', 'wait-for', 'Opacity value', '-w', $inspectorWindow,
                '-p', 'HasKeyboardFocus', '--value', 'False', '-t', '5000')
            $afterHeader = Invoke-Cli @('ui', 'get-focused', '-w', $inspectorWindow)
            Check ($afterHeader.element.automationId -ne 'Opacity value') 'a collapsed property has no second header Tab stop'
            $null = Invoke-Cli @('ui', 'send-keys', 'shift+tab', '-w', $inspectorWindow, '--via', 'send-input')
            $null = Invoke-Cli @('ui', 'wait-for', 'Opacity value', '-w', $inspectorWindow,
                '-p', 'HasKeyboardFocus', '--value', 'True', '-t', '5000')
            $onHeader = Invoke-Cli @('ui', 'get-focused', '-w', $inspectorWindow)
            Check ($onHeader.element.automationId -eq 'Opacity value') 'Shift+Tab returns to the single property header'
            Check ((Property-State).Name -eq 'Opacity, 1') 'the focused property header includes its current value'
            $null = Invoke-Cli @('ui', 'send-keys', 'enter', '-w', $inspectorWindow, '--via', 'send-input')
            Check-PropertyState 'Expanded'
            $null = Invoke-Cli @('ui', 'send-keys', 'space', '-w', $inspectorWindow, '--via', 'send-input')
            Check-PropertyState 'Collapsed'
            $null = Invoke-Cli @('ui', 'send-keys', 'space', '-w', $inspectorWindow, '--via', 'send-input')
            Check-PropertyState 'Expanded'
            $null = Invoke-Cli @('ui', 'screenshot', '-w', $inspectorWindow, '-o', (Join-Path $evidence 'property-header-expanded.png'))
            $null = Invoke-Cli @('ui', 'send-keys', 'tab', '-w', $inspectorWindow, '--via', 'send-input')
            $null = Invoke-Cli @('ui', 'wait-for', 'Opacity kind', '-w', $inspectorWindow,
                '-p', 'HasKeyboardFocus', '--value', 'True', '-t', '5000')
            $inEditor = Invoke-Cli @('ui', 'get-focused', '-w', $inspectorWindow)
            Check ($inEditor.element.automationId -eq 'Opacity kind') 'Tab from an expanded header reaches its editor controls'
            $null = Invoke-Cli @('ui', 'click', 'Opacity editor', '-w', $inspectorWindow)
            Check-PropertyState 'Expanded'
            $null = Invoke-Cli @('ui', 'set-value', 'Opacity editor', '0.75', '-w', $inspectorWindow)
            $null = Invoke-Cli @('ui', 'send-keys', 'enter', '-w', $inspectorWindow, '--via', 'send-input')
            Check-PropertyState 'Expanded'
            $null = Invoke-Cli @('ui', 'wait-for', 'Opacity value', '-w', $inspectorWindow,
                '-p', 'Name', '--value', 'Opacity, 0.75', '-t', '5000')
            Check ((Property-State).Name -eq 'Opacity, 0.75') 'committing an edit refreshes the accessible header value without collapsing it'
            $null = Invoke-Cli @('ui', 'set-value', 'Opacity editor', '1', '-w', $inspectorWindow)
            $null = Invoke-Cli @('ui', 'send-keys', 'enter', '-w', $inspectorWindow, '--via', 'send-input')
        }
        finally {
            $null = Invoke-Cli @('devtools', 'call', 'Window.close', '-a', $app)
        }

        # Ctrl+Shift+F12 moves keyboard focus to the toolbar; Esc returns it to the app element that had it.
        $null = Invoke-Cli @('ui', 'focus', 'ShortcutReturn', '-a', $app)
        $null = Invoke-Cli @('ui', 'send-keys', 'ctrl+shift+f12', '-a', $app, '--via', 'send-input')
        Check ((Wait-Focused 'DevToolsToolbarPick') -eq 'DevToolsToolbarPick') 'Ctrl+Shift+F12 moves keyboard focus to the toolbar'
        $null = Invoke-Cli @('ui', 'send-keys', 'esc', '-a', $app, '--via', 'send-input')
        Check ((Wait-Focused 'ShortcutReturn') -eq 'ShortcutReturn') 'Esc from the toolbar returns keyboard focus to the app'
        $null = Invoke-Cli @('ui', 'focus', 'ShortcutOther', '-a', $app)
        $null = Invoke-Cli @('ui', 'send-keys', 'ctrl+shift+f12', '-a', $app, '--via', 'send-input')
        Check ((Wait-Focused 'DevToolsToolbarPick') -eq 'DevToolsToolbarPick') 'the first shortcut after focus moves on from an Esc return reaches the toolbar'
        $null = Invoke-Cli @('ui', 'send-keys', 'esc', '-a', $app, '--via', 'send-input')
        Check ((Wait-Focused 'ShortcutOther') -eq 'ShortcutOther') 'Esc returns focus to the element the shortcut left'
        # Open the bar from the keyboard: hovering the pill depends on where the pointer rests, and the bar can close
        # again as it opens under the pointer. Focus inside the toolbar keeps the bar open.
        $null = Invoke-Cli @('ui', 'send-keys', 'ctrl+shift+f12', '-a', $app, '--via', 'send-input')
        $null = Wait-Focused 'DevToolsToolbarPick'
        $null = Invoke-Cli @('ui', 'focus', 'DevToolsToolbarMore', '-a', $app)
        $null = Invoke-Cli @('ui', 'send-keys', 'space', '-a', $app, '--via', 'send-input')
        $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsMenuHideToolbar', '-a', $app, '-t', '3000')
        Check ((Wait-Focused 'DevToolsMenuHideToolbar') -eq 'DevToolsMenuHideToolbar') 'a keyboard-opened menu focuses its first action'
        $null = Invoke-Cli @('ui', 'send-keys', 'down', '-a', $app, '--via', 'send-input')
        Check ((Wait-Focused 'DevToolsMenuKeepToolbarOpen') -eq 'DevToolsMenuKeepToolbarOpen') 'arrow keys navigate standard menu items'
        $null = Invoke-Cli @('ui', 'send-keys', 'esc', '-a', $app, '--via', 'send-input')
        Check ((Wait-Focused 'DevToolsToolbarMore') -eq 'DevToolsToolbarMore') 'Escape dismisses the menu and restores its anchor focus'
        Open-ToolbarMenu More
        $pinBefore = (Invoke-Cli @('ui', 'get-property', 'DevToolsMenuKeepToolbarOpen', '-a', $app, '-p', 'ToggleState')).properties.ToggleState
        try {
            $null = Invoke-Cli @('ui', 'invoke', 'DevToolsMenuKeepToolbarOpen', '-a', $app, '--action', 'toggle')
            Open-ToolbarMenu More
            $pinAfter = (Invoke-Cli @('ui', 'get-property', 'DevToolsMenuKeepToolbarOpen', '-a', $app, '-p', 'ToggleState')).properties.ToggleState
            Check ($pinBefore -ne $pinAfter) 'the standard Keep toolbar open item changes and remembers its checked state'
        }
        finally {
            $pinCurrent = (Invoke-Cli @('ui', 'get-property', 'DevToolsMenuKeepToolbarOpen', '-a', $app, '-p', 'ToggleState')).properties.ToggleState
            if ($pinCurrent -ne $pinBefore) {
                $null = Invoke-Cli @('ui', 'invoke', 'DevToolsMenuKeepToolbarOpen', '-a', $app, '--action', 'toggle')
            } else {
                $null = Invoke-Cli @('ui', 'send-keys', 'esc', '-a', $app, '--via', 'send-input')
            }
        }
        Open-ToolbarMenu More
        $null = Invoke-Cli @('ui', 'hover', 'WindowHeading', '-a', $app)
        $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsMenuHideToolbar', '-a', $app, '-t', '3000')
        $null = Invoke-Cli @('ui', 'click', 'ShortcutOther', '-a', $app)
        $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsMenuHideToolbar', '-a', $app, '--gone', '-t', '3000')
        Check $true 'leaving the toolbar does not dismiss a standard menu; clicking outside light-dismisses it'
        Open-ToolbarMenu More
        $null = Invoke-Cli @('ui', 'invoke', 'DevToolsMenuHideToolbar', '-a', $app)
        $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsToolbar', '-a', $app, '--gone', '-t', '3000')
        $null = Invoke-Cli @('devtools', 'call', 'Overlay.show', '-a', $app)
        # A command run through UI Automation leaves keyboard focus where it was, so the app's own shortcuts still work.
        # Show brings the bar back open; hovering it the way a mouse user would keeps it open without moving keyboard focus.
        $null = Invoke-Cli @('ui', 'focus', 'ShortcutReturn', '-a', $app)
        $null = Invoke-Cli @('ui', 'hover', 'DevToolsToolbar', '-a', $app)
        $null = Invoke-Cli @('ui', 'hover', 'DevToolsToolbarLayout', '-a', $app)
        $null = Invoke-Cli @('ui', 'invoke', 'DevToolsToolbarLayout', '-a', $app)
        Check ((Wait-Focused 'ShortcutReturn') -eq 'ShortcutReturn') 'a toolbar command invoked through UI Automation returns focus to the app'
        $null = Invoke-Cli @('ui', 'invoke', 'DevToolsToolbarLayout', '-a', $app)
        # Keep the app's button hover animation out of the screenshot comparison.
        $null = Invoke-Cli @('ui', 'hover', 'WindowHeading', '-a', $app)
        Start-Sleep -Milliseconds 400

        # A screenshot shows the app alone: the toolbar on screen leaves no pixels, and stays on screen afterwards.
        $shown = Join-Path $evidence 'screenshot-toolbar-shown.png'
        $hiddenShot = Join-Path $evidence 'screenshot-toolbar-hidden.png'
        $null = Invoke-Cli @('ui', 'screenshot', '-a', $app, '-o', $shown)
        Check ((Invoke-Cli @('devtools', 'call', 'Overlay.getState', '-a', $app)).result.toolbarVisible -eq $true) 'a screenshot leaves the toolbar on screen'
        $null = Invoke-Cli @('devtools', 'call', 'Overlay.hide', '-a', $app)
        $null = Invoke-Cli @('ui', 'screenshot', '-a', $app, '-o', $hiddenShot)
        $null = Invoke-Cli @('devtools', 'call', 'Overlay.show', '-a', $app)
        Check ((Get-FileHash -LiteralPath $shown).Hash -eq (Get-FileHash -LiteralPath $hiddenShot).Hash) 'a screenshot with the toolbar shown matches one with it hidden'

        # A centered or margined window content starts away from the window origin; the highlight must still
        # land on the selected element.
        $rootPanel = @(Nodes $tree.elements | Where-Object { @($_.children | Where-Object name -eq 'WindowHeading').Count -eq 1 })
        Check ($rootPanel.Count -eq 1) 'the fixture root panel is identified'
        $null = Invoke-Cli @('devtools', 'call', 'Selection.select', 'handle=0', '-a', $app)
        $null = Invoke-Cli @('devtools', 'call', 'Overlay.highlight', "handle=$($heading[0].handle)", '-a', $app)
        # The highlight follows a layout change without being set again.
        $null = Invoke-Cli @('devtools', 'set-property', [string]$rootPanel[0].selector, 'Margin', '48,40,0,0', '-a', $app)
        try {
            Start-Sleep -Milliseconds 500
            $offset = @((Inspect-WithChrome).windows | ForEach-Object { Nodes $_.elements })
            $headingBox = @($offset | Where-Object { $_.automationId -eq 'WindowHeading' })
            $highlight = @($offset | Where-Object { $_.automationId -eq 'WinAppDevToolsHighlight' -and -not $_.isOffscreen })
            Check ($headingBox.Count -eq 1 -and $highlight.Count -eq 1 -and
                [Math]::Abs($highlight[0].x - $headingBox[0].x) -le 2 -and [Math]::Abs($highlight[0].y - $headingBox[0].y) -le 2) 'the highlight follows its element when window content moves'
        }
        finally {
            $null = Invoke-Cli @('devtools', 'set-property', [string]$rootPanel[0].selector, 'Margin', '0', '-a', $app)
        }

        # A windowed app menu drawn over the toolbar takes the click; the toolbar under it does not.
        $null = Invoke-Cli @('devtools', 'call', 'Selection.disarm', '-a', $app)
        $beforeMenu = Inspect-WithChrome
        $toolbarHalf = @($beforeMenu.windows | ForEach-Object { Nodes $_.elements } | Where-Object {
            $_.automationId -in @('DevToolsToolbarExpand', 'DevToolsToolbar') -and -not $_.isOffscreen })
        Check ($toolbarHalf.Count -eq 1) 'one visible toolbar half before the menu overlap probe'
        $centerX = [int]($toolbarHalf[0].x + $toolbarHalf[0].width / 2)
        $centerY = [int]($toolbarHalf[0].y + $toolbarHalf[0].height / 2)
        Control "menu:$centerX,$centerY"
        $null = Invoke-Cli @('ui', 'wait-for', 'FixtureMenuItem', '-a', $app, '-t', '5000')
        $menuItem = @((Invoke-Cli @('ui', 'search', 'FixtureMenuItem', '-a', $app)).matches | Where-Object automationId -eq 'FixtureMenuItem')
        $itemX = $menuItem[0].x + $menuItem[0].width / 2
        $itemY = $menuItem[0].y + $menuItem[0].height / 2
        Check ($menuItem.Count -eq 1 -and $itemX -gt $toolbarHalf[0].x -and $itemX -lt $toolbarHalf[0].x + $toolbarHalf[0].width -and
            $itemY -gt $toolbarHalf[0].y -and $itemY -lt $toolbarHalf[0].y + $toolbarHalf[0].height) 'app menu item is drawn over the toolbar'
        $null = Invoke-Cli @('ui', 'click', 'FixtureMenuItem', '-a', $app)
        $menuDeadline = [DateTime]::UtcNow.AddSeconds(3)
        while (-not (Test-Path -LiteralPath ($report + '.menu')) -and [DateTime]::UtcNow -lt $menuDeadline) { Start-Sleep -Milliseconds 100 }
        Check (Test-Path -LiteralPath ($report + '.menu')) 'a click on an app menu drawn over the toolbar reaches the app'
        $afterMenu = Inspect-WithChrome
        Check (@($afterMenu.windows | ForEach-Object { Nodes $_.elements } | Where-Object {
            $_.automationId -eq $toolbarHalf[0].automationId -and -not $_.isOffscreen }).Count -eq 1) 'the toolbar under the menu did not react to the click'

        # Comment mode picks what is visible: a menu item in an open app menu, not the element beneath it.
        $anchor = @((Invoke-Cli @('ui', 'search', 'WindowHeading', '-a', $app)).matches | Where-Object automationId -eq 'WindowHeading')[0]
        Enter-CommentMode
        Control "menu:$([int]($anchor.x + 80)),$([int]($anchor.y + 60))"
        $null = Invoke-Cli @('ui', 'wait-for', 'FixtureMenuItem', '-a', $app, '-t', '5000')
        $null = Invoke-Cli @('ui', 'click', 'FixtureMenuItem', '-a', $app)
        $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsSelComment', '-a', $app, '-t', '5000')
        $pickedTitle = Invoke-Cli @('ui', 'get-property', 'DevToolsSelTitle', '-a', $app, '-p', 'Name')
        Check ($pickedTitle.properties.Name -like 'MenuFlyoutItem*') 'comment mode selects the menu item under the pointer in an open app menu'
        $null = Invoke-Cli @('ui', 'invoke', 'DevToolsSelClose', '-a', $app)
        $null = Invoke-Cli @('devtools', 'call', 'Selection.disarm', '-a', $app)
        $null = Invoke-Cli @('ui', 'send-keys', 'esc', '-a', $app, '--via', 'send-input')

        # A pick inside an open light-dismiss popup must not close it: the popup and the selection both stay.
        foreach ($case in @(@{ Opener = 'PickCombo'; Target = 'PickComboBeta'; Title = 'ComboBoxItem*' },
                            @{ Opener = 'FlyoutOpener'; Target = 'FlyoutText'; Title = 'TextBlock*' })) {
            Enter-CommentMode
            $null = Invoke-Cli @('ui', 'invoke', $case.Opener, '-a', $app)
            $null = Invoke-Cli @('ui', 'wait-for', $case.Target, '-a', $app, '-t', '5000')
            $null = Invoke-Cli @('ui', 'click', $case.Target, '-a', $app)
            $null = Invoke-Cli @('ui', 'wait-for', 'DevToolsSelComment', '-a', $app, '-t', '5000')
            Start-Sleep -Milliseconds 800
            $title = Invoke-Cli @('ui', 'get-property', 'DevToolsSelTitle', '-a', $app, '-p', 'Name')
            $still = Invoke-Cli @('ui', 'search', $case.Target, '-a', $app)
            Check ($title.properties.Name -like $case.Title -and @($still.matches | Where-Object automationId -eq $case.Target).Count -eq 1) `
                "a pick inside an open $($case.Opener) popup keeps the popup and its selection"
            $null = Invoke-Cli @('ui', 'invoke', 'DevToolsSelClose', '-a', $app)
            $null = Invoke-Cli @('devtools', 'call', 'Selection.disarm', '-a', $app)
            $null = Invoke-Cli @('ui', 'send-keys', 'esc', '-a', $app, '--via', 'send-input')
        }
        [ordered]@{
            processId = $owned.Id; startTicksUtc = $started.Ticks; executable = $executable
            sourceHandle = [string]$heading[0].handle
            sourceLine = $sourceLine[0].name
            visibleSaveCandidates = $saveCandidates; popupBounds = $popupBounds
            commentPanelHwnd = $popupWindow
            toolbarVisibilityVerified = $true; keyboardFocusId = $focused.element.automationId
            maximumOwnedWidth = $maximumWidth; maximumOwnedHeight = $maximumHeight
            commentSaveVerified = $true; newerDraftVerified = $true
            pinPlacementVerified = $true
            remaining = 'Tree scrolling is observation-only.'
        } | ConvertTo-Json -Depth 30 | Set-Content (Join-Path $evidence 'overlay-observations.json')
        [ordered]@{ checks = $checks; result = 'passed' } | ConvertTo-Json | Set-Content (Join-Path $evidence 'result.json')
        return
    }
    foreach ($which in @('alpha', 'beta')) {
        $window = [string]$windows.$which
        Window-Guard $window
        $tree = Invoke-Cli @('devtools', 'inspect', '-w', $window, '--all', '--depth', '30')
        Check ($tree.truncated -eq $false -and $tree.depthLimitedElements -eq 0) 'complete fixture tree'
        $nodes = @(Nodes $tree.elements)
        $label = if ($which -eq 'alpha') { 'Alpha' } else { 'Beta' }
        foreach ($pair in @(@('WindowHeading', $label), @('PageHeading', 'Page source'), @('ControlHeading', 'Control source'))) {
            $target = @($nodes | Where-Object name -eq $pair[0])
            Check ($target.Count -eq 1) "unique $($pair[0]) in $which"
            if ($which -eq 'alpha' -and $pair[0] -eq 'WindowHeading') { $closedHandle = [string]$target[0].handle }
            Diagnose ([string]$target[0].handle) $window $pair[1]
        }
        $rows = @($nodes | Where-Object name -eq 'TemplateHeading')
        Check ($rows.Count -eq 2) 'two same-named typed-template instances realized'
        $values = foreach ($row in $rows) {
            Window-Guard $window
            $result = Invoke-Cli @('devtools', 'diagnose-binding', ([string]$row.handle), 'Text', '-w', $window)
            Check ($result.ok -eq $true) 'typed-template instance diagnosed'
            $result.result.sourceValue
        }
        Check (@(Compare-Object ($values | Sort-Object) @("$label row one", "$label row two")).Count -eq 0) 'templates use distinct dataRoot instances'
    }
    $window = [string]$windows.unsupported
    Window-Guard $window
    # A Window held only in a static App field (App.MainWindow { get; private set; }) is still proven by its generated bindings.
    $static = Invoke-Cli @('devtools', 'diagnose-binding', 'WindowHeading', 'Text', '-w', $window)
    Check ($static.ok -eq $true -and $static.result.sourceValue -ceq 'Static-only') 'static-held Window owner is diagnosed from its own bindings'
    if ($VerifyComments) {
        $sourceRoot = Split-Path -Parent $project
        $window = [string]$windows.beta
        $tree = Invoke-Cli @('devtools', 'inspect', '-w', $window, '--all', '--depth', '30')
        $nodes = @(Nodes $tree.elements)
        $named = @($nodes | Where-Object name -eq 'WindowHeading')
        $templates = @($nodes | Where-Object name -eq 'TemplateHeading')
        Check ($named.Count -eq 1 -and $templates.Count -eq 2) 'comment targets are exact owned-window handles'
        $offline = Invoke-Cli @('devtools', 'comments', 'add', '--id', 'offline-named', '--text', 'Offline source marker',
            '--file', 'MainWindow.xaml', '--name', 'WindowHeading', '--source-root', $sourceRoot)
        Check (-not $offline.comment.anchor.elementPath) 'offline source comment has no stored runtime anchor'
        $storePath = Join-Path $sourceRoot '.winapp\ui-comments.json'
        $offlineStored = ((Get-Content -LiteralPath $storePath -Raw | ConvertFrom-Json).comments |
            Where-Object id -eq 'offline-named') | ConvertTo-Json -Depth 100 -Compress
        Check (-not ($offlineStored | ConvertFrom-Json).anchor.elementPath) 'persisted offline comment has no runtime anchor'
        $null = Invoke-Cli @('devtools', 'attach', '--pid', [string]$owned.Id, '--source-root', $sourceRoot)
        $markers = (Invoke-Cli @('devtools', 'call', 'Comment.list', '-a', [string]$owned.Id)).result
        Check ($markers.total -eq 1 -and $markers.placed -eq 0 -and $markers.comments.Count -eq 1 -and
            $markers.comments[0].id -eq 'offline-named' -and -not $markers.comments[0].placed -and
            -not $markers.comments[0].anchor -and $markers.comments[0].handle -eq '0') 'duplicate live instances refuse the offline marker'
        $repeated = Invoke-Cli @('devtools', 'comments', 'add', '--id', 'repeated', '--text', 'A unique x:Name is one place to edit',
            '--from-element', [string]$named[0].handle, '--app', [string]$owned.Id, '--source-root', $sourceRoot)
        Check ($repeated.comment.anchorConfirmed -and -not $repeated.comment.requiresConfirmation) 'a unique x:Name confirms even when its window is open twice'
        $templated = Invoke-Cli @('devtools', 'comments', 'add', '--id', 'template', '--text', 'Template instance requires confirmation',
            '--from-element', [string]$templates[0].handle, '--app', [string]$owned.Id, '--source-root', $sourceRoot)
        Check (-not $templated.comment.anchorConfirmed -and $templated.comment.requiresConfirmation) 'typed-template comment cannot auto-confirm'
        Guard
        Control 'close-duplicates'
        $deadline = [DateTime]::UtcNow.AddSeconds(10)
        while (-not (Test-Path -LiteralPath ($report + '.single')) -and [DateTime]::UtcNow -lt $deadline) {
            Guard
            Start-Sleep -Milliseconds 100
        }
        Check (Test-Path -LiteralPath ($report + '.single')) 'duplicate owned windows closed normally'
        Window-Guard $window
        $tree = Invoke-Cli @('devtools', 'inspect', '-w', $window, '--all', '--depth', '30')
        Check ($tree.truncated -eq $false -and $tree.depthLimitedElements -eq 0) 'comment handles come from a complete fixture tree without warming source classification'
        $nodes = @(Nodes $tree.elements)
        $named = @($nodes | Where-Object name -eq 'WindowHeading')
        $unnamed = @($nodes | Where-Object {
            $_.type -match '(^|\.)TextBlock$' -and -not $_.name -and
            @($_.preview | Where-Object { $_.name -eq 'Text' -and $_.value -eq 'Beta' }).Count -eq 1
        })
        Check ($named.Count -eq 1 -and $unnamed.Count -eq 1) 'unique named and unnamed fixture declarations'
        if ($LargeCommentTree) {
            Check ($nodes.Count -ge 400) 'larger fixture retains at least 400 live nodes'
            $cold = Invoke-Cli @('devtools', 'comments', 'add', '--id', 'cold-large', '--text', 'Bounded cold capture',
                '--from-element', [string]$named[0].handle, '--app', [string]$owned.Id, '--source-root', $sourceRoot)
            Check ($cold.comment.anchorConfirmed -and -not $cold.comment.requiresConfirmation) 'a unique x:Name confirms without waiting for the large census'
            for ($attempt = 0; $attempt -lt 20; $attempt++) {
                $classification = (Invoke-Cli @('devtools', 'call', 'VisualTree.getAppAuthored', '-a', [string]$owned.Id)).result
                if ($classification.truncated -eq $false) { break }
            }
            Check ($classification.truncated -eq $false -and $classification.censusNodes -ge 400) 'explicit bounded classification completes the larger census'
        }
        $null = Invoke-Cli @('devtools', 'attach', '--pid', [string]$owned.Id, '--source-root', $sourceRoot)
        $markers = (Invoke-Cli @('devtools', 'call', 'Comment.list', '-a', [string]$owned.Id)).result
        $marker = @($markers.comments | Where-Object id -eq 'offline-named')
        Check ($marker.Count -eq 1 -and $marker[0].placed -and $marker[0].anchor -and
            $marker[0].handle -eq [string]$named[0].handle -and $markers.total -eq $markers.comments.Count -and
            $markers.placed -eq @($markers.comments | Where-Object placed -eq $true).Count) 'refresh places the offline marker on the exact surviving native handle'
        $offlineCurrent = ((Get-Content -LiteralPath $storePath -Raw | ConvertFrom-Json).comments |
            Where-Object id -eq 'offline-named') | ConvertTo-Json -Depth 100 -Compress
        Check ($offlineCurrent -ceq $offlineStored) 'runtime placement leaves the stored anchor and original comment identity unchanged'
        $captured = Invoke-Cli @('devtools', 'comments', 'add', '--id', 'named', '--text', 'Review the heading',
            '--from-element', [string]$named[0].handle, '--app', [string]$owned.Id, '--source-root', $sourceRoot)
        Check ($marker[0].anchor -ceq $captured.comment.anchor.elementPath) 'offline marker anchor matches a fresh live capture'
        $plain = Invoke-Cli @('devtools', 'comments', 'add', '--id', 'unnamed', '--text', 'Review the unnamed heading',
            '--from-element', [string]$unnamed[0].handle, '--app', [string]$owned.Id, '--source-root', $sourceRoot)
        Check ($captured.comment.anchorConfirmed -and $plain.comment.anchorConfirmed) 'unique authored declarations confirm despite bound runtime text'
        $historical = $captured.comment.anchor.line
        $declaration = $captured.comment.anchor.authored.declaration
        $path = Join-Path $sourceRoot 'MainWindow.xaml'
        $original = [IO.File]::ReadAllText($path)
        Guard
        [IO.File]::WriteAllText($path, "`n`n" + $original)
        $moved = Invoke-Cli @('devtools', 'comments', 'get', 'named', '--source-root', $sourceRoot)
        Check ($moved.comment.anchorConfirmed -and $moved.comment.hits[0].line -eq $historical + 2) 'line movement preserves strong current identity'
        Check ($moved.comment.anchor.line -eq $historical -and $moved.comment.anchor.authored.declaration -ceq $declaration) 'creation location and declaration are immutable'
        Guard
        [IO.File]::WriteAllText($path, ("`n`n" + $original).Replace('Text="{x:Bind HeadingText, Mode=OneWay}"', 'Text="Implemented heading"'))
        $edited = Invoke-Cli @('devtools', 'comments', 'get', 'named', '--source-root', $sourceRoot)
        Check ($edited.comment.anchorConfirmed -and $edited.comment.hits[0].text.Contains('Implemented heading')) 'named declaration survives successful authored edit'
        $weak = Invoke-Cli @('devtools', 'comments', 'get', 'unnamed', '--source-root', $sourceRoot)
        Check (-not $weak.comment.anchorConfirmed -and $weak.comment.requiresConfirmation -and $weak.comment.hits.Count -gt 0) 'changed unnamed declaration remains a ranked suggestion'
        $null = Invoke-Cli @('devtools', 'attach', '--pid', [string]$owned.Id, '--source-root', $sourceRoot)
        $markers = (Invoke-Cli @('devtools', 'call', 'Comment.list', '-a', [string]$owned.Id)).result
        $marker = @($markers.comments | Where-Object id -eq 'offline-named')
        Check ($marker.Count -eq 1 -and -not $marker[0].placed -and -not $marker[0].anchor -and
            $marker[0].handle -eq '0') 'refresh refuses an offline marker whose captured source declaration changed'
        $offlineCurrent = ((Get-Content -LiteralPath $storePath -Raw | ConvertFrom-Json).comments |
            Where-Object id -eq 'offline-named') | ConvertTo-Json -Depth 100 -Compress
        Check ($offlineCurrent -ceq $offlineStored) 'stale-source refusal preserves the entire stored offline comment'
        $saved = Invoke-Cli @('devtools', 'comments', 'update', 'named', '--status', 'resolved', '--note', 'Verified staged source', '--source-root', $sourceRoot)
        Check ($saved.comment.status -eq 'resolved' -and $saved.comment.anchor.authored.declaration -ceq $declaration) 'status update preserves creation evidence'
        Guard
        [IO.File]::WriteAllText($path, $original)
    }
    Guard
    Control 'close-alpha'
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    while (-not (Test-Path -LiteralPath ($report + '.closed')) -and [DateTime]::UtcNow -lt $deadline) {
        Guard
        Start-Sleep -Milliseconds 100
    }
    Check (Test-Path -LiteralPath ($report + '.closed')) 'first owned Window closed normally'
    Diagnose 'WindowHeading' ([string]$windows.beta) 'Beta'
    Window-Guard ([string]$windows.beta)
    $closed = Invoke-Cli @('devtools', 'diagnose-binding', $closedHandle, 'Text', '-w', [string]$windows.beta) $false
    Check ($closed.ok -eq $false) 'closed target is not rebound to the surviving Window'
    $overlay = (Invoke-Cli @('devtools', 'call', 'Overlay.getState', '-a', [string]$owned.Id)).result
    Check ($overlay.toolbarVisible -eq $false) 'overlay remains hidden'
    if ($VerifyComments) {
        Control 'exit'
        Check ($owned.WaitForExit(30000) -and $owned.ExitCode -eq 0) 'original fixture exits before the launch-only marker check'
        $owned = $null
        $report += '.launch'
        $launchStarted = [DateTime]::UtcNow
        $launchArguments = '"' + $report + '" single-large'
        # Without --json, so the log keeps the warning that says why a marker was not placed.
        $launchLog = Join-Path $evidence 'launch-only.log'
        Guard
        & $Cli run $project --devtools headless --detach --args $launchArguments *> $launchLog
        if ($LASTEXITCODE) { throw "Relaunch failed with exit $LASTEXITCODE; see $launchLog" }
        Guard
        $candidate = Get-Process -Id ([int](@(Get-Content -LiteralPath $launchLog) -match '^\d+$')[-1]) -ErrorAction Stop
        $executable = $candidate.Path
        $started = $candidate.StartTime.ToUniversalTime()
        if ($candidate.ProcessName -ne $name -or $started -lt $launchStarted -or
            -not $executable.StartsWith($stage + '\', [StringComparison]::OrdinalIgnoreCase)) {
            throw 'Relaunch did not identify the owned fixture.'
        }
        $owned = $candidate
        $null = $owned.Handle
        # Read placement before attach or any command that could warm source classification.
        $markers = (Invoke-Cli @('devtools', 'call', 'Comment.list', '-a', [string]$owned.Id)).result
        $marker = @($markers.comments | Where-Object id -eq 'offline-named')
        Check ($marker.Count -eq 1 -and $marker[0].placed -and $marker[0].anchor) 'launch alone places the offline marker in the larger window'
        $tree = Invoke-Cli @('devtools', 'inspect', '-a', [string]$owned.Id, '--all', '--depth', '30')
        $nodes = @(Nodes $tree.elements)
        $named = @($nodes | Where-Object name -eq 'WindowHeading')
        Check ($nodes.Count -ge 400 -and $named.Count -eq 1 -and
            $marker[0].handle -eq [string]$named[0].handle) 'launch marker targets the exact named handle in the larger tree'
        $offlineCurrent = ((Get-Content -LiteralPath $storePath -Raw | ConvertFrom-Json).comments |
            Where-Object id -eq 'offline-named') | ConvertTo-Json -Depth 100 -Compress
        Check ($offlineCurrent -ceq $offlineStored) 'launch placement preserves the stored offline comment'
    }
    [ordered]@{ checks = $checks; result = 'passed' } | ConvertTo-Json | Set-Content (Join-Path $evidence 'result.json')
}
finally {
    try {
        # A failed launch may have created the unique app before returning its PID.
        if (-not $owned) {
            $candidates = @(Get-Process | Where-Object ProcessName -eq $name)
            if ($candidates.Count -eq 1 -and $candidates[0].StartTime.ToUniversalTime() -ge $launchStarted -and
                $candidates[0].Path.StartsWith($stage + '\', [StringComparison]::OrdinalIgnoreCase)) {
                $owned = $candidates[0]
                $null = $owned.Handle
                $started = $owned.StartTime.ToUniversalTime()
                $executable = $owned.Path
            }
        }
        if ($owned -and -not $owned.HasExited) {
            Control 'exit'
            if (-not $owned.WaitForExit(30000)) {
                throw "Owned PID $($owned.Id) did not exit normally. Retaining its package/stage; no kill attempted."
            }
        }
        $package = @(Get-AppxPackage -Name $name)
        if ($ProbeOverlay -and $owned) {
            Copy-Item -LiteralPath (Join-Path $env:TEMP "winapp-devtools-$($owned.Id).log") -Destination $evidence -ErrorAction SilentlyContinue
        }
        if ($owned -and $owned.HasExited) {
            [ordered]@{ pid = $owned.Id; exitCode = $owned.ExitCode } | ConvertTo-Json |
                Set-Content (Join-Path $evidence 'normal-shutdown.json')
            foreach ($item in $package) {
                if (-not $item.InstallLocation.StartsWith($stage + '\', [StringComparison]::OrdinalIgnoreCase)) {
                    throw 'Package install location does not match the owned stage; cleanup refused.'
                }
                Remove-AppxPackage -Package $item.PackageFullName
            }
            if ($owned.ExitCode -ne 0) { throw "Owned fixture exit was abnormal: $($owned.ExitCode)" }
        }
        if (@(Get-AppxPackage -Name $name).Count -eq 0 -and @(Get-Process | Where-Object ProcessName -eq $name).Count -eq 0) {
            Remove-Item -LiteralPath $stage -Recurse -Force
        }
        else { throw 'Owned fixture process or package remains; retaining its stage.' }
        if (Test-Path -LiteralPath $stage) { throw 'Owned fixture stage remains after cleanup.' }
        [ordered]@{ package = $name; processAbsent = $true; packageAbsent = $true; stageAbsent = $true } |
            ConvertTo-Json | Set-Content (Join-Path $evidence 'cleanup.json')
    }
    finally {
        foreach ($setting in $localSettings) {
            if ($setting.existed) { Move-Item -LiteralPath $setting.saved -Destination $setting.path -Force }
            elseif (Test-Path -LiteralPath $setting.path) { Remove-Item -LiteralPath $setting.path }
        }
    }
}

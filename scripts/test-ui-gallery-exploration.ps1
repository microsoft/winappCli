# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.
param(
    [Parameter(Mandatory)][string]$ProbePath,
    [Parameter(Mandatory)][string]$WinAppPath,
    [Parameter(Mandatory)][string]$OutputPath,
    [string]$OwnedTargetPath,
    [string]$ResumePath,
    [switch]$ResumeFromObservedBoundary,
    [switch]$DesktopAuthorized,
    [switch]$KeepOwnedProcess,
    [ValidateRange(0, 128)][int]$MaxPages = 0,
    [ValidateRange(1, 64)][int]$MaxBatches = 32,
    [ValidateRange(0, 128)][int]$MaxActions = 96,
    [ValidateRange(1, 128)][int]$MaxStates = 96,
    [ValidateRange(1, 120)][int]$TimeoutSeconds = 120
)
if (-not $DesktopAuthorized) { throw 'Separate Gallery desktop authorization required.' }
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\UiExploration.ps1"
Initialize-UiExplorationGuard
$probe = (Resolve-Path $ProbePath).Path
$cli = (Resolve-Path $WinAppPath).Path
if (Test-Path -LiteralPath $OutputPath) { throw 'OutputPath must not already exist.' }
$null = New-Item -ItemType Directory -Path $OutputPath
$output = (Resolve-Path $OutputPath).Path
$app = $null
$target = $null
$summary = @{ status = 'running'; batches = [Collections.Generic.List[object]]::new()
    screenshots = 0; target = $null; ownedProcessExited = $false; routes = @()
    boundary = 'Gallery main NavigationView MenuItemsHost only; footer/settings excluded. No page list or ready markers.'
    coverage = 'partial'; stopReason = $null; treeBackend = 'bounded-native-rawview'; referenceCli = $cli
    pages = [Collections.Generic.List[object]]::new(); elapsedMilliseconds = 0; pageLimit = $MaxPages; completedPages = 0 }
$completedPages = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$clock = [Diagnostics.Stopwatch]::StartNew()
function Resolve-GalleryNavigationScope($Snapshot) {
    $hosts = @($Snapshot.nodes | Where-Object { $_.automationId -eq 'MenuItemsHost' -and $_.controlType -eq 50026 })
    if ($hosts.Count -ne 1) { throw 'gallery_main_menu_ambiguous' }
    $parent = @($Snapshot.nodes | Where-Object runtimeId -EQ $hosts[0].parentId)
    if ($parent.Count -ne 1 -or $parent[0].automationId -ne 'MenuItemsScrollViewer') { throw 'gallery_menu_scroll_boundary_unverified' }
    $pane = @($Snapshot.nodes | Where-Object runtimeId -EQ $parent[0].parentId)
    if ($pane.Count -ne 1 -or $pane[0].automationId -ne 'PaneRoot' -or $pane[0].className -ne 'SplitViewPane') { throw 'gallery_pane_boundary_unverified' }
    $navigation = @($Snapshot.nodes | Where-Object runtimeId -EQ $pane[0].parentId)
    if ($navigation.Count -ne 1 -or $navigation[0].automationId -ne 'NavigationViewControl') { throw 'gallery_navigation_boundary_unverified' }
    $hosts[0].runtimeId
}
function Start-OwnedGallery([string]$AppId) {
    if (-not ('GalleryActivation' -as [type])) {
        Add-Type @'
using System;
using System.Runtime.InteropServices;
[ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IGalleryActivationManager {
    [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appId,
        [MarshalAs(UnmanagedType.LPWStr)] string arguments, uint options, out uint processId);
}
[ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
class GalleryActivationManager {}
public static class GalleryActivation {
    public static int Launch(string appId) {
        var manager = (IGalleryActivationManager)new GalleryActivationManager();
        try {
            uint processId;
            Marshal.ThrowExceptionForHR(manager.ActivateApplication(appId, "", 0, out processId));
            return checked((int)processId);
        } finally { Marshal.ReleaseComObject(manager); }
    }
}
'@
    }
    Get-Process -Id ([GalleryActivation]::Launch($AppId))
}
try {
    if ($OwnedTargetPath) {
        $target = Get-Content $OwnedTargetPath -Raw | ConvertFrom-Json
        $app = Get-Process -Id $target.processId
        if ($app.StartTime.ToUniversalTime().Ticks -ne ([datetime]$target.processStartedUtc).ToUniversalTime().Ticks -or
            $app.MainWindowHandle.ToInt64() -ne $target.windowHandle -or $app.Path -ne $target.executable) { throw 'owned_gallery_identity_changed' }
    } else {
        if (Get-Process WinUIGallery -ErrorAction SilentlyContinue) { throw 'Gallery already running; will not adopt or close it.' }
        $packages = @(Get-AppxPackage Microsoft.WinUI3ControlsGallery.Debug)
        if ($packages.Count -ne 1) { throw 'gallery_registration_missing_or_ambiguous' }
        $executable = Join-Path $packages[0].InstallLocation 'WinUIGallery.exe'
        $manifest = Get-AppxPackageManifest $packages[0]
        $applications = @($manifest.Package.Applications.Application)
        if ($applications.Count -ne 1 -or $applications[0].Executable -ne 'WinUIGallery.exe') { throw 'gallery_application_entry_ambiguous' }
        $app = Start-OwnedGallery "$($packages[0].PackageFamilyName)!$($applications[0].Id)"
        for ($poll = 0; $poll -lt 30; $poll++) {
            Start-Sleep -Milliseconds 100
            $app.Refresh()
            if ($app.HasExited) { throw 'owned_gallery_exited' }
            if ($app.MainWindowHandle -ne [IntPtr]::Zero -and
                [UiExplorationNative]::GetForegroundRoot() -eq $app.MainWindowHandle) { break }
        }
        $target = @{ processId = $app.Id; processStartedUtc = $app.StartTime.ToUniversalTime()
            windowHandle = $app.MainWindowHandle.ToInt64(); executable = $app.Path }
    }
    $summary.target = $target
    $target | ConvertTo-Json | Set-Content (Join-Path $output 'owned-target.json')
    if ([UiExplorationNative]::GetForegroundRoot().ToInt64() -ne $target.windowHandle) { throw 'foreground_changed_no_focus_reclaim' }
    $event = @{ exitCode = $null; outcome = 'unknown' }
    $reply = Invoke-UiExplorationProcess -File $probe -Arguments @('--discover-window', "$($target.windowHandle)",
        "$($target.processId)", "$(([datetime]$target.processStartedUtc).ToUniversalTime().Ticks)") `
        -Prefix (Join-Path $output 'boundary') -Seconds 10 -Event $event `
        -Guard {
            $app.Refresh()
            if ($app.HasExited -or $app.StartTime.ToUniversalTime().Ticks -ne ([datetime]$target.processStartedUtc).ToUniversalTime().Ticks) { throw 'target_changed' }
            if ([UiExplorationNative]::GetForegroundRoot().ToInt64() -ne $target.windowHandle) { throw 'foreground_changed_no_focus_reclaim' }
        } | ConvertFrom-Json
    if ($reply.status -ne 'available') { throw "gallery_discovery_unavailable:$($reply.error)" }
    $scope = Resolve-GalleryNavigationScope $reply.snapshot
    $summary.navigationScopeRuntimeId = $scope
    $resume = $ResumePath
    $observedResume = [bool]$ResumeFromObservedBoundary
    for ($batch = 0; $batch -lt $MaxBatches; $batch++) {
        $directory = Join-Path $output ('batch-{0:D3}' -f ($batch + 1))
        $arguments = @{ ProbePath = $probe; OutputPath = $directory; WindowHandle = $target.windowHandle
            ProcessId = $target.processId; ProcessStartedUtc = $target.processStartedUtc
            NavigationScopeRuntimeId = $scope; Consumers = @((New-UiExplorationTreeStateConsumer $probe))
            MaxActions = $MaxActions; MaxStates = $MaxStates; TimeoutSeconds = $TimeoutSeconds }
        if ($MaxPages -gt 0) { $arguments.MaxPages = $MaxPages - $completedPages.Count }
        if ($batch -lt $MaxBatches - 1) { $arguments.DeferRestoration = $true }
        if ($resume) { $arguments.ResumePath = $resume }
        if ($observedResume) { $arguments.ResumeFromObservedBoundary = $true }
        $null = & "$PSScriptRoot\collect-ui-navigation.ps1" @arguments
        $path = Join-Path $directory 'exploration.json'
        $report = Get-Content $path -Raw | ConvertFrom-Json
        $summary.batches.Add(@{ report = $path; states = $report.batchStates; actions = $report.batchActions
            stopReason = $report.stopReason; restoration = $report.restoration; resume = $report.resume })
        $summary.routes = @($report.routes)
        foreach ($page in $report.pages) {
            if ($page.status -eq 'collected') { $null = $completedPages.Add($page.route) }
            $summary.pages.Add(@{ name = $page.name; route = $page.route; status = $page.status; reason = $page.reason
                elapsedMilliseconds = $page.elapsedMilliseconds; states = $page.states.Count; scrolls = $page.scrolls.Count
                tabActions = $page.tabActions.Count; report = $path })
        }
        $summary.completedPages = $completedPages.Count
        $summary.elapsedMilliseconds = $clock.ElapsedMilliseconds
        $summary.stopReason = $report.stopReason
        $summary | ConvertTo-Json -Depth 30 | Set-Content (Join-Path $output 'result.json')
        if ($report.stopReason -in @('discovered_permitted_routes_accounted', 'page_limit') -or
            ($MaxPages -gt 0 -and $completedPages.Count -ge $MaxPages)) { break }
        if ($report.restoration.status -notin @('restored', 'unchanged_observed_baseline', 'deferred_to_session_end') -or
            $report.stopReason -notin @('state_limit', 'action_limit', 'session_deadline')) { break }
        if ($report.batchStates -eq 0 -and $report.batchActions -eq 0) { break }
        $resume = $path
        $observedResume = $report.restoration.status -eq 'unchanged_observed_baseline'
        if ($batch -eq $MaxBatches - 1) { $summary.stopReason = 'batch_limit' }
    }
    $summary.status = 'stopped'
} catch {
    $summary.status = 'failed'; $summary.stopReason = $_.Exception.Message
    $summary.driverError = @{ id = $_.FullyQualifiedErrorId; line = $_.InvocationInfo.ScriptLineNumber }
} finally {
    $summary.elapsedMilliseconds = $clock.ElapsedMilliseconds
    if ($app -and $target) {
        $app.Refresh()
        if (-not $KeepOwnedProcess -and -not $app.HasExited -and $app.StartTime.ToUniversalTime().Ticks -eq ([datetime]$target.processStartedUtc).ToUniversalTime().Ticks -and
            $app.Path -eq $target.executable) {
            Stop-Process -Id $app.Id
            $null = $app.WaitForExit(5000)
        }
        $summary.ownedProcessExited = $app.HasExited
        $app.Dispose()
    }
    $summary | ConvertTo-Json -Depth 40 | Set-Content (Join-Path $output 'result.json')
}
[pscustomobject]@{ Report = (Join-Path $output 'result.json'); StopReason = $summary.stopReason
    Batches = $summary.batches.Count; Routes = $summary.routes.Count; OwnedProcessExited = $summary.ownedProcessExited }

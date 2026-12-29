# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.

function Initialize-UiExplorationGuard {
    if ('UiExplorationNative' -as [type]) { return }
    Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class UiExplorationNative {
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    public static IntPtr GetForegroundRoot() => GetAncestor(GetForegroundWindow(), 2);
}
'@
}

function Invoke-UiExplorationProcess([string]$File, [string[]]$Arguments, [string]$Prefix,
    [int[]]$Expected = @(0), [int]$Seconds = 12, [scriptblock]$Guard, [scriptblock]$Observe,
    [bool]$MayActivateTarget = $false, $Event) {
    if ($Guard) { $null = & $Guard $false }
    $start = [Diagnostics.ProcessStartInfo]::new($File)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $child = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $child.StandardOutput.ReadToEndAsync()
        $stderr = $child.StandardError.ReadToEndAsync()
        $phaseClock = [Diagnostics.Stopwatch]::StartNew()
        while (-not $child.WaitForExit(50)) {
            if ($Guard) { $null = & $Guard $MayActivateTarget }
            if ($phaseClock.Elapsed.TotalSeconds -gt $Seconds) { throw 'phase_deadline' }
            if ($Observe) { $null = & $Observe $phaseClock.ElapsedMilliseconds }
        }
        $text = $stdout.GetAwaiter().GetResult()
        $errorText = $stderr.GetAwaiter().GetResult()
        if ($Prefix) {
            [IO.File]::WriteAllText("$Prefix.stdout.txt", $text)
            [IO.File]::WriteAllText("$Prefix.stderr.txt", $errorText)
        }
        if ($null -ne $Event) { $Event.exitCode = $child.ExitCode }
        if ($child.ExitCode -notin $Expected) { throw "unexpected_exit_$($child.ExitCode)" }
        if ($Guard) { $null = & $Guard $MayActivateTarget }
        if ($null -ne $Event) { $Event.outcome = 'completed' }
        return $text
    } finally {
        if (-not $child.HasExited) { $child.Kill($true); $null = $child.WaitForExit(2000) }
        $child.Dispose()
    }
}

function Confirm-UiPageState($Snapshot, $Page) {
    if ($Snapshot.tab.properties.IsSelected -ne 'True') { throw 'page_not_selected' }
    if ($Snapshot.tab.element.type -ne 'TabItem' -or
        $Snapshot.tab.element.automationId -ne $Page.TabSelector -or $Snapshot.tab.element.isOffscreen -ne $false -or
        $Snapshot.ready.element.automationId -ne $Page.ReadySelector -or
        $Snapshot.ready.element.name -ne $Page.ReadyName -or $Snapshot.ready.element.isOffscreen -ne $false -or
        $Snapshot.ready.element.width -le 0 -or $Snapshot.ready.element.height -le 0) { throw 'page_not_ready' }
}

function Get-UiPageState($Page, [string]$GroupSelector, [long]$WindowHandle, [scriptblock]$RunProcess) {
    $tab = & $RunProcess @('ui', 'get-property', $Page.TabSelector, '--type', 'TabItem',
        '--root', $GroupSelector, '-w', "$WindowHandle", '--json') $false | ConvertFrom-Json
    if ($tab.properties.IsSelected -ne 'True') { return @{ tab = $tab; ready = $null } }
    $ready = & $RunProcess @('ui', 'get-property', $Page.ReadySelector, '--type', 'Text',
        '--root', $GroupSelector, '-w', "$WindowHandle", '--json') $false | ConvertFrom-Json
    @{ tab = $tab; ready = $ready }
}

function Confirm-UiStablePage($Page, [scriptblock]$ReadPage) {
    $before = & $ReadPage $Page
    Confirm-UiPageState $before $Page
    Start-Sleep -Milliseconds 100
    $after = & $ReadPage $Page
    Confirm-UiPageState $after $Page
    if ($before.tab.element.selector -ne $after.tab.element.selector -or
        $before.ready.element.selector -ne $after.ready.element.selector) { throw 'page_identity_changed' }
    return $after
}

function Select-UiExplorationPage($From, $To, [string]$GroupSelector, [long]$WindowHandle,
    [scriptblock]$ConfirmPage, [scriptblock]$RunProcess) {
    $null = & $ConfirmPage $From
    $result = & $RunProcess @('ui', 'invoke', $To.TabSelector, '--action', 'select', '--type', 'TabItem',
        '--root', $GroupSelector, '-w', "$WindowHandle", '--json') $true | ConvertFrom-Json
    if ($result.pattern -ne 'SelectionItemPattern' -or $result.performedAction -ne 'select' -or
        $result.requestedAction -ne 'select' -or [long]$result.hwnd -ne $WindowHandle) { throw 'page_selection_unverified' }
    return & $ConfirmPage $To
}

function New-UiTreeStateConsumer([string]$WinAppPath, [string]$RootSelector) {
    $cli = (Resolve-Path -LiteralPath $WinAppPath).Path
    $root = $RootSelector
    @{
        Name = 'ui-tree'
        Prepare = {
            param($context)
            $arguments = @('ui', 'inspect')
            if ($root) { $arguments += $root }
            $arguments += @('--depth', '12', '-w', [string]$context.target.windowHandle, '--json')
            @{ Executable = $cli; Arguments = $arguments; ExitCodes = @(0); StdoutFile = 'tree.json' }
        }.GetNewClosure()
        Validate = {
            param($context, $result)
            $tree = $result.stdout | ConvertFrom-Json
            if ($tree.windows.Count -ne 1 -or $tree.windows[0].hwnd -ne $context.target.windowHandle -or
                $tree.windows[0].elementCount -le 0 -or $tree.windows[0].elements.Count -eq 0) { throw 'empty_or_wrong_window_ui_tree' }
            @{ Artifacts = @('tree.json'); Data = @{ kind = 'ui-tree'; scope = $root; windowHandle = $context.target.windowHandle } }
        }.GetNewClosure()
    }

}

function Invoke-UiStateConsumer($Consumer, $Context, [scriptblock]$RunProcess) {
    $specification = & $Consumer.Prepare $Context
    $result = & $RunProcess $specification.Executable $specification.Arguments $specification.ExitCodes
    $errorId = if ($result.exitCode -notin $specification.ExitCodes) { 'capture_failed' }
        elseif ($specification.ContainsKey('StdoutFile') -and
            [IO.Path]::GetFileName($specification.StdoutFile) -ne $specification.StdoutFile) { 'invalid_capture_path' }
    if ($errorId) {
        $exception = [InvalidOperationException]::new($errorId)
        $exception.Data['UiExplorationStopReason'] = $errorId
        throw $exception
    }

    if ($specification.ContainsKey('StdoutFile')) {
        $null = New-Item -ItemType Directory -Path $Context.directory -Force
        [IO.File]::WriteAllText((Join-Path $Context.directory $specification.StdoutFile), $result.stdout)
    }
    & $Consumer.Validate $Context $result
}

function New-UiExplorationTreeStateConsumer([string]$ProbePath) {
    $probe = (Resolve-Path -LiteralPath $ProbePath).Path
    @{
        Name = 'ui-tree'
        Prepare = {
            param($context)
            @{ Executable = $probe; ExitCodes = @(0); StdoutFile = 'tree.json'
                Arguments = @('--discover-window', [string]$context.target.windowHandle, [string]$context.target.processId,
                    [string]([datetime]$context.target.processStartedUtc).ToUniversalTime().Ticks) }
        }.GetNewClosure()
        Validate = {
            param($context, $result)
            $tree = $result.stdout | ConvertFrom-Json
            if ($tree.status -ne 'available' -or $tree.target.windowHandle -ne $context.target.windowHandle -or
                $tree.target.processId -ne $context.target.processId -or
                ([datetime]$tree.target.processStartedUtc).ToUniversalTime().Ticks -ne ([datetime]$context.target.processStartedUtc).ToUniversalTime().Ticks -or
                $tree.snapshot.nodes.Count -eq 0) { throw 'empty_or_wrong_target_raw_ui_tree' }
            @{ Artifacts = @('tree.json'); Data = @{ kind = 'ui-tree'; view = 'bounded-rawview'
                nodeCount = $tree.snapshot.nodes.Count; omittedBranches = @($tree.snapshot.omittedBranches) } }
        }.GetNewClosure()
    }
}

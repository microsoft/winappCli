Set-StrictMode -Version Latest
$script:LastUiaHit = $null

# Helpers for WinUI scenarios: build an app in the workspace, start it, and read or drive its UI, mostly
# through UI Automation patterns. Real mouse and keyboard input (Invoke-RealClick, Invoke-RealMouseClick,
# Invoke-RealDrag, Send-RealKeyPress, Set-RealCursorPosition) exists for checks that need it, and refuses to
# run outside the benchmark Sandbox or a box run (Test-RealInputAllowed); checkers must not declare their own
# input P/Invoke. Checkers and setup scripts import it next to TaskCheck.psm1:
#   Import-Module (Join-Path (Split-Path (Get-Module TaskCheck).Path) 'WinUICheck.psm1') -Force

#region Build and launch

function Stop-ProcessesUnder {
    # Stops every process whose executable lives under a folder: an app the agent left running would
    # otherwise lock its output and fail the checker's build.
    param([Parameter(Mandatory)][string]$Root)
    $full = [System.IO.Path]::GetFullPath($Root).TrimEnd('\') + '\'
    foreach ($p in Get-Process -ErrorAction SilentlyContinue) {
        $path = try { $p.Path } catch { $null }
        if ($path -and $path.StartsWith($full, [StringComparison]::OrdinalIgnoreCase)) {
            try { $p.Kill($true) } catch { }
        }
    }
}

function Get-BuildOutputExe {
    # The app's .exe as a build of this project writes it (TargetDir + AssemblyName), with the same
    # extra MSBuild arguments the build used.
    param([Parameter(Mandatory)][string]$Project, [string[]]$Arguments = @())
    $json = & dotnet msbuild $Project -nologo -getProperty:TargetDir -getProperty:AssemblyName @Arguments 2>$null | Out-String
    try { $p = ($json | ConvertFrom-Json).Properties } catch { return $null }
    if (-not $p.TargetDir -or -not $p.AssemblyName) { return $null }
    return (Join-Path $p.TargetDir "$($p.AssemblyName).exe")
}

function Start-AppWindow {
    # Starts an app and waits for its main window. Returns the process (or $null), the window handle,
    # and a detail string. An app that exits first reports its exit code. A dialog (#32770), such as
    # an error message box, isn't the app's window, so the wait goes on.
    param(
        [Parameter(Mandatory)][string]$Exe,
        [int]$TimeoutSeconds = 90,
        [string[]]$ArgumentList = @(),
        [hashtable]$Environment = @{}
    )
    if (-not (Test-Path -LiteralPath $Exe)) { return [pscustomobject]@{ Process = $null; Hwnd = [IntPtr]::Zero; Detail = "no executable at $Exe" } }
    $psi = [System.Diagnostics.ProcessStartInfo]::new($Exe)
    foreach ($a in $ArgumentList) { $psi.ArgumentList.Add($a) }
    $psi.WorkingDirectory = Split-Path $Exe
    $psi.UseShellExecute = $false
    foreach ($k in $Environment.Keys) { $psi.Environment[$k] = [string]$Environment[$k] }
    $p = [System.Diagnostics.Process]::Start($psi)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $sawDialog = $false
    while ((Get-Date) -lt $deadline) {
        if ($p.HasExited) { return [pscustomobject]@{ Process = $null; Hwnd = [IntPtr]::Zero; Detail = "the app exited with code 0x$('{0:X8}' -f $p.ExitCode) before showing a window" } }
        $p.Refresh()
        $windows = Get-TopLevelWindows
        $r = Resolve-LaunchOutcome -ProcessIds @($p.Id) -Windows $windows
        if ($r -and $r.Outcome -eq 'window') { return [pscustomobject]@{ Process = $p; Hwnd = $r.Hwnd; Detail = "window shown after $([int]($TimeoutSeconds - ($deadline - (Get-Date)).TotalSeconds)) s" } }
        if (@($windows | Where-Object { $_.ProcessId -eq $p.Id -and $_.Visible -and $_.ClassName -eq '#32770' })) { $sawDialog = $true }
        Start-Sleep -Milliseconds 500
    }
    try { $p.Kill($true) } catch { }
    return [pscustomobject]@{ Process = $null; Hwnd = [IntPtr]::Zero; Detail = "no window within $TimeoutSeconds s$(if ($sawDialog) { ' (only a dialog box)' })" }
}

function Stop-AppWindow {
    param($App)
    if ($App -and $App.Process) { try { $App.Process.Kill($true); [void]$App.Process.WaitForExit(10000) } catch { } }
}

function Test-AppAlive {
    # The app is still running after a pause (an app that crashes on a click or a page load is gone by then).
    param([Parameter(Mandatory)]$App, [int]$Seconds = 3)
    Start-Sleep -Seconds $Seconds
    if (-not $App.Process) { return $false }
    $App.Process.Refresh()
    return -not $App.Process.HasExited
}

function Find-AppProject {
    # The workspace's .csproj (not under bin or obj), preferring the given name.
    param([Parameter(Mandatory)][string]$Workspace, [string]$Name)
    $all = @(Get-ChildItem -LiteralPath $Workspace -Recurse -File -Filter '*.csproj' -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' })
    return (@($all | Sort-Object { $_.BaseName -ne $Name }, { $_.FullName.Length }) | Select-Object -First 1)
}

function Start-ProjectApp {
    # Stops anything still running from the project folder, builds the project, and starts the built app.
    # Returns Build (from Invoke-DotnetBuild), Exe and App (from Start-AppWindow, $null when the build failed).
    param([Parameter(Mandatory)][string]$Project, [int]$TimeoutSeconds = 90, [hashtable]$Environment = @{}, [string[]]$BuildArguments = @())
    Stop-ProcessesUnder -Root (Split-Path $Project)
    $build = Invoke-DotnetBuild $Project -Arguments $BuildArguments
    if (-not $build.Ok) { return [pscustomobject]@{ Build = $build; Exe = $null; App = $null } }
    $exe = Get-BuildOutputExe -Project $Project -Arguments $BuildArguments
    $app = Start-AppWindow -Exe $exe -TimeoutSeconds $TimeoutSeconds -Environment $Environment
    return [pscustomobject]@{ Build = $build; Exe = $exe; App = $app }
}

#endregion

#region UI Automation

function Initialize-Uia {
    if (-not ('System.Windows.Automation.AutomationElement' -as [type])) { Add-Type -AssemblyName WindowsBase, UIAutomationClient, UIAutomationTypes }
}

function ConvertTo-PatternName {
    # "InvokePatternIdentifiers.Pattern" -> "Invoke"
    param([Parameter(Mandatory)][string]$ProgrammaticName)
    return ($ProgrammaticName -replace 'PatternIdentifiers\.Pattern$', '' -replace 'Identifiers\.Pattern$', '')
}

function ConvertTo-UiaRecord {
    param([Parameter(Mandatory)]$Element)
    $c = $Element.Current
    $patterns = @($Element.GetSupportedPatterns() | ForEach-Object { ConvertTo-PatternName $_.ProgrammaticName })
    $value = $null
    if ('Value' -in $patterns) { try { $value = $Element.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value } catch { } }
    $toggle = $null
    if ('Toggle' -in $patterns) { try { $toggle = [string]$Element.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState } catch { } }
    $selected = $null
    if ('SelectionItem' -in $patterns) { try { $selected = $Element.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected } catch { } }
    $r = $c.BoundingRectangle
    return [pscustomobject]@{
        AutomationId        = $c.AutomationId
        Name                = $c.Name
        ControlType         = ($c.ControlType.ProgrammaticName -replace '^ControlType\.', '')
        ClassName           = $c.ClassName
        HelpText            = $c.HelpText
        IsEnabled           = $c.IsEnabled
        IsOffscreen         = $c.IsOffscreen
        IsKeyboardFocusable = $c.IsKeyboardFocusable
        HasKeyboardFocus    = $c.HasKeyboardFocus
        Rect                = if ($r.IsEmpty) { $null } else { [pscustomobject]@{ X = $r.X; Y = $r.Y; Width = $r.Width; Height = $r.Height } }
        Patterns            = $patterns
        Value               = $value
        ToggleState         = $toggle
        IsSelected          = $selected
        Element             = $Element
    }
}

function Get-UiaErrorKind {
    # 'timeout' when UI Automation gave up waiting on the app (0x80131505, COR_E_TIMEOUT), 'gone' when the element's
    # window closed, otherwise $null. The UI Automation client wraps these in different exception types, so the whole
    # inner-exception chain is checked.
    param([Parameter(Mandatory)][System.Exception]$Exception)
    Initialize-Uia
    $chain = @(); for ($e = $Exception; $e; $e = $e.InnerException) { $chain += $e }
    if (@($chain | Where-Object { $_ -is [System.TimeoutException] -or $_.HResult -eq -2146233083 }).Count) { return 'timeout' }
    if (@($chain | Where-Object { $_ -is [System.Windows.Automation.ElementNotAvailableException] }).Count) { return 'gone' }
    return $null
}

function Get-UiaWindows {
    # Top-level UI Automation windows of a process (the main window and any separate popup windows).
    param([Parameter(Mandatory)][int]$ProcessId)
    Initialize-Uia
    $cond = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $ProcessId)
    # A window that closes mid-search (the app crashed or closed a popup) makes FindAll throw; search again, and
    # treat a window that keeps vanishing as gone. A search that times out because the app's UI thread is blocked
    # finds nothing: callers see no answer, which is what a frozen app gives a user.
    for ($try = 1; ; $try++) {
        try { return @([System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $cond)) }
        catch {
            $kind = Get-UiaErrorKind $_.Exception
            if ($kind -eq 'timeout') { return @() }
            if ($kind -ne 'gone') { throw }
            if ($try -ge 3) { return @() }
            Start-Sleep -Milliseconds 200
        }
    }
}

function Get-UiaElements {
    # Every element in every top-level window of a process, as records (see ConvertTo-UiaRecord).
    param([Parameter(Mandatory)][int]$ProcessId)
    $records = [System.Collections.Generic.List[object]]::new()
    foreach ($w in Get-UiaWindows -ProcessId $ProcessId) {
        try {
            $records.Add((ConvertTo-UiaRecord $w))
            foreach ($e in $w.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
                try { $records.Add((ConvertTo-UiaRecord $e)) } catch { }
            }
        }
        catch { }
    }
    return @($records)
}

function Find-UiaElement {
    # Waits for the first element that matches every given filter. Name matches exactly unless -NameLike.
    param(
        [Parameter(Mandatory)][int]$ProcessId,
        [string]$AutomationId,
        [string]$Name,
        [string]$NameLike,
        [string]$ControlType,
        [int]$TimeoutSeconds = 10
    )
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        $hit = @(Get-UiaElements -ProcessId $ProcessId | Where-Object {
                (-not $AutomationId -or $_.AutomationId -eq $AutomationId) -and
                (-not $Name -or $_.Name -eq $Name) -and
                (-not $NameLike -or $_.Name -like $NameLike) -and
                (-not $ControlType -or $_.ControlType -eq $ControlType)
            }) | Select-Object -First 1
        if ($hit) { return $hit }
        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $deadline)
    return $null
}

function Invoke-UiaAction {
    # Acts on an element through its UI Automation pattern, as assistive technology would. Returns
    # $true when the pattern exists and the call returned.
    param(
        [Parameter(Mandatory)]$Element,
        [Parameter(Mandatory)][ValidateSet('Invoke', 'Select', 'Toggle', 'SetValue', 'Focus', 'Expand', 'Collapse', 'ScrollIntoView')][string]$Action,
        [string]$Value
    )
    Initialize-Uia
    $e = if ($Element -is [System.Windows.Automation.AutomationElement]) { $Element } else { $Element.Element }
    try {
        switch ($Action) {
            'Invoke' { $e.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
            'Select' { $e.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }
            'Toggle' { $e.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle() }
            'SetValue' { $e.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($Value) }
            'Focus' { $e.SetFocus() }
            'Expand' { $e.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand() }
            'Collapse' { $e.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse() }
            'ScrollIntoView' { $e.GetCurrentPattern([System.Windows.Automation.ScrollItemPattern]::Pattern).ScrollIntoView() }
        }
        return $true
    }
    catch { Write-Verbose "$Action failed: $($_.Exception.Message)"; return $false }
}

function Get-UiaTopWindowHandle {
    # The handle of the top-level window that contains an element.
    param([Parameter(Mandatory)][System.Windows.Automation.AutomationElement]$Element)
    $walker = [System.Windows.Automation.TreeWalker]::RawViewWalker
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $cur = $Element; $hwnd = 0
    for ($i = 0; $cur -and $i -lt 60 -and -not [System.Windows.Automation.Automation]::Compare($cur, $root); $i++) {
        if ($cur.Current.NativeWindowHandle) { $hwnd = $cur.Current.NativeWindowHandle }
        $cur = $walker.GetParent($cur)
    }
    return [IntPtr]$hwnd
}

function Set-WindowAbove {
    # Puts a window above every other window (or back to normal), without activating it or sending input.
    # Checks that look at the screen use it, so another program's window can't stand in front of the app.
    param([Parameter(Mandatory)][IntPtr]$Hwnd, [bool]$Above = $true)
    if ($Hwnd -eq [IntPtr]::Zero) { return $false }
    if (-not ('BenchZOrder' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class BenchZOrder {
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
'@
    }
    # SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_SHOWWINDOW; HWND_TOPMOST = -1, HWND_NOTOPMOST = -2.
    return [BenchZOrder]::SetWindowPos($Hwnd, [IntPtr]($Above ? -1 : -2), 0, 0, 0, 0, 0x0001 -bor 0x0002 -bor 0x0010 -bor 0x0040)
}

function Test-UiaHit {
    # Hit-tests the center of an element: $true when the element there is this one or inside it, so it
    # is on screen and nothing in the app covers it. The app's window is raised above other programs' windows
    # first, so only the app's own content can cover the element. $script:LastUiaHit names what was hit.
    param([Parameter(Mandatory)]$Element)
    Initialize-Uia
    $e = if ($Element -is [System.Windows.Automation.AutomationElement]) { $Element } else { $Element.Element }
    $script:LastUiaHit = $null
    $top = Get-UiaTopWindowHandle -Element $e
    $raised = Set-WindowAbove -Hwnd $top
    try {
        if ($raised) { Start-Sleep -Milliseconds 300 }
        $r = $e.Current.BoundingRectangle
        if ($r.IsEmpty -or $r.Width -lt 1 -or $r.Height -lt 1) { $script:LastUiaHit = 'no bounds'; return $false }
        $pt = [System.Windows.Point]::new($r.X + $r.Width / 2, $r.Y + $r.Height / 2)
        try { $hit = [System.Windows.Automation.AutomationElement]::FromPoint($pt) } catch { $script:LastUiaHit = "hit test failed: $($_.Exception.Message)"; return $false }
        if ($hit) { $script:LastUiaHit = "$($hit.Current.ControlType.ProgrammaticName) '$($hit.Current.Name)' id '$($hit.Current.AutomationId)' pid $($hit.Current.ProcessId)" }
        $walker = [System.Windows.Automation.TreeWalker]::RawViewWalker
        $target = $e.GetRuntimeId() -join '.'
        for ($i = 0; $hit -and $i -lt 50; $i++) {
            if (($hit.GetRuntimeId() -join '.') -eq $target) { return $true }
            $hit = $walker.GetParent($hit)
        }
        return $false
    }
    finally { if ($raised) { [void](Set-WindowAbove -Hwnd $top -Above $false) } }
}

function Get-LastUiaHit { return $script:LastUiaHit }

#region Real input (benchmark Sandbox or box runs only)

$script:RealInputRefusal = 'real input is only allowed in a benchmark run (inside the benchmark Sandbox, or with WINAPP_BENCH_REAL_INPUT=1 set by a box run)'

function Test-RealInputAllowed {
    # Real mouse and keyboard input reaches whatever desktop it runs on, so it is allowed only inside the
    # benchmark Sandbox (user WDAGUtilityAccount) or when a box run sets WINAPP_BENCH_REAL_INPUT=1.
    param([string]$UserName = $env:USERNAME, [string]$EnvValue = $env:WINAPP_BENCH_REAL_INPUT)
    return ($UserName -ieq 'WDAGUtilityAccount') -or ($EnvValue -ceq '1')
}

function Assert-RealInputAllowed {
    if (-not (Test-RealInputAllowed)) { throw $script:RealInputRefusal }
}

function Initialize-RealInput {
    # The only real-input code in the benchmark. Each method repeats the guard, so calling the class
    # directly can't send input on a developer's desktop.
    if ('BenchRealInput' -as [type]) { return }
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Threading;
public static class BenchRealInput {
    const string Refusal = "real input is only allowed in a benchmark run (inside the benchmark Sandbox, or with WINAPP_BENCH_REAL_INPUT=1 set by a box run)";
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    const uint MOVE = 0x0001, LEFTDOWN = 0x0002, LEFTUP = 0x0004, VIRTUALDESK = 0x4000, ABSOLUTE = 0x8000, KEYUP = 0x0002;
    static void Guard() {
        bool wdag = string.Equals(Environment.UserName, "WDAGUtilityAccount", StringComparison.OrdinalIgnoreCase);
        bool box = Environment.GetEnvironmentVariable("WINAPP_BENCH_REAL_INPUT") == "1";
        if (!wdag && !box) throw new InvalidOperationException(Refusal);
    }
    public static void MoveTo(int x, int y) {
        Guard();
        // Absolute coordinates are 0..65535 across the virtual screen (all monitors).
        int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77), vw = Math.Max(1, GetSystemMetrics(78) - 1), vh = Math.Max(1, GetSystemMetrics(79) - 1);
        uint ax = (uint)Math.Round((x - vx) * 65535.0 / vw), ay = (uint)Math.Round((y - vy) * 65535.0 / vh);
        mouse_event(MOVE | ABSOLUTE | VIRTUALDESK, ax, ay, 0, UIntPtr.Zero);
    }
    public static void SetCursor(int x, int y) { Guard(); SetCursorPos(x, y); }
    public static void Down() { Guard(); mouse_event(LEFTDOWN, 0, 0, 0, UIntPtr.Zero); }
    public static void Up() { Guard(); mouse_event(LEFTUP, 0, 0, 0, UIntPtr.Zero); }
    static void Delays(params int[] ms) {
        foreach (int d in ms) if (d < 0) throw new ArgumentOutOfRangeException("delay", d, "Delays must be 0 or more milliseconds.");
    }
    public static void Click(int x, int y) { Guard(); Click(x, y, 50, 50, false); }
    public static void Click(int x, int y, int moveDelayMs, int holdMs) { Guard(); Click(x, y, moveDelayMs, holdMs, false); }
    public static void Click(int x, int y, int moveDelayMs, int holdMs, bool absolute) {
        Guard(); Delays(moveDelayMs, holdMs);
        if (absolute) MoveTo(x, y); else SetCursor(x, y);
        Thread.Sleep(moveDelayMs); Down(); Thread.Sleep(holdMs); Up();
    }
    public static void DoubleClick(int x, int y) { Guard(); DoubleClick(x, y, 50, 50, 80, false); }
    public static void DoubleClick(int x, int y, int moveDelayMs, int holdMs, int gapMs) { Guard(); DoubleClick(x, y, moveDelayMs, holdMs, gapMs, false); }
    public static void DoubleClick(int x, int y, int moveDelayMs, int holdMs, int gapMs, bool absolute) {
        Guard(); Delays(moveDelayMs, holdMs, gapMs);
        Click(x, y, moveDelayMs, holdMs, absolute); Thread.Sleep(gapMs); Down(); Thread.Sleep(holdMs); Up();
    }
    public static void Drag(int x0, int y0, int x1, int y1, int steps) { Guard(); Drag(x0, y0, x1, y1, steps, 50, 80, 15, 80); }
    public static void Drag(int x0, int y0, int x1, int y1, int steps, int downDelayMs, int holdBeforeMoveMs, int stepDelayMs, int upDelayMs) {
        Guard(); Delays(downDelayMs, holdBeforeMoveMs, stepDelayMs, upDelayMs);
        if (steps < 1) steps = 1;
        MoveTo(x0, y0); Thread.Sleep(downDelayMs); Down(); Thread.Sleep(holdBeforeMoveMs);
        for (int i = 1; i <= steps; i++) { MoveTo(x0 + (x1 - x0) * i / steps, y0 + (y1 - y0) * i / steps); Thread.Sleep(stepDelayMs); }
        Thread.Sleep(upDelayMs); Up();
    }
    public static void KeyPress(int vk) { Guard(); KeyPress(vk, 30); }
    public static void KeyPress(int vk, int holdMs) {
        Guard(); Delays(holdMs);
        keybd_event((byte)vk, 0, 0, UIntPtr.Zero); Thread.Sleep(holdMs); keybd_event((byte)vk, 0, KEYUP, UIntPtr.Zero);
    }
}
'@
}

function Set-RealCursorPosition {
    param([Parameter(Mandatory)][int]$X, [Parameter(Mandatory)][int]$Y, [switch]$Absolute)
    Assert-RealInputAllowed
    Initialize-RealInput
    if ($Absolute) { [BenchRealInput]::MoveTo($X, $Y) } else { [BenchRealInput]::SetCursor($X, $Y) }
}

function Invoke-RealMouseClick {
    param(
        [Parameter(Mandatory)][int]$X, [Parameter(Mandatory)][int]$Y, [switch]$Double, [switch]$Absolute,
        [ValidateRange(0, 10000)][int]$MoveDelayMs = 50, [ValidateRange(0, 10000)][int]$HoldMs = 50, [ValidateRange(0, 10000)][int]$DoubleClickGapMs = 80
    )
    # -HoldMs applies to each click of a double click; -DoubleClickGapMs is the pause between them.
    # -Absolute moves with an absolute mouse_event over the virtual screen instead of SetCursorPos.
    Assert-RealInputAllowed
    Initialize-RealInput
    if ($Double) { [BenchRealInput]::DoubleClick($X, $Y, $MoveDelayMs, $HoldMs, $DoubleClickGapMs, [bool]$Absolute) } else { [BenchRealInput]::Click($X, $Y, $MoveDelayMs, $HoldMs, [bool]$Absolute) }
}

function Invoke-RealDrag {
    # Move to the start, pause -DownDelayMs, press, pause -HoldBeforeMoveMs, move in -Steps steps with
    # -StepDelayMs after each, pause -UpDelayMs, release.
    param(
        [Parameter(Mandatory)][int]$FromX, [Parameter(Mandatory)][int]$FromY, [Parameter(Mandatory)][int]$ToX, [Parameter(Mandatory)][int]$ToY, [int]$Steps = 20,
        [ValidateRange(0, 10000)][int]$DownDelayMs = 50, [ValidateRange(0, 10000)][int]$HoldBeforeMoveMs = 80,
        [ValidateRange(0, 10000)][int]$StepDelayMs = 15, [ValidateRange(0, 10000)][int]$UpDelayMs = 80
    )
    Assert-RealInputAllowed
    Initialize-RealInput
    [BenchRealInput]::Drag($FromX, $FromY, $ToX, $ToY, $Steps, $DownDelayMs, $HoldBeforeMoveMs, $StepDelayMs, $UpDelayMs)
}

function Send-RealKeyPress {
    param([Parameter(Mandatory)][int]$VirtualKey, [ValidateRange(0, 10000)][int]$HoldMs = 30)
    Assert-RealInputAllowed
    Initialize-RealInput
    [BenchRealInput]::KeyPress($VirtualKey, $HoldMs)
}

#endregion

function Invoke-RealClick {
    <#
      Clicks the center of an element with real mouse input, the way a user does: the click reaches whatever is on
      top at that point, so a transparent element over a button takes it. The app's window is raised above other
      programs' windows first. Returns $false when the element has no usable bounds. A checker must confirm that clicks
      are delivered at all (click a control nothing covers) before it reads a missed click as the app's fault.
    #>
    param([Parameter(Mandatory)]$Element)
    Assert-RealInputAllowed
    Initialize-Uia
    Initialize-RealInput
    $e = if ($Element -is [System.Windows.Automation.AutomationElement]) { $Element } else { $Element.Element }
    $top = Get-UiaTopWindowHandle -Element $e
    $raised = Set-WindowAbove -Hwnd $top
    try {
        if ($raised) { Start-Sleep -Milliseconds 300 }
        $r = $e.Current.BoundingRectangle
        if ($r.IsEmpty -or $r.Width -lt 1 -or $r.Height -lt 1) { return $false }
        [BenchRealInput]::Click([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2))
        Start-Sleep -Milliseconds 300
        return $true
    }
    finally { if ($raised) { [void](Set-WindowAbove -Hwnd $top -Above $false) } }
}

function Get-ScreenAreaHash {
    # A hash of what the screen shows in a rectangle (screen pixels), to tell whether that area was redrawn.
    # $null when it can't be captured.
    param([Parameter(Mandatory)]$Rect, [int]$Margin = 2)
    if (-not $Rect -or $Rect.IsEmpty -or $Rect.Width -lt 1 -or $Rect.Height -lt 1) { return $null }
    Add-Type -AssemblyName System.Drawing
    $x = [int][Math]::Floor($Rect.X) - $Margin; $y = [int][Math]::Floor($Rect.Y) - $Margin
    $w = [int][Math]::Ceiling($Rect.Width) + 2 * $Margin; $h = [int][Math]::Ceiling($Rect.Height) + 2 * $Margin
    try {
        $bmp = [System.Drawing.Bitmap]::new($w, $h)
        try {
            $g = [System.Drawing.Graphics]::FromImage($bmp)
            try { $g.CopyFromScreen($x, $y, 0, 0, $bmp.Size) } finally { $g.Dispose() }
            return Get-BitmapHash $bmp
        }
        finally { $bmp.Dispose() }
    }
    catch { return $null }
}

function Get-WindowAreaPrintHash {
    # Like Get-ScreenAreaHash, but asks the window to render itself (PrintWindow, full content), so it doesn't
    # depend on the Sandbox client drawing the screen. $null when it can't be captured.
    param([Parameter(Mandatory)][IntPtr]$Hwnd, [Parameter(Mandatory)]$Rect)
    if ($Hwnd -eq [IntPtr]::Zero -or -not $Rect -or $Rect.IsEmpty -or $Rect.Width -lt 1 -or $Rect.Height -lt 1) { return $null }
    Add-Type -AssemblyName System.Drawing
    if (-not ('BenchPrint' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class BenchPrint {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);
}
'@
    }
    $wr = [BenchPrint+RECT]::new()
    if (-not [BenchPrint]::GetWindowRect($Hwnd, [ref]$wr)) { return $null }
    $w = $wr.Right - $wr.Left; $h = $wr.Bottom - $wr.Top
    if ($w -lt 1 -or $h -lt 1) { return $null }
    try {
        $bmp = [System.Drawing.Bitmap]::new($w, $h)
        try {
            $g = [System.Drawing.Graphics]::FromImage($bmp)
            $hdc = $g.GetHdc()
            try { $ok = [BenchPrint]::PrintWindow($Hwnd, $hdc, 2) } finally { $g.ReleaseHdc($hdc); $g.Dispose() }
            if (-not $ok) { return $null }
            $x = [Math]::Max(0, [int][Math]::Floor($Rect.X) - $wr.Left); $y = [Math]::Max(0, [int][Math]::Floor($Rect.Y) - $wr.Top)
            $cw = [Math]::Min($w - $x, [int][Math]::Ceiling($Rect.Width)); $ch = [Math]::Min($h - $y, [int][Math]::Ceiling($Rect.Height))
            if ($cw -lt 1 -or $ch -lt 1) { return $null }
            $crop = $bmp.Clone([System.Drawing.Rectangle]::new($x, $y, $cw, $ch), [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
            try { return Get-BitmapHash $crop } finally { $crop.Dispose() }
        }
        finally { $bmp.Dispose() }
    }
    catch { return $null }
}

function Get-BitmapHash {
    param([Parameter(Mandatory)][System.Drawing.Bitmap]$Bitmap)
    $rect = [System.Drawing.Rectangle]::new(0, 0, $Bitmap.Width, $Bitmap.Height)
    $data = $Bitmap.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    try {
        $bytes = [byte[]]::new([Math]::Abs($data.Stride) * $Bitmap.Height)
        [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $bytes, 0, $bytes.Length)
        return [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($bytes))
    }
    finally { $Bitmap.UnlockBits($data) }
}

#endregion

Export-ModuleMember -Function *

Set-StrictMode -Version Latest

# Helpers for WinUI scenarios: build an app in the workspace, start it, and read or drive its UI through
# UI Automation patterns (no synthetic mouse or keyboard input, which the minimized Sandbox client can't
# deliver reliably). Checkers and setup scripts import it next to TaskCheck.psm1:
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
    # and a detail string. An app that exits first reports its exit code.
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
    while ((Get-Date) -lt $deadline) {
        if ($p.HasExited) { return [pscustomobject]@{ Process = $null; Hwnd = [IntPtr]::Zero; Detail = "the app exited with code 0x$('{0:X8}' -f $p.ExitCode) before showing a window" } }
        $p.Refresh()
        if ($p.MainWindowHandle -ne [IntPtr]::Zero) { return [pscustomobject]@{ Process = $p; Hwnd = $p.MainWindowHandle; Detail = "window shown after $([int]($TimeoutSeconds - ($deadline - (Get-Date)).TotalSeconds)) s" } }
        Start-Sleep -Milliseconds 500
    }
    try { $p.Kill($true) } catch { }
    return [pscustomobject]@{ Process = $null; Hwnd = [IntPtr]::Zero; Detail = "no window within $TimeoutSeconds s" }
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

function Get-UiaWindows {
    # Top-level UI Automation windows of a process (the main window and any separate popup windows).
    param([Parameter(Mandatory)][int]$ProcessId)
    Initialize-Uia
    $cond = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $ProcessId)
    return @([System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $cond))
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

function Test-UiaHit {
    # Hit-tests the center of an element: $true when the element there is this one or inside it, so it
    # is on screen and nothing covers it.
    param([Parameter(Mandatory)]$Element)
    Initialize-Uia
    $e = if ($Element -is [System.Windows.Automation.AutomationElement]) { $Element } else { $Element.Element }
    $r = $e.Current.BoundingRectangle
    if ($r.IsEmpty -or $r.Width -lt 1 -or $r.Height -lt 1) { return $false }
    $pt = [System.Windows.Point]::new($r.X + $r.Width / 2, $r.Y + $r.Height / 2)
    try { $hit = [System.Windows.Automation.AutomationElement]::FromPoint($pt) } catch { return $false }
    $walker = [System.Windows.Automation.TreeWalker]::RawViewWalker
    $target = $e.GetRuntimeId() -join '.'
    for ($i = 0; $hit -and $i -lt 50; $i++) {
        if (($hit.GetRuntimeId() -join '.') -eq $target) { return $true }
        $hit = $walker.GetParent($hit)
    }
    return $false
}

#endregion

Export-ModuleMember -Function *

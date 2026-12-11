// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Runtime.InteropServices;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;

namespace Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;

internal sealed record UiDiagnosticScrollState(double Percent, double ViewSizePercent, double WindowWidth, double WindowHeight, uint Dpi);

internal sealed partial class UiAutomationService
{
    internal UiDiagnosticScrollState ReadDiagnosticScroll(UiTarget target, UiElement element)
    {
        var source = GetAutomationElement(target, element, ct: CancellationToken.None)
            ?? throw new InvalidOperationException("scroll_container_unavailable");
        bool Flag(UIA_PROPERTY_ID property)
        {
            using var value = source.GetCurrentPropertyValueEx(property, true);
            if (value.VarType != VarEnum.VT_BOOL) { throw new InvalidOperationException("scroll_state_unavailable"); }
            return value.As<bool>();
        }
        if (source.get_CurrentProcessId() != target.ProcessId
            || !Flag(UIA_PROPERTY_ID.UIA_IsEnabledPropertyId) || Flag(UIA_PROPERTY_ID.UIA_IsOffscreenPropertyId))
        {
            throw new InvalidOperationException("scroll_container_unavailable");
        }
        // Use this element's own pattern; the public scroll command can instead find an ancestor.
        var pattern = (IUIAutomationScrollPattern)source.GetCurrentPattern(UIA_PATTERN_ID.UIA_ScrollPatternId);
        if (!(bool)pattern.get_CurrentVerticallyScrollable()) { throw new InvalidOperationException("direct_scroll_pattern_unavailable"); }
        // Provider element bounds can include changing scrollbar/focus visuals, not the viewport.
        if (!global::Windows.Win32.PInvoke.GetWindowRect(new HWND((nint)target.WindowHandle), out var bounds))
        {
            throw new InvalidOperationException("scroll_state_unavailable");
        }
        return new(pattern.get_CurrentVerticalScrollPercent(), pattern.get_CurrentVerticalViewSize(),
            (double)bounds.right - bounds.left, (double)bounds.bottom - bounds.top,
            DiagnosticWindowDpi((nint)target.WindowHandle));
    }

    internal void SetDiagnosticScroll(UiTarget target, UiElement element, double percent)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(percent);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percent, 100);
        if (!double.IsFinite(percent)) { throw new ArgumentOutOfRangeException(nameof(percent)); }
        var source = GetAutomationElement(target, element, ct: CancellationToken.None)
            ?? throw new InvalidOperationException("scroll_container_unavailable");
        var pattern = (IUIAutomationScrollPattern)source.GetCurrentPattern(UIA_PATTERN_ID.UIA_ScrollPatternId);
        pattern.SetScrollPercent(-1, percent);
    }
}

// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Globalization;
using System.Runtime.InteropServices;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;

namespace Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;

internal sealed record UiDiagnosticScrollState(double Percent, double ViewSizePercent, double WindowWidth, double WindowHeight, uint Dpi);

internal sealed partial class UiAutomationService
{
    internal UiElement FindDiagnosticScrollContainer(UiTarget target, string runtimeId)
    {
        if (!target.IsExplicitWindow || target.WindowHandle == 0 || target.ProcessId <= 0)
        {
            throw new InvalidOperationException("explicit_scroll_target_required");
        }
        var root = s_elementFromHandle(this, (nint)target.WindowHandle)
            ?? throw new InvalidOperationException("scroll_root_unavailable");
        var rootId = DiagnosticRuntimeId(root);
        if (rootId is null || root.get_CurrentProcessId() != target.ProcessId
            || (nint)root.get_CurrentNativeWindowHandle() != (nint)target.WindowHandle)
        {
            throw new InvalidOperationException("scroll_root_unverified");
        }
        var walker = s_getRawViewWalker(this);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        IUIAutomationElement? match = null;
        var count = 0;
        Visit(root, 0);
        var current = s_elementFromHandle(this, (nint)target.WindowHandle);
        if (current is null || DiagnosticRuntimeId(current) != rootId
            || current.get_CurrentProcessId() != target.ProcessId
            || (nint)current.get_CurrentNativeWindowHandle() != (nint)target.WindowHandle)
        {
            throw new InvalidOperationException("scroll_root_changed");
        }
        return match is null ? throw new InvalidOperationException("scroll_container_missing")
            : new UiElement { Context = new(match), RequiresCurrentIdentity = true };

        void Visit(IUIAutomationElement source, int depth)
        {
            if (++count > 2000 || depth > 30) { throw new InvalidOperationException("scroll_collection_limit"); }
            if (source.get_CurrentProcessId() != target.ProcessId)
            {
                return;
            }
            var handle = source.get_CurrentNativeWindowHandle();
            if (!handle.IsNull && (nint)global::Windows.Win32.PInvoke.GetAncestor(handle,
                global::Windows.Win32.UI.WindowsAndMessaging.GET_ANCESTOR_FLAGS.GA_ROOT) != (nint)target.WindowHandle)
            {
                // WinUI can project a separate popup into RawView. Do not enter that window.
                return;
            }
            var identity = DiagnosticRuntimeId(source);
            if (identity is not null && !visited.Add(identity))
            {
                if (identity == runtimeId) { throw new InvalidOperationException("scroll_identity_ambiguous"); }
                return;
            }
            if (identity == runtimeId) { match = source; }
            for (var child = walker.GetFirstChildElement(source); child is not null; child = walker.GetNextSiblingElement(child))
            {
                Visit(child, depth + 1);
            }
        }
    }

    internal UiDiagnosticScrollState ReadDiagnosticScroll(UiTarget target, UiElement element, bool horizontal = false)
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
        if (!(horizontal ? (bool)pattern.get_CurrentHorizontallyScrollable() : (bool)pattern.get_CurrentVerticallyScrollable()))
        {
            throw new InvalidOperationException("direct_scroll_pattern_unavailable");
        }
        // Provider element bounds can include changing scrollbar/focus visuals, not the viewport.
        if (!global::Windows.Win32.PInvoke.GetWindowRect(new HWND((nint)target.WindowHandle), out var bounds))
        {
            throw new InvalidOperationException("scroll_state_unavailable");
        }
        return new(horizontal ? pattern.get_CurrentHorizontalScrollPercent() : pattern.get_CurrentVerticalScrollPercent(),
            horizontal ? pattern.get_CurrentHorizontalViewSize() : pattern.get_CurrentVerticalViewSize(),
            (double)bounds.right - bounds.left, (double)bounds.bottom - bounds.top,
            DiagnosticWindowDpi((nint)target.WindowHandle));
    }

    internal void SetDiagnosticScroll(UiTarget target, UiElement element, double percent, bool horizontal = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(percent);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percent, 100);
        if (!double.IsFinite(percent)) { throw new ArgumentOutOfRangeException(nameof(percent)); }
        var source = GetAutomationElement(target, element, ct: CancellationToken.None)
            ?? throw new InvalidOperationException("scroll_container_unavailable");
        var pattern = (IUIAutomationScrollPattern)source.GetCurrentPattern(UIA_PATTERN_ID.UIA_ScrollPatternId);
        pattern.SetScrollPercent(horizontal ? percent : -1, horizontal ? -1 : percent);
    }

    internal static unsafe string? DiagnosticRuntimeId(IUIAutomationElement element)
    {
        var runtimeId = element.GetRuntimeId();
        try
        {
            if (runtimeId == null || runtimeId->cDims != 1 || runtimeId->rgsabound[0].cElements is 0 or > 64
                || runtimeId->pvData is null) { return null; }
            var parts = new List<string>();
            var data = (int*)runtimeId->pvData;
            for (var index = 0; index < runtimeId->rgsabound[0].cElements; index++)
            {
                parts.Add(unchecked((uint)data[index]).ToString("X", CultureInfo.InvariantCulture));
            }
            return "[" + string.Join(',', parts) + "]";
        }
        finally
        {
            if (runtimeId != null) { _ = SafeArrayDestroy(runtimeId); }
        }
    }

    [LibraryImport("user32.dll", EntryPoint = "GetDpiForWindow")]
    private static partial uint DiagnosticWindowDpi(nint window);
}

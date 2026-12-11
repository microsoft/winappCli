// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;

namespace Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;

internal sealed partial class UiAutomationService
{
    internal UiDiagnosticSnapshot CollectDiagnostics(long windowHandle, int processId, CancellationToken cancellationToken)
    {
        var sampled = DateTime.UtcNow;
        var clock = Stopwatch.StartNew();
        var elements = new List<UiDiagnosticElement>();
        var failures = 0;
        var limited = false;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var root = _automation.ElementFromHandle(new HWND((nint)windowHandle));
        var rootId = DiagnosticRuntimeId(root);
        var dpi = DiagnosticWindowDpi((nint)windowHandle);
        if (rootId is null || root.get_CurrentProcessId() != processId
            || (nint)root.get_CurrentNativeWindowHandle() != (nint)windowHandle)
        {
            return UiDiagnosticSnapshot.Unavailable("root_unverified");
        }
        var walker = _automation.get_RawViewWalker();

        T? Read<T>(Func<T> read) where T : struct
        {
            try { return read(); }
            catch (Exception ex) when (ex is COMException or InvalidCastException)
            {
                failures++;
                return null;
            }
        }

        bool? Flag(IUIAutomationElement element, UIA_PROPERTY_ID property) => Read(() =>
        {
            using var value = element.GetCurrentPropertyValueEx(property, true);
            if (value.VarType != VarEnum.VT_BOOL) { throw new InvalidCastException(); }
            return value.As<bool>();
        });

        bool Visit(IUIAutomationElement element, int? parentId, int depth, string? contentOmission, bool insideNamedControl)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (elements.Count >= 2000 || depth > 30 || clock.Elapsed > TimeSpan.FromSeconds(8))
            {
                limited = true;
                return false;
            }
            try
            {
                if (element.get_CurrentProcessId() != processId) { return false; }
                var hwnd = element.get_CurrentNativeWindowHandle();
                if (!hwnd.IsNull && (nint)global::Windows.Win32.PInvoke.GetAncestor(hwnd,
                    global::Windows.Win32.UI.WindowsAndMessaging.GET_ANCESTOR_FLAGS.GA_ROOT) != (nint)windowHandle)
                {
                    return false;
                }
                var runtimeId = DiagnosticRuntimeId(element);
                if (runtimeId is null) { failures++; return false; }
                if (!visited.Add(runtimeId))
                {
                    for (var index = 0; index < elements.Count; index++)
                    {
                        if (elements[index].RuntimeId == runtimeId)
                        {
                            var duplicate = elements[index];
                            elements[index] = duplicate with
                            {
                                RuntimeId = null,
                                AccessibleName = duplicate.AccessibleName is { } name
                                    ? UiDiagnosticText.Unavailable(name.Source, "identity_ambiguous") : null,
                                TextContent = duplicate.TextContent is { } text
                                    ? UiDiagnosticText.Unavailable(text.Source, "identity_ambiguous") : null,
                            };
                        }
                    }
                    failures++;
                    return false;
                }
                var type = GetControlTypeName(element.get_CurrentControlType());
                var collectName = type is "Button" or "ListItem" or "Hyperlink";
                var rect = Read(element.get_CurrentBoundingRectangle);
                var bounds = rect is { } r
                    ? new UiDiagnosticBounds(r.left, r.top, (double)r.right - r.left, (double)r.bottom - r.top) : null;
                var password = Flag(element, UIA_PROPERTY_ID.UIA_IsPasswordPropertyId);
                var id = elements.Count + 1;
                elements.Add(new(id, parentId, runtimeId, type, bounds,
                    Flag(element, UIA_PROPERTY_ID.UIA_IsEnabledPropertyId),
                    Flag(element, UIA_PROPERTY_ID.UIA_IsOffscreenPropertyId),
                    Flag(element, UIA_PROPERTY_ID.UIA_IsKeyboardFocusablePropertyId), password,
                    Flag(element, UIA_PROPERTY_ID.UIA_IsInvokePatternAvailablePropertyId)));
                contentOmission ??= password == true ? "sensitive_content"
                    : type is "Edit" or "Document" ? "editable_or_document_content" : null;
                if (collectName && password != false) { contentOmission ??= "privacy_unknown"; }
                var complete = true;
                for (var child = walker.GetFirstChildElement(element); child is not null; child = walker.GetNextSiblingElement(child))
                {
                    if (!Visit(child, id, depth + 1, contentOmission, insideNamedControl || collectName)) { complete = false; }
                    if (limited) { break; }
                }
                elements[id - 1] = elements[id - 1] with { SubtreeComplete = complete };
                if (collectName || (type == "Text" && insideNamedControl))
                {
                    var omission = contentOmission;
                    omission ??= !complete ? "subtree_incomplete"
                        : elements.Skip(id).Any(child => child.IsPassword == true || child.ControlType is "Edit" or "Document")
                            ? "sensitive_or_editable_descendant" : null;
                    var text = CollectText(element, elements[id - 1],
                        collectName ? "UIA.Name" : "UIA.TextPattern", omission);
                    elements[id - 1] = collectName
                        ? elements[id - 1] with { AccessibleName = text }
                        : elements[id - 1] with { TextContent = text };
                }
                return complete;
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException)
            {
                failures++;
                return false;
            }
        }

        UiDiagnosticText CollectText(IUIAutomationElement source, UiDiagnosticElement metadata, string kind, string? omission)
        {
            omission ??= metadata.IsPassword != false ? "privacy_unknown"
                : metadata.Offscreen != false ? metadata.Offscreen == true ? "offscreen" : "visibility_unknown"
                : metadata.Bounds is not { IsPositive: true } ? "bounds_unavailable" : null;
            if (omission is not null) { return UiDiagnosticText.Omitted(kind, omission); }
            try
            {
                string text;
                Func<string> reread;
                IUIAutomationTextRange? range = null;
                if (kind == "UIA.Name")
                {
                    reread = () => GetBstr(source.get_CurrentName);
                }
                else
                {
                    if (Flag(source, UIA_PROPERTY_ID.UIA_IsTextPatternAvailablePropertyId) != true)
                    {
                        return UiDiagnosticText.Unavailable(kind, "text_pattern_unavailable");
                    }
                    var pattern = (IUIAutomationTextPattern)source.GetCurrentPattern(UIA_PATTERN_ID.UIA_TextPatternId);
                    range = pattern.get_DocumentRange();
                    using var hidden = range.GetAttributeValue(UIA_TEXTATTRIBUTE_ID.UIA_IsHiddenAttributeId);
                    if (hidden.VarType != VarEnum.VT_BOOL || hidden.As<bool>())
                    {
                        return UiDiagnosticText.Omitted(kind, "hidden_or_unknown_text");
                    }
                    reread = () => GetBstr(() => range.GetText(257));
                }
                text = reread();
                if (Flag(source, UIA_PROPERTY_ID.UIA_IsPasswordPropertyId) != false
                    || Flag(source, UIA_PROPERTY_ID.UIA_IsOffscreenPropertyId) != false
                    || DiagnosticRuntimeId(source) != metadata.RuntimeId || reread() != text)
                {
                    return UiDiagnosticText.Unavailable(kind, "element_changed");
                }
                if (range is not null)
                {
                    using var hidden = range.GetAttributeValue(UIA_TEXTATTRIBUTE_ID.UIA_IsHiddenAttributeId);
                    if (hidden.VarType != VarEnum.VT_BOOL || hidden.As<bool>())
                    {
                        return UiDiagnosticText.Unavailable(kind, "element_changed");
                    }
                }
                return UiDiagnosticText.Capture(kind, text);
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
            {
                failures++;
                return UiDiagnosticText.Unavailable(kind, "provider_read_failed");
            }
        }

        var complete = Visit(root, null, 0, null, false);
        var current = _automation.ElementFromHandle(new HWND((nint)windowHandle));
        if (DiagnosticRuntimeId(current) != rootId || current.get_CurrentProcessId() != processId
            || (nint)current.get_CurrentNativeWindowHandle() != (nint)windowHandle
            || DiagnosticWindowDpi((nint)windowHandle) != dpi)
        {
            return UiDiagnosticSnapshot.Unavailable("target_changed");
        }
        return new(complete && failures == 0 ? "available" : "partial",
            limited ? "collection_limit" : complete && failures == 0 ? null : "provider_data_unavailable",
            sampled, dpi, failures, elements);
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

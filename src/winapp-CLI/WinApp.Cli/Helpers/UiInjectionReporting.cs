// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.Extensions.Logging;
using Windows.Win32.UI.WindowsAndMessaging;

namespace WinApp.Cli.Helpers;

/// <summary>
/// CLI presentation for the UI Automation library's pre-injection guards. The library decides
/// whether a gesture may proceed; these helpers turn that decision into the CLI's text and
/// <c>--json</c> error output.
/// </summary>
internal static class UiInjectionReporting
{
    /// <remarks>
    /// Process-global seams, like <see cref="UiErrors.s_isWindowMinimized"/>: the defaults read live
    /// top-level windows, and tests replace them.
    /// </remarks>
    internal static Func<long, bool> s_isWindowDisabled = hwnd =>
        Root(hwnd) is { IsNull: false } root && !Windows.Win32.PInvoke.IsWindowEnabled(root);

    /// <summary>The top-level window that would receive input at the point instead of the target's, or 0.</summary>
    internal static Func<long, PointerPoint, long> s_getCoveringWindow = (hwnd, point) =>
    {
        var target = Root(hwnd);
        var atPoint = Root(Windows.Win32.PInvoke.WindowFromPoint(new System.Drawing.Point(point.X, point.Y)));
        return target.IsNull || atPoint.IsNull || IsWindowOrItsPopup(atPoint, target) ? 0 : (long)(nint)atPoint;
    };

    /// <summary>
    /// Whether the window is the target or a menu or dropdown it opened. WinForms and WPF report open menu items
    /// as part of the main window, but draw them in a separate owned window. A title bar means a dialog instead.
    /// </summary>
    internal static bool IsWindowOrItsPopup(nint windowHandle, nint target)
    {
        const int MaxNestedMenus = 8;
        var window = new Windows.Win32.Foundation.HWND(windowHandle);
        for (var i = 0; i <= MaxNestedMenus && !window.IsNull; i++)
        {
            if (window == target)
            {
                return true;
            }

            var style = (WINDOW_STYLE)Windows.Win32.PInvoke.GetWindowLong(window, WINDOW_LONG_PTR_INDEX.GWL_STYLE);
            if ((style & WINDOW_STYLE.WS_CAPTION) == WINDOW_STYLE.WS_CAPTION)
            {
                return false;
            }

            var owner = Windows.Win32.PInvoke.GetWindow(window, GET_WINDOW_CMD.GW_OWNER);
            if (owner.IsNull)
            {
                // Dropdowns in Electron 44 and older have no owner, only these styles.
                const WINDOW_EX_STYLE Dropdown = WINDOW_EX_STYLE.WS_EX_TOOLWINDOW | WINDOW_EX_STYLE.WS_EX_NOACTIVATE;
                var exStyle = (WINDOW_EX_STYLE)Windows.Win32.PInvoke.GetWindowLong(window, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
                return (exStyle & Dropdown) == Dropdown && ProcessId(window) == ProcessId(new(target));
            }

            window = owner;
        }

        return false;
    }

    private static unsafe uint ProcessId(Windows.Win32.Foundation.HWND window)
    {
        uint processId = 0;
        _ = Windows.Win32.PInvoke.GetWindowThreadProcessId(window, &processId);
        return processId;
    }

    private static Windows.Win32.Foundation.HWND Root(long hwnd) =>
        Windows.Win32.PInvoke.GetAncestor(
            new Windows.Win32.Foundation.HWND((nint)hwnd), GET_ANCESTOR_FLAGS.GA_ROOT);

    /// <summary>
    /// Verifies that input meant for a named element would reach its window: the window accepts input, and no
    /// other window is over <paramref name="point"/>. The foreground check can't see either problem. Explicit
    /// <c>x,y</c> points name no element, so callers skip this for them.
    /// </summary>
    /// <param name="point">Where pointer input goes, or <see langword="null"/> for keyboard input.</param>
    public static bool TryEnsureReachable(
        long targetHwnd, PointerPoint? point, ILogger logger, bool json, string action, TextWriter? errorOut = null)
    {
        string message;
        if (s_isWindowDisabled(targetHwnd))
        {
            message = $"Target window HWND {targetHwnd} is not accepting input, usually because the app has a dialog open. " +
                $"No {action} input was sent. Run '{UiCommandAdvice.Command("list-windows -a <app>")}' to find the dialog, " +
                "respond to it with -w <hwnd>, then retry.";
        }
        else if (point is { } p && s_getCoveringWindow(targetHwnd, p) is var covering and not 0)
        {
            message = $"Another window (HWND {covering}) is over the target at ({p.X},{p.Y}) and would get the input. " +
                $"No {action} input was sent. Move or close that window, then retry.";
        }
        else
        {
            return true;
        }

        logger.LogError("{Symbol} {Message}", UiSymbols.Error, message);
        UiJsonError.Emit(json, UiJsonError.CodeForegroundNotTarget, message, errorOut: errorOut);
        return false;
    }

    /// <summary>
    /// Verifies the target window is in the foreground before an OS-wide input injection and emits the
    /// appropriate error when it isn't. Returns <see langword="true"/> to proceed,
    /// <see langword="false"/> to abort. A <paramref name="targetHwnd"/> of 0 means there is no window
    /// to verify against (e.g. a bare coordinate target) and is allowed through. Distinguishes a
    /// locked / secure desktop (<c>no_interactive_desktop</c>) from another window holding the
    /// foreground (<c>foreground_not_target</c>), so callers never report the misleading "target may be
    /// elevated" cause for a simply-locked session. A minimized target is refused too, except for "focus".
    /// </summary>
    /// <param name="action">Verb used in the message, e.g. "click", "drag", "scroll --wheel".</param>
    /// <param name="dropHwnd">Window a drag ends on, or 0. It only has to not be minimized.</param>
    public static bool TryEnsureForeground(
        this IForegroundGuard guard, long targetHwnd, ILogger logger, bool json, string action,
        TextWriter? errorOut = null, string? gate = null, string? requestDetails = null, long dropHwnd = 0)
    {
        ForegroundCheckSnapshot? snapshot = null;
        var outcome = gate is null
            ? guard.CheckForeground(targetHwnd)
            : guard.CheckForeground(targetHwnd, out snapshot);

        // A minimized window can hold the foreground, but its elements report off-screen coordinates, so
        // input would land on whatever is at the screen edge. ui focus restores the window itself.
        var minimizedHwnd = UiErrors.s_isWindowMinimized(targetHwnd) ? targetHwnd : dropHwnd;
        var minimized = action != "focus" && UiErrors.s_isWindowMinimized(minimizedHwnd);
        var details = gate is not null && outcome != ForegroundCheck.Proceed
            ? FormatForegroundDetails(gate, requestDetails, snapshot)
            : null;
        if (details is not null && !json)
        {
            logger.LogDebug("{ForegroundDetails}", details);
        }

        switch (outcome)
        {
            case ForegroundCheck.Proceed when !minimized:
                return true;

            case ForegroundCheck.NoInteractiveDesktop when action == "focus":
                // Also happens right after switching to an app that has stopped responding.
                var noForeground = $"Windows reports no window in the foreground, so focus on HWND {targetHwnd} could not be confirmed. " +
                    "Either the app is not responding, or the session is locked or on a secure desktop. " +
                    "Check the app, unlock the session if needed, then retry.";
                logger.LogError("{Symbol} {Message}", UiSymbols.Error, noForeground);
                UiJsonError.Emit(json, UiJsonError.CodeNoInteractiveDesktop, noForeground, details: details, errorOut: errorOut);
                return false;

            case ForegroundCheck.NoInteractiveDesktop:
                logger.LogError(
                    "{Symbol} No interactive desktop is available — the session is locked or on a secure desktop. Unlock the session and retry.",
                    UiSymbols.Error);
                UiJsonError.Emit(json, UiJsonError.CodeNoInteractiveDesktop,
                    "No interactive desktop is available (session locked or on a secure desktop). Unlock the session and retry.",
                    details: details, errorOut: errorOut);
                return false;

            case ForegroundCheck.ForegroundNotTarget:
            default:
                var message = minimized
                    ? $"Target window HWND {minimizedHwnd} is minimized, so input can't reach it. No input was sent. " +
                        $"Run '{UiCommandAdvice.Command($"focus -w {minimizedHwnd}")}' to restore it, then retry."
                    : ForegroundNotTargetMessage(targetHwnd, action);
                logger.LogError("{Symbol} {Message}", UiSymbols.Error, message);
                UiJsonError.Emit(json, UiJsonError.CodeForegroundNotTarget, message,
                    details: details, errorOut: errorOut);
                return false;
        }
    }

    private static string ForegroundNotTargetMessage(long targetHwnd, string action)
    {
        if (action == "focus")
        {
            // ui focus already asked Windows to bring the window forward, so suggesting ui focus would loop.
            // This runs both after activation and after focusing the control, so name both causes.
            return $"HWND {targetHwnd} is not in the foreground, so focus could not be confirmed. " +
                "Windows can refuse to switch windows while you are using another app, or another window took over. " +
                "Click the window to bring it forward, check for a blocking dialog, then retry.";
        }

        var advice = targetHwnd == 0
            ? "Activate the intended window manually"
            : $"Run '{UiCommandAdvice.Command($"focus -w {targetHwnd}")}' to bring it forward";
        return $"Target window is not in the foreground — refusing to {action} to avoid acting on the wrong window. " +
            $"{advice}, check for a blocking dialog, then retry.";
    }

    private static string FormatForegroundDetails(string gate, string? requestDetails, ForegroundCheckSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return $"gate={gate}; guardSnapshot=unavailable; {requestDetails}";
        }

        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"gate={gate}; comparedAtUtc={snapshot.ComparedAtUtc:O}; targetHwnd={snapshot.TargetHwnd}; " +
            $"rootHwnd={snapshot.RootHwnd}; rootWasCompared={snapshot.RootWasCompared}; foregroundHwnd={snapshot.ForegroundHwnd}; " +
            $"classifiedAtUtc={snapshot.ClassifiedAtUtc:O}; classificationForegroundHwnd={snapshot.ClassificationForegroundHwnd}; " +
            $"metadataAtUtc={snapshot.MetadataAtUtc:O}; targetPid={snapshot.TargetProcessId}; rootPid={snapshot.RootProcessId}; " +
            $"foregroundPid={snapshot.ForegroundProcessId}; classificationForegroundPid={snapshot.ClassificationForegroundProcessId}; " +
            $"ownershipMetadata=queried-after-decision; {requestDetails}");
    }

    /// <summary>
    /// Returns <see langword="true"/> when the target settled (proceed with the gesture). Otherwise logs
    /// and emits the matching JSON error (<c>target_moved</c> for a vanished/animating element,
    /// <c>zero_size_element</c> for a collapsed one) and returns <see langword="false"/> so the caller
    /// aborts with a non-zero exit — converting the old "silent miss reported as success" into a clear,
    /// machine-readable signal.
    /// </summary>
    public static bool TryReport(StableTarget target, ILogger logger, bool json, string selector, string action)
    {
        switch (target.Status)
        {
            case TargetStatus.Ok:
                return true;

            case TargetStatus.ZeroSize:
                logger.LogError("{Symbol} Element collapsed to zero size before the {Action} — gesture not sent.",
                    UiSymbols.Error, action);
                UiJsonError.Emit(json, UiJsonError.CodeZeroSize,
                    $"Element collapsed to zero size before the {action} — gesture not sent.", selector);
                return false;

            case TargetStatus.NotFound:
                logger.LogError(
                    "{Symbol} Element could not be re-resolved just before the {Action} — it moved or was removed. Gesture not sent (it would have hit empty space). Retry, or use a UIA-pattern verb (invoke/set-value/scroll --direction) for changing UI.",
                    UiSymbols.Error, action);
                UiJsonError.Emit(json, UiJsonError.CodeTargetMoved,
                    $"Element could not be re-resolved just before the {action} — it moved or was removed; gesture not sent.", selector);
                return false;

            case TargetStatus.Moving:
            default:
                logger.LogError(
                    "{Symbol} Element is still moving/resizing — {Action} not sent to avoid hitting empty space (the target never settled). Retry once the UI is static, or use a UIA-pattern verb (invoke/set-value/scroll --direction) which doesn't depend on screen coordinates.",
                    UiSymbols.Error, action);
                UiJsonError.Emit(json, UiJsonError.CodeTargetMoved,
                    $"Element is still moving/resizing — {action} not sent because the target never settled. Retry once static, or use a UIA-pattern verb.", selector);
                return false;
        }
    }
}

// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.Extensions.Logging;

namespace WinApp.Cli.Helpers;

/// <summary>
/// CLI presentation for the UI Automation library's pre-injection guards. The library decides
/// whether a gesture may proceed; these helpers turn that decision into the CLI's text and
/// <c>--json</c> error output.
/// </summary>
internal static class UiInjectionReporting
{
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

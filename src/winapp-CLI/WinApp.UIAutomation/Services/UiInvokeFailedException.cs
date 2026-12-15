// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

namespace Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;

/// <summary>
/// Thrown when an element supports the UIA pattern that was called, but the call failed inside the
/// app, for example because the app's Click handler threw. The call reached the app, so callers
/// must not retry another pattern or an ancestor. <see cref="Exception.HResult"/> is the HRESULT
/// the app returned.
/// </summary>
/// <remarks>
/// Internal so it isn't part of the package's public API. The CLI can't see this assembly's
/// internals (both generate their own CsWin32 types, so InternalsVisibleTo fails with CS0436),
/// so it recognizes this error by its full type name. Renaming it breaks that match.
/// </remarks>
internal sealed class UiInvokeFailedException : Exception
{
    private const int UiaElementNotEnabled = unchecked((int)0x80040200);

    /// <summary>Creates the error for a <paramref name="pattern"/> call on <paramref name="element"/> that failed in the app.</summary>
    /// <param name="element">The element whose pattern was called.</param>
    /// <param name="pattern">The pattern that was called, such as "InvokePattern".</param>
    /// <param name="innerException">The error the app returned; its HRESULT becomes this exception's HRESULT.</param>
    public UiInvokeFailedException(UiElement element, string pattern, Exception innerException)
        : base(FormatMessage(element, pattern, innerException), innerException)
    {
        Pattern = pattern;
        HResult = innerException.HResult;
    }

    /// <summary>The UIA pattern that was called, such as "InvokePattern".</summary>
    public string Pattern { get; }

    private static string FormatMessage(UiElement element, string pattern, Exception inner)
    {
        var hint = inner.HResult == UiaElementNotEnabled
            ? "The element is disabled. Wait until it is enabled, then retry."
            : "The app's handler for this action probably threw an exception. Check the app's output or debug it.";
        // NativeAOT trims .NET's own exception messages to resource keys such as
        // "Arg_InvalidOperationException", so name the exception type instead.
        var detail = inner is System.Runtime.InteropServices.COMException ? inner.Message : inner.GetType().Name;
        return $"Element {element.Selector ?? element.Id} ({element.Type}) supports {pattern}, but the app returned an error " +
            $"when it was called: HRESULT 0x{inner.HResult:X8} ({detail}). {hint}";
    }
}

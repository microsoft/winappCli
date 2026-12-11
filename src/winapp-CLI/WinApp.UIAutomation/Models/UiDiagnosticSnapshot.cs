// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

namespace Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;

internal sealed record UiDiagnosticText(string Source, string Status, string? Reason, string? Text)
{
    internal static UiDiagnosticText Capture(string source, string text) => text.Length <= 256
        ? new(source, "available", null, text)
        : new(source, "omitted", "text_limit", null);

    internal static UiDiagnosticText Omitted(string source, string reason) => new(source, "omitted", reason, null);
    internal static UiDiagnosticText Unavailable(string source, string reason) => new(source, "unavailable", reason, null);
}

internal sealed record UiDiagnosticBounds(double X, double Y, double Width, double Height)
{
    internal bool IsPositive => double.IsFinite(X) && double.IsFinite(Y)
        && double.IsFinite(Width) && double.IsFinite(Height) && Width > 0 && Height > 0;

    internal bool Contains(UiDiagnosticBounds other) => IsPositive && other.IsPositive
        && other.X >= X && other.Y >= Y
        && other.X + other.Width <= X + Width && other.Y + other.Height <= Y + Height;
}

internal sealed record UiDiagnosticElement(
    int Id, int? ParentId, string? RuntimeId, string ControlType, UiDiagnosticBounds? Bounds,
    bool? Enabled, bool? Offscreen, bool? Focusable, bool? IsPassword, bool? Invokable,
    UiDiagnosticText? AccessibleName = null, UiDiagnosticText? TextContent = null, bool SubtreeComplete = false);

internal sealed record UiDiagnosticSnapshot(
    string Status, string? Error, DateTime SampledUtc, uint Dpi, int PropertyReadFailures,
    IReadOnlyList<UiDiagnosticElement> Elements)
{
    internal static UiDiagnosticSnapshot Unavailable(string error) =>
        new("unavailable", error, DateTime.UtcNow, 0, 0, []);
}

internal static class UiDiagnosticRules
{
    internal static bool IsSmallTarget(UiDiagnosticElement element, uint dpi) =>
        dpi > 0 && element.ControlType == "Button" && element.Enabled == true
        && element.Offscreen == false && element.Invokable == true && element.Bounds is { IsPositive: true } bounds
        && (bounds.Width * 96 / dpi < 24 || bounds.Height * 96 / dpi < 24);

}

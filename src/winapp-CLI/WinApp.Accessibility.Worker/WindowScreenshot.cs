// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;

namespace WinApp.Accessibility.Worker;

internal sealed record ScreenshotMarker(int Number, int ElementId, double X, double Y, double Width, double Height);
internal sealed record ScreenshotOmission(int ElementId, string Reason);

internal sealed record WindowScreenshot(
    string Status, string? Error, DateTime? CapturedUtc, UiDiagnosticBounds? Bounds,
    int Width, int Height, byte[]? Png,
    IReadOnlyList<ScreenshotMarker> Markers, IReadOnlyList<ScreenshotOmission> UnplacedElements)
{
    internal static WindowScreenshot Unavailable(string error) =>
        new("unavailable", error, null, null, 0, 0, null, [], []);

    internal static WindowScreenshot Create(WindowScanReport report, UiDiagnosticFrame frame,
        byte[] png, UiDiagnosticSnapshot after)
    {
        if (frame.Bounds is not { IsPositive: true } || frame.Width <= 0 || frame.Height <= 0
            || frame.Bounds.Width != frame.Width || frame.Bounds.Height != frame.Height)
        {
            return Unavailable("capture_geometry_invalid");
        }
        if (report.Evidence is not { } before || after.Status is not ("available" or "partial")
            || before.Dpi != after.Dpi
            || before.Elements.SingleOrDefault(element => element.ParentId is null)?.RuntimeId is not { } rootId
            || after.Elements.SingleOrDefault(element => element.ParentId is null)?.RuntimeId != rootId)
        {
            return Unavailable("metadata_changed_or_unavailable");
        }
        if (png.Length > 8_000_000) { return Unavailable("encoded_image_too_large"); }
        var current = after.Elements.Where(element => element.RuntimeId is not null)
            .GroupBy(element => FindingProjection.IdentityKey(element.RuntimeId), StringComparer.Ordinal)
            .Where(group => group.Key is not null && group.Count() == 1)
            .ToDictionary(group => group.Key!, group => group.Single(), StringComparer.Ordinal);
        var markers = new List<ScreenshotMarker>();
        var unplaced = new List<ScreenshotOmission>();
        var ids = report.Groups.SelectMany(group => group.Findings)
            .Where(finding => finding.ElementId is not null).Select(finding => finding.ElementId!.Value)
            .Concat(report.TargetSizeObservations.Select(size => size.ElementId))
            .Distinct().Order().ToArray();
        foreach (var id in ids)
        {
            var element = before.Elements.Single(element => element.Id == id);
            var key = FindingProjection.IdentityKey(element.RuntimeId);
            string? error = null;
            if (key is null || !current.TryGetValue(key, out var fresh)) { error = "element_not_revalidated"; }
            else if (element.Bounds != fresh.Bounds || element.ControlType != fresh.ControlType
                || element.AccessibleName != fresh.AccessibleName || element.TextContent != fresh.TextContent
                || element.Enabled != fresh.Enabled
                || element.IsPassword != fresh.IsPassword || element.Offscreen != fresh.Offscreen
                || element.Invokable != fresh.Invokable)
            {
                error = "element_changed";
            }
            else if (element.Offscreen != false || element.Bounds is null || !frame.Bounds.Contains(element.Bounds))
            {
                error = "not_fully_inside_capture";
            }
            if (error is not null)
            {
                unplaced.Add(new(id, error));
                continue;
            }
            var bounds = element.Bounds!;
            markers.Add(new(markers.Count + 1, id, bounds.X - frame.Bounds.X, bounds.Y - frame.Bounds.Y,
                bounds.Width, bounds.Height));
        }
        return new(unplaced.Count > 0 ? "partial" : "available", null, frame.CapturedUtc,
            frame.Bounds, frame.Width, frame.Height, png, markers, unplaced);
    }
}

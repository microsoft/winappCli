// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Text.Json;
using WinApp.Accessibility.Worker;
using WinApp.Cli.Helpers;

namespace Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation.Tests;

[TestClass]
public sealed class AccessibilityScreenshotTests
{
    private static readonly UiDiagnosticElement Root = new(1, null, "[2A,1]", "Window",
        new(-200, 100, 200, 140), true, false, false, false, false);
    private static readonly UiDiagnosticElement Button = new(2, 1, "[2A,2]", "Button",
        new(-180, 130, 12, 12), true, false, true, false, true, UiDiagnosticText.Capture("UIA.Name", "Submit"));
    private static readonly UiDiagnosticSnapshot Evidence = new("available", null, DateTime.UnixEpoch, 96, 0, [Root, Button]);
    private static readonly UiDiagnosticFrame Frame = new(DateTime.UnixEpoch, Root.Bounds!, 200, 140, new byte[200 * 140 * 4]);
    private static readonly byte[] Png = PngImage.Encode(Frame.Pixels, Frame.Width, Frame.Height);

    private static WindowScanReport Report()
    {
        var finding = new ScanFinding("NameNotNull", "name", "fix", "tag", "[2A,2]");
        return WindowScanReport.FromEngineResults(new(123, 456, DateTime.UnixEpoch), "2.4.2",
            [new(1, [finding]), new(1, [finding])]).WithEvidence(Evidence);
    }

    [TestMethod]
    public void Arguments_RequireExplicitScreenshotOptInAndOutputDirectory()
    {
        Assert.IsFalse(WorkerCommand.ParseArguments(["--window", "123", "--output", "new-directory"]).IncludeScreenshot);
        Assert.IsTrue(WorkerCommand.ParseArguments(["--window", "123", "--include-screenshot", "--output", "new-directory"]).IncludeScreenshot);
        Assert.AreEqual("screenshot_requires_output_directory",
            Assert.ThrowsExactly<ScanException>(() => WorkerCommand.ParseArguments(["--window", "123", "--include-screenshot"])).Message);
        Assert.AreEqual("duplicate_option",
            Assert.ThrowsExactly<ScanException>(() => WorkerCommand.ParseArguments(
                ["--window", "123", "--output", "new-directory", "--include-screenshot", "--include-screenshot"])).Message);
        Assert.AreEqual("missing_option_value",
            Assert.ThrowsExactly<ScanException>(() => WorkerCommand.ParseArguments(["--window", "123", "--output"])).Message);
    }

    [TestMethod]
    public void Markers_TranslatePhysicalPixelsAndShareNumbersAcrossRepeatedFindingsAndChecks()
    {
        var report = Report();
        var screenshot = WindowScreenshot.Create(report, Frame, Png, Evidence);
        Assert.AreEqual("available", screenshot.Status);
        Assert.AreEqual(1, screenshot.Markers.Count);
        Assert.AreEqual(new ScreenshotMarker(1, 2, 20, 30, 12, 12), screenshot.Markers[0]);
        Assert.AreEqual(0, screenshot.UnplacedElements.Count);
        Assert.AreEqual(2, report.RawErrorCount);
        var reordered = Evidence with { Elements = [Root, Button with { Id = 9 }] };
        Assert.AreEqual(screenshot.Markers[0], WindowScreenshot.Create(report, Frame, Png, reordered).Markers[0]);
    }

    [TestMethod]
    [DataRow("moved", "element_changed")]
    [DataRow("changed_name", "element_changed")]
    [DataRow("removed", "element_not_revalidated")]
    [DataRow("duplicate", "element_not_revalidated")]
    [DataRow("offscreen", "not_fully_inside_capture")]
    [DataRow("clipped", "not_fully_inside_capture")]
    [DataRow("unknown_visibility", "not_fully_inside_capture")]
    public void Markers_UnreliableElementsAreNotGuessed(string scenario, string reason)
    {
        var before = scenario switch
        {
            "offscreen" => Evidence with { Elements = [Root, Button with { Offscreen = true }] },
            "unknown_visibility" => Evidence with { Elements = [Root, Button with { Offscreen = null }] },
            "clipped" => Evidence with { Elements = [Root, Button with { Bounds = new(-205, 130, 12, 12) }] },
            _ => Evidence,
        };
        var after = scenario switch
        {
            "moved" => before with { Elements = [Root, Button with { Bounds = new(-170, 130, 12, 12) }] },
            "changed_name" => before with
            {
                Elements = [Root, Button with { AccessibleName = UiDiagnosticText.Capture("UIA.Name", "Save") }],
            },
            "removed" => before with { Elements = [Root] },
            "duplicate" => before with { Elements = [Root, Button, Button with { Id = 3 }] },
            _ => before,
        };
        var screenshot = WindowScreenshot.Create(Report().WithEvidence(before), Frame, Png, after);
        Assert.AreEqual("partial", screenshot.Status);
        Assert.AreEqual(0, screenshot.Markers.Count);
        Assert.AreEqual(reason, screenshot.UnplacedElements.Single().Reason);
    }

    [TestMethod]
    public void Capture_ChangedRootDpiOrMissingMetadataDiscardsImage()
    {
        foreach (var after in new[]
        {
            Evidence with { Elements = [Root with { RuntimeId = "[2A,9]" }, Button] },
            Evidence with { Dpi = 144 },
            UiDiagnosticSnapshot.Unavailable("provider_failed"),
        })
        {
            var screenshot = WindowScreenshot.Create(Report(), Frame, Png, after);
            Assert.AreEqual("unavailable", screenshot.Status);
            Assert.IsNull(screenshot.Png);
            Assert.AreEqual(0, screenshot.Markers.Count);
        }
    }

    [TestMethod]
    public void Html_EmbedsOfflineImageAndMatchingMarkerLinks_WithoutParentLinks()
    {
        var report = Report();
        report = report with { Screenshot = WindowScreenshot.Create(report, Frame, Png, Evidence) };
        var html = ScanReportWriter.RenderHtml(report);
        Assert.Contains("data:image/png;base64," + Convert.ToBase64String(Png), html);
        Assert.Contains("viewBox=\"0 0 200 140\"", html);
        Assert.Contains("id=\"marker-1\"", html);
        Assert.Contains("href=\"#marker-1\"", html);
        Assert.Contains("<rect x=\"20\" y=\"30\" width=\"12\" height=\"12\"", html);
        Assert.Contains("</th><td>Element 1</td>", html);
        Assert.DoesNotContain("href=\"#element-1\"", html);
        Assert.Contains("may contain sensitive text", html);
        Assert.DoesNotContain("<script", html);
        var roundTrip = JsonSerializer.Deserialize<WindowScanReport>(report.ToJson(), WindowScanReport.JsonOptions)!;
        Assert.AreSequenceEqual(Png, roundTrip.Screenshot!.Png!);
        Assert.AreEqual(report.Screenshot.Markers[0], roundTrip.Screenshot.Markers[0]);
    }

    [TestMethod]
    public void Html_DefaultHasNoPixels_AndCaptureFailureKeepsDiagnostics()
    {
        var report = Report();
        var html = ScanReportWriter.RenderHtml(report);
        Assert.DoesNotContain("data:image", html);
        Assert.Contains("No screenshot was requested", html);
        html = ScanReportWriter.RenderHtml(report with { Screenshot = WindowScreenshot.Unavailable("<script>private</script>") });
        Assert.DoesNotContain("data:image", html);
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("Raw occurrences: 2", html);
    }

    [TestMethod]
    public async Task CaptureTimeout_RetainsEngineResultsAndMetadataAsync()
    {
        var report = Report();
        var start = new ProcessStartInfo("powershell.exe");
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("[Console]::Out.WriteLine('"
            + JsonSerializer.Serialize(report, WindowScanReport.CompactJsonOptions).Replace("'", "''", StringComparison.Ordinal)
            + "'); [Console]::Out.Flush(); Start-Sleep -Seconds 30");
        var result = await WorkerCommand.RunChildAsync(start, TimeSpan.FromSeconds(3), CancellationToken.None, includeScreenshot: true);
        var saved = JsonSerializer.Deserialize<WindowScanReport>(result.Json, WindowScanReport.JsonOptions)!;
        Assert.AreEqual(2, saved.RawErrorCount);
        Assert.AreEqual(2, saved.Evidence!.Elements.Count);
        Assert.AreEqual("available", saved.Evidence.Status);
        Assert.AreEqual("timeout", saved.Screenshot!.Error);
        Assert.IsNull(saved.Screenshot.Png);
    }

    [TestMethod]
    public async Task CoreTimeout_DoesNotMisreportRequestedScreenshotAsOptedOutAsync()
    {
        var start = new ProcessStartInfo("powershell.exe");
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("Start-Sleep -Seconds 30");
        var result = await WorkerCommand.RunChildAsync(start, TimeSpan.FromMilliseconds(250),
            CancellationToken.None, includeScreenshot: true);
        var saved = JsonSerializer.Deserialize<WindowScanReport>(result.Json, WindowScanReport.JsonOptions)!;
        Assert.AreEqual("incomplete", saved.Status);
        Assert.AreEqual("timeout", saved.Error);
        Assert.AreEqual("core_not_completed", saved.Screenshot!.Error);
        Assert.DoesNotContain("No screenshot was requested", ScanReportWriter.RenderHtml(saved));
    }
}

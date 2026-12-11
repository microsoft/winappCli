// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Text.Json;
using Axe.Windows.Automation;
using Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation.TestSupport;
using WinApp.Accessibility.Worker;

namespace Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation.Tests;

[TestClass]
public class AccessibilityWorkerTests
{
    private static readonly ScanTarget Target = new(123, 456, DateTime.UnixEpoch);

    [TestMethod]
    public void FromEngineResults_KeepsEveryRuleAndRawOccurrence_NotJustNameChecks()
    {
        var first = new ScanFinding("NameNotNull", "name", "fix", "ObjectInformation", "[2A,1]");
        var other = new ScanFinding("ButtonShouldHavePatterns", "pattern", "fix", "AvailableActions", "[2A,1]");
        var report = WindowScanReport.FromEngineResults(Target, "2.4.2",
        [
            new(2, [first, other]),
            new(1, [first]),
        ]);
        Assert.AreEqual(3, report.RawErrorCount);
        Assert.AreEqual(other, report.Groups[0].Findings[1]);
        Assert.AreEqual(first, report.Groups[1].Findings[0]);
        Assert.AreEqual("partial", report.Status);
        Assert.IsTrue(report.EngineCompleted);
        Assert.AreEqual("unverified", report.ScopeStatus);
    }

    [TestMethod]
    public void FromEngineResults_NoGroupsOrMismatchedCounts_DoesNotBecomeCleanScan()
    {
        Assert.ThrowsExactly<ScanException>(() => WindowScanReport.FromEngineResults(Target, "2.4.2", []));
        Assert.ThrowsExactly<ScanException>(() => WindowScanReport.FromEngineResults(Target, "2.4.2", [new(1, [])]));
        var report = WindowScanReport.FromEngineResults(Target, "2.4.2", [new(0, [])]);
        Assert.AreEqual("partial", report.Status);
        Assert.AreEqual("scan_scope_unverified", report.Error);
        Assert.AreEqual(0, report.RawErrorCount);
        Assert.IsTrue(report.Limitations.Any(value => value.Contains("failures only", StringComparison.Ordinal)));
    }

    [TestMethod]
    [DataRow("[2A,290980,4,9]", "[2A,290980,4,9]")]
    [DataRow("secret-value", null)]
    [DataRow("[2A,1]\nsecret", null)]
    [DataRow("[2A,1]\n", null)]
    public void Projection_ExportsOnlyValidatedRuntimeIdentity_NotAppProperties(string runtimeId, string? expected)
    {
        var finding = FindingProjection.Create("NameNotNull", "name", "fix", "ObjectInformation",
            new Dictionary<string, string>
            {
                ["RuntimeId"] = runtimeId,
                ["Name"] = "private-name",
                ["Value"] = "private-password",
                ["AutomationId"] = "private-id",
            });
        Assert.AreEqual(expected, finding.RuntimeId);
        var json = WindowScanReport.FromEngineResults(Target, "2.4.2", [new(1, [finding])]).ToJson();
        Assert.DoesNotContain("private-", json);
        Assert.DoesNotContain("secret", json);
    }

    [TestMethod]
    [DataRow("0")]
    [DataRow("-1")]
    [DataRow("0x1234")]
    [DataRow("9223372036854775808")]
    public void Arguments_InvalidWindow_RejectsBeforeScanning(string value) =>
        Assert.ThrowsExactly<ScanException>(() => WorkerCommand.ParseArguments(["--window", value]));

    [TestMethod]
    [DataRow("0")]
    [DataRow("121")]
    [DataRow("unbounded")]
    public void Arguments_InvalidTimeout_RejectsBeforeScanning(string value) =>
        Assert.ThrowsExactly<ScanException>(() => WorkerCommand.ParseArguments(["--window", "123", "--timeout-seconds", value]));

    [TestMethod]
    [DataRow("same-window", null)]
    [DataRow("other-window", "result_outside_target_window")]
    [DataRow("other-process", "result_outside_target_process")]
    [DataRow("no-window", "result_window_unverified")]
    [DataRow("cycle", "invalid_element_ancestry")]
    public void Scope_RequiresSelectedWindowAncestry(string scenario, string? expectedError)
    {
        var system = new FakeSystemUiQuery();
        system.RootWindowByHwnd[789] = Target.WindowHandle;
        var parent = new ElementInfo();
        var element = new ElementInfo();
        // The SDK exposes read-only result objects; reflection is confined to test setup.
        typeof(ElementInfo).GetProperty(nameof(ElementInfo.Properties))!.SetValue(parent,
            new Dictionary<string, string>
            {
                ["ProcessId"] = "123",
                ["NativeWindowHandle"] = scenario == "other-window" ? "999" : "789",
            });
        typeof(ElementInfo).GetProperty(nameof(ElementInfo.Properties))!.SetValue(element,
            new Dictionary<string, string>
            {
                ["ProcessId"] = scenario == "other-process" ? "321" : "123",
            });
        if (scenario != "no-window")
        {
            typeof(ElementInfo).GetProperty(nameof(ElementInfo.Parent))!.SetValue(element, parent);
        }
        if (scenario == "cycle")
        {
            typeof(ElementInfo).GetProperty(nameof(ElementInfo.Parent))!.SetValue(parent, element);
        }
        if (expectedError is null)
        {
            AxeWindowScanner.VerifyFindingScope(element, Target, system);
        }
        else
        {
            var error = Assert.ThrowsExactly<ScanException>(
                () => AxeWindowScanner.VerifyFindingScope(element, Target, system));
            Assert.AreEqual(expectedError, error.Message);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Deadline_TerminatesOnlyOwnedWorker_AndReturnsIncompleteAsync(bool cancelled)
    {
        var start = new ProcessStartInfo("powershell.exe");
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("Start-Sleep -Seconds 30");
        using var cancellation = new CancellationTokenSource();
        if (cancelled)
        {
            cancellation.CancelAfter(250);
        }
        var result = await WorkerCommand.RunChildAsync(start,
            cancelled ? TimeSpan.FromSeconds(30) : TimeSpan.FromMilliseconds(250), cancellation.Token);
        Assert.AreEqual(2, result.ExitCode);
        using var document = JsonDocument.Parse(result.Json);
        Assert.AreEqual("incomplete", document.RootElement.GetProperty("status").GetString());
        Assert.AreEqual(cancelled ? "cancelled" : "timeout", document.RootElement.GetProperty("error").GetString());
    }

    [TestMethod]
    public void Html_EncodesContentAndKeepsScopeWarning_WhenNoFailures()
    {
        var finding = new ScanFinding("<script>alert(1)</script>", "<img src=x>", "\"quoted\" & fix", "tag", null);
        var report = WindowScanReport.FromEngineResults(Target, "2.4.2", [new(1, [finding])]);
        var html = ScanReportWriter.RenderHtml(report);
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("<img", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("&quot;quoted&quot; &amp; fix", html);
        Assert.Contains("unverified", html);
        var empty = WindowScanReport.FromEngineResults(Target, "2.4.2", [new(0, [])]);
        Assert.Contains("not a clean-window result", ScanReportWriter.RenderHtml(empty));
    }

    [TestMethod]
    [DataRow("available")]
    [DataRow("partial")]
    public void Html_LabelEvidenceKeepsNamesFragmentsAndOmissionReasonsWithoutComparing(string status)
    {
        var button = new UiDiagnosticElement(1, null, "[2A,1]", "Button", new(0, 0, 40, 40),
            true, false, true, false, true, UiDiagnosticText.Capture("UIA.Name", "<script>Submit</script>"),
            SubtreeComplete: true);
        var text = new UiDiagnosticElement(3, 1, "[2A,3]", "Text", new(0, 0, 20, 20),
            true, false, false, false, null, TextContent: UiDiagnosticText.Capture("UIA.TextPattern", "Save..."),
            SubtreeComplete: true);
        var report = WindowScanReport.FromEngineResults(Target, "2.4.2", [new(0, [])])
            .WithEvidence(new(status, status == "partial" ? "metadata_limited" : null, DateTime.UnixEpoch, 96, 0,
            [
                button,
                button with { Id = 2, RuntimeId = "[2A,2]",
                    ControlType = "ListItem", AccessibleName = UiDiagnosticText.Omitted("UIA.Name", "privacy_unknown"),
                    SubtreeComplete = false },
                text,
                text with { Id = 4, RuntimeId = "[2A,4]", TextContent = UiDiagnosticText.Capture("UIA.TextPattern", "Second part") },
                text with { Id = 5, ParentId = 2, RuntimeId = "[2A,5]",
                    TextContent = UiDiagnosticText.Unavailable("UIA.TextPattern", "text_pattern_unavailable") },
                button with { Id = 6, ParentId = 2, RuntimeId = "[2A,6]", ControlType = "Hyperlink",
                    AccessibleName = UiDiagnosticText.Capture("UIA.Name", "Separate link") },
            ]));

        var html = ScanReportWriter.RenderHtml(report);

        Assert.Contains("2 of 3 sampled control names captured; 2 of 3 descendant text reads captured.", html);
        Assert.Contains("ListItem", html);
        Assert.Contains("Hyperlink", html);
        Assert.Contains("Separate link", html);
        Assert.Contains("nested controls", html);
        Assert.Contains(status == "partial" ? "Partial metadata; " : "Sampled metadata; ", html);
        Assert.Contains("No label assignment or match conclusion is computed", html);
        Assert.Contains("&lt;script&gt;Submit&lt;/script&gt;", html);
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("Save...", html);
        Assert.Contains("Second part", html);
        Assert.Contains("privacy_unknown", html);
        Assert.Contains("text_pattern_unavailable", html);
        Assert.Contains("Incomplete", html);
        Assert.DoesNotContain("labelReviewCandidates", report.ToJson());
        Assert.DoesNotContain("labelStatus", report.ToJson());
        var saved = JsonSerializer.Deserialize<WindowScanReport>(report.ToJson(), WindowScanReport.JsonOptions)!;
        Assert.AreEqual(button.AccessibleName, saved.Evidence!.Elements[0].AccessibleName);
        Assert.AreEqual(text.TextContent, saved.Evidence.Elements[2].TextContent);
        Assert.AreEqual(1, saved.Evidence.Elements[2].ParentId);
        Assert.Contains("Uncertain outcomes have no element location", html);
        Assert.Contains("Behavior and other states</th><td>Not tested", html);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Html_MissingMetadataDoesNotShowZeroSuccessfulCandidateChecks(bool collected)
    {
        var report = WindowScanReport.Failed("timeout");
        if (collected) { report = report.WithEvidence(UiDiagnosticSnapshot.Unavailable("provider_failed")); }

        var html = ScanReportWriter.RenderHtml(report);

        Assert.Contains("Core scan incomplete", html);
        Assert.Contains("Not collected: metadata unavailable", html);
        Assert.Contains("observations are unavailable", html);
        Assert.DoesNotContain("0 candidates", html);
        Assert.DoesNotContain("0 of 0 sampled buttons compared", html);
        if (collected) { Assert.Contains("provider_failed", html); }
    }

    [TestMethod]
    public void Reports_IncludeAgentGuideAndKeepMachineEvidenceUnchanged()
    {
        var path = Path.Combine(Path.GetTempPath(), "winapp-a11y-guide-" + Guid.NewGuid().ToString("N"));
        try
        {
            var report = WindowScanReport.FromEngineResults(Target, "2.4.2", [new(0, [])]);

            ScanReportWriter.Write(ScanReportWriter.PrepareDirectory(path), report.ToJson());

            Assert.AreEqual(report.ToJson(), File.ReadAllText(Path.Combine(path, "report.json")));
            var html = File.ReadAllText(Path.Combine(path, "report.html"));
            Assert.Contains("href=\"agent-guide.md\"", html);
            Assert.Contains("href=\"report.json\"", html);
            var guide = File.ReadAllText(Path.Combine(path, "agent-guide.md"));
            Assert.Contains("`report.json`", guide);
            Assert.Contains("`report.html`", guide);
            Assert.Contains("`groups[0].findings[1]`", guide);
            Assert.Contains("does not authorize uploading", guide);
            Assert.DoesNotContain("data:image", html);
        }
        finally
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
    }

    [TestMethod]
    public void Reports_RejectExistingOutput_AndKeepJsonIfHtmlCannotBeWritten()
    {
        var path = Path.Combine(Path.GetTempPath(), "winapp-a11y-report-" + Guid.NewGuid().ToString("N"));
        try
        {
            var directory = ScanReportWriter.PrepareDirectory(path);
            Assert.AreEqual("output_already_exists",
                Assert.ThrowsExactly<ScanException>(() => ScanReportWriter.PrepareDirectory(path)).Message);
            File.WriteAllText(Path.Combine(directory, "report.html"), "existing-content");
            var report = WindowScanReport.FromEngineResults(Target, "2.4.2", [new(0, [])]);
            Assert.AreEqual("report_write_failed",
                Assert.ThrowsExactly<ScanException>(() => ScanReportWriter.Write(directory, report.ToJson())).Message);
            Assert.AreEqual(report.ToJson(), File.ReadAllText(Path.Combine(directory, "report.json")));
            Assert.AreEqual("existing-content", File.ReadAllText(Path.Combine(directory, "report.html")));
        }
        finally
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }

    }

    [TestMethod]
    public void Execution_ReportsActualOutcomesAndDuplicateWork_WithoutExportingAppData()
    {
        var collector = new EngineExecutionCollector();
        for (var index = 0; index < 2; index++)
        {
            collector.PublishEvent("Scan_Statistics", new Dictionary<string, string>
            {
                ["ElementsInScan"] = "7",
                ["UpperBoundExceeded"] = "False",
            });
            collector.PublishEvent("SingleRule_Tested_Results", new Dictionary<string, string>
            {
                ["TestResults"] = """
                        {"RuleId":"NameNotNull","Results":[
                        {"ControlType":"private-control","UIFramework":"private-framework","Pass":"3","Uncertain":"1"},
                        {"Pass":"2","Fail":"1"}]}
                        """,
            });
        }
        collector.ReportException(new InvalidOperationException("private-exception-message"));
        var execution = collector.Snapshot(2);
        Assert.AreEqual("available", execution.Status);
        Assert.AreEqual(14, execution.ElementVisits);
        Assert.AreEqual(1, execution.RuleCount);
        Assert.AreEqual(10, execution.PassOccurrences);
        Assert.AreEqual(2, execution.FailOccurrences);
        Assert.AreEqual(2, execution.UncertainOccurrences);
        Assert.AreEqual(1, execution.SdkExceptionCount);
        var report = WindowScanReport.FromEngineResults(Target, "2.4.2", [new(0, [])], execution);
        Assert.DoesNotContain("private-", report.ToJson());
        var html = ScanReportWriter.RenderHtml(report);
        Assert.Contains("element visits: 14", html);
        Assert.Contains("rules with reported outcomes: 1", html);
        Assert.Contains("2 uncertain", html);
        Assert.DoesNotContain("private-", html);
    }

    [TestMethod]
    [DataRow("""{"RuleId":"NameNotNull","Results":[{"Pass":"-1"}]}""")]
    [DataRow("""{"RuleId":"NameNotNull","Results":[{"Pass":"secret-value"}]}""")]
    [DataRow("""{"RuleId":"private-rule","Results":[{"Pass":"1"}]}""")]
    [DataRow("""{"RuleId":"NameNotNull","Results":[{"NoResult":"1"}]}""")]
    [DataRow("""{"RuleId":"NameNotNull","Results":[{"Pass":"2"},{"Pass":"2147483647"}]}""")]
    [DataRow("not json")]
    public void Execution_MalformedEvents_DoNotBecomeSuccessfulEvidence(string payload)
    {
        var collector = new EngineExecutionCollector();
        collector.PublishEvent("Scan_Statistics", new Dictionary<string, string>
        {
            ["ElementsInScan"] = "1",
            ["UpperBoundExceeded"] = "False",
        });
        collector.PublishEvent("SingleRule_Tested_Results", new Dictionary<string, string> { ["TestResults"] = payload });
        var snapshot = collector.Snapshot(1);
        Assert.AreEqual("partial", snapshot.Status);
        Assert.AreEqual(0, snapshot.RuleCount);
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(snapshot));
        Assert.DoesNotContain("private", JsonSerializer.Serialize(snapshot));
    }

    [TestMethod]
    public void Execution_MissingCallbacks_AreUnavailable_NotZeroSuccessfulTests()
    {
        var execution = new EngineExecutionCollector().Snapshot(5);
        Assert.AreEqual("unavailable", execution.Status);
        var report = WindowScanReport.FromEngineResults(Target, "2.4.2", [new(0, [])], execution);
        Assert.Contains("Execution evidence was not available", ScanReportWriter.RenderHtml(report));
    }

    [TestMethod]
    [DataRow("Save...")]
    [DataRow(" Save \n document ")]
    [DataRow("Cafe\u0301")]
    [DataRow("")]
    [DataRow("\uE74E")]
    public void TextCapture_PreservesPunctuationGlyphsEmptyAndUnnormalizedText(string text)
    {
        var evidence = UiDiagnosticText.Capture("UIA.TextPattern", text);
        Assert.AreEqual("available", evidence.Status);
        Assert.AreEqual(text, evidence.Text);
        Assert.IsNull(evidence.Reason);
    }

    [TestMethod]
    [DataRow(256)]
    [DataRow(257)]
    public void TextCapture_OmitsLongContentInsteadOfSilentlyTruncating(int length)
    {
        var evidence = UiDiagnosticText.Capture("UIA.Name", new string('a', length));
        if (length == 256)
        {
            Assert.AreEqual(length, evidence.Text!.Length);
        }
        else
        {
            Assert.AreEqual("omitted", evidence.Status);
            Assert.AreEqual("text_limit", evidence.Reason);
            Assert.IsNull(evidence.Text);
        }
    }

    [TestMethod]
    public void SizeObservations_UseDpiAndExcludeUnknownHiddenDisabledOrNonButtonTargets()
    {
        var element = new UiDiagnosticElement(1, null, "[2A,1]", "Button", new(10, 20, 36, 36),
            true, false, true, false, true);
        Assert.IsFalse(UiDiagnosticRules.IsSmallTarget(element, 96));
        Assert.IsTrue(UiDiagnosticRules.IsSmallTarget(element, 192));
        Assert.IsFalse(UiDiagnosticRules.IsSmallTarget(element, 0));
        Assert.IsFalse(UiDiagnosticRules.IsSmallTarget(element with { Enabled = false }, 192));
        Assert.IsFalse(UiDiagnosticRules.IsSmallTarget(element with { Enabled = null }, 192));
        Assert.IsFalse(UiDiagnosticRules.IsSmallTarget(element with { Offscreen = true }, 192));
        Assert.IsFalse(UiDiagnosticRules.IsSmallTarget(element with { Offscreen = null }, 192));
        Assert.IsFalse(UiDiagnosticRules.IsSmallTarget(element with { Invokable = null }, 192));
        Assert.IsFalse(UiDiagnosticRules.IsSmallTarget(element with { ControlType = "Text" }, 192));
        Assert.IsTrue(UiDiagnosticRules.IsSmallTarget(element with { Bounds = new(0, 0, 48, 12) }, 96));
        Assert.IsFalse(UiDiagnosticRules.IsSmallTarget(element with { Bounds = null }, 192));
        Assert.IsFalse(UiDiagnosticRules.IsSmallTarget(element with { Bounds = new(0, 0, 0, 12) }, 192));
        Assert.IsFalse(UiDiagnosticRules.IsSmallTarget(element with { Bounds = new(0, 0, double.NaN, 12) }, 192));
    }

    [TestMethod]
    public void EvidenceLinks_RequireExactUniqueRuntimeIds_AndPreserveRawFailures()
    {
        var finding = new ScanFinding("NameNotNull", "name", "fix", "tag", "[002a,01]");
        var element = new UiDiagnosticElement(1, 2, "[2A,1]", "Button", new(10, 20, 12, 12),
            true, false, true, false, true, UiDiagnosticText.Capture("UIA.Name", "Submit"));
        var evidence = new UiDiagnosticSnapshot("available", null, DateTime.UnixEpoch, 96, 0, [element]);
        var report = WindowScanReport.FromEngineResults(Target, "2.4.2", [new(1, [finding]), new(1, [finding])]);
        var linked = report.WithEvidence(evidence);
        Assert.AreEqual(2, linked.RawErrorCount);
        Assert.IsTrue(linked.Groups.All(group => group.Findings[0].ElementId == 1));
        Assert.AreEqual(1, linked.TargetSizeObservations.Count);
        Assert.IsNull(report.WithEvidence(evidence with { Elements = [element, element with { Id = 2 }] })
            .Groups[0].Findings[0].ElementId);
        Assert.IsNull(report.WithEvidence(evidence with { Elements = [element with { RuntimeId = "[2A,2]" }] })
            .Groups[0].Findings[0].ElementId);
        var html = ScanReportWriter.RenderHtml(linked);
        Assert.Contains("href=\"#element-1\"", html);
        Assert.Contains("</th><td>Element 2</td>", html);
        Assert.DoesNotContain("href=\"#element-2\"", html);
        Assert.Contains("10, 20, 12, 12", html);
        Assert.Contains("not confirmed violations", html);
        Assert.Contains("No label assignment or match conclusion is computed", html);
    }

    [TestMethod]
    [DataRow("timeout")]
    [DataRow("crash")]
    public async Task EvidencePhase_FailureRetainsCompletedEngineResultsAsync(string scenario)
    {
        var report = WindowScanReport.FromEngineResults(Target, "2.4.2",
            [new(1, [new("NameNotNull", "name", "fix", "tag", "[2A,1]")])]);
        var compact = JsonSerializer.Serialize(report, WindowScanReport.CompactJsonOptions);
        var start = new ProcessStartInfo("powershell.exe");
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("[Console]::Out.WriteLine('" + compact.Replace("'", "''", StringComparison.Ordinal)
            + "'); [Console]::Out.Flush(); " + (scenario == "timeout" ? "Start-Sleep -Seconds 30" : "exit 1"));
        var result = await WorkerCommand.RunChildAsync(start, TimeSpan.FromSeconds(3), CancellationToken.None);
        var saved = JsonSerializer.Deserialize<WindowScanReport>(result.Json, WindowScanReport.JsonOptions)!;
        Assert.IsTrue(saved.EngineCompleted);
        Assert.AreEqual(1, saved.RawErrorCount);
        Assert.AreEqual(Target, saved.Target);
        Assert.AreEqual("unavailable", saved.Evidence!.Status);
        Assert.AreEqual(scenario == "timeout" ? "timeout" : "collection_failed", saved.Evidence.Error);
    }
}

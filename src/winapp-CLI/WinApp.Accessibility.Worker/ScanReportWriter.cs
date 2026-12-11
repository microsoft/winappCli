// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Net;
using System.Text;
using System.Text.Json;
using System.Globalization;
using Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;

namespace WinApp.Accessibility.Worker;

internal static partial class ScanReportWriter
{
    internal static string PrepareDirectory(string path)
    {
        try
        {
            var directory = Path.GetFullPath(path);
            if (Directory.Exists(directory) || File.Exists(directory))
            {
                throw new ScanException("output_already_exists");
            }
            Directory.CreateDirectory(directory);
            using var probe = new FileStream(Path.Combine(directory, ".write-test"), FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return directory;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new ScanException("output_directory_unavailable");
        }
    }

    internal static void Write(string directory, string json)
    {
        var report = JsonSerializer.Deserialize<WindowScanReport>(json, WindowScanReport.JsonOptions)
            ?? throw new ScanException("invalid_worker_output");
        try
        {
            // Write the core result first so a later HTML failure cannot discard it.
            WriteNew(Path.Combine(directory, "report.json"), report.ToJson());
            WriteNew(Path.Combine(directory, "report.html"), RenderHtml(report));
            using var guidance = typeof(ScanReportWriter).Assembly
                .GetManifestResourceStream("WinApp.Accessibility.Worker.AgentGuide.md")
                ?? throw new InvalidOperationException("agent_guide_unavailable");
            using var reader = new StreamReader(guidance);
            WriteNew(Path.Combine(directory, "agent-guide.md"), reader.ReadToEnd());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ScanException("report_write_failed");
        }
    }

    private static void WriteNew(string path, string content)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(content);
    }

    internal static string RenderHtml(WindowScanReport report)
    {
        static string Encode(string? value) => WebUtility.HtmlEncode(value ?? "Unavailable");
        var html = new StringBuilder("""
            <!doctype html>
            <html lang="en"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src data:; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'">
            <title>Windows accessibility diagnostics</title>
            <style>
            body{font:1rem/1.5 system-ui,sans-serif;max-width:76rem;margin:2rem auto;padding:0 1rem;color:#171717;background:#fff}
            h1,h2{line-height:1.2}.notice{border-left:.4rem solid #865500;padding:1rem;background:#fff4d6}
            table{border-collapse:collapse;width:100%}th,td{text-align:left;vertical-align:top;padding:.65rem;border:1px solid #999}
            td{overflow-wrap:anywhere}code{font-size:.95em}li{margin:.5rem 0}.fix{white-space:pre-wrap}
            .window-capture{display:block;width:100%;height:auto;border:1px solid #999}
            :target{outline:3px solid #075bb5;outline-offset:3px}
            </style></head><body><main><h1>Windows accessibility diagnostics</h1>
            <p class="notice"><strong>Internal diagnostic report. No accessibility pass or whole-app conformance conclusion.</strong></p>
            """);
        html.Append("<h2>Run status</h2><dl><dt>Result</dt><dd>").Append(Encode(report.Status))
            .Append("</dd><dt>Engine collection</dt><dd>").Append(report.EngineCompleted ? "Completed" : "Incomplete")
            .Append("</dd><dt>Target-window coverage</dt><dd>").Append(Encode(report.ScopeStatus))
            .Append("</dd><dt>Reason</dt><dd>").Append(Encode(report.Error))
            .Append("</dd><dt>Engine</dt><dd>").Append(Encode(report.Engine)).Append(' ').Append(Encode(report.EngineVersion))
            .Append("</dd></dl>");
        if (report.Target is { } target)
        {
            html.Append("<p>Requested target: PID ").Append(target.ProcessId)
                .Append(", HWND ").Append(target.WindowHandle).Append(".</p>");
        }
        AppendEvidenceSummary(html, report);
        AppendScreenshot(html, report);
        AppendEvidence(html, report);
        html.Append("<h2>What the engine actually checked</h2>");
        if (report.Execution is not { } execution || execution.Status == "unavailable")
        {
            html.Append("<p>Execution evidence was not available. Zero reported failures does not establish that controls or rules were evaluated.</p>");
        }
        else
        {
            html.Append("<p>Execution evidence: <strong>").Append(Encode(execution.Status))
                .Append("</strong>. SDK collection observations: ").Append(execution.Scans.Count)
                .Append("; element visits: ").Append(execution.ElementVisits)
                .Append("; rules with reported outcomes: ").Append(execution.RuleCount)
                .Append(".</p><p>Rule-element outcome occurrences: ")
                .Append(execution.PassOccurrences).Append(" passed, ")
                .Append(execution.FailOccurrences).Append(" failed, ")
                .Append(execution.UncertainOccurrences).Append(" uncertain.</p>")
                .Append("<p>These are local SDK observations, not unique-control counts or proof of the requested scan scope. Overlapping scans repeat work. A rule absent from this list has no execution evidence, not a pass.</p>");
            if (execution.SdkExceptionCount > 0 || execution.Scans.Any(scan => scan.ElementLimitExceeded))
            {
                html.Append("<p class=\"notice\">The SDK reported exception events or an element limit. These can include unavailable provider properties; the callback does not identify affected controls. Exception events: ")
                    .Append(execution.SdkExceptionCount).Append(". This is not a count of accessibility violations.</p>");
            }
            html.Append("<details><summary>Observed element counts per SDK collection</summary><ol>");
            foreach (var scan in execution.Scans)
            {
                html.Append("<li>").Append(scan.ElementCount).Append(" element visits")
                    .Append(scan.ElementLimitExceeded ? " (limit exceeded)" : "").Append("</li>");
            }
            html.Append("</ol></details><details><summary>Rule execution outcomes</summary>")
                .Append("<p>Uncertain means the engine could not establish a pass or confirmed failure. It can include checks needing human review; no element-level review finding is supplied by this API.</p>")
                .Append("<table><caption>Observed outcomes, including duplicate work across collections</caption><thead><tr>")
                .Append("<th scope=\"col\">Rule</th><th scope=\"col\">Pass</th><th scope=\"col\">Fail</th><th scope=\"col\">Uncertain</th></tr></thead><tbody>");
            foreach (var rule in execution.Rules.OrderByDescending(rule => rule.Uncertain > 0).ThenBy(rule => rule.RuleId, StringComparer.Ordinal))
            {
                html.Append("<tr><th scope=\"row\">").Append(Encode(rule.RuleId)).Append("</th><td>").Append(rule.Pass)
                    .Append("</td><td>").Append(rule.Fail).Append("</td><td>").Append(rule.Uncertain).Append("</td></tr>");
            }
            html.Append("</tbody></table></details>");
        }
        html.Append("<h2>Window-verified failures</h2><p>Raw occurrences: ").Append(report.RawErrorCount)
            .Append(". Overlapping SDK groups can repeat a finding; this is not a unique-issue count.</p>");
        if (report.RawErrorCount == 0)
        {
            html.Append("<p><strong>No failures are listed. This is not a clean-window result: scan coverage was not verified.</strong></p>");
        }
        else
        {
            html.Append("<table><caption>Failures returned by the engine, with each element checked against the requested window</caption>")
                .Append("<thead><tr><th scope=\"col\">Rule</th><th scope=\"col\">Description and fix</th><th scope=\"col\">Standard tag</th><th scope=\"col\">Element context and runtime ID</th></tr></thead><tbody>");
            foreach (var finding in report.Groups.SelectMany(group => group.Findings))
            {
                html.Append("<tr><th scope=\"row\">").Append(Encode(finding.RuleId)).Append("</th><td>")
                    .Append(Encode(finding.Description)).Append("<p class=\"fix\">").Append(Encode(finding.HowToFix))
                    .Append("</p></td><td>").Append(Encode(finding.Standard)).Append("</td><td>");
                AppendElementLink(html, finding.ElementId, report);
                html.Append("<br><code>")
                    .Append(Encode(finding.RuntimeId)).Append("</code></td></tr>");
            }
            html.Append("</tbody></table>");
        }
        html.Append("<h2>Scope and limitations</h2><ul>");
        foreach (var limitation in report.Limitations)
        {
            html.Append("<li>").Append(Encode(limitation)).Append("</li>");
        }
        return html.Append("</ul></main></body></html>").ToString();
    }

    private static void AppendElementLink(StringBuilder html, int? id, WindowScanReport report)
    {
        if (id is null) { html.Append("No unique context match"); return; }
        var marker = report.Screenshot?.Markers.SingleOrDefault(marker => marker.ElementId == id);
        if (marker is not null)
        {
            html.Append("<a href=\"#marker-").Append(marker.Number).Append("\">Marker ")
                .Append(marker.Number).Append("</a> (Element ").Append(id.Value).Append(')');
            return;
        }
        html.Append("<a href=\"#element-").Append(id.Value).Append("\">Element ").Append(id.Value).Append("</a>");
    }

    private static void AppendEvidenceSummary(StringBuilder html, WindowScanReport report)
    {
        html.Append("<h2>Evidence and gaps</h2>")
            .Append("<p>Separate recorded facts from interpretation. For agent-assisted diagnosis, read ")
            .Append("<a href=\"agent-guide.md\">agent-guide.md</a> with <a href=\"report.json\">report.json</a>; ")
            .Append("the guide explains evidence references, uncertainty and optional source inspection. No agent runs automatically.</p>")
            .Append("<table><caption>What this report can support</caption><thead><tr>")
            .Append("<th scope=\"col\">Evidence</th><th scope=\"col\">This run</th><th scope=\"col\">Interpretation boundary</th></tr></thead><tbody>")
            .Append("<tr><th scope=\"row\">Engine rule failures</th><td>")
            .Append(report.EngineCompleted ? "Engine results collected" : "Core scan incomplete")
            .Append("</td><td>Exported failures were checked against the selected window. No failures does not prove coverage or conformance.</td></tr>")
            .Append("<tr><th scope=\"row\">Rule outcome evidence</th><td>");
        if (report.Execution is not { Status: "available" or "partial" } execution)
        {
            html.Append("Unavailable; no execution coverage can be inferred");
        }
        else
        {
            html.Append(execution.Status == "available" ? "Available" : "Partial")
                .Append("; aggregate outcomes are listed below");
        }
        html.Append("</td><td>Pass and uncertain counts are rule occurrences, not standards passed or unique issues. Uncertain outcomes have no element location.</td></tr>")
            .Append("<tr><th scope=\"row\">Control name and text evidence</th><td>");
        if (report.Evidence is not { Status: "available" or "partial" } evidence)
        {
            html.Append("Not collected: metadata unavailable</td><td>No label or target-size conclusion can be drawn from missing metadata.</td></tr>");
        }
        else
        {
            var names = evidence.Elements.Where(element => element.AccessibleName is not null).ToArray();
            var texts = evidence.Elements.Where(element => element.TextContent is not null).ToArray();
            html.Append(evidence.Status == "partial" ? "Partial metadata; " : "Sampled metadata; ")
                .Append(names.Count(element => element.AccessibleName?.Status == "available")).Append(" of ")
                .Append(names.Length).Append(" sampled control names captured; ")
                .Append(texts.Count(element => element.TextContent?.Status == "available")).Append(" of ")
                .Append(texts.Length).Append(" descendant text reads captured.")
                .Append("</td><td>No label assignment or match conclusion is computed. Read statuses explain omissions; parent relationships are structural evidence, not proof of a visual label.</td></tr>");
        }
        html.Append("<tr><th scope=\"row\">Target-size observations</th><td>")
            .Append(report.Evidence is { Status: "available" or "partial" }
                ? "Sampled UIA button bounds only" : "Not evaluated: metadata unavailable")
            .Append("</td><td>Small bounds prompt review. Clickable area, spacing and other exceptions were not verified; no observation is not a pass.</td></tr>")
            .Append("<tr><th scope=\"row\">Behavior and other states</th><td>Not tested</td>")
            .Append("<td>No keyboard traversal, actual screen-reader output, rendered text contrast, other-page or complete-flow verification.</td></tr>")
            .Append("</tbody></table>");
    }

    private static void AppendEvidence(StringBuilder html, WindowScanReport report)
    {
        static string Encode(string? value) => WebUtility.HtmlEncode(value ?? "Unavailable");
        static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
        html.Append("<h2>Actionable evidence</h2>");
        if (report.Evidence is not { } evidence)
        {
            html.Append("<p>Element context was not collected; control text evidence and target-size observations are unavailable.</p>");
            return;
        }
        html.Append("<p>Collection: <strong>").Append(Encode(evidence.Status)).Append("</strong>; reason: ")
            .Append(Encode(evidence.Error)).Append("; sampled after the engine at ")
            .Append(Encode(evidence.SampledUtc.ToString("O", CultureInfo.InvariantCulture)))
            .Append("; metadata elements: ").Append(evidence.Elements.Count)
            .Append("; unavailable property reads: ").Append(evidence.PropertyReadFailures).Append(".</p>");
        if (evidence.Status is not ("available" or "partial"))
        {
            html.Append("<p>Element context is unavailable; control text evidence and target-size observations are unavailable.</p>");
            return;
        }
        AppendLabelEvidence(html, report, evidence);
        html.Append("<h3>Target-size observations</h3><p>").Append(report.TargetSizeObservations.Count)
            .Append(" enabled, onscreen, invokable buttons below 24 DIPs in at least one dimension. DIPs are Windows layout units; window DPI: ")
            .Append(evidence.Dpi).Append(". Spacing and other exceptions were not checked, so these are not confirmed violations.</p>");
        if (report.TargetSizeObservations.Count > 0)
        {
            html.Append("<ul>");
            foreach (var size in report.TargetSizeObservations)
            {
                html.Append("<li>");
                AppendElementLink(html, size.ElementId, report);
                html.Append(": ").Append(Number(size.WidthDips)).Append(" by ").Append(Number(size.HeightDips))
                    .Append(" DIPs. Check the clickable area and nearby targets.</li>");
            }
            html.Append("</ul>");
        }
        html.Append("<p>No size observations does not mean all targets passed. Metadata does not identify which elements produced the SDK's uncertain outcomes.</p>")
            .Append("<details><summary>Element location and parent context</summary>")
            .Append("<p>Per-run IDs are not source-code IDs or live selectors. Bounds are physical screen pixels: x, y, width, height. Parent IDs describe this later raw UIA snapshot, not verified whole-window coverage.</p>")
            .Append("<table><thead><tr><th scope=\"col\">Element</th><th scope=\"col\">Parent</th><th scope=\"col\">Screen bounds (pixels)</th><th scope=\"col\">State</th></tr></thead><tbody>");
        foreach (var element in evidence.Elements)
        {
            html.Append("<tr id=\"element-").Append(element.Id).Append("\"><th scope=\"row\">Element ")
                .Append(element.Id).Append(": ").Append(Encode(element.ControlType))
                .Append("</th><td>");
            if (element.ParentId is { } parent) { html.Append("Element ").Append(parent); }
            else { html.Append("Snapshot root"); }
            html.Append("</td><td>");
            if (element.Bounds is { IsPositive: true } bounds)
            {
                html.Append(Number(bounds.X)).Append(", ").Append(Number(bounds.Y)).Append(", ")
                    .Append(Number(bounds.Width)).Append(", ").Append(Number(bounds.Height));
            }
            else { html.Append("Unavailable or empty"); }
            html.Append("</td><td>Enabled: ").Append(Encode(element.Enabled?.ToString()))
                .Append("; offscreen: ").Append(Encode(element.Offscreen?.ToString()))
                .Append("; focusable: ").Append(Encode(element.Focusable?.ToString()))
                .Append("</td></tr>");
        }
        html.Append("</tbody></table></details>");
    }

    private static void AppendLabelEvidence(StringBuilder html, WindowScanReport report, UiDiagnosticSnapshot evidence)
    {
        static string Encode(string? value) => WebUtility.HtmlEncode(value ?? "Unavailable");
        html.Append("<h3>Control names and descendant text</h3>")
            .Append("<p class=\"notice\">Captured names and text may contain sensitive business content, even without a screenshot. No automatic redaction is guaranteed. Keep this report within your authorized analysis environment.</p>")
            .Append("<p>Names are sampled for Button, ListItem and Hyperlink controls; this is not every interactive control type. UIA.Name is the control's accessible name. UIA.TextPattern is text read from descendant Text nodes; it can be a caption, description, glyph or other content. Multiple fragments, punctuation and mixed content are retained, not compared or combined into an assumed label. Disabled controls are not excluded solely because they are disabled.</p>")
            .Append("<p>Follow Parent IDs through the element context table to inspect the observed structure, including nested controls. A list item can contain a separate link or button; its descendant text is not automatically its label. No descendant text does not prove there is no visible label. Text outside these control subtrees and edit/document content are not collected. Each read is limited to 256 characters; longer content is omitted, not silently truncated.</p>")
            .Append("<table><caption>Text evidence and explicit read limitations; not accessibility verdicts</caption><thead><tr>")
            .Append("<th scope=\"col\">Element</th><th scope=\"col\">Parent</th><th scope=\"col\">Source</th>")
            .Append("<th scope=\"col\">Read status and reason</th><th scope=\"col\">Captured text</th>")
            .Append("<th scope=\"col\">Subtree collection</th></tr></thead><tbody>");
        foreach (var element in evidence.Elements)
        {
            var text = element.AccessibleName ?? element.TextContent;
            if (text is null) { continue; }
            html.Append("<tr><th scope=\"row\">");
            AppendElementLink(html, element.Id, report);
            html.Append(": ").Append(Encode(element.ControlType)).Append("</th><td>");
            if (element.ParentId is { } parent) { html.Append("Element ").Append(parent); }
            else { html.Append("Snapshot root"); }
            html.Append("</td><td>").Append(Encode(text.Source)).Append("</td><td>")
                .Append(Encode(text.Status));
            if (text.Reason is not null) { html.Append(": ").Append(Encode(text.Reason)); }
            html.Append("</td><td class=\"fix\">");
            if (text.Text is null) { html.Append("Not captured"); }
            else if (text.Text.Length == 0) { html.Append("<em>Empty string</em>"); }
            else { html.Append(Encode(text.Text)); }
            html.Append("</td><td>").Append(element.SubtreeComplete ? "Complete" : "Incomplete")
                .Append("</td></tr>");
        }
        html.Append("</tbody></table>");
    }
}

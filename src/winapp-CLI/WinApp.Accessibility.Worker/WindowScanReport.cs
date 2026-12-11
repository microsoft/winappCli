// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.RegularExpressions;
using System.Globalization;
using Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;

namespace WinApp.Accessibility.Worker;

internal sealed record ScanTarget(int ProcessId, long WindowHandle, DateTime ProcessStartedUtc);

internal sealed record ScanFinding(
    string RuleId, string Description, string HowToFix, string Standard, string? RuntimeId, int? ElementId = null);

internal sealed record ScanGroup(int ErrorCount, IReadOnlyList<ScanFinding> Findings);

internal sealed record TargetSizeObservation(int ElementId, double WidthDips, double HeightDips);

internal sealed record WindowScanReport(
    int SchemaVersion,
    string Status,
    string ScopeStatus,
    string? Error,
    ScanTarget? Target,
    string Engine,
    string EngineVersion,
    IReadOnlyList<ScanGroup> Groups,
    EngineExecution? Execution,
    IReadOnlyList<string> Limitations,
    UiDiagnosticSnapshot? Evidence = null,
    WindowScreenshot? Screenshot = null)
{
    public int RawErrorCount => Groups.Sum(group => group.ErrorCount);
    public bool EngineCompleted => Status == "partial";
    public IReadOnlyList<TargetSizeObservation> TargetSizeObservations => Evidence is not { } evidence ? []
        : evidence.Elements.Where(element => UiDiagnosticRules.IsSmallTarget(element, evidence.Dpi))
            .Select(element => new TargetSizeObservation(element.Id,
                Math.Round(element.Bounds!.Width * 96 / evidence.Dpi, 2),
                Math.Round(element.Bounds!.Height * 96 / evidence.Dpi, 2))).ToArray();

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };
    internal static readonly JsonSerializerOptions CompactJsonOptions = new(JsonOptions) { WriteIndented = false };

    internal static WindowScanReport FromEngineResults(ScanTarget target, string version, IReadOnlyList<ScanGroup> groups,
        EngineExecution? execution = null)
    {
        if (groups.Count == 0)
        {
            throw new ScanException("no_result_groups");
        }
        foreach (var group in groups)
        {
            if (group.ErrorCount < 0 || group.ErrorCount != group.Findings.Count
                || group.Findings.Any(finding => string.IsNullOrWhiteSpace(finding.RuleId)))
            {
                throw new ScanException("invalid_engine_results");
            }
        }
        // The supported API cannot prove scan-root identity, including for zero-error groups.
        return new(2, "partial", "unverified", "scan_scope_unverified", target, "Axe.Windows", version, groups, execution,
        [
            "Internal experiment; not a published report contract or a whole-app conformance assessment.",
            "Current window state only; no input, navigation, or DevTools attachment. Screenshots require explicit opt-in and can contain sensitive visible text.",
            "Element-level findings contain failures only. Execution counts come from the SDK's local telemetry callback, not a complete rule-applicability inventory.",
            "Element visits and rule outcomes include overlapping SDK scans, not unique controls or issues. Uncertain outcomes need further investigation; they are not confirmed violations.",
            "Raw occurrences are preserved, including duplicates from overlapping SDK result groups.",
            "Each exported failure is checked against the selected window; scan-root identity and whole-window coverage remain unverified.",
            "The supported SDK may fall back to process-wide scanning if window lookup fails. It exposes no scan-root identity, even when zero errors are returned.",
            "Structured evidence can contain Button, ListItem and Hyperlink accessible names and descendant TextPattern text, including sensitive business content. No automatic redaction is guaranteed. Edit/document content, known sensitive subtrees, window titles, AutomationIds and control values are not intentionally collected.",
            "Optional element metadata is sampled after the engine scan. Only exact, unique RuntimeId matches link failures to this later snapshot; positions and per-run element IDs can change.",
            "Names for Button, ListItem and Hyperlink controls and their descendant text are evidence, not label assignments or match conclusions. Parent IDs describe UIA structure, including nested controls; text may be a caption, description, glyph or other content. Labels outside these control subtrees and other control types are not collected. Omitted or unavailable text includes a reason; partial subtrees cannot prove absence.",
            "Targets below 24 DIPs are size observations, not WCAG failures. Spacing, equivalent targets, and other exceptions have not been evaluated. DIPs are Windows layout units, converted from screen pixels using the window DPI.",
        ]);
    }

    internal static WindowScanReport Failed(string error) =>
        new(2, "incomplete", "not_checked", error, null, "Axe.Windows", EngineVersionValue, [], null, []);

    internal static string EngineVersionValue =>
        typeof(Axe.Windows.Automation.ScannerFactory).Assembly.GetName().Version?.ToString()
        ?? throw new InvalidOperationException("engine_version_unavailable");

    internal string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    internal WindowScanReport WithEvidence(UiDiagnosticSnapshot evidence)
    {
        var matches = evidence.Elements.Where(element => element.RuntimeId is not null)
            .GroupBy(element => FindingProjection.IdentityKey(element.RuntimeId), StringComparer.Ordinal)
            .Where(group => group.Key is not null && group.Count() == 1)
            .ToDictionary(group => group.Key!, group => group.Single().Id, StringComparer.Ordinal);
        return this with
        {
            Evidence = evidence,
            Groups = Groups.Select(group => group with
            {
                Findings = group.Findings.Select(finding => finding with
                {
                    ElementId = FindingProjection.IdentityKey(finding.RuntimeId) is { } key
                        && matches.TryGetValue(key, out var id) ? id : null,
                }).ToArray(),
            }).ToArray(),
        };
    }
}

internal static partial class FindingProjection
{
    internal static string? IdentityKey(string? runtimeId)
    {
        if (runtimeId is null || runtimeId.Length > 512 || !RuntimeIdFormat().IsMatch(runtimeId)) { return null; }
        var parts = runtimeId[1..^1].Split(',');
        var keys = new List<string>();
        foreach (var part in parts)
        {
            if (!uint.TryParse(part, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)) { return null; }
            keys.Add(value.ToString("X", CultureInfo.InvariantCulture));
        }
        return string.Join(',', keys);
    }

    internal static ScanFinding Create(
        string ruleId, string description, string howToFix, string standard,
        IReadOnlyDictionary<string, string>? properties)
    {
        var runtimeId = properties?.GetValueOrDefault("RuntimeId");
        // The SDK formats RuntimeId as hexadecimal integers, not application text.
        if (runtimeId is null || runtimeId.Length > 512 || !RuntimeIdFormat().IsMatch(runtimeId))
        {
            runtimeId = null;
        }
        return new(ruleId, description, howToFix, standard, runtimeId);
    }

    [GeneratedRegex(@"\A\[(?:[0-9A-Fa-f]+,)*[0-9A-Fa-f]+\]\z", RegexOptions.CultureInvariant)]
    private static partial Regex RuntimeIdFormat();
}

internal sealed class ScanException(string code) : Exception(code);

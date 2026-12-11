// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Globalization;
using System.Text.Json;
using Axe.Windows.Core.Enums;
using Axe.Windows.Telemetry;

namespace WinApp.Accessibility.Worker;

internal sealed record EngineScanObservation(int ElementCount, bool ElementLimitExceeded);

internal sealed record RuleExecution(string RuleId, int Pass, int Fail, int Uncertain);

internal sealed record EngineExceptionCount(int HResult, int Count);

internal sealed record EngineExecution(
    string Status, IReadOnlyList<EngineScanObservation> Scans, IReadOnlyList<RuleExecution> Rules,
    IReadOnlyList<EngineExceptionCount> Exceptions)
{
    public int ElementVisits => Scans.Sum(scan => scan.ElementCount);
    public int RuleCount => Rules.Count;
    public int PassOccurrences => Rules.Sum(rule => rule.Pass);
    public int FailOccurrences => Rules.Sum(rule => rule.Fail);
    public int UncertainOccurrences => Rules.Sum(rule => rule.Uncertain);
    public int SdkExceptionCount => Exceptions.Sum(exception => exception.Count);
}

internal sealed class EngineExecutionCollector : IAxeWindowsTelemetry
{
    private readonly List<EngineScanObservation> _scans = [];
    private readonly Dictionary<string, RuleExecution> _rules = new(StringComparer.Ordinal);
    private readonly Dictionary<int, int> _exceptions = [];
    private readonly object _gate = new();
    private bool _invalidEvent;

    public bool IsEnabled => true;

    public void ReportException(Exception e)
    {
        lock (_gate)
        {
            _exceptions[e.HResult] = _exceptions.GetValueOrDefault(e.HResult) + 1;
        }
    }

    public void PublishEvent(string eventName, IReadOnlyDictionary<string, string> properties)
    {
        lock (_gate)
        {
            ReadEvent(eventName, properties);
        }
    }

    private void ReadEvent(string eventName, IReadOnlyDictionary<string, string> properties)
    {
        try
        {
            if (eventName == "Scan_Statistics")
            {
                if (!TryCount(properties.GetValueOrDefault("ElementsInScan"), out var count)
                    || !bool.TryParse(properties.GetValueOrDefault("UpperBoundExceeded"), out var exceeded))
                {
                    _invalidEvent = true;
                    return;
                }
                _scans.Add(new(count, exceeded));
            }
            else if (eventName == "SingleRule_Tested_Results")
            {
                ReadRule(properties["TestResults"]);
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or OverflowException or ArgumentNullException)
        {
            // The SDK suppresses callback exceptions; retain an explicit evidence-quality flag.
            _invalidEvent = true;
        }
    }

    internal EngineExecution Snapshot(int expectedGroups)
    {
        lock (_gate)
        {
            return new(
                _scans.Count == 0 && _rules.Count == 0 ? "unavailable"
                    : _invalidEvent || _scans.Count != expectedGroups || _rules.Count == 0 ? "partial" : "available",
                _scans.ToArray(), _rules.Values.OrderBy(rule => rule.RuleId, StringComparer.Ordinal).ToArray(),
                _exceptions.OrderBy(pair => pair.Key).Select(pair => new EngineExceptionCount(pair.Key, pair.Value)).ToArray());
        }
    }

    private void ReadRule(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var ruleName = root.GetProperty("RuleId").GetString();
        if (!Enum.TryParse<RuleId>(ruleName, out var ruleId) || !Enum.IsDefined(ruleId)
            || ruleName != ruleId.ToString())
        {
            _invalidEvent = true;
            return;
        }
        var pass = 0;
        var fail = 0;
        var uncertain = 0;
        foreach (var row in root.GetProperty("Results").EnumerateArray())
        {
            pass = checked(pass + ReadCount(row, "Pass"));
            fail = checked(fail + ReadCount(row, "Fail"));
            uncertain = checked(uncertain + ReadCount(row, "Uncertain"));
        }
        if (pass == 0 && fail == 0 && uncertain == 0)
        {
            _invalidEvent = true;
            return;
        }
        var previous = _rules.GetValueOrDefault(ruleId.ToString());
        var rule = new RuleExecution(ruleId.ToString(), checked(pass + (previous?.Pass ?? 0)),
            checked(fail + (previous?.Fail ?? 0)), checked(uncertain + (previous?.Uncertain ?? 0)));
        _rules[rule.RuleId] = rule;
    }

    private static int ReadCount(JsonElement row, string status)
    {
        if (!row.TryGetProperty(status, out var value))
        {
            return 0;
        }
        if (value.ValueKind != JsonValueKind.String || !TryCount(value.GetString(), out var count))
        {
            throw new JsonException();
        }
        return count;
    }

    private static bool TryCount(string? value, out int count) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out count) && count >= 0;
}

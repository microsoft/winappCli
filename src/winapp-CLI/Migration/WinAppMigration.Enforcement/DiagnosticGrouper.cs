// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text.RegularExpressions;

namespace WinAppMigration.Enforcement;

public static partial class DiagnosticGrouper
{
    [GeneratedRegex(
        @"^(?:(?<location>.*?)(?:\((?<line>\d+)(?:,\d+){0,3}\))?\s*:\s*)?(?<severity>error|warning)\s+(?<code>[A-Za-z]+\d+)\s*:\s*(?<message>.*?)(?:\s+\[.*\])?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DiagnosticPattern();

    public static List<DiagnosticGroup> Group(string output)
    {
        var diagnostics = new Dictionary<
            (string Severity, string Code, string Message),
            DiagnosticGroup>();
        using var reader = new StringReader(output ?? string.Empty);
        while (reader.ReadLine() is { } line)
        {
            var match = DiagnosticPattern().Match(line.Trim());
            if (!match.Success)
            {
                continue;
            }

            var severity = match.Groups["severity"].Value.ToLowerInvariant();
            var code = match.Groups["code"].Value.ToUpperInvariant();
            var message = match.Groups["message"].Value.Trim();
            var key = (severity, code, message);
            if (!diagnostics.TryGetValue(key, out var group))
            {
                group = new DiagnosticGroup
                {
                    Severity = severity,
                    Code = code,
                    Message = message
                };
                diagnostics.Add(key, group);
            }

            group.Count++;
            var location = match.Groups["location"].Value.Trim();
            if (!string.IsNullOrWhiteSpace(location) && match.Groups["line"].Success)
            {
                location += ":" + match.Groups["line"].Value;
            }

            if (!string.IsNullOrWhiteSpace(location) &&
                !group.Locations.Contains(location, StringComparer.OrdinalIgnoreCase))
            {
                group.Locations.Add(location);
            }
        }

        return diagnostics.Values
            .OrderBy(group => group.Severity, StringComparer.Ordinal)
            .ThenBy(group => group.Code, StringComparer.Ordinal)
            .ThenBy(group => group.Message, StringComparer.Ordinal)
            .ToList();
    }

}

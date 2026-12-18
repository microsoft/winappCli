// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using UwpMigration.Enforcement;
using WinAppMigration.Enforcement;

namespace WinAppMigration.Cli.Pipelines.Uwp;

internal static class UwpDevOutput
{
    internal const int MaximumBytes = 12288;

    internal static async Task<string> SummarizeAsync(
        DevelopmentResult receipt, CancellationToken cancellationToken)
    {
        var target = new DirectoryInfo(receipt.TargetRoot);
        var resultPath = Path.Combine(Path.GetDirectoryName(receipt.OutputPath)!, "result.json");
        await EnforcementStore.WriteAtomicAsync(target, resultPath, receipt,
            UwpJsonContext.Shared.DevelopmentResult, cancellationToken);

        var result = JsonSerializer.SerializeToNode(receipt, UwpJsonContext.Shared.DevelopmentResult)!.AsObject();
        var diagnostics = new JsonArray();
        result[nameof(receipt.Diagnostics)] = diagnostics;
        result["ResultPath"] = resultPath;
        var errors = receipt.Diagnostics.Where(group => group.Severity == "error").ToArray();
        var wrapperOnly = errors.Length > 0 && errors.All(group => group.Code is "MSB3073" or "MSB6006");
        var summary = new JsonObject
        {
            ["Status"] = wrapperOnly ? "tool-failure-only" : errors.Length > 0
                ? "compiler-errors-reported" : "no-compiler-errors-reported",
            ["ErrorCount"] = errors.Sum(group => (long)group.Count),
            ["WarningCount"] = receipt.Diagnostics.Where(group => group.Severity == "warning")
                .Sum(group => (long)group.Count),
            ["CountsScope"] = "Recognized diagnostic occurrences, including repeated build summaries; not the compiler's authoritative error/warning totals.",
            ["TotalGroups"] = receipt.Diagnostics.Count,
            ["OmittedGroups"] = receipt.Diagnostics.Count,
            ["ExcerptsTruncated"] = false,
            ["ErrorTruncated"] = false,
            ["Note"] = wrapperOnly
                ? "Only build-tool failure errors were reported. The underlying compiler diagnostic may be missing; a tool exit is not a root cause. Obtain the compiler's diagnostics before choosing a source repair."
                : errors.Length > 0
                    ? "Reported errors are evidence, not root-cause analysis. The excerpts are not the complete build output."
                    : "No recognized compiler error was reported. This does not establish a successful build or a root cause; inspect the original output for other errors and exception details.",
            ["FullEvidence"] = "ResultPath contains the complete result and diagnostic groups; OutputPath and ErrorPath contain the unchanged stdout and stderr, including warnings and unrecognized lines."
        };
        result["DiagnosticSummary"] = summary;
        if (receipt.Error is not null)
        {
            result[nameof(receipt.Error)] = Excerpt(receipt.Error, 512);
            summary["ErrorTruncated"] = receipt.Error.Length > 512;
        }

        foreach (var group in receipt.Diagnostics.OrderBy(group => group.Severity != "error" ? 2 :
            group.Code is "MSB3073" or "MSB6006" ? 1 : 0))
        {
            var message = Excerpt(group.Message, 512);
            var locations = group.Locations.Take(2).Select(location => Excerpt(location, 256)).ToArray();
            var excerpt = new JsonObject
            {
                ["severity"] = group.Severity,
                ["code"] = group.Code,
                ["message"] = message,
                ["count"] = group.Count,
                ["locations"] = new JsonArray(locations.Select(location => (JsonNode?)JsonValue.Create(location)).ToArray())
            };
            diagnostics.Add((JsonNode)excerpt);
            var wasTruncated = summary["ExcerptsTruncated"]!.GetValue<bool>();
            summary["OmittedGroups"] = receipt.Diagnostics.Count - diagnostics.Count;
            summary["ExcerptsTruncated"] = wasTruncated || message != group.Message ||
                group.Locations.Count != locations.Length ||
                !group.Locations.Take(2).SequenceEqual(locations, StringComparer.Ordinal);
            if (Size(result) <= MaximumBytes)
            {
                continue;
            }

            diagnostics.RemoveAt(diagnostics.Count - 1);
            summary["OmittedGroups"] = receipt.Diagnostics.Count - diagnostics.Count;
            summary["ExcerptsTruncated"] = wasTruncated;
            break;
        }

        if (Size(result) > MaximumBytes)
        {
            throw new InvalidDataException(
                $"Development result metadata exceeds the output byte limit. The complete result is saved at {resultPath}.");
        }

        return result.ToJsonString(EnforcementStore.JsonOptions);
    }

    private static string Excerpt(string value, int maximumLength)
    {
        if (value.Length <= maximumLength)
        {
            return value;
        }

        if (char.IsHighSurrogate(value[maximumLength - 1]))
        {
            maximumLength--;
        }

        return value[..maximumLength];
    }

    private static int Size(JsonObject value) =>
        Encoding.UTF8.GetByteCount(value.ToJsonString(EnforcementStore.JsonOptions) + Environment.NewLine);
}

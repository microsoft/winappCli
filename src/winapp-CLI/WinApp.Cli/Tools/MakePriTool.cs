// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace WinApp.Cli.Tools;

/// <summary>
/// Tool wrapper for makepri.exe with specific error parsing
/// </summary>
public partial class MakePriTool : Tool
{
    public override string ExecutableName => "makepri.exe";

    // makepri.exe writes UTF-16 LE to redirected stdout and stderr pipes.
    public override Encoding? OutputEncoding => Encoding.Unicode;

    [GeneratedRegex(@"ERROR:\s*(PRI\d+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PriErrorLineCodeRegex();

    [GeneratedRegex(@"\b(PRI\d+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PriCodeRegex();

    public override string FormatFailureMessage(int exitCode, string stdout, string stderr)
    {
        var code = TryExtractPriCode(stderr) ?? TryExtractPriCode(stdout);
        return code is not null
            ? $"{ExecutableName} execution failed with {code}"
            : base.FormatFailureMessage(exitCode, stdout, stderr);
    }

    private static string? TryExtractPriCode(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        // makepri.exe prints a generic PRI175 ("Processing Resources failed") line before the
        // specific error (e.g., PRI277); prefer the specific error code when present.
        var errorMatches = PriErrorLineCodeRegex().Matches(text);
        if (errorMatches.Count > 0)
        {
            var specific = errorMatches
                .Select(m => m.Groups[1].Value.ToUpperInvariant())
                .FirstOrDefault(code => !string.Equals(code, "PRI175", StringComparison.Ordinal));
            return specific ?? errorMatches[0].Groups[1].Value.ToUpperInvariant();
        }

        var match = PriCodeRegex().Match(text);
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() : null;
    }

    /// <summary>
    /// Print error text from makepri.exe output, extracting relevant error lines
    /// </summary>
    public override void PrintErrorText(string stdout, string stderr, ILogger logger)
    {
        // makepri.exe writes errors to stderr, so just print stderr if there is any.
        if (string.IsNullOrWhiteSpace(stderr))
        {
            base.PrintErrorText(stdout, stderr, logger);
        }
        else
        {
            logger.LogError("{Stderr}", stderr.Trim());
        }
    }
}

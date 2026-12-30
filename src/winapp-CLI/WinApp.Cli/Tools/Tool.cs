// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text;
using Microsoft.Extensions.Logging;

namespace WinApp.Cli.Tools;

/// <summary>
/// Base class for Windows SDK build tools
/// </summary>
public abstract class Tool
{
    /// <summary>
    /// The executable name (e.g., "signtool.exe", "makeappx.exe")
    /// </summary>
    public abstract string ExecutableName { get; }

    /// <summary>
    /// Encoding used to decode redirected stdout and stderr from the tool, or null to use the system default.
    /// </summary>
    public virtual Encoding? OutputEncoding => null;

    /// <summary>
    /// Formats the failure message used when the tool exits with a non-zero exit code.
    /// </summary>
    public virtual string FormatFailureMessage(int exitCode, string stdout, string stderr)
    {
        return $"{ExecutableName} execution failed with exit code {exitCode}";
    }

    /// <summary>
    /// Print error text from stdout/stderr.
    /// Tool can parse and print what it believes to be the error output.
    /// Default implementation prints both stdout and stderr.
    /// </summary>
    /// <param name="stdout">Standard output from the tool</param>
    /// <param name="stderr">Standard error from the tool</param>
    /// <param name="logger">Logger for outputting error messages</param>
    public virtual void PrintErrorText(string stdout, string stderr, ILogger logger)
    {
        // We don't know this tool, so print all output.
        if (!string.IsNullOrWhiteSpace(stdout))
        {
            logger.LogError("{Stdout}", stdout);
        }
        if (!string.IsNullOrWhiteSpace(stderr))
        {
            logger.LogError("{Stderr}", stderr);
        }
    }
}

// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.ComponentModel;

namespace WinApp.Cli.Helpers;

/// <summary>
/// Finds the installed .NET host (<c>dotnet.exe</c>) that winapp runs for SDK commands.
/// </summary>
/// <remarks>
/// winapp starts <c>dotnet</c> by its absolute path, like every other tool it launches, so the program
/// that runs is always an installed .NET host and never depends on the folder winapp was started from.
/// Candidates, in order:
/// <list type="number">
/// <item><c>DOTNET_HOST_PATH</c>, which the SDK sets to the host running the current build.</item>
/// <item>Each absolute <c>PATH</c> entry other than the current directory, the same host a terminal finds.</item>
/// <item><c>%DOTNET_ROOT%\dotnet.exe</c>.</item>
/// <item><c>%ProgramFiles%\dotnet\dotnet.exe</c>, the default install location.</item>
/// </list>
/// </remarks>
internal static class DotNetHost
{
    internal const string ExecutableName = "dotnet.exe";

    private const int ErrorFileNotFound = 2;

    private static string? s_cached;

    /// <summary>The resolved host path, or <see langword="null"/> when no installed host was found.</summary>
    public static string? TryGetPath()
    {
        if (Volatile.Read(ref s_cached) is { } cached)
        {
            return cached;
        }

        var resolved = Resolve(
            Environment.GetEnvironmentVariable,
            Environment.CurrentDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            File.Exists);

        // Only a found host is cached, so a later call can still succeed if the first one found nothing.
        if (resolved is not null)
        {
            Volatile.Write(ref s_cached, resolved);
        }

        return resolved;
    }

    /// <summary>
    /// The resolved host path. Throws the same <see cref="Win32Exception"/> (file not found) that starting
    /// a missing program does, so callers keep their existing "the .NET SDK is required" handling.
    /// </summary>
    public static string GetPath() =>
        TryGetPath() ?? throw new Win32Exception(
            ErrorFileNotFound,
            "The .NET host (dotnet.exe) was not found. Install the .NET SDK from https://dotnet.microsoft.com/download.");

    internal static string? Resolve(
        Func<string, string?> getEnvironmentVariable,
        string currentDirectory,
        string? programFiles,
        Func<string, bool> fileExists)
    {
        foreach (var candidate in Candidates(getEnvironmentVariable, currentDirectory, programFiles))
        {
            if (fileExists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    internal static IEnumerable<string> Candidates(
        Func<string, string?> getEnvironmentVariable,
        string currentDirectory,
        string? programFiles)
    {
        if (Normalize(getEnvironmentVariable("DOTNET_HOST_PATH")) is { } hostPath
            && string.Equals(Path.GetFileName(hostPath), ExecutableName, StringComparison.OrdinalIgnoreCase))
        {
            yield return hostPath;
        }

        foreach (var directory in SearchDirectories(getEnvironmentVariable("PATH"), currentDirectory))
        {
            yield return Path.Join(directory, ExecutableName);
        }

        if (Normalize(getEnvironmentVariable("DOTNET_ROOT")) is { } dotnetRoot)
        {
            yield return Path.Join(dotnetRoot, ExecutableName);
        }

        if (Normalize(programFiles) is { } programFilesRoot)
        {
            yield return Path.Join(programFilesRoot, "dotnet", ExecutableName);
        }
    }

    /// <summary>
    /// The absolute folders in <paramref name="path"/>, in order, without empty, relative (including
    /// <c>.</c>) or current-directory entries.
    /// </summary>
    internal static IEnumerable<string> SearchDirectories(string? path, string currentDirectory)
    {
        var current = Normalize(currentDirectory);
        foreach (var entry in (path ?? string.Empty).Split(Path.PathSeparator))
        {
            if (Normalize(entry) is { } directory
                && !string.Equals(directory, current, StringComparison.OrdinalIgnoreCase))
            {
                yield return directory;
            }
        }
    }

    /// <summary>
    /// Returns an absolute, normalized path without a trailing separator, or <see langword="null"/> for an
    /// empty, relative (including <c>.</c>) or malformed value.
    /// </summary>
    private static string? Normalize(string? value)
    {
        var trimmed = value?.Trim().Trim('"');
        if (string.IsNullOrEmpty(trimmed) || !Path.IsPathFullyQualified(trimmed))
        {
            return null;
        }

        try
        {
            var full = Path.GetFullPath(trimmed);
            return full.Length > Path.GetPathRoot(full)!.Length
                ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                : full;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}

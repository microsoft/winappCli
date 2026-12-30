// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Collections.Concurrent;
using System.ComponentModel;
using WinApp.Cli.Helpers;

namespace WinApp.Cli.Services;

/// <summary>
/// Asks MSBuild where a .NET project's restore output (<c>project.assets.json</c>) is. Settings such as
/// <c>UseArtifactsOutput</c> or <c>BaseIntermediateOutputPath</c> move it out of <c>&lt;project&gt;\obj</c>, and only
/// evaluating the project says where. Each project is evaluated once per process.
/// </summary>
internal sealed class ProjectAssetsLocator(IDotNetService dotNetService)
{
    private const string AssetsFileProperty = "ProjectAssetsFile";
    private const string RestoreFolderProperty = "MSBuildProjectExtensionsPath";

    // An evaluation can wait on the network (an MSBuild SDK that has to be downloaded). A query must not hang on it.
    private static readonly TimeSpan EvaluationTimeout = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<string, Lazy<string?>> evaluated = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The full path of <paramref name="projectFile"/>'s restore output as MSBuild evaluates it, whether or not the file
    /// exists. Null when that is unknown: not a .NET project, no usable .NET SDK, or a project that fails to evaluate.
    /// </summary>
    public string? Evaluate(string projectFile)
    {
        var fullPath = Path.GetFullPath(projectFile);
        return Path.GetExtension(fullPath).ToLowerInvariant() is ".csproj" or ".fsproj" or ".vbproj"
            ? evaluated.GetOrAdd(fullPath, static (path, self) => new Lazy<string?>(() => self.RunEvaluation(path)), this).Value
            : null;
    }

    private string? RunEvaluation(string projectFile)
    {
        if (!File.Exists(projectFile))
        {
            return null;
        }

        var projectDir = Path.GetDirectoryName(projectFile)!;
        try
        {
            using var timeout = new CancellationTokenSource(EvaluationTimeout);
            // Until a project with <TargetFrameworks> is restored in its current layout, the file property is empty
            // and only the folder it will be restored to is known.
            // A cloned repository must not get to run its own code here. Its global.json could name an SDK inside the
            // repository, so dotnet starts outside it. Its Directory.Build.rsp could add -t:<target>, hence -noAutoResponse.
            var (exitCode, output, _) = dotNetService.RunDotnetCommandAsync(
                new DirectoryInfo(Environment.SystemDirectory),
                ["msbuild", projectFile, "-noAutoResponse", $"--getProperty:{AssetsFileProperty}", $"--getProperty:{RestoreFolderProperty}"],
                cancellationToken: timeout.Token).GetAwaiter().GetResult();
            if (exitCode != 0)
            {
                return null;
            }

            var properties = MsBuildPropertyReader.Parse(output, [AssetsFileProperty, RestoreFolderProperty]);
            if (properties.TryGetValue(AssetsFileProperty, out var file) && !string.IsNullOrWhiteSpace(file))
            {
                return Path.GetFullPath(file.Trim(), projectDir);
            }

            return properties.TryGetValue(RestoreFolderProperty, out var folder) && !string.IsNullOrWhiteSpace(folder)
                ? Path.GetFullPath(Path.Combine(folder.Trim(), "project.assets.json"), projectDir)
                : null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or OperationCanceledException
            or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// The restore output to read for <paramref name="projectFile"/>: where <paramref name="evaluate"/> says it is, or
    /// <c>&lt;project&gt;\obj\project.assets.json</c> when that is unknown. Null when the evaluated path is not safe to read.
    /// </summary>
    public static string? AssetsFileToRead(string projectFile, Func<string, string?>? evaluate)
    {
        var projectDir = Path.GetDirectoryName(Path.GetFullPath(projectFile))!;
        return evaluate?.Invoke(projectFile) is { } path
            ? IsSafeToRead(path, projectDir) ? path : null
            : Path.Combine(projectDir, "obj", "project.assets.json");
    }

    /// <summary>
    /// Whether an evaluated path may be read. A cloned repository can choose it, so it must not reach a network
    /// location or, inside the project, pass through a link. Outside the project a link to another local drive is a
    /// normal way to move build output. A project that is itself on a share may keep its output on that share.
    /// </summary>
    public static bool IsSafeToRead(string path, string projectDir)
    {
        if (PathSafety.IsUnder(path, projectDir))
        {
            return !PathSafety.CrossesReparsePoint(path, projectDir);
        }

        var sameRoot = string.Equals(Path.GetPathRoot(path), Path.GetPathRoot(projectDir), StringComparison.OrdinalIgnoreCase);
        return (sameRoot && PathSafety.IsNetworkPath(projectDir))
            || (!PathSafety.RedirectsToNetwork(path) && (sameRoot || !PathSafety.IsNetworkDriveRoot(path)));
    }
}

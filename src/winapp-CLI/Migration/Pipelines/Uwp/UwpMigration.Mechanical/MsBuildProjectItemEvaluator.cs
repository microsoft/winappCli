// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.ComponentModel;
using System.Text.Json;


namespace UwpMigration.Mechanical;

public sealed partial class MsBuildProjectItemEvaluator(
    IProcessRunner processRunner) : IMsBuildProjectItemEvaluator
{
    internal static readonly string[] ItemKinds =
    [
        "Compile",
        "EmbeddedResource",
        "Page",
        "ApplicationDefinition",
        "PRIResource",
        "Content",
        "None",
        "ProjectReference"
    ];

    internal const string ProjectAssetsFileProperty = "ProjectAssetsFile";
    internal const string DuplicatePriItemsTarget = "CheckForDuplicatePriItems";

    internal static readonly string[] ContextProperties =
    [
        ProjectAssetsFileProperty, "Configuration", "Platform", "TargetFramework",
        "TargetFrameworks", "RuntimeIdentifier"
    ];

    public Task<MsBuildProjectItemEvaluation> EvaluateAsync(
        FileInfo project,
        CancellationToken cancellationToken = default) =>
        EvaluateAsync(project, new Dictionary<string, string>(), cancellationToken);

    public async Task<MsBuildProjectItemEvaluation> EvaluateAsync(
        FileInfo project,
        IReadOnlyDictionary<string, string> globalProperties,
        CancellationToken cancellationToken)
    {
        MsBuildProjectItemEvaluation Failure(string error) =>
            MsBuildProjectItemEvaluation.Failure(error) with
            {
                GlobalProperties = new Dictionary<string, string>(globalProperties, StringComparer.OrdinalIgnoreCase)
            };
        if (globalProperties.Keys.Any(name => !GlobalPropertyIdentifier().IsMatch(name)))
        {
            return Failure("MSBuild global property names must be literal identifiers.");
        }

        var arguments = new List<string>
        {
            "msbuild",
            project.FullName
        };
        arguments.AddRange(ItemKinds.Select(kind => $"--getItem:{kind}"));
        arguments.AddRange(ContextProperties.Select(property => $"--getProperty:{property}"));
        var propertyArguments = globalProperties.Select(property =>
            $"--property:{property.Key}={EscapeProperty(property.Value)}").ToList();
        arguments.AddRange(propertyArguments);

        try
        {
            var (exitCode, output, error) =
                await processRunner.RunDotNetAsync(
                    project.Directory!,
                    arguments,
                    cancellationToken);
            if (exitCode != 0)
            {
                return Failure(
                    string.IsNullOrWhiteSpace(error)
                        ? $"dotnet msbuild exited with code {exitCode}."
                        : error.Trim());
            }

            if (!MsBuildPropertyReader.TryParseItemFacts(
                    output,
                    out var groups))
            {
                return Failure(
                    "dotnet msbuild returned malformed item JSON.");
            }

            var items = new List<MsBuildProjectItem>();
            foreach (var kind in ItemKinds)
            {
                if (!groups.TryGetValue(kind, out var facts))
                {
                    return Failure(
                        $"dotnet msbuild omitted the requested {kind} item group.");
                }

                foreach (var fact in facts)
                {
                    if (!Path.IsPathFullyQualified(fact.FullPath)
                        || !Path.IsPathFullyQualified(
                            fact.DefiningProjectFullPath))
                    {
                        return Failure(
                            $"dotnet msbuild returned an unqualified path for {kind} item '{fact.Identity}'.");
                    }

                    items.Add(new MsBuildProjectItem(
                        kind,
                        fact.Identity,
                        fact.FullPath,
                        fact.DefiningProjectFullPath,
                        fact.Metadata));
                }
            }

            var properties = MsBuildPropertyReader.Parse(
                output,
                ContextProperties);
            var restoredPackageDirectories = new List<string>();
            var duplicatePriItemsValidated = false;
            if (properties.TryGetValue(
                    ProjectAssetsFileProperty,
                    out var assetsFile)
                && !string.IsNullOrWhiteSpace(assetsFile))
            {
                if (!Path.IsPathFullyQualified(assetsFile))
                {
                    return Failure(
                        "dotnet msbuild returned an unqualified ProjectAssetsFile path.");
                }
                if (File.Exists(assetsFile)
                    && !TryReadRestoredPackageDirectories(
                        assetsFile,
                        out restoredPackageDirectories,
                        out var assetsError))
                {
                    return Failure(
                        $"The evaluated project assets file is invalid: {assetsError}");
                }
                if (File.Exists(assetsFile))
                {
                    var duplicateArguments = new List<string>
                    {
                        "msbuild",
                        project.FullName,
                        $"--target:{DuplicatePriItemsTarget}"
                    };
                    duplicateArguments.AddRange(propertyArguments);
                    var (
                        duplicateExitCode,
                        duplicateOutput,
                        duplicateError) =
                        await processRunner.RunDotNetAsync(
                            project.Directory!,
                            duplicateArguments,
                            cancellationToken);
                    if (duplicateExitCode == 0)
                    {
                        duplicatePriItemsValidated = true;
                    }
                    else
                    {
                        var duplicateMessage = string.IsNullOrWhiteSpace(
                            duplicateError)
                            ? duplicateOutput.Trim()
                            : duplicateError.Trim();
                        if (!duplicateMessage.Contains(
                                "MSB4057",
                                StringComparison.OrdinalIgnoreCase)
                            || !duplicateMessage.Contains(
                                DuplicatePriItemsTarget,
                                StringComparison.OrdinalIgnoreCase))
                        {
                            return Failure(
                                $"Target PRIResource duplicate-item validation failed: {duplicateMessage}");
                        }
                    }
                }
            }

            return MsBuildProjectItemEvaluation.Success(
                items,
                restoredPackageDirectories,
                duplicatePriItemsValidated) with
            {
                GlobalProperties = new Dictionary<string, string>(globalProperties, StringComparer.OrdinalIgnoreCase),
                Properties = properties
            };
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or Win32Exception)
        {
            return Failure(
                $"dotnet msbuild evaluation failed: {exception.Message}");
        }
    }

    private static string EscapeProperty(string value) =>
        string.Concat(value.Select(character => character is '%' or '$' or '@' or '(' or ')' or '*' or '?' or ';' or ',' or '\'' or '"'
            ? $"%{(int)character:X2}" : character.ToString()));

    private static bool TryReadRestoredPackageDirectories(
        string assetsFile,
        out List<string> packageDirectories,
        out string error)
    {
        packageDirectories = [];
        error = string.Empty;
        try
        {
            using var assets = JsonDocument.Parse(
                File.ReadAllBytes(assetsFile));
            if (!assets.RootElement.TryGetProperty(
                    "packageFolders",
                    out var packageFolders)
                || packageFolders.ValueKind != JsonValueKind.Object
                || !assets.RootElement.TryGetProperty(
                    "libraries",
                    out var libraries)
                || libraries.ValueKind != JsonValueKind.Object)
            {
                error =
                    "packageFolders or libraries is missing.";
                return false;
            }

            var roots = new List<string>();
            foreach (var folder in packageFolders.EnumerateObject())
            {
                if (!Path.IsPathFullyQualified(folder.Name))
                {
                    error =
                        $"package folder '{folder.Name}' is not fully qualified.";
                    return false;
                }
                roots.Add(Path.GetFullPath(folder.Name));
            }

            foreach (var library in libraries.EnumerateObject())
            {
                if (!library.Value.TryGetProperty(
                        "type",
                        out var type)
                    || type.ValueKind != JsonValueKind.String
                    || !string.Equals(
                        type.GetString(),
                        "package",
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (!library.Value.TryGetProperty(
                        "path",
                        out var path)
                    || path.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(path.GetString()))
                {
                    error =
                        $"package library '{library.Name}' has no path.";
                    return false;
                }

                var rawPath = path.GetString()!;
                var segments = rawPath.Split(
                    ['/', '\\'],
                    StringSplitOptions.RemoveEmptyEntries);
                if (Path.IsPathRooted(rawPath)
                    || segments.Length == 0
                    || segments.Any(segment =>
                        segment is "." or ".."
                        || segment.EndsWith('.')
                        || segment.EndsWith(' ')))
                {
                    error =
                        $"package library '{library.Name}' has an unsafe path.";
                    return false;
                }
                var relativePath = string.Join(
                    Path.DirectorySeparatorChar,
                    segments);
                foreach (var root in roots)
                {
                    var candidate = Path.GetFullPath(
                        Path.Combine(root, relativePath));
                    var relativeCandidate = Path.GetRelativePath(
                        root,
                        candidate);
                    if (Path.IsPathRooted(relativeCandidate)
                        || relativeCandidate == ".."
                        || relativeCandidate.StartsWith(
                            $"..{Path.DirectorySeparatorChar}",
                            StringComparison.Ordinal))
                    {
                        error =
                            $"package library '{library.Name}' escapes its package folder.";
                        return false;
                    }
                    if (Directory.Exists(candidate))
                    {
                        packageDirectories.Add(candidate);
                    }
                }
            }

            packageDirectories = packageDirectories
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            return true;
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            error = exception.Message;
            return false;
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial System.Text.RegularExpressions.Regex GlobalPropertyIdentifier();
}

// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using UwpMigration.Contracts;


namespace UwpMigration.Mechanical;

public static partial class MechanicalMigration
{
    public sealed partial class Engine
    {
        private static readonly HashSet<string>
            TargetGraphProjectDiscoveryExcludedDirectories =
            new(
                [
                    "bin",
                    "obj",
                    ".git",
                    ".github",
                    ".migration-evidence",
                    ".uwp-source",
                    ".vs"
                ],
                StringComparer.OrdinalIgnoreCase);

        private sealed record NestedTargetProject(
            string ProjectPath,
            string DirectoryPath,
            string FullProjectPath);

        private sealed record ExternalTargetProjectItem(
            string Kind,
            string SamplePath);

        internal static async Task<MigrationTargetProjectGraphVerification>
            AnalyzeTargetProjectGraphAsync(
                string targetRoot,
                string targetProject,
                IMsBuildProjectItemEvaluator evaluator,
                CancellationToken cancellationToken,
                MsBuildProjectItemEvaluation? precomputedEntryEvaluation = null)
        {
            var entryDirectory = Path.GetDirectoryName(targetProject)!;
            var entryProject = NormalizePath(
                Path.GetRelativePath(targetRoot, targetProject));
            var analysis = new MigrationTargetProjectGraphVerification
            {
                EntryProject = entryProject
            };

            var nestedProjects = DiscoverNestedTargetProjects(
                targetRoot,
                entryDirectory,
                targetProject,
                entryProject,
                analysis.Issues);
            analysis.NestedProjects = nestedProjects
                .Select(project => project.ProjectPath)
                .ToList();

            var entryEvaluation = precomputedEntryEvaluation
                ?? await evaluator.EvaluateAsync(
                    new FileInfo(targetProject),
                    cancellationToken);
            RecordProjectEvaluation(analysis, entryProject, "entry", entryEvaluation);
            if (NeedsFrameworkSelection(entryEvaluation))
            {
                analysis.Issues.Add(CreateTargetGraphIssue("target-project-graph-incomplete", "review-required",
                    entryProject, null, [], [entryProject], [],
                    "The multi-targeted entry has no selected TargetFramework; use --framework for the intended evaluation context."));
            }

            var referencedProjects = new Queue<(MsBuildProjectItem Reference, MsBuildProjectItemEvaluation Parent)>(
                entryEvaluation.Items.Where(item => item.Kind == "ProjectReference").Select(item => (item, entryEvaluation)));
            var discovered = nestedProjects.Select(project => project.FullProjectPath)
                .Append(targetProject).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var referencedEvaluations = new Dictionary<string, List<MsBuildProjectItemEvaluation>>(StringComparer.OrdinalIgnoreCase);
            var visitedContexts = new HashSet<string>(StringComparer.Ordinal)
            {
                EvaluationKey(targetProject, entryEvaluation.GlobalProperties)
            };
            while (referencedProjects.TryDequeue(out var edge))
            {
                if (visitedContexts.Count >= 256)
                {
                    analysis.Issues.Add(CreateTargetGraphIssue("target-project-graph-incomplete", "review-required",
                        entryProject, null, ["ProjectReference"], [], [],
                        "Project-reference evaluation exceeded 256 distinct property contexts; the remaining graph was not evaluated."));
                    break;
                }
                var reference = edge.Reference;
                if (!MigrationPathResolver.TryResolveContainedAbsolutePath(targetRoot, reference.FullPath,
                    out var referencedPath, out _, out _) || !File.Exists(referencedPath))
                {
                    analysis.Issues.Add(CreateTargetGraphIssue("target-external-file-items", "error", entryProject,
                        null, ["ProjectReference"], [reference.Identity], [],
                        "An evaluated ProjectReference is missing, outside the contained target graph, or not safely inspectable."));
                    continue;
                }
                if (!TryReferenceProperties(edge.Parent, reference, out var properties, out var propertyError))
                {
                    analysis.Issues.Add(CreateTargetGraphIssue("target-project-graph-incomplete", "review-required",
                        entryProject, null, ["ProjectReference"], [reference.Identity], [], propertyError));
                    continue;
                }
                if (!visitedContexts.Add(EvaluationKey(referencedPath, properties)))
                {
                    continue;
                }

                if (discovered.Add(referencedPath))
                {
                    nestedProjects.Add(new NestedTargetProject(
                        NormalizePath(Path.GetRelativePath(targetRoot, referencedPath)),
                        NormalizePath(Path.GetRelativePath(targetRoot, Path.GetDirectoryName(referencedPath)!)), referencedPath));
                }

                var referencedEvaluation = await evaluator.EvaluateAsync(new FileInfo(referencedPath), properties, cancellationToken);
                RecordProjectEvaluation(analysis, NormalizePath(Path.GetRelativePath(targetRoot, referencedPath)),
                    "evaluated-reference", referencedEvaluation);
                if (NeedsFrameworkSelection(referencedEvaluation))
                {
                    analysis.Issues.Add(CreateTargetGraphIssue("target-project-graph-incomplete", "review-required",
                        entryProject, null, ["ProjectReference"], [reference.Identity], [],
                        "A multi-targeted reference has no selected TargetFramework. Set its reference-specific framework metadata; evaluation did not run build-time framework negotiation."));
                }

                if (!referencedEvaluations.TryGetValue(referencedPath, out var evaluations))
                {
                    referencedEvaluations[referencedPath] = evaluations = [];
                }

                evaluations.Add(referencedEvaluation);
                foreach (var child in referencedEvaluation.Items.Where(item => item.Kind == "ProjectReference"))
                {
                    referencedProjects.Enqueue((child, referencedEvaluation));
                }
            }
            // Directory discovery remains an accidental-SDK-glob check, not a substitute for references.
            analysis.NestedProjects = nestedProjects.Select(project => project.ProjectPath).ToList();
            var entryError = string.Empty;
            if (!entryEvaluation.Succeeded
                || !TryCollectContainedOwnership(
                    targetRoot,
                    entryEvaluation.Items,
                    entryEvaluation.RestoredPackageDirectories,
                    out var entryOwnership,
                    out var entryExternalItems,
                    out entryError))
            {
                AddIncompleteTargetGraphIssues(
                    analysis,
                    nestedProjects,
                    entryProject,
                    entryEvaluation.Error ?? entryError);
                return FinalizeTargetProjectGraphAnalysis(
                    analysis,
                    "incomplete");
            }
            AddExternalTargetItemsIssue(
                analysis,
                entryProject,
                null,
                entryExternalItems);

            if (nestedProjects.Count == 0)
            {
                return FinalizeTargetProjectGraphAnalysis(
                    analysis,
                    analysis.Issues.Any(issue =>
                        issue.Kind == "target-external-file-items")
                        ? "failed"
                        : analysis.Issues.Count == 0
                            ? "not-required"
                            : "incomplete");
            }

            var owners = new List<(string Project, string FullPath, MsBuildProjectItemEvaluation Evaluation, Dictionary<string, HashSet<string>> Items)>
            {
                (entryProject, targetProject, entryEvaluation, entryOwnership)
            };
            foreach (var nestedProject in nestedProjects)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!referencedEvaluations.TryGetValue(nestedProject.FullProjectPath, out var nestedEvaluations))
                {
                    var candidate = await evaluator.EvaluateAsync(new FileInfo(nestedProject.FullProjectPath), cancellationToken);
                    RecordProjectEvaluation(analysis, nestedProject.ProjectPath, "candidate-ownership-only", candidate);
                    nestedEvaluations = [candidate];
                }
                foreach (var nestedEvaluation in nestedEvaluations)
                {
                    var nestedError = string.Empty;
                    if (!nestedEvaluation.Succeeded
                        || !TryCollectContainedOwnership(
                            targetRoot, nestedEvaluation.Items, nestedEvaluation.RestoredPackageDirectories,
                            out var nestedOwnership, out var nestedExternalItems, out nestedError))
                    {
                        analysis.Issues.Add(CreateTargetGraphIssue(
                            "target-project-graph-incomplete", "review-required", entryProject, nestedProject,
                            [], [nestedProject.ProjectPath], [], nestedEvaluation.Error ?? nestedError));
                        continue;
                    }
                    AddExternalTargetItemsIssue(analysis, entryProject, nestedProject, nestedExternalItems);
                    foreach (var owner in owners.Where(owner =>
                        !owner.FullPath.Equals(nestedProject.FullProjectPath, StringComparison.OrdinalIgnoreCase)))
                    {
                        var collisionPaths = owner.Items.Keys.Intersect(nestedOwnership.Keys, StringComparer.OrdinalIgnoreCase)
                            .Where(File.Exists)
                            .Where(path => IsGeneratedTargetPath(NormalizePath(Path.GetRelativePath(targetRoot, path)))
                                || nestedOwnership[path].Any(IsCompilationItemKind)
                                    && HasDefaultCompilationOwnership(owner.Evaluation, path, nestedProject.FullProjectPath)
                                || owner.Items[path].Any(IsCompilationItemKind)
                                    && HasDefaultCompilationOwnership(nestedEvaluation, path, owner.FullPath))
                            .Order(StringComparer.OrdinalIgnoreCase).ToList();
                        if (collisionPaths.Count == 0)
                        {
                            continue;
                        }

                        var relativePaths = collisionPaths.Select(path => NormalizePath(Path.GetRelativePath(targetRoot, path))).ToList();
                        var itemKinds = collisionPaths.SelectMany(path => owner.Items[path].Concat(nestedOwnership[path]))
                            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
                        analysis.Issues.Add(CreateTargetGraphIssue(
                            "nested-project-default-item-collision", "error", entryProject, nestedProject,
                            itemKinds, relativePaths.Take(8).ToList(), relativePaths.Where(IsGeneratedTargetPath).Take(8).ToList(),
                            $"Projects '{owner.Project}' and '{nestedProject.ProjectPath}' both evaluate {collisionPaths.Count} contained physical file(s) as owned items."));
                    }
                    owners.Add((nestedProject.ProjectPath, nestedProject.FullProjectPath, nestedEvaluation, nestedOwnership));
                }
            }

            var status = analysis.Issues.Any(issue =>
                    issue.Kind is
                        "nested-project-default-item-collision"
                        or "target-external-file-items")
                ? "failed"
                : analysis.Issues.Count > 0
                    ? "incomplete"
                    : "passed";
            return FinalizeTargetProjectGraphAnalysis(
                analysis,
                status);
        }

        private static bool IsCompilationItemKind(string kind) => kind is "Compile" or "Page" or "ApplicationDefinition";

        private static bool NeedsFrameworkSelection(MsBuildProjectItemEvaluation evaluation) =>
            evaluation.Properties.TryGetValue("TargetFrameworks", out var frameworks) && !string.IsNullOrWhiteSpace(frameworks)
            && (!evaluation.Properties.TryGetValue("TargetFramework", out var framework) || string.IsNullOrWhiteSpace(framework));

        private static bool HasDefaultCompilationOwnership(MsBuildProjectItemEvaluation evaluation, string path, string otherProject) =>
            path.StartsWith(Path.GetDirectoryName(otherProject)! + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && evaluation.Items.Any(item => item.FullPath.Equals(path, StringComparison.OrdinalIgnoreCase)
                && IsCompilationItemKind(item.Kind) && IsDefaultTargetCompileDefinition(item));

        private static string EvaluationKey(string path, IReadOnlyDictionary<string, string> properties) =>
            path.ToUpperInvariant() + "\n" + System.Text.Json.JsonSerializer.Serialize(
                properties.OrderBy(property => property.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(property => new KeyValuePair<string, string>(property.Key.ToUpperInvariant(), property.Value)).ToArray(),
                MigrateJsonContext.Default.EvaluationProperties);

        private static void RecordProjectEvaluation(
            MigrationTargetProjectGraphVerification analysis, string project, string role, MsBuildProjectItemEvaluation evaluation)
        {
            var properties = new Dictionary<string, string>(evaluation.GlobalProperties, StringComparer.OrdinalIgnoreCase);
            foreach (var property in evaluation.Properties.Where(property => property.Key != MsBuildProjectItemEvaluator.ProjectAssetsFileProperty))
            {
                properties[property.Key] = property.Value;
            }

            analysis.Evaluations.Add(new()
            {
                Project = project, Role = role, Properties = properties, Succeeded = evaluation.Succeeded
            });
        }

        private static bool TryReferenceProperties(
            MsBuildProjectItemEvaluation parent, MsBuildProjectItem reference,
            out Dictionary<string, string> properties, out string error)
        {
            properties = new Dictionary<string, string>(parent.GlobalProperties, StringComparer.OrdinalIgnoreCase);
            error = string.Empty;
            properties.Remove("TargetFramework");
            foreach (var name in new[] { "Configuration", "Platform" })
            {
                if (!properties.ContainsKey(name) && parent.Properties.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value))
                {
                    properties[name] = value;
                }
            }

            foreach (var name in new[] { "GlobalPropertiesToRemove", "UndefineProperties" })
            {
                if (reference.Metadata.TryGetValue(name, out var removed))
                {
                    foreach (var key in removed.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        properties.Remove(key);
                    }
                }
            }

            foreach (var name in new[] { "Properties", "SetConfiguration", "SetPlatform", "SetTargetFramework", "AdditionalProperties" })
            {
                if (!reference.Metadata.TryGetValue(name, out var assignments) || string.IsNullOrWhiteSpace(assignments))
                {
                    continue;
                }

                foreach (var assignment in assignments.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var separator = assignment.IndexOf('=');
                    if (separator <= 0 || ContainsMsBuildExpression(assignment))
                    {
                        error = $"ProjectReference '{reference.Identity}' has unresolved {name} metadata; its build context was not guessed.";
                        return false;
                    }
                    var key = assignment[..separator].Trim();
                    if (!EvaluationPropertyIdentifier().IsMatch(key))
                    {
                        error = $"ProjectReference '{reference.Identity}' has an invalid global property name.";
                        return false;
                    }
                    properties[key] = assignment[(separator + 1)..].Trim();
                }
            }
            return true;
        }

        private static bool TryCollectContainedOwnership(
            string targetRoot,
            IReadOnlyList<MsBuildProjectItem> items,
            IReadOnlyList<string> restoredPackageDirectories,
            out Dictionary<string, HashSet<string>> ownership,
            out List<ExternalTargetProjectItem> externalItems,
            out string error)
        {
            ownership = new Dictionary<string, HashSet<string>>(
                StringComparer.OrdinalIgnoreCase);
            externalItems = [];
            error = string.Empty;
            foreach (var item in items)
            {
                if (item.Kind == "ProjectReference")
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(item.Kind)
                    || string.IsNullOrWhiteSpace(item.Identity)
                    || !Path.IsPathFullyQualified(item.FullPath)
                    || !Path.IsPathFullyQualified(
                        item.DefiningProjectFullPath))
                {
                    error =
                        $"MSBuild returned incomplete ownership facts for item '{item.Identity}'.";
                    return false;
                }

                string fullPath;
                string relativePath;
                try
                {
                    fullPath = Path.GetFullPath(item.FullPath);
                    relativePath = Path.GetRelativePath(
                        Path.GetFullPath(targetRoot),
                        fullPath);
                }
                catch (Exception exception) when (
                    exception is ArgumentException
                    or NotSupportedException
                    or PathTooLongException)
                {
                    error =
                        $"MSBuild returned an invalid path for item '{item.Identity}': {exception.Message}";
                    return false;
                }

                if (Path.IsPathRooted(relativePath)
                    || relativePath == ".."
                    || relativePath.StartsWith(
                        $"..{Path.DirectorySeparatorChar}",
                        StringComparison.Ordinal))
                {
                    if (IsRestoredPackageItem(
                            targetRoot,
                            item,
                            restoredPackageDirectories))
                    {
                        continue;
                    }
                    externalItems.Add(new ExternalTargetProjectItem(
                        item.Kind,
                        NormalizePath(item.Identity.Trim())));
                    continue;
                }
                if (!MigrationPathResolver.TryResolveContainedAbsolutePath(
                        targetRoot,
                        fullPath,
                        out var containedPath,
                        out _,
                        out var pathError))
                {
                    error =
                        $"MSBuild item '{item.Identity}' could not be trusted as a contained path: {pathError}";
                    return false;
                }

                if (!ownership.TryGetValue(
                        containedPath,
                        out var kinds))
                {
                    kinds = new HashSet<string>(
                        StringComparer.OrdinalIgnoreCase);
                    ownership[containedPath] = kinds;
                }
                kinds.Add(item.Kind);
            }
            return true;
        }

        private static bool IsRestoredPackageItem(
            string targetRoot,
            MsBuildProjectItem item,
            IReadOnlyList<string> restoredPackageDirectories) =>
            restoredPackageDirectories.Any(root =>
                !MigrationPathResolver.TryResolveContainedAbsolutePath(
                    root,
                    targetRoot,
                    out _,
                    out _,
                    out _)
                && !MigrationPathResolver.TryResolveContainedAbsolutePath(
                    targetRoot,
                    item.DefiningProjectFullPath,
                    out _,
                    out _,
                    out _)
                && MigrationPathResolver.TryResolveContainedAbsolutePath(
                    root,
                    item.FullPath,
                    out _,
                    out _,
                    out _)
                && MigrationPathResolver.TryResolveContainedAbsolutePath(
                    root,
                    item.DefiningProjectFullPath,
                    out _,
                    out _,
                    out _));

        private static void AddExternalTargetItemsIssue(
            MigrationTargetProjectGraphVerification analysis,
            string entryProject,
            NestedTargetProject? nestedProject,
            IReadOnlyCollection<ExternalTargetProjectItem> externalItems)
        {
            if (externalItems.Count == 0)
            {
                return;
            }

            analysis.Issues.Add(new MigrationTargetProjectGraphIssue
            {
                Kind = "target-external-file-items",
                EntryProject = entryProject,
                NestedProject = nestedProject?.ProjectPath,
                NestedDirectory = nestedProject?.DirectoryPath,
                ItemKinds = externalItems
                    .Select(item => item.Kind)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Order(StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                SamplePaths = externalItems
                    .Select(item => item.SamplePath)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(20)
                    .ToList(),
                Reason =
                    $"{externalItems.Count} evaluated target file item(s) resolve outside the migration target.",
                RequiredResolution =
                    "Copy required files under the migration target and reference them with target-relative paths. Do not depend on the source checkout or machine-specific paths."
            });
        }

        private static bool IsDefaultTargetCompileDefinition(MsBuildProjectItem item)
        {
            if (item.Metadata.TryGetValue("Link", out var link) && !string.IsNullOrWhiteSpace(link))
            {
                return false;
            }

            var file = Path.GetFileName(item.DefiningProjectFullPath);
            return file.StartsWith("Microsoft.NET.Sdk.DefaultItems.", StringComparison.OrdinalIgnoreCase)
                || file.StartsWith("Microsoft.WinUI.DefaultItems.", StringComparison.OrdinalIgnoreCase)
                || item.Kind is "Page" or "ApplicationDefinition" && file.Equals("Microsoft.WinUI.props", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsGeneratedTargetPath(string path) =>
            path.Split('/')
                .Any(segment =>
                    segment.Equals(
                        "bin",
                        StringComparison.OrdinalIgnoreCase)
                    || segment.Equals(
                        "obj",
                        StringComparison.OrdinalIgnoreCase));

        private static MigrationTargetProjectGraphVerification
            FinalizeTargetProjectGraphAnalysis(
                MigrationTargetProjectGraphVerification analysis,
                string status)
        {
            analysis.Status = status;
            analysis.Issues = analysis.Issues
                .OrderBy(
                    issue => issue.NestedProject
                        ?? issue.NestedDirectory
                        ?? string.Empty,
                    StringComparer.OrdinalIgnoreCase)
                .ThenBy(
                    issue => issue.Kind,
                    StringComparer.Ordinal)
                .ThenBy(
                    issue => issue.Reason,
                    StringComparer.Ordinal)
                .ToList();
            return analysis;
        }

        private static MigrationTargetProjectGraphIssue
            CreateTargetGraphIssue(
                string kind,
                string severity,
                string entryProject,
                NestedTargetProject? nestedProject,
                List<string> itemKinds,
                List<string> samplePaths,
                List<string> generatedPaths,
                string reason) =>
            new()
            {
                Kind = kind,
                Severity = severity,
                EntryProject = entryProject,
                NestedProject = nestedProject?.ProjectPath,
                NestedDirectory = nestedProject?.DirectoryPath,
                ItemKinds = itemKinds,
                SamplePaths = samplePaths,
                GeneratedPaths = generatedPaths,
                Reason = reason,
                RequiredResolution =
                    "Resolve contained project references and prevent accidental entry SDK compile/XAML ownership of nested project files. Intentional linked source or non-compilation sharing is allowed."
            };

        private static void AddIncompleteTargetGraphIssues(
            MigrationTargetProjectGraphVerification analysis,
            IReadOnlyCollection<NestedTargetProject> nestedProjects,
            string entryProject,
            string reason)
        {
            if (nestedProjects.Count == 0)
            {
                analysis.Issues.Add(new MigrationTargetProjectGraphIssue
                {
                    Kind = "target-project-graph-incomplete",
                    Severity = "review-required",
                    EntryProject = entryProject,
                    Reason = reason,
                    RequiredResolution =
                        "Make the entry target project evaluable before target project ownership verification."
                });
                return;
            }

            foreach (var nestedProject in nestedProjects)
            {
                analysis.Issues.Add(CreateTargetGraphIssue(
                    "target-project-graph-incomplete",
                    "review-required",
                    entryProject,
                    nestedProject,
                    [],
                    [nestedProject.ProjectPath],
                    [],
                    reason));
            }
        }

        private static List<NestedTargetProject>
            DiscoverNestedTargetProjects(
                string targetRoot,
                string entryDirectory,
                string targetProject,
                string entryProject,
                List<MigrationTargetProjectGraphIssue> issues)
        {
            var projects = new List<NestedTargetProject>();
            var pending = new Stack<string>();
            try
            {
                foreach (var directory in Directory.EnumerateDirectories(
                    entryDirectory,
                    "*",
                    SearchOption.TopDirectoryOnly))
                {
                    pending.Push(directory);
                }
            }
            catch (Exception exception) when (
                exception is IOException
                or UnauthorizedAccessException)
            {
                issues.Add(new MigrationTargetProjectGraphIssue
                {
                    Kind = "target-project-graph-incomplete",
                    Severity = "review-required",
                    EntryProject = entryProject,
                    Reason =
                        $"The entry project directory could not be inspected safely: {exception.Message}",
                    RequiredResolution =
                        "Make the contained entry project directory inspectable before target project ownership verification."
                });
                return projects;
            }

            while (pending.Count > 0)
            {
                var directory = pending.Pop();
                if (TargetGraphProjectDiscoveryExcludedDirectories.Contains(
                        Path.GetFileName(directory)))
                {
                    continue;
                }

                var relativeDirectory = Path.GetRelativePath(
                    entryDirectory,
                    directory);
                if (!MigrationPathResolver.TryResolveContainedRelativePath(
                        entryDirectory,
                        relativeDirectory,
                        out var containedDirectory,
                        out _,
                        out _)
                    || !MigrationPathResolver.TryResolveContainedRelativePath(
                        targetRoot,
                        Path.GetRelativePath(
                            targetRoot,
                            containedDirectory),
                        out _,
                        out var targetRelativeDirectory,
                        out _))
                {
                    continue;
                }

                try
                {
                    foreach (var project in Directory.EnumerateFiles(
                        containedDirectory,
                        "*.csproj",
                        SearchOption.TopDirectoryOnly))
                    {
                        if (!MigrationPathResolver.TryResolveContainedRelativePath(
                                entryDirectory,
                                Path.GetRelativePath(
                                    entryDirectory,
                                    project),
                                out var containedProject,
                                out _,
                                out _)
                            || string.Equals(
                                containedProject,
                                targetProject,
                                StringComparison.OrdinalIgnoreCase)
                            || !MigrationPathResolver.TryResolveContainedRelativePath(
                                targetRoot,
                                Path.GetRelativePath(
                                    targetRoot,
                                    containedProject),
                                out _,
                                out var targetRelativeProject,
                                out _))
                        {
                            continue;
                        }

                        projects.Add(new NestedTargetProject(
                            targetRelativeProject,
                            targetRelativeDirectory,
                            containedProject));
                    }

                    foreach (var child in Directory.EnumerateDirectories(
                        containedDirectory,
                        "*",
                        SearchOption.TopDirectoryOnly))
                    {
                        pending.Push(child);
                    }
                }
                catch (Exception exception) when (
                    exception is IOException
                    or UnauthorizedAccessException)
                {
                    issues.Add(new MigrationTargetProjectGraphIssue
                    {
                        Kind = "target-project-graph-incomplete",
                        Severity = "review-required",
                        EntryProject = entryProject,
                        NestedDirectory = targetRelativeDirectory,
                        Reason =
                            $"The nested target directory could not be inspected safely: {exception.Message}",
                        RequiredResolution =
                            "Make the contained directory inspectable before target project ownership verification.",
                        SamplePaths = [targetRelativeDirectory]
                    });
                }
            }

            return projects
                .DistinctBy(
                    project => project.ProjectPath,
                    StringComparer.OrdinalIgnoreCase)
                .OrderBy(
                    project => project.ProjectPath,
                    StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z_]\w*$")]
        private static partial System.Text.RegularExpressions.Regex EvaluationPropertyIdentifier();
    }
}

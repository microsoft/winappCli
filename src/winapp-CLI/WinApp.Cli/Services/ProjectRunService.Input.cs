// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using Spectre.Console;
using WinApp.Cli.Helpers;
using WinApp.Cli.Models;

namespace WinApp.Cli.Services;

/// <summary>
/// Input and solution resolution for <see cref="ProjectRunService" />: mapping a file/folder/solution
/// argument to a runnable project, and computing sibling-restore plans.
/// </summary>
internal sealed partial class ProjectRunService
{
    /// <inheritdoc />
    public async Task<RunInputResolution> ResolveInputAsync(FileSystemInfo input, CancellationToken cancellationToken, string? projectSelector = null, ProjectClassificationInputs? classificationInputs = null)
    {
        // Explicit file input: a .cs file-based app (single-file mode), a .csproj (project mode),
        // or a .sln/.slnx (solution mode).
        if (input is FileInfo file)
        {
            if (IsSingleFileApp(file))
            {
                // Single-file mode is reachable ONLY from an explicitly-typed .cs path — never from
                // directory inference — so folder mode's classification is completely untouched.
                if (!string.IsNullOrWhiteSpace(projectSelector))
                {
                    throw new ProjectRunException(
                        $"--project does not apply to '{file.Name}'. A .NET file-based app IS the project; omit --project.");
                }

                var singleFileDir = file.Directory ?? new DirectoryInfo(Directory.GetCurrentDirectory());
                return new RunInputResolution(WinAppRunMode.SingleFile, null, singleFileDir, SingleFile: file);
            }

            if (IsSolutionFile(file))
            {
                return await ResolveSolutionAsync(file, projectSelector, classificationInputs, cancellationToken);
            }

            if (CargoProjectService.IsCargoManifest(file))
            {
                return new RunInputResolution(WinAppRunMode.Cargo, file, file.Directory!);
            }

            if (!string.Equals(file.Extension, ".csproj", StringComparison.OrdinalIgnoreCase) && !IsCppProject(file))
            {
                throw new ProjectRunException(
                    $"'{file.FullName}' is not a runnable input. Pass a .cs file-based app, a .csproj or C++ .vcxproj project, a Cargo.toml, a .sln/.slnx solution, a directory containing one, or a build-output folder.");
            }

            var projectDir = file.Directory ?? new DirectoryInfo(Directory.GetCurrentDirectory());

            // An explicit .csproj IS the project; a --project selector must agree with it rather than be
            // silently dropped (matching it is a harmless no-op).
            if (!string.IsNullOrWhiteSpace(projectSelector) && MatchProjectSelector([file], projectSelector, projectDir) is null)
            {
                throw new ProjectRunException(
                    $"--project '{projectSelector}' does not match the specified project '{file.Name}'. Omit --project when passing a project file directly.");
            }

            // A bare .csproj has no solution context, so $(SolutionDir) and sibling Solution* properties
            // are undefined — projects that reference them in imports/AdditionalFiles then fail to build.
            // Walk up to the owning solution so the build defines them as `dotnet build <sln>` / VS does.
            var owningSolution = FindOwningSolution(file);
            return new RunInputResolution(WinAppRunMode.Project, file, projectDir, owningSolution);
        }

        var dir = (DirectoryInfo)input;

        // A solution in the directory wins over loose .csproj files: it carries the config→platform map
        // and defines $(SolutionDir), which some projects need to build at all. Matches what VS opens.
        var solutions = CollapseSolutionMigrationPairs(SafeEnumerateFiles(dir, "*.sln", "*.slnx"));

        if (solutions.Count == 1)
        {
            // A discovered solution with no runnable C# project (native/library-only) degrades to folder
            // mode, so a build-output folder next to such a solution keeps working.
            return await ResolveSolutionAsync(solutions[0], projectSelector, classificationInputs, cancellationToken, allowFolderFallback: true);
        }

        if (solutions.Count > 1)
        {
            var slnNames = string.Join(", ", solutions.Select(s => s.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
            throw new ProjectRunException(
                $"Multiple solution files found in '{dir.FullName}' ({slnNames}). Specify which one to run, e.g. 'winapp run {solutions[0].Name}'.");
        }

        var csprojs = SafeEnumerateFiles(dir, "*.csproj");

        // No top-level .csproj → a lone C++ application project, else folder mode (unchanged).
        // Build-output folders (bin/…) fall here; this path performs NO MSBuild evaluation.
        if (csprojs.Count == 0)
        {
            return ResolveCppDirectory(dir, projectSelector);
        }

        // A C++ app beside C# projects (e.g. a C# helper library) is used when no C# app is runnable.
        var vcxprojs = SafeEnumerateFiles(dir, "*.vcxproj");

        if (csprojs.Count == 1)
        {
            // Honor an explicit --project even with only one .csproj, so a mismatched selector errors
            // rather than being silently ignored. An explicit selector is honored as-is (no runnability
            // gate). Attach the owning solution so $(SolutionDir) is defined as on the other paths.
            if (!string.IsNullOrWhiteSpace(projectSelector))
            {
                var loneSelected = MatchCsOrCppProjectSelector(csprojs, vcxprojs, projectSelector, dir);
                if (loneSelected is null)
                {
                    throw new ProjectRunException(vcxprojs.Count == 0
                        ? $"--project '{projectSelector}' did not match '{csprojs[0].Name}' in '{dir.FullName}'."
                        : $"--project '{projectSelector}' did not match a project in '{dir.FullName}'. Available: {FormatProjectNameList([.. csprojs.Select(p => p.Name), .. vcxprojs.Select(p => p.Name)])}.");
                }

                return IsCppProject(loneSelected)
                    ? new RunInputResolution(WinAppRunMode.Project, loneSelected, dir, FindOwningSolution(loneSelected), "matched --project")
                    : new RunInputResolution(WinAppRunMode.Project, loneSelected, dir, FindOwningSolution(loneSelected));
            }

            // Auto-selection: only switch to project mode when the lone project is actually runnable; a
            // non-runnable library beside build output stays in folder mode (G4 guarantee). Resolve the
            // owning solution FIRST so classification sees the same $(SolutionDir)/Solution* context the
            // build will (M1) — otherwise a project whose OutputType/IsTestProject is conditional on it
            // would misclassify. Reuse the solution for the final resolution to avoid walking twice.
            var loneOwningSolution = FindOwningSolution(csprojs[0]);
            var loneProps = BuildClassificationPropertyTokens(classificationInputs, loneOwningSolution);
            var (loneApps, loneTests) = await ClassifyRunnablesAsync(csprojs, dir, loneProps, classificationInputs, loneOwningSolution, cancellationToken);
            var lonePick = PickRunnableProject(loneApps, loneTests, out var lonePickedTest);
            if (loneApps.Count == 0 && TryResolveCppApp(dir, vcxprojs) is { } loneCppApp)
            {
                return loneCppApp;
            }

            if (lonePick is null)
            {
                // Non-runnable lone project → preserve existing folder-mode behavior unchanged.
                return new RunInputResolution(WinAppRunMode.Folder, null, dir);
            }

            if (lonePickedTest)
            {
                LogRunningLoneTestProject(lonePick, dir.FullName);
            }

            return new RunInputResolution(WinAppRunMode.Project, lonePick, dir, loneOwningSolution);
        }

        // A --project selector disambiguates directly without evaluation.
        if (!string.IsNullOrWhiteSpace(projectSelector))
        {
            var selected = MatchCsOrCppProjectSelector(csprojs, vcxprojs, projectSelector, dir);
            if (selected is null)
            {
                // List only the projects the user can actually run (not every library) so the hint guides
                // them to a valid choice instead of a wall of non-runnable names.
                var available = await BuildRunnableAvailableHintAsync(
                    csprojs, dir, BuildClassificationPropertyTokens(classificationInputs, solution: null),
                    classificationInputs, solution: null, cancellationToken);
                var cppApps = vcxprojs.Where(IsCppApplicationProject).Select(p => p.Name).ToList();
                throw new ProjectRunException(cppApps.Count == 0
                    ? $"--project '{projectSelector}' did not match a single .csproj in '{dir.FullName}'. Available: {available}."
                    : $"--project '{projectSelector}' did not match a single project in '{dir.FullName}'. Available: {available}, {FormatProjectNameList(cppApps)}.");
            }

            return new RunInputResolution(WinAppRunMode.Project, selected, dir, FindOwningSolution(selected), "matched --project");
        }

        // Multiple .csproj files — classify each via MSBuild evaluation so an executable/test project is
        // detected even when OutputType/IsTestProject come from an import (SDK defaults, Directory.Build.props,
        // the test SDK) a static parse can't see. Evaluation falls back to the static parse per-project when
        // the SDK/restore is unavailable. The effective build inputs (Configuration/arch/TFM/user -p) are
        // threaded in so a candidate whose markers are conditional on them classifies as it will build.
        var dirClassificationProps = BuildClassificationPropertyTokens(classificationInputs, solution: null);
        var (dirApps, dirTests) = await ClassifyRunnablesAsync(csprojs, dir, dirClassificationProps, classificationInputs, solution: null, cancellationToken);

        var dirPick = PickRunnableProject(dirApps, dirTests, out var dirPickedTest);
        if (dirApps.Count == 0 && TryResolveCppApp(dir, vcxprojs) is { } dirCppApp)
        {
            return dirCppApp;
        }

        if (dirPick is not null)
        {
            if (dirPickedTest)
            {
                LogRunningLoneTestProject(dirPick, dir.FullName);
            }

            return new RunInputResolution(WinAppRunMode.Project, dirPick, dir, FindOwningSolution(dirPick), "only runnable project");
        }

        // Zero or several runnable candidates → we cannot safely guess; require explicit selection. List only
        // the projects the user can actually run (matching the solution path) so the suggestion is valid.
        if (dirApps.Count == 0 && dirTests.Count == 0)
        {
            throw new ProjectRunException(
                $"No runnable app project found in '{dir.FullName}' ({FormatProjectNameList(csprojs.Select(p => p.Name))}). 'winapp run' requires an executable project (OutputType Exe or WinExe).");
        }

        // C++ apps lose auto-selection to C# apps but stay valid --project choices, so list them too.
        var dirCandidates = dirApps.Count > 0 ? [.. dirApps, .. vcxprojs.Where(IsCppApplicationProject)] : dirTests;
        var dirCandidateList = FormatProjectNameList(dirCandidates.Select(p => p.Name));
        var dirReason = dirApps.Count > 1
            ? $"Multiple runnable app projects found in '{dir.FullName}' ({dirCandidateList})"
            : $"Only test projects found in '{dir.FullName}' ({dirCandidateList})";
        var dirExample = Path.GetFileNameWithoutExtension(
            dirCandidates.Select(p => p.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).First());

        throw new ProjectRunException(
            $"{dirReason}. Specify which project to run, e.g. '{FormatDirectoryRunExample(dir, dirExample)}'.");
    }

    /// <summary>
    /// Resolves a directory with no top-level <c>.csproj</c>: a lone C++ application project (or the one
    /// <c>--project</c> names) runs in project mode; otherwise the directory stays a build-output folder.
    /// Read statically, so a build-output folder still needs no MSBuild.
    /// </summary>
    private static RunInputResolution ResolveCppDirectory(DirectoryInfo dir, string? projectSelector)
    {
        var vcxprojs = SafeEnumerateFiles(dir, "*.vcxproj");
        if (vcxprojs.Count == 0)
        {
            return CargoProjectService.FindCargoManifest(dir) is { } cargoManifest
                ? new RunInputResolution(WinAppRunMode.Cargo, cargoManifest, dir)
                : new RunInputResolution(WinAppRunMode.Folder, null, dir);
        }

        if (!string.IsNullOrWhiteSpace(projectSelector))
        {
            var selected = MatchProjectSelector(vcxprojs, projectSelector, dir)
                ?? throw new ProjectRunException(
                    $"--project '{projectSelector}' did not match a single .vcxproj in '{dir.FullName}'. Available: {FormatProjectNameList(vcxprojs.Select(p => p.Name))}.");
            return new RunInputResolution(WinAppRunMode.Project, selected, dir, FindOwningSolution(selected), "matched --project");
        }

        if (TryResolveCppApp(dir, vcxprojs) is { } app)
        {
            return app;
        }

        // Only C++ libraries (or none runnable): stay in folder mode. The run command reports a library-only
        // folder when no manifest is available either, since folder mode would only fail with "manifest not found".
        return new RunInputResolution(WinAppRunMode.Folder, null, dir);
    }

    /// <summary>
    /// Explains why a folder can't run when its only projects are C++ libraries, or returns null when the
    /// folder has no <c>.vcxproj</c> or contains a C++ application project.
    /// </summary>
    internal static string? DescribeCppLibraryOnlyFolder(DirectoryInfo dir)
    {
        var vcxprojs = SafeEnumerateFiles(dir, "*.vcxproj");
        if (vcxprojs.Count == 0 || vcxprojs.Any(IsCppApplicationProject))
        {
            return null;
        }

        return $"{FormatProjectNameList(vcxprojs.Select(p => p.Name))} in '{dir.FullName}' {(vcxprojs.Count == 1 ? "builds a library" : "build libraries")}, not an app, so there is nothing to run. " +
            "Run the app project that uses it, or pass a build-output folder that contains an app.";
    }

    /// <summary>
    /// Matches <c>--project</c> against C# and C++ projects in a folder. A selector naming a <c>.vcxproj</c>
    /// is tried against C++ projects first, so <c>Foo.vcxproj</c> isn't taken as <c>Foo.csproj</c> by stem.
    /// </summary>
    private static FileInfo? MatchCsOrCppProjectSelector(List<FileInfo> csprojs, List<FileInfo> vcxprojs, string selector, DirectoryInfo dir) =>
        selector.Trim().EndsWith(".vcxproj", StringComparison.OrdinalIgnoreCase)
            ? MatchProjectSelector(vcxprojs, selector, dir) ?? MatchProjectSelector(csprojs, selector, dir)
            : MatchProjectSelector(csprojs, selector, dir) ?? MatchProjectSelector(vcxprojs, selector, dir);

    /// <summary>
    /// The lone C++ application project among <paramref name="vcxprojs"/> as a project-mode resolution, or
    /// null when there is none. Several are ambiguous and require <c>--project</c>.
    /// </summary>
    private static RunInputResolution? TryResolveCppApp(DirectoryInfo dir, List<FileInfo> vcxprojs)
    {
        var apps = vcxprojs.Where(IsCppApplicationProject).ToList();
        return apps.Count switch
        {
            0 => null,
            1 => new RunInputResolution(WinAppRunMode.Project, apps[0], dir, FindOwningSolution(apps[0])),
            _ => throw new ProjectRunException(
                $"Multiple C++ application projects found in '{dir.FullName}' ({FormatProjectNameList(apps.Select(p => p.Name))}). Specify which project to run, e.g. '{FormatDirectoryRunExample(dir, apps.Select(p => p.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).First())}'."),
        };
    }

    /// <summary>
    /// Builds a copy-pasteable <c>winapp run [dir] --project &lt;name&gt;</c> example. The directory is made
    /// relative to the current working directory (and omitted when it IS the cwd) because a bare project
    /// file name would be resolved against the cwd, not the directory the user passed.
    /// </summary>
    private static string FormatDirectoryRunExample(DirectoryInfo dir, string projectName)
    {
        var relative = Path.GetRelativePath(Directory.GetCurrentDirectory(), dir.FullName);
        var dirArg = relative == "." ? string.Empty : $"{QuoteIfNeeded(relative)} ";
        return $"winapp run {dirArg}--project {QuoteIfNeeded(projectName)}";
    }

    private static string QuoteIfNeeded(string value) => value.Contains(' ') ? $"\"{value}\"" : value;

    /// <summary>
    /// Builds the "Available: …" hint for a failed <c>--project</c> match. Prefers the projects the user
    /// can actually run (apps first, then test projects) so a mismatch in a large solution doesn't dump a
    /// wall of library/build-only project names; falls back to every project name when classification
    /// surfaces nothing runnable, so the hint is never empty and still helps correct a typo. Runs only on
    /// the (already-failed) error path, so it adds no cost to a successful run.
    /// </summary>
    private async Task<string> BuildRunnableAvailableHintAsync(
        List<FileInfo> projects,
        DirectoryInfo workingDirectory,
        IReadOnlyList<string>? props,
        ProjectClassificationInputs? classificationInputs,
        FileInfo? solution,
        CancellationToken cancellationToken)
    {
        var (apps, tests) = await ClassifyRunnablesAsync(projects, workingDirectory, props, classificationInputs, solution, cancellationToken);
        var runnable = apps.Concat(tests).Select(p => p.Name).ToList();
        var names = runnable.Count > 0 ? runnable : projects.Select(p => p.Name);
        return FormatProjectNameList(names);
    }

    /// <summary>
    /// Maximum project names shown in a "which project?" error before the list is elided. A 100+ project
    /// solution otherwise emits an unreadable single-line wall of names; showing the first few alphabetically
    /// plus an accurate total keeps the message scannable while still conveying the scale (reviewer F5:
    /// "it gets long fast on a real solution").
    /// </summary>
    private const int MaxListedProjectNames = 12;

    /// <summary>
    /// Renders project names alphabetically as a comma-separated list, eliding the tail beyond
    /// <see cref="MaxListedProjectNames"/> as <c>… (+N more of M)</c> so the caller can still see the
    /// total. Used by every "specify --project" error so they stay consistent with each other.
    /// </summary>
    private static string FormatProjectNameList(IEnumerable<string> names)
    {
        var ordered = names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        if (ordered.Count <= MaxListedProjectNames)
        {
            return string.Join(", ", ordered);
        }

        var shown = string.Join(", ", ordered.Take(MaxListedProjectNames));
        return $"{shown}, … (+{ordered.Count - MaxListedProjectNames} more of {ordered.Count})";
    }

    /// <summary>True when the file is a solution (<c>.sln</c> or the newer XML <c>.slnx</c>).</summary>
    private static bool IsSolutionFile(FileInfo file) =>
        string.Equals(file.Extension, ".sln", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(file.Extension, ".slnx", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when the file is a .NET file-based app — a single <c>.cs</c> the SDK builds through a virtual
    /// <c>&lt;stem&gt;.cs.csproj</c>. Extension-only: the <c>#:</c> directives are optional (a bare
    /// <c>.cs</c> builds with SDK defaults), so requiring them would reject valid input.
    /// </summary>
    internal static bool IsSingleFileApp(FileInfo file) =>
        string.Equals(file.Extension, ".cs", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Collapses same-basename <c>.sln</c>/<c>.slnx</c> pairs — Visual Studio leaves BOTH side by side
    /// during .slnx migration — into a single entry, preferring the newer <c>.slnx</c>. Solutions with
    /// distinct base names are left untouched, so a genuinely multi-solution folder still requires an
    /// explicit choice. Without this, a folder mid-migration is wrongly rejected as "multiple solutions".
    /// </summary>
    private static List<FileInfo> CollapseSolutionMigrationPairs(List<FileInfo> solutions)
    {
        if (solutions.Count <= 1)
        {
            return solutions;
        }

        return solutions
            .GroupBy(s => Path.GetFileNameWithoutExtension(s.Name), StringComparer.OrdinalIgnoreCase)
            .Select(group =>
                group.FirstOrDefault(s => string.Equals(s.Extension, ".slnx", StringComparison.OrdinalIgnoreCase))
                ?? group.First())
            .ToList();
    }

    /// <summary>Matches any project entry in a classic <c>.sln</c>, capturing the (relative) project path (any type).</summary>
    [GeneratedRegex(
        "Project\\(\"\\{[^\"}]*\\}\"\\)\\s*=\\s*\"[^\"]*\",\\s*\"([^\"]+)\"",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SlnAnyProjectPathRegex();

    /// <summary>
    /// Enumerates top-level files in <paramref name="dir"/> matching any of <paramref name="patterns"/>
    /// (in order), returning an empty list when the directory can't be read (missing/locked/denied).
    /// </summary>
    private static List<FileInfo> SafeEnumerateFiles(DirectoryInfo dir, params string[] patterns)
    {
        try
        {
            return patterns
                .SelectMany(pattern => dir.EnumerateFiles(pattern, SearchOption.TopDirectoryOnly))
                .ToList();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return [];
        }
    }

    /// <summary>
    /// Finds the solution that owns a bare <c>.csproj</c> so a direct-file run defines <c>$(SolutionDir)</c>
    /// as <c>dotnet build &lt;sln&gt;</c> / VS do. Walks up from the project directory; at the nearest ancestor
    /// with any <c>.sln</c>/<c>.slnx</c>, prefers a solution that lists this project, else attaches a lone
    /// solution whose listing is indeterminate (empty/unreadable) by locality. A lone solution that CONFIRMS
    /// the project is absent — or several non-listing solutions — is not guessed; the walk continues upward,
    /// returning null when no solution demonstrably owns the project.
    /// </summary>
    private static FileInfo? FindOwningSolution(FileInfo csproj)
    {
        for (var dir = csproj.Directory; dir is not null; dir = dir.Parent)
        {
            var solutions = SafeEnumerateFiles(dir, "*.sln", "*.slnx")
                .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (solutions.Count == 0)
            {
                continue;
            }

            // Prefer a solution at this level that actually lists the project (deterministic: alpha order).
            var owning = solutions.FirstOrDefault(s => InspectSolutionOwnership(s, csproj) == SolutionOwnership.Lists);
            if (owning is not null)
            {
                return owning;
            }

            // No solution here lists the project. Attach a lone solution by locality ONLY when its listing
            // can't be inspected (empty/unreadable) — as a developer would open that one in VS. When exactly
            // one solution is readable and CONFIRMS the project is absent, don't fabricate ownership (that
            // would inject an unrelated $(SolutionDir)/Solution* set). Keep walking, then fall back to null.
            if (solutions.Count == 1 && InspectSolutionOwnership(solutions[0], csproj) == SolutionOwnership.Indeterminate)
            {
                return solutions[0];
            }
        }

        return null;
    }

    /// <summary>Whether a solution file demonstrably owns a project.</summary>
    private enum SolutionOwnership
    {
        /// <summary>The solution lists the project.</summary>
        Lists,

        /// <summary>The solution was read and lists real projects, but not this one → definitively not owned.</summary>
        ConfirmedAbsent,

        /// <summary>The solution couldn't be read, or parsed to no project entries → ownership unknown.</summary>
        Indeterminate,
    }

    /// <summary>
    /// Inspects whether a solution owns a project, distinguishing a CONFIRMED-absent solution (readable,
    /// lists real projects, none match) from an <see cref="SolutionOwnership.Indeterminate"/> one
    /// (unreadable, or zero entries). Parses the solution text directly (no <c>dotnet</c> shell-out):
    /// classic <c>.sln</c> via regex, <c>.slnx</c> via XML; each path resolved relative to the solution dir.
    /// </summary>
    private static SolutionOwnership InspectSolutionOwnership(FileInfo solution, FileInfo project)
    {
        string text;
        try
        {
            text = File.ReadAllText(solution.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SolutionOwnership.Indeterminate;
        }

        var solutionDir = solution.Directory?.FullName ?? Directory.GetCurrentDirectory();
        // Compare against projects of the target's own type (.csproj or .vcxproj).
        var relativePaths = (string.Equals(solution.Extension, ".slnx", StringComparison.OrdinalIgnoreCase)
                ? ExtractSlnxAllProjectPaths(text)
                : ExtractSlnAllProjectPaths(text))
            .Where(p => p.EndsWith(project.Extension, StringComparison.OrdinalIgnoreCase));

        var sawProject = false;
        foreach (var relative in relativePaths)
        {
            var full = TryResolveSolutionRelativePath(solutionDir, relative);
            if (full is null)
            {
                continue;
            }

            sawProject = true;
            if (string.Equals(full, project.FullName, StringComparison.OrdinalIgnoreCase))
            {
                return SolutionOwnership.Lists;
            }
        }

        // Read a real, non-empty project list without a match → confirmed absent. An empty/opaque list
        // (nothing parsed) leaves ownership unknown.
        return sawProject ? SolutionOwnership.ConfirmedAbsent : SolutionOwnership.Indeterminate;
    }

    /// <summary>
    /// True when a solution file lists the given project. Thin wrapper over
    /// <see cref="InspectSolutionOwnership"/> for callers that only need the yes/no answer.
    /// </summary>
    private static bool SolutionListsProject(FileInfo solution, FileInfo project) =>
        InspectSolutionOwnership(solution, project) == SolutionOwnership.Lists;

    /// <summary>Extracts every listed project path (any type) from a classic <c>.sln</c> file.</summary>
    private static List<string> ExtractSlnAllProjectPaths(string text) =>
        SolutionProjectReader.ExtractSlnAllProjectPaths(text);

    /// <summary>Extracts every listed project path (any type) from an XML <c>.slnx</c> solution.</summary>
    private static List<string> ExtractSlnxAllProjectPaths(string text) =>
        SolutionProjectReader.ExtractSlnxAllProjectPaths(text);

    /// <summary>Extracts the relative <c>.csproj</c> paths from an XML <c>.slnx</c> solution.</summary>
    private static List<string> ExtractSlnxProjectPaths(string text) =>
        ExtractSlnxAllProjectPaths(text)
            .Where(p => p.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .ToList();

    /// <summary>Managed project types that <c>dotnet restore</c> handles on a VS-less host.</summary>
    private static readonly string[] ManagedProjectExtensions = [".csproj", ".vbproj", ".fsproj"];

    /// <summary>True when the project path is a dotnet-restorable managed type (<c>.csproj</c>/<c>.vbproj</c>/<c>.fsproj</c>).</summary>
    private static bool IsManagedProjectPath(string path) =>
        ManagedProjectExtensions.Any(ext => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// What a solution build must restore besides the target.
    /// </summary>
    /// <param name="ManagedSiblings">
    /// Managed projects on disk, excluding the target and projects that reference it, in solution order.
    /// </param>
    /// <param name="ManagedSiblingEntries">
    /// The same projects as the solution spells them, which a solution filter must repeat verbatim.
    /// </param>
    /// <param name="MissingProjects">Listed projects that aren't on disk, as the solution spells them.</param>
    /// <param name="CanUseSolutionFilter">
    /// Whether MSBuild can read the solution without opening entries winapp didn't vet. MSBuild opens every
    /// <c>.etp</c> entry a solution lists, and the files it references, even through a solution filter, and
    /// it decodes <c>%XX</c> escapes in entries; either can lead it to a share.
    /// </param>
    internal sealed record SolutionRestorePlan(
        IReadOnlyList<FileInfo> ManagedSiblings,
        IReadOnlyList<string> ManagedSiblingEntries,
        IReadOnlyList<string> MissingProjects,
        bool CanUseSolutionFilter = true);

    /// <summary>
    /// Computes the restore plan for a solution build. VS (and <c>dotnet build &lt;sln&gt;</c>) restore the
    /// <em>whole solution</em> before building — including build-dependency projects that aren't
    /// <c>ProjectReference</c>s of the target — whereas <c>winapp run</c> restores only the target, so those
    /// siblings lack a <c>project.assets.json</c> and the build fails with <c>NETSDK1004</c>. Enumerates the
    /// solution's listed projects from its text (no shell-out) and returns the managed siblings on disk to
    /// restore, excluding the target, plus the listed projects that are missing (for example, in an
    /// uninitialized git submodule). Rooted and reparse-redirected entries are left out entirely.
    /// </summary>
    internal static SolutionRestorePlan ComputeSolutionRestorePlan(FileInfo solution, FileInfo target)
    {
        string text;
        try
        {
            text = File.ReadAllText(solution.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SolutionRestorePlan([], [], []);
        }

        var solutionDir = solution.Directory?.FullName ?? Directory.GetCurrentDirectory();
        var entries = string.Equals(solution.Extension, ".slnx", StringComparison.OrdinalIgnoreCase)
            ? ExtractSlnxAllProjectPaths(text)
            : ExtractSlnAllProjectPaths(text);

        // Drop classic-.sln solution-folder entries (their "path" is the folder name, no ...proj extension).
        var projectPaths = entries.Where(p => p.EndsWith("proj", StringComparison.OrdinalIgnoreCase)).ToList();

        var siblings = new List<FileInfo>();
        var siblingEntries = new List<string>();
        var missing = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var relative in projectPaths)
        {
            // TryResolve rejects rooted and reparse-redirected entries, so File.Exists below never probes a share.
            var full = TryResolveSolutionRelativePath(solutionDir, relative);
            if (full is null || !seen.Add(full))
            {
                continue;
            }
            if (!File.Exists(full))
            {
                missing.Add(relative);
                continue;
            }

            if (IsManagedProjectPath(relative) && !string.Equals(full, target.FullName, StringComparison.OrdinalIgnoreCase))
            {
                siblings.Add(new FileInfo(full));
                siblingEntries.Add(relative);
            }
        }

        // A sibling that references the target (such as a unit test project) can't be a build dependency
        // of it, and restoring it would also restore the target through that reference, with the solution
        // restore's RuntimeIdentifiers instead of the build's. The two restores would then keep rewriting
        // the target's project.assets.json, so leave such siblings to their own builds.
        var referencesTarget = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        for (var i = siblings.Count - 1; i >= 0; i--)
        {
            if (ReachesProject(siblings[i], target, referencesTarget))
            {
                siblings.RemoveAt(i);
                siblingEntries.RemoveAt(i);
            }
        }

        // Check the raw text and the parsed entries (a .slnx path can be spelled with XML character references).
        // MSBuild also decodes %XX escapes in an entry, so the file it opens may not be the one vetted above.
        var canUseSolutionFilter = !text.Contains(".etp", StringComparison.OrdinalIgnoreCase)
            && !entries.Any(entry => entry.Contains(".etp", StringComparison.OrdinalIgnoreCase) || entry.Contains('%'));

        return new SolutionRestorePlan(siblings, siblingEntries, missing, canUseSolutionFilter);
    }

    /// <summary>
    /// True when <paramref name="target"/> is in <paramref name="start"/>'s <c>ProjectReference</c> closure,
    /// as declared in the project files. Build-only references count, since restore follows them too.
    /// References spelled with MSBuild properties or globs, under a <c>Condition</c>, or inside a
    /// <c>Target</c> are ignored, since they can't be followed or may not apply.
    /// <paramref name="cache"/> holds results per project and may be shared across calls for one target.
    /// </summary>
    private static bool ReachesProject(FileInfo start, FileInfo target, Dictionary<string, bool> cache)
    {
        if (cache.TryGetValue(start.FullName, out var cached))
        {
            return cached;
        }

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { start.FullName };
        var queue = new Queue<FileInfo>();
        queue.Enqueue(start);
        var reaches = false;
        while (!reaches && queue.Count > 0 && visited.Count <= MaxProjectReferenceClosure)
        {
            var current = queue.Dequeue();
            XDocument doc;
            try
            {
                doc = XDocument.Load(current.FullName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
            {
                continue;
            }

            // A conditional reference, or one inside a target, may not apply to this build, so it doesn't
            // count. Keeping such a sibling in the restore is the safe choice.
            var includes = doc.Descendants()
                .Where(e => e.Name.LocalName == "ProjectReference"
                    && !e.AncestorsAndSelf().Any(a => a.Attribute("Condition") is not null || a.Name.LocalName == "Target"))
                .Select(e => e.Attribute("Include")?.Value)
                .Where(include => !string.IsNullOrWhiteSpace(include))
                .SelectMany(include => include!.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            foreach (var include in includes)
            {
                if (!TryResolveReferencePath(current, include, out var reference) || !visited.Add(reference.FullName))
                {
                    continue;
                }

                if (string.Equals(reference.FullName, target.FullName, StringComparison.OrdinalIgnoreCase)
                    || (cache.TryGetValue(reference.FullName, out var known) && known))
                {
                    reaches = true;
                    break;
                }

                queue.Enqueue(reference);
            }
        }

        cache[start.FullName] = reaches;
        return reaches;
    }

    /// <summary>
    /// Resolves the runnable app project out of a solution and records the solution on the result so the
    /// build defines <c>$(SolutionDir)</c>. A classic <c>.sln</c>'s project list comes from <c>dotnet sln
    /// list</c>; an XML <c>.slnx</c> is parsed locally. Each candidate is classified with the same MSBuild
    /// evaluation used for a multi-<c>.csproj</c> directory. Exactly one launchable (non-test executable)
    /// project is required unless a matching <c>--project</c> selector is supplied. C++ application
    /// projects (<c>.vcxproj</c>) are read from the solution text and are candidates only when no C#
    /// project is runnable.
    /// </summary>
    private async Task<RunInputResolution> ResolveSolutionAsync(FileInfo solution, string? projectSelector, ProjectClassificationInputs? classificationInputs, CancellationToken cancellationToken, bool allowFolderFallback = false)
    {
        var solutionDir = solution.Directory ?? new DirectoryInfo(Directory.GetCurrentDirectory());

        // C++ projects are read from the solution text. A C++-only solution never needs the .NET SDK.
        List<FileInfo> listed;
        try
        {
            listed = ReadSolutionProjectsFromText(
                solution,
                solutionDir,
                string.Equals(solution.Extension, ".slnx", StringComparison.OrdinalIgnoreCase) ? ExtractSlnxAllProjectPaths : ExtractSlnAllProjectPaths);
        }
        catch (ProjectRunException)
        {
            // Unreadable here: the .csproj path below reports it as before.
            listed = [];
        }

        var cppProjects = listed.Where(IsCppProject).ToList();

        // A --project naming a C++ project resolves from the solution text, so it never needs the .NET SDK (or
        // even a working one) to inspect the solution's C# projects.
        if (!string.IsNullOrWhiteSpace(projectSelector)
            && MatchCsOrCppProjectSelector(
                listed.Where(p => string.Equals(p.Extension, ".csproj", StringComparison.OrdinalIgnoreCase)).ToList(),
                cppProjects, projectSelector, solutionDir) is { } textSelected
            && IsCppProject(textSelected))
        {
            return new RunInputResolution(WinAppRunMode.Project, textSelected, textSelected.Directory ?? solutionDir, solution, "matched --project");
        }

        var projects = cppProjects.Count == 0 || listed.Any(p => string.Equals(p.Extension, ".csproj", StringComparison.OrdinalIgnoreCase))
            ? await GetSolutionProjectsAsync(solution, solutionDir, cancellationToken)
            : [];

        if (projects.Count == 0 && cppProjects.Count == 0)
        {
            // A solution that lists no .csproj or .vcxproj has nothing runnable. A directory input
            // degrades to folder mode; an explicit .sln keeps the error.
            if (allowFolderFallback)
            {
                return new RunInputResolution(WinAppRunMode.Folder, null, solutionDir);
            }

            throw new ProjectRunException(
                $"No .csproj or .vcxproj projects were found in '{solution.Name}'. 'winapp run' needs a runnable C# or C++ app project in the solution.");
        }

        // An explicit --project selector short-circuits classification.
        if (!string.IsNullOrWhiteSpace(projectSelector))
        {
            var selected = MatchProjectSelector([.. projects, .. cppProjects], projectSelector, solutionDir);
            if (selected is null)
            {
                // List only the runnable projects (not every project in the solution) so a large solution
                // doesn't dump 100+ names, most of which the user can't run.
                var available = projects.Count > 0
                    ? await BuildRunnableAvailableHintAsync(
                        projects, solutionDir, BuildClassificationPropertyTokens(classificationInputs, solution),
                        classificationInputs, solution, cancellationToken)
                    : FormatProjectNameList(cppProjects.Select(p => p.Name));
                throw new ProjectRunException(
                    $"--project '{projectSelector}' did not match a single project in '{solution.Name}'. Available: {available}.");
            }

            return new RunInputResolution(WinAppRunMode.Project, selected, selected.Directory ?? solutionDir, solution, "matched --project");
        }

        var solutionProps = BuildClassificationPropertyTokens(classificationInputs, solution);
        var (apps, tests) = projects.Count > 0
            ? await ClassifyRunnablesAsync(projects, solutionDir, solutionProps, classificationInputs, solution, cancellationToken)
            : (new List<FileInfo>(), new List<FileInfo>());

        // C++ application projects are candidates only when no C# app is runnable, so a C# app with a
        // native helper .exe keeps resolving to the C# app, and a C++ app still wins over C# test projects.
        if (apps.Count == 0)
        {
            apps = cppProjects.Where(IsCppApplicationProject).ToList();
        }

        var pick = PickRunnableProject(apps, tests, out var pickedTest);
        if (pick is not null)
        {
            if (pickedTest)
            {
                LogRunningLoneTestProject(pick, solution.Name);
            }

            return new RunInputResolution(WinAppRunMode.Project, pick, pick.Directory ?? solutionDir, solution, "only runnable project");
        }

        // Zero or several runnable app projects → we don't emulate VS's startup-project selection; require
        // an explicit --project so the wrong app is never launched. (A lone test project auto-runs above.)
        // Exception: a directory input whose sole solution has NO runnable project (libraries only) degrades
        // to folder mode, mirroring the lone non-runnable .csproj path; an explicit .sln always errors.
        if (allowFolderFallback && apps.Count == 0 && tests.Count == 0)
        {
            return new RunInputResolution(WinAppRunMode.Folder, null, solutionDir);
        }

        var candidatePool = apps.Count > 0
            // C++ apps lose auto-selection to C# apps but stay valid --project choices, so list them too.
            ? apps.Concat(cppProjects.Where(IsCppApplicationProject)).DistinctBy(p => p.FullName, StringComparer.OrdinalIgnoreCase).ToList()
            : (tests.Count > 0 ? tests : [.. projects, .. cppProjects]);
        var candidateList = FormatProjectNameList(candidatePool.Select(p => p.Name));
        string reason;
        if (apps.Count > 1)
        {
            reason = $"'{solution.Name}' contains multiple runnable app projects ({candidateList})";
        }
        else if (tests.Count > 1)
        {
            reason = $"'{solution.Name}' contains only test projects ({candidateList})";
        }
        else
        {
            reason = $"No runnable app project was found in '{solution.Name}' ({candidateList})";
        }

        throw new ProjectRunException(
            $"{reason}. Specify which project to run with --project <name>.");
    }

    /// <summary>
    /// Classifies each candidate project into runnable apps and runnable test projects via
    /// <see cref="IProjectDetectionService.ClassifyRunnableAsync"/>. Non-runnable projects (libraries,
    /// etc.) are dropped. Test projects are kept separate so <see cref="PickRunnableProject"/> can prefer
    /// a real app but still fall back to a lone test project.
    /// </summary>
    private async Task<(List<FileInfo> Apps, List<FileInfo> Tests)> ClassifyRunnablesAsync(
        List<FileInfo> projects,
        DirectoryInfo workingDirectory,
        IReadOnlyList<string>? extraMsbuildProperties,
        ProjectClassificationInputs? classificationInputs,
        FileInfo? solution,
        CancellationToken cancellationToken)
    {
        // Each project's classification spawns up to two `dotnet` evaluations, so a large solution (100+
        // projects) ran for minutes when done sequentially. Classify with bounded parallelism instead —
        // the per-project work is independent — while capping concurrency so we don't spawn a dotnet
        // process storm. Results are reassembled in the original project order so the candidate lists and
        // auto-selection stay deterministic regardless of completion order.
        var degree = Math.Max(1, Math.Min(Environment.ProcessorCount, projects.Count));
        using var throttle = new SemaphoreSlim(degree);
        var kinds = new ProjectRunnability[projects.Count];

        var classifyTasks = projects.Select(async (project, index) =>
        {
            await throttle.WaitAsync(cancellationToken);
            try
            {
                var projectProps = await AddEffectiveFrameworkForClassificationAsync(
                    project, workingDirectory, extraMsbuildProperties, classificationInputs, solution, cancellationToken);
                kinds[index] = await projectDetectionService.ClassifyRunnableAsync(project, workingDirectory, projectProps, cancellationToken);
            }
            finally
            {
                throttle.Release();
            }
        });

        await Task.WhenAll(classifyTasks);

        var apps = new List<FileInfo>();
        var tests = new List<FileInfo>();
        for (var i = 0; i < projects.Count; i++)
        {
            switch (kinds[i])
            {
                case ProjectRunnability.App:
                    apps.Add(projects[i]);
                    break;
                case ProjectRunnability.Test:
                    tests.Add(projects[i]);
                    break;
            }
        }

        return (apps, tests);
    }

    /// <summary>
    /// Appends <c>-p:TargetFramework=&lt;first&gt;</c> to a candidate's classification properties when it is
    /// multi-targeted and the user gave no <c>--framework</c>, so the classify evaluate reads
    /// <c>OutputType</c>/test markers on the SAME inner single-TFM node the build pins. Without this, a
    /// project whose executable <c>OutputType</c> is conditional on <c>$(TargetFramework)</c> evaluates on
    /// the cross-targeting outer node (empty TFM) → appears non-runnable → auto-selection fails before the
    /// build. Reuses <see cref="ResolveEffectiveFrameworkAsync"/>, which no-ops for single-targeted projects
    /// and when a TFM can't be resolved (SDK-less / pre-restore).
    /// </summary>
    private async Task<IReadOnlyList<string>?> AddEffectiveFrameworkForClassificationAsync(
        FileInfo project,
        DirectoryInfo workingDirectory,
        IReadOnlyList<string>? extraMsbuildProperties,
        ProjectClassificationInputs? classificationInputs,
        FileInfo? solution,
        CancellationToken cancellationToken)
    {
        // Nothing to resolve when arch didn't resolve (inputs null) or the user already pinned a TFM (then
        // BuildClassificationPropertyTokens already threaded -p:TargetFramework in).
        if (classificationInputs is null || !string.IsNullOrWhiteSpace(classificationInputs.Framework))
        {
            return extraMsbuildProperties;
        }

        var probe = new ProjectRunOptions(
            classificationInputs.Configuration,
            classificationInputs.Architecture,
            Framework: null,
            NoBuild: true,
            NoRestore: true,
            classificationInputs.Properties,
            Solution: solution);

        var resolved = await ResolveEffectiveFrameworkAsync(project, probe, workingDirectory, cancellationToken);
        if (string.IsNullOrWhiteSpace(resolved.Framework))
        {
            return extraMsbuildProperties;
        }

        return [.. extraMsbuildProperties ?? [], $"-p:TargetFramework={resolved.Framework}"];
    }

    /// <summary>
    /// Auto-selection: a single real app wins; test projects are skipped when any app exists; a lone test
    /// project (tests-only solution) is run as a convenience. Any other shape (several apps, several
    /// tests-only, none) returns null so the caller can require an explicit <c>--project</c>.
    /// </summary>
    private static FileInfo? PickRunnableProject(List<FileInfo> apps, List<FileInfo> tests, out bool pickedTestProject)
    {
        pickedTestProject = false;

        if (apps.Count == 1)
        {
            return apps[0];
        }

        if (apps.Count == 0 && tests.Count == 1)
        {
            pickedTestProject = true;
            return tests[0];
        }

        return null;
    }

    private void LogRunningLoneTestProject(FileInfo project, string sourceName)
    {
        // Courtesy note that obeys the output mode: gate on Information so --json keeps stdout a pure JSON
        // envelope and --quiet suppresses it. Runs during input resolution, ahead of the command's own
        // gating, so it must self-gate.
        if (!logger.IsEnabled(LogLevel.Information))
        {
            return;
        }

        ansiConsole.MarkupLineInterpolated(
            $"{UiSymbols.Note} No runnable app project found in '{sourceName}'; running the only runnable project '{project.Name}', which is a test project.");
    }

    /// <summary>
    /// Lists the C# projects in a solution, resolving each to an absolute <see cref="FileInfo"/>.
    /// Non-<c>.csproj</c> projects are excluded (<c>winapp run</c> builds/launches managed app projects).
    /// A classic <c>.sln</c> is enumerated via <c>dotnet sln list</c>; an XML <c>.slnx</c> is parsed directly
    /// (<c>dotnet sln list</c> needs SDK 9.0.200+ for <c>.slnx</c>, but the target <c>.csproj</c> is what
    /// gets built, so no <c>.slnx</c>-aware SDK is required).
    /// </summary>
    private async Task<List<FileInfo>> GetSolutionProjectsAsync(FileInfo solution, DirectoryInfo solutionDir, CancellationToken cancellationToken)
    {
        // A solution's purpose is to build, so a missing/too-old SDK is always fatal — surface the
        // actionable install/upgrade message rather than masking it as a folder-mode miss.
        var sdkError = await CheckSdkAsync(solutionDir, cancellationToken);
        if (sdkError != null)
        {
            throw new ProjectRunException(sdkError);
        }

        // .slnx: parse locally (dotnet sln list needs SDK 9.0.200+ for .slnx; our 8.0.100 floor doesn't
        // cover it). We build the resolved .csproj directly, so only the local XML parse is needed.
        if (string.Equals(solution.Extension, ".slnx", StringComparison.OrdinalIgnoreCase))
        {
            return ReadSolutionProjectsFromText(solution, solutionDir, ExtractSlnxProjectPaths);
        }

        var arguments = WindowsCommandLine.JoinArguments(["sln", solution.FullName, "list"]) ?? string.Empty;

        int exitCode;
        string stdout;
        string stderr;
        try
        {
            (exitCode, stdout, stderr) = await dotNetService.RunDotnetCommandAsync(solutionDir, arguments, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Honor Ctrl+C during solution discovery instead of reporting it as an unreadable solution.
            throw;
        }
        catch (Exception ex)
        {
            throw new ProjectRunException(
                $"Could not read the solution '{solution.Name}' ('dotnet sln list' failed): {ex.Message}");
        }

        if (exitCode != 0)
        {
            var detail = string.Join(Environment.NewLine,
                new[] { stdout, stderr }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.TrimEnd()));
            throw new ProjectRunException(
                $"Could not read the solution '{solution.Name}' ('dotnet sln list' exited {exitCode}). {detail}".TrimEnd());
        }

        var resolved = stdout
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            // Skip the `dotnet sln list` header ("Project(s)" and its dashed underline) and non-.csproj entries.
            .Where(raw => !(raw.All(c => c == '-') || string.Equals(raw, "Project(s)", StringComparison.OrdinalIgnoreCase)))
            .Where(raw => raw.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .Select(raw => TryResolveSolutionRelativePath(solutionDir.FullName, raw))
            .Where(full => full is not null)
            .Select(full => full!);

        return DistinctProjectFiles(resolved);
    }

    /// <summary>
    /// Normalizes a solution-relative project path (either slash flavor) and resolves it to an absolute path
    /// under <paramref name="solutionDir"/>. Returns <c>null</c> when the path is malformed so callers skip
    /// it.
    /// </summary>
    private static string? TryResolveSolutionRelativePath(string solutionDir, string relative) =>
        SolutionProjectReader.TryResolveRelativePath(solutionDir, relative);

    /// <summary>De-duplicates absolute project paths (case-insensitive) into <see cref="FileInfo"/> entries, preserving first-seen order.</summary>
    private static List<FileInfo> DistinctProjectFiles(IEnumerable<string> fullPaths)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<FileInfo>();
        foreach (var full in fullPaths)
        {
            if (seen.Add(full))
            {
                files.Add(new FileInfo(full));
            }
        }

        return files;
    }

    /// <summary>
    /// Reads a solution file's text and resolves the relative <c>.csproj</c> paths (via
    /// <paramref name="extractProjectPaths"/>) to absolute, de-duplicated <see cref="FileInfo"/> entries.
    /// Used for the pure-text solution formats (<c>.slnx</c>). Throws <see cref="ProjectRunException"/> when
    /// the solution can't be read.
    /// </summary>
    private static List<FileInfo> ReadSolutionProjectsFromText(
        FileInfo solution,
        DirectoryInfo solutionDir,
        Func<string, List<string>> extractProjectPaths)
    {
        string text;
        try
        {
            text = File.ReadAllText(solution.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ProjectRunException(
                $"Could not read the solution '{solution.Name}': {ex.Message}");
        }

        var resolved = extractProjectPaths(text)
            .Select(relative => TryResolveSolutionRelativePath(solutionDir.FullName, relative))
            .Where(full => full is not null)
            .Select(full => full!);

        return DistinctProjectFiles(resolved);
    }

    /// <summary>
    /// Matches a <c>--project</c> selector against candidate projects by full path, file name (with or
    /// without the <c>.csproj</c> extension). Returns the single match, or null when zero or several
    /// candidates match (ambiguous).
    /// </summary>
    internal static FileInfo? MatchProjectSelector(IReadOnlyList<FileInfo> projects, string selector, DirectoryInfo baseDir)
    {
        var trimmed = selector.Trim();
        // Resolve a path-style selector against the input/solution directory (not the process cwd). --project
        // is user input: an unsupported path format makes Path.GetFullPath throw — treat that as "no match"
        // so the caller emits the normal selector error rather than leaking an exception.
        string rooted;
        try
        {
            rooted = Path.GetFullPath(trimmed, baseDir.FullName);
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException)
        {
            return null;
        }

        var matches = projects.Where(p =>
            string.Equals(p.FullName, rooted, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFileNameWithoutExtension(p.Name), trimmed, StringComparison.OrdinalIgnoreCase))
            .ToList();

        // A relative path-style selector may not be rooted where we computed. Fall back to matching the
        // selector while honoring its directory intent: a selector with a directory component suffix-matches
        // the full path (so `src/App/App.csproj` resolves there yet a different same-named project isn't
        // picked); a bare leaf falls back to a name match. A fully qualified selector is exact — no fallback.
        if (matches.Count == 0 && !Path.IsPathFullyQualified(trimmed))
        {
            var normalized = trimmed.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            if (normalized.Contains(Path.DirectorySeparatorChar))
            {
                var suffix = Path.DirectorySeparatorChar + normalized;
                matches = projects.Where(p => p.FullName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            else if (!string.IsNullOrEmpty(normalized))
            {
                matches = projects.Where(p =>
                    string.Equals(p.Name, normalized, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(Path.GetFileNameWithoutExtension(p.Name), Path.GetFileNameWithoutExtension(normalized), StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }
        }

        return matches.Count == 1 ? matches[0] : null;
    }
}

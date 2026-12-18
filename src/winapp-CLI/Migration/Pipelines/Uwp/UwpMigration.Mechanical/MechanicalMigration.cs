// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

using UwpMigration.Contracts;


namespace UwpMigration.Mechanical;

/// <summary>
/// Performs the deterministic portion of a UWP to WinUI 3 migration and records known residual work.
/// </summary>
public static partial class MechanicalMigration
{

    // Files that must NOT be copied from the UWP source into the WinUI target: build artifacts,
    // project/solution system files, IDE state, packaging outputs, and private signing material.
    // Everything else — including fonts, JSON/XML data, audio/video, shaders and other project
    // content — is copied so the migrated code never references a missing runtime asset.
    // (Directories such as bin/obj are already pruned by ExcludeDirSegments; Package.appxmanifest
    // is handled by PreserveUwpReferences.)
    private static readonly string[] DoNotCopyExtensions =
    [
        ".csproj", ".vcxproj", ".vbproj", ".shproj", ".projitems", ".sln", ".slnf",
        ".user", ".suo", ".cache", ".vsidx", ".pdb", ".ilk", ".exp", ".idb", ".tlog",
        ".exe", ".dll", ".lib", ".obj", ".appxmanifest",
        ".appx", ".msix", ".appxbundle", ".appxupload", ".nupkg", ".snupkg",
        // Private signing material — must never be copied into (and risk being committed with)
        // the migrated project.
        ".pfx", ".snk", ".p12", ".pvk", ".key"
    ];

    private static readonly string[] ExcludeDirSegments =
    [
        "bin", "obj", ".uwp-source", ".migration-evidence", ".vs", ".git", ".github", ".copilot"
    ];

    private static readonly HashSet<string> AllowedExistingOutputEntries =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".git",
            ".github"
        };

    private const string RidFixMarker = "<!-- arm64-f5-fix:winapp-migrate-uwp-scaffold -->";
    private const string PresentationXamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private const string WinUiControlsNamespace = "using:Microsoft.UI.Xaml.Controls";
    private const string XamlLanguageNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly HashSet<string> ItemsStackPanelCompatibleAttributes =
        new(StringComparer.Ordinal)
        {
            "AllowDrop",
            "AreStickyGroupHeadersEnabled",
            "Background",
            "CacheLength",
            "CacheMode",
            "ChildrenTransitions",
            "Clip",
            "CompositeMode",
            "DataContext",
            "FlowDirection",
            "GroupHeaderPlacement",
            "Height",
            "HorizontalAlignment",
            "IsHitTestVisible",
            "Language",
            "ManipulationMode",
            "Margin",
            "MaxHeight",
            "MaxWidth",
            "MinHeight",
            "MinWidth",
            "Name",
            "Opacity",
            "Orientation",
            "RenderTransform",
            "RenderTransformOrigin",
            "RequestedTheme",
            "Resources",
            "Tag",
            "Transitions",
            "UseLayoutRounding",
            "VerticalAlignment",
            "Visibility",
            "Width"
        };

    private static readonly HashSet<string> CompatibleXamlDirectives =
        new(StringComparer.Ordinal)
        {
            "DeferLoadStrategy",
            "Key",
            "Load",
            "Name",
            "Phase",
            "Uid"
        };

    public sealed partial class Engine(
        IProcessRunner processRunner,
        IMsBuildProjectItemEvaluator msBuildProjectItemEvaluator)
    {
        internal Func<DirectoryInfo, string, string, CancellationToken, Task<ProcessResult>>? ScaffoldWinUiProjectAsync { get; init; }

        public Task<int> MigrateAsync(
            MigrationRequest request,
            CancellationToken cancellationToken = default) =>
            InvokeCore(request, cancellationToken);

        private async Task<int> InvokeCore(
            MigrationRequest request,
            CancellationToken cancellationToken)
        {
            var source = request.Source;
            var target = request.Output;

            var sourceRoot = source.FullName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var targetRoot = target.FullName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            Console.Out.WriteLine("==> winapp migrate uwp create");
            Console.Out.WriteLine($"    Source : {sourceRoot}");
            Console.Out.WriteLine($"    Output : {targetRoot}");

            if (TryFindReparsePointAncestor(sourceRoot, out var sourceReparsePoint))
            {
                Console.Out.WriteLine(
                    $"[ERROR] Source directory cannot be a reparse point or have a reparse-point ancestor: {sourceReparsePoint}");
                return 1;
            }

            if (TryFindReparsePointAncestor(targetRoot, out var targetReparsePoint))
            {
                Console.Out.WriteLine(
                    $"[ERROR] Output directory cannot be a reparse point or have a reparse-point ancestor: {targetReparsePoint}");
                return 1;
            }

            // Reject overlapping paths: copying a directory onto itself, or into/from an
            // ancestor, corrupts the source or loops the WinUI scaffold back through the copy.
            if (PathsOverlap(sourceRoot, targetRoot))
            {
                Console.Out.WriteLine("[ERROR] Source and target must be two distinct, non-nested directories.");
                return 1;
            }

            var sourceFiles = CreateSourceFileInventory(sourceRoot, out var uninspectedSourcePaths);

            // Verify the advertised prerequisites before mutating any files.
            if (!TrySelectSourceProject(sourceRoot, sourceFiles, out var sourceProject, out var sourceError))
            {
                Console.Out.WriteLine($"[ERROR] {sourceError}");
                return 1;
            }

            if (!TryResolveSourceWorkspace(sourceRoot, request.SourceWorkspace, out var sourceWorkspace, out var workspaceError))
            {
                Console.Out.WriteLine($"[ERROR] {workspaceError}");
                return 1;
            }
            var dependencies = AnalyzeSourceDependencies(sourceRoot, sourceProject, sourceWorkspace);
            PlanSourceProjects(sourceRoot, sourceProject!, dependencies);
            if (sourceFiles.Any(file => Path.GetRelativePath(sourceRoot, file).Split(Path.DirectorySeparatorChar)[0]
                    .Equals(MigratedProjectsDirectory, StringComparison.OrdinalIgnoreCase))
                || dependencies.Projects.Where(project => project.MigrationStatus is "planned" or "entry-project")
                    .Any(project => Directory.Exists(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(project.Path, sourceRoot))!, SharedFilesDirectory)))
                || dependencies.Projects.Any(project => PathsOverlap(
                    Path.GetDirectoryName(Path.GetFullPath(project.Path, sourceRoot))!, targetRoot)))
            {
                Console.Out.WriteLine("[ERROR] The output overlaps a source dependency, or the source uses a reserved .migration-projects/.migration-files directory.");
                return 1;
            }
            var libraryRoots = dependencies.Projects.Where(project => project.MigrationStatus == "planned")
                .Select(project => Path.GetDirectoryName(Path.GetFullPath(project.Path, sourceRoot))!).ToList();
            sourceFiles = sourceFiles.Where(file => !libraryRoots.Any(root =>
                root.StartsWith(sourceRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && file.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))).ToList();

            var unsupportedOutputEntries = GetUnsupportedOutputEntries(targetRoot);
            if (unsupportedOutputEntries.Count > 0)
            {
                Console.Out.WriteLine(
                    "[ERROR] Output directory may contain only supported control-plane metadata " +
                    $"(.git and .github). Remove or relocate: {string.Join(", ", unsupportedOutputEntries)}");
                return 1;
            }

            var requestedName = request.Name;
            var projectName = string.IsNullOrWhiteSpace(requestedName)
                ? GetProjectName(sourceRoot, sourceProject)
                : SanitizeProjectName(requestedName);
            var targetParent = Directory.GetParent(targetRoot);
            if (targetParent is null)
            {
                Console.Out.WriteLine("[ERROR] Output directory must have a parent directory.");
                return 1;
            }
            targetParent.Create();

            var stagingRoot = Path.Combine(
                targetParent.FullName,
                $".{Path.GetFileName(targetRoot)}.winapp-migrate-uwp-{Guid.NewGuid():N}");
            IReadOnlyList<string> templateArguments =
                ["new", "winui", "--name", projectName, "--output", stagingRoot, "--no-update-check"];
            var templateCommand = ScaffoldWinUiProjectAsync is null ? "dotnet new winui" : "winapp new";

            string? stagedProject;
            try
            {
                var templateResult = ScaffoldWinUiProjectAsync is null
                    ? await processRunner.RunDotNetAsync(targetParent, templateArguments, cancellationToken)
                    : await ScaffoldWinUiProjectAsync(targetParent, projectName, stagingRoot, cancellationToken);
                if (templateResult.ExitCode != 0)
                {
                    Console.Out.WriteLine($"[ERROR] Could not create the WinUI 3 project with '{templateCommand}'.");
                    var listCommand = ScaffoldWinUiProjectAsync is null ? "dotnet new list winui" : "winapp new --list";
                    Console.Out.WriteLine($"        Run '{listCommand}' to verify or repair the official WinUI template pack.");
                    if (!string.IsNullOrWhiteSpace(templateResult.Error))
                    {
                        Console.Out.WriteLine(templateResult.Error.Trim());
                    }
                    return 1;
                }

                stagedProject = Directory.EnumerateFiles(stagingRoot, "*.csproj", SearchOption.TopDirectoryOnly).FirstOrDefault();
                if (stagedProject is null || FindFile(stagingRoot, "MainWindow.xaml") is null)
                {
                    Console.Out.WriteLine($"[ERROR] The '{templateCommand}' template did not produce the expected project files.");
                    return 1;
                }

                if (!TryMergeScaffold(stagingRoot, targetRoot, out var mergeError))
                {
                    Console.Out.WriteLine($"[ERROR] Could not merge the WinUI scaffold into the output directory: {mergeError}");
                    return 1;
                }
            }
            finally
            {
                if (Directory.Exists(stagingRoot))
                {
                    Directory.Delete(stagingRoot, recursive: true);
                }
            }

            if (request.PackageIdentity is { } packageIdentity
                && !TryApplyPackageIdentity(targetRoot, packageIdentity, out var identityError))
            {
                Console.Out.WriteLine(
                    $"[ERROR] Could not apply the requested package identity: {identityError}");
                return 1;
            }

            var targetProject = Path.Combine(targetRoot, Path.GetRelativePath(stagingRoot, stagedProject!));
            var report = new MigrationReport
            {
                Source = new MigrationProject
                {
                    Root = NormalizePath(sourceRoot),
                    ProjectFile = sourceProject is null ? null : NormalizePath(Path.GetRelativePath(sourceRoot, sourceProject))
                },
                Target = new MigrationProject
                {
                    Root = request.PortableReport ? "." : NormalizePath(targetRoot),
                    ProjectFile = NormalizePath(Path.GetRelativePath(targetRoot, targetProject))
                }
            };
            report.Transforms.Add(new MigrationTransform
            {
                Id = "UWMIG-SCAFFOLD",
                Summary = "Created the target with the official WinUI project template",
                ChangedFiles = 1
            });
            report.DependencyAnalysis = dependencies;
            dependencies.Projects.Single(project => project.MigrationStatus == "entry-project").TargetProject =
                NormalizePath(Path.GetRelativePath(targetRoot, targetProject));
            Console.Out.WriteLine(
                $"    Inventoried {report.DependencyAnalysis.PackageReferences.Count} package reference(s) and " +
                $"{report.DependencyAnalysis.ProjectReferences.Count} project reference(s) across " +
                $"{report.DependencyAnalysis.Projects.Count} source project(s); " +
                $"{report.DependencyAnalysis.Issues.Count} inspection issue(s)");
            var activationResult = AnalyzeActivationContracts(
                sourceRoot,
                targetRoot,
                applyChanges: true);
            report.ActivationAnalysis = activationResult.Analysis;
            report.Transforms.Add(new MigrationTransform
            {
                Id = "UWMIG-ACTIVATION-MANIFEST",
                Summary = "Migrated deterministic protocol and file association declarations",
                ChangedFiles = activationResult.ChangedFiles
            });
            Console.Out.WriteLine(
                $"    Activation contracts: {report.ActivationAnalysis.Contracts.Count}; " +
                $"status: {report.ActivationAnalysis.Status}; " +
                $"issues: {report.ActivationAnalysis.Issues.Count}");

            var copied = new List<string>();
            var preservedStartup = new List<string>();
            var uncertainBuildFiles = GetUncertainSourceBuildFiles(sourceRoot, sourceProject, sourceFiles, targetRoot);
            AddAssetDependencyEvidence(sourceRoot, sourceFiles, report);
            var preservedBuildFiles = new List<string>();

            // ── 1. Copy source files (everything but the project) ────────────────
            foreach (var file in sourceFiles)
            {
                if (file.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
                    && !file.Equals(sourceProject, StringComparison.OrdinalIgnoreCase))
                {
                    var referencePath = Path.GetRelativePath(sourceRoot, file);
                    PreserveSourceFile(sourceRoot, targetRoot, referencePath);
                    preservedBuildFiles.Add(referencePath);
                    continue;
                }
                if (!ShouldCopy(file))
                {
                    continue;
                }

                var rel = Path.GetRelativePath(sourceRoot, file);
                if (uncertainBuildFiles.Contains(rel)
                    && !IsScaffoldStartupFile(rel))
                {
                    PreserveSourceFile(sourceRoot, targetRoot, rel);
                    preservedBuildFiles.Add(rel);
                    continue;
                }

                // Never overwrite the WinUI scaffold's own startup files with their UWP
                // counterparts: a UWP App.xaml.cs launches via Window.Current, so replacing
                // the scaffold's MainWindow bootstrap leaves the migrated app unable to start.
                if (IsScaffoldStartupFile(rel))
                {
                    preservedStartup.Add(rel);
                    continue;
                }

                CopyInto(file, Path.Combine(targetRoot, rel));
                copied.Add(rel);
            }
            Console.Out.WriteLine($"    Copied {copied.Count} source files");
            if (preservedStartup.Count > 0)
            {
                Console.Out.WriteLine($"    Preserved WinUI scaffold startup file(s), did NOT copy UWP: {string.Join(", ", preservedStartup)}");
                Console.Out.WriteLine("      Migrate app-level resources from the UWP App.xaml manually (the WinUI startup bootstrap was kept).");
                if (preservedStartup.Any(path => path.Equals("App.xaml", StringComparison.OrdinalIgnoreCase)))
                {
                    report.Todos.Add(CreateAppResourcesTodo(preservedStartup, sourceProject is not null));
                }

                report.Todos.Add(CreateStartupLifecycleTodo(
                    sourceRoot,
                    targetRoot,
                    sourceFiles,
                    preservedStartup,
                    sourceProject is not null));
            }

            // ── 2. Preserve UWP .csproj / .appxmanifest under .uwp-source/ ───────
            MigrateSourceLibraries(sourceRoot, targetRoot, targetProject, report.DependencyAnalysis);
            report.Transforms.Add(new MigrationTransform
            {
                Id = "UWMIG-SOURCE-PROJECTS",
                Summary = "Mechanically migrated supported candidate libraries and retained conditional project-reference boundaries",
                ChangedFiles = report.DependencyAnalysis.Projects.Count(project => project.MigrationStatus == "mechanically-migrated")
            });
            PreserveUwpReferences(sourceRoot, targetRoot, sourceFiles, preservedStartup, report);
            AddSourceBuildContractTodo(
                sourceRoot, sourceProject, preservedBuildFiles, copied.Concat(preservedStartup), report);
            AddSourceProjectGuidance(targetRoot, report);
            var rootedStartupFiles = 0;
            foreach (var startup in new[] { "App.xaml.cs", "MainWindow.xaml.cs" })
            {
                var file = Path.Combine(targetRoot, startup);
                if (File.Exists(file))
                {
                    var encoded = ReadTextFile(file);
                    var rooted = CSharpPlatformIdentity.RootScaffoldPlatformReferences(encoded.Content);
                    if (rooted != encoded.Content)
                    {
                        WriteTextFile(file, rooted, encoded.Encoding);
                        rootedStartupFiles++;
                    }
                }
            }
            report.Transforms.Add(new()
            {
                Id = "UWMIG-SCAFFOLD-IDENTITY",
                Summary = "Rooted platform references in target-owned App/MainWindow bootstrap to prevent source name rebinding",
                ChangedFiles = rootedStartupFiles
            });
            var preservedReferences = sourceFiles
                .Where(file =>
                    preservedBuildFiles.Contains(Path.GetRelativePath(sourceRoot, file), StringComparer.OrdinalIgnoreCase)
                    || preservedStartup.Contains(
                        Path.GetRelativePath(sourceRoot, file),
                        StringComparer.OrdinalIgnoreCase)
                    || sourceProject is not null
                        && string.Equals(file, sourceProject, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(
                            Path.GetDirectoryName(file),
                            sourceRoot,
                            StringComparison.OrdinalIgnoreCase)
                        && string.Equals(
                            Path.GetExtension(file),
                            ".appxmanifest",
                            StringComparison.OrdinalIgnoreCase))
                .Select(file => Path.GetRelativePath(sourceRoot, file))
                .ToList();
            var intentionallyExcluded = sourceFiles
                .Where(file => !ShouldCopy(file))
                .Select(file => Path.GetRelativePath(sourceRoot, file))
                .Except(preservedReferences, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // ── 2b. Patch deterministic WinUI 3 project settings ────────────────
            var projectFiles = PatchProjectSettings(targetRoot);
            AddTargetProfileEvidence(sourceRoot, targetRoot, targetProject, report);
            report.Transforms.Add(new MigrationTransform
            {
                Id = "UWMIG-PROJECT",
                Summary = "Patched deterministic WinUI project settings",
                ChangedFiles = projectFiles
            });

            // ── 3. Namespace rewrite: Windows.UI.Xaml -> Microsoft.UI.Xaml ──────
            var namespaceFiles = RewriteNamespaces(targetRoot);
            report.Transforms.Add(new MigrationTransform
            {
                Id = "UWMIG-XAML-NS",
                Summary = "Rewrote Windows.UI.Xaml namespaces to Microsoft.UI.Xaml",
                ChangedFiles = namespaceFiles
            });

            var reswNamespaceFiles = RewriteReswNamespaces(targetRoot);
            report.Transforms.Add(new MigrationTransform
            {
                Id = "UWMIG-RESW-NS",
                Summary = "Rewrote Windows.UI.Xaml namespaces in WinRT resource keys",
                ChangedFiles = reswNamespaceFiles
            });

            var projectItemResult = MigrateSourceProjectItems(
                sourceRoot,
                sourceProject,
                targetRoot,
                targetProject,
                applyChanges: true,
                null,
                report.DependencyAnalysis);
            report.Transforms.Add(new MigrationTransform
            {
                Id = "UWMIG-PROJECT-ITEMS",
                Summary = "Migrated deterministic Content and PRIResource project items",
                ChangedFiles = projectItemResult.ChangedFiles
            });

            var itemsPanelFiles = RewriteVirtualizingStackPanels(targetRoot, report);
            report.Transforms.Add(new MigrationTransform
            {
                Id = "UWMIG-XAML-ITEMS-PANEL",
                Summary = "Replaced safe ItemsPanelTemplate VirtualizingStackPanel elements with ItemsStackPanel",
                ChangedFiles = itemsPanelFiles
            });

            var keyStateFiles = RewriteCoreWindowKeyState(targetRoot);
            report.Transforms.Add(new MigrationTransform
            {
                Id = "UWMIG-KEY-STATE",
                Summary = "Rewrote unambiguous UWP CoreWindow key-state calls to InputKeyboardSource",
                ChangedFiles = keyStateFiles
            });

            var dispatcherFiles = RewriteDispatcherAccess(targetRoot);
            report.Transforms.Add(new MigrationTransform
            {
                Id = "UWMIG-DISPATCHER",
                Summary = "Rewrote DependencyObject.Dispatcher.HasThreadAccess to DispatcherQueue.HasThreadAccess",
                ChangedFiles = dispatcherFiles
            });
            AddDispatcherResidualTodo(targetRoot, report);
            AddWindowingResidualTodo(targetRoot, report);
            AddDisplayInformationResidualTodo(targetRoot, report);
            AddPickerResidualTodo(targetRoot, report);
            report.MechanicalVerification = await VerifyMechanicalMigrationAsync(
                sourceRoot,
                sourceFiles,
                copied,
                preservedReferences,
                intentionallyExcluded,
                targetRoot,
                targetProject,
                projectItemResult,
                report,
                msBuildProjectItemEvaluator,
                cancellationToken);
            report.MechanicalVerification.Inventory.UninspectedSourcePaths = uninspectedSourcePaths;
            report.MechanicalVerification.Inventory.CoverageStatus = uninspectedSourcePaths.Count == 0 ? "complete" : "partial";
            if (uninspectedSourcePaths.Count > 0)
            {
                report.Todos.Add(CreateSourceInspectionCoverageTodo(uninspectedSourcePaths));
            }

            report.Status = report.MechanicalVerification.Status == "passed"
                ? "mechanical-migration-complete"
                : "mechanical-verification-failed";

            report.Summary.CopiedFiles = copied.Count
                + report.DependencyAnalysis.Projects.Sum(project => (project.Inventory?.CopiedFiles ?? 0)
                    + project.SharedFileItems.DistinctBy(item => item.TargetPath, StringComparer.OrdinalIgnoreCase).Count());
            report.Summary.TransformOperations = report.Transforms.Sum(transform => transform.ChangedFiles);
            report.Summary.TodoCategories = report.Todos.Count;
            var reportPath = Path.Combine(targetRoot, "migration-report.json");
            MigrationReportPreparation.Prepare(report);
            await MigrationReportStore.WriteAtomicAsync(
                reportPath,
                report,
                cancellationToken);

            Console.Out.WriteLine();
            Console.Out.WriteLine(
                report.MechanicalVerification.Status == "passed"
                    ? "=== MECHANICAL MIGRATION COMPLETE ==="
                    : "=== MECHANICAL MIGRATION VERIFICATION FAILED ===");
            Console.Out.WriteLine($"Changed: {report.Summary.CopiedFiles} copied files, {report.Summary.TransformOperations} transform operations");
            Console.Out.WriteLine(
                $"Coverage: {report.MechanicalVerification.Inventory.ClassifiedFiles}/{report.MechanicalVerification.Inventory.SourceFiles} source files classified; " +
                $"{report.MechanicalVerification.ProjectItems.MigratedItems}/{report.MechanicalVerification.ProjectItems.SourceItems} Content/PRIResource items migrated");
            Console.Out.WriteLine($"Remaining work: {report.Summary.TodoCategories} known TODO categor{(report.Summary.TodoCategories == 1 ? "y" : "ies")}");
            foreach (var todo in report.Todos)
            {
                Console.Out.WriteLine($"  [{todo.Priority}] {todo.Category}: {todo.Summary}");
            }
            WriteTodoSummary(report);
            Console.Out.WriteLine("Details: migration-report.json");
            Console.Out.WriteLine("This result is not guaranteed to build or run.");
            Console.Out.WriteLine("=====================================");

            return report.MechanicalVerification.Status == "passed" ? 0 : 1;
        }

        private static bool TryApplyPackageIdentity(
            string targetRoot,
            Guid packageIdentity,
            out string error)
        {
            var manifestPath = Path.Combine(targetRoot, "Package.appxmanifest");
            if (!File.Exists(manifestPath))
            {
                error = "Package.appxmanifest was not produced by the WinUI template.";
                return false;
            }

            try
            {
                var document = XDocument.Load(
                    manifestPath,
                    LoadOptions.PreserveWhitespace);
                var identity = document
                    .Descendants()
                    .FirstOrDefault(element =>
                        element.Name.LocalName == "Identity"
                        && element.Attribute("Name") is not null);
                if (identity is null)
                {
                    error = "Package.appxmanifest has no Identity Name attribute.";
                    return false;
                }

                var value = packageIdentity.ToString("D").ToUpperInvariant();
                identity.SetAttributeValue("Name", value);
                foreach (var phoneIdentity in document
                    .Descendants()
                    .Where(element =>
                        element.Name.LocalName == "PhoneIdentity"
                        && element.Attribute("PhoneProductId") is not null))
                {
                    phoneIdentity.SetAttributeValue("PhoneProductId", value);
                }

                document.Save(manifestPath, SaveOptions.DisableFormatting);
                error = string.Empty;
                return true;
            }
            catch (Exception exception) when (
                exception is IOException
                or UnauthorizedAccessException
                or System.Xml.XmlException)
            {
                error = exception.Message;
                return false;
            }
        }

        // ───────────────────────────── 2 ───────────────────────────────────────
        private static void PreserveUwpReferences(
            string sourceRoot,
            string targetRoot,
            IReadOnlyList<string> sourceFiles,
            IReadOnlyList<string> preservedStartup,
            MigrationReport report)
        {
            var refDir = Path.Combine(targetRoot, ".uwp-source");

            var csprojs = Directory.EnumerateFiles(sourceRoot, "*.csproj", SearchOption.TopDirectoryOnly).ToList();
            foreach (var p in csprojs)
            {
                Directory.CreateDirectory(refDir);
                var dst = Path.Combine(refDir, Path.GetFileName(p) + ".reference");
                File.Copy(p, dst, overwrite: true);
                Console.Out.WriteLine($"    Preserved {Path.GetFileName(p)} as .uwp-source/{Path.GetFileName(p)}.reference (reference only)");
            }
            if (csprojs.Count == 0)
            {
                Console.Out.WriteLine("[WARN] No .csproj found under source — no reference for the original PackageReference list.");
            }
            else
            {
                report.Todos.Add(CreateProjectDependenciesTodo(
                    sourceRoot,
                    targetRoot,
                    sourceFiles,
                    csprojs,
                    report.DependencyAnalysis));
            }

            foreach (var relativePath in preservedStartup)
            {
                var sourcePath = Path.Combine(sourceRoot, relativePath);
                if (!File.Exists(sourcePath))
                {
                    continue;
                }

                Directory.CreateDirectory(refDir);
                var destination = Path.Combine(refDir, relativePath + ".reference");
                var destinationDirectory = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(destinationDirectory))
                {
                    Directory.CreateDirectory(destinationDirectory);
                }
                File.Copy(sourcePath, destination, overwrite: true);
            }

            var manifests = new List<string>();
            foreach (var mf in Directory.EnumerateFiles(sourceRoot, "*.appxmanifest", SearchOption.TopDirectoryOnly))
            {
                Directory.CreateDirectory(refDir);
                var dst = Path.Combine(refDir, Path.GetFileName(mf) + ".reference");
                File.Copy(mf, dst, overwrite: true);
                manifests.Add(dst);
                Console.Out.WriteLine($"    Preserved {Path.GetFileName(mf)} as .uwp-source/{Path.GetFileName(mf)}.reference (do not overwrite the scaffold manifest)");
            }
            var activationCategories = report.ActivationAnalysis.Contracts
                .Select(contract => contract.Category)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (activationCategories.Count > 0)
            {
                Console.Out.WriteLine(
                    $"    Activation declarations: {string.Join(", ", activationCategories)}; " +
                    $"mechanical status: {report.ActivationAnalysis.Status}");
            }
            if (manifests.Count > 0)
            {
                report.Todos.Add(CreateManifestTodo(
                    targetRoot,
                    manifests,
                    activationCategories,
                    report.ActivationAnalysis));
            }
        }

        private static void WriteTodoSummary(MigrationReport report)
        {
            Console.Out.WriteLine(
                $"TODO contract: {report.Todos.Count} item(s); " +
                $"{report.Todos.Count(todo => todo.Priority.Equals("required", StringComparison.OrdinalIgnoreCase))} required; " +
                $"{report.Todos.Count(todo => todo.Origin == "discovered")} discovered");
        }

        // ───────────────────────────── 2b ──────────────────────────────────────
        private static int PatchProjectSettings(string targetRoot)
        {
            var csprojs = EnumerateFiles(targetRoot)
                .Where(f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                .ToList();
            int patched = 0, ridAlreadyPatched = 0;
            foreach (var cp in csprojs)
            {
                var body = File.ReadAllText(cp);
                var changed = false;

                if (body.Contains(RidFixMarker))
                {
                    ridAlreadyPatched++;
                }
                else
                {
                    var runtimeIdentifier = HostArchRuntimeIdentifier().Match(body);
                    if (runtimeIdentifier.Success)
                    {
                        var indent = runtimeIdentifier.Groups["indent"].Value;
                        var injection =
                            $"{indent}{RidFixMarker}\r\n" +
                            $"{indent}<RuntimeIdentifier Condition=\"'$(RuntimeIdentifier)' == '' AND '$(Platform)' == 'x86'\">win-x86</RuntimeIdentifier>\r\n" +
                            $"{indent}<RuntimeIdentifier Condition=\"'$(RuntimeIdentifier)' == '' AND '$(Platform)' == 'x64'\">win-x64</RuntimeIdentifier>\r\n" +
                            $"{indent}<RuntimeIdentifier Condition=\"'$(RuntimeIdentifier)' == '' AND '$(Platform)' == 'ARM64'\">win-arm64</RuntimeIdentifier>\r\n" +
                            runtimeIdentifier.Value;
                        body = body[..runtimeIdentifier.Index] + injection + body[(runtimeIdentifier.Index + runtimeIdentifier.Length)..];
                        changed = true;
                        Console.Out.WriteLine($"    Patched architecture-specific RuntimeIdentifier fallback in {Path.GetFileName(cp)}; build and runtime verification are still required");
                    }
                }

                var projectDirectory = Path.GetDirectoryName(cp);
                var assemblyInfo = projectDirectory is null ? null : Path.Combine(projectDirectory, "Properties", "AssemblyInfo.cs");
                var existingAttributes = assemblyInfo is not null && File.Exists(assemblyInfo)
                    && TryReadInspectableText(assemblyInfo, out var assemblyText)
                    ? FindConflictingAssemblyAttributes(assemblyText)
                    : [];
                if (existingAttributes.Count > 0
                    && !body.Contains("<GenerateAssemblyInfo>", StringComparison.OrdinalIgnoreCase))
                {
                    var propertyGroup = FirstPropertyGroup().Match(body);
                    if (propertyGroup.Success)
                    {
                        var newline = body.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
                        var propertyIndent = propertyGroup.Groups["indent"].Value + "  ";
                        var injection =
                            propertyGroup.Value + newline +
                            string.Join(newline, existingAttributes.Where(attribute =>
                                !body.Contains($"<Generate{attribute}Attribute>", StringComparison.OrdinalIgnoreCase))
                                .Select(attribute => $"{propertyIndent}<Generate{attribute}Attribute>false</Generate{attribute}Attribute>"));
                        body = body[..propertyGroup.Index] + injection + body[(propertyGroup.Index + propertyGroup.Length)..];
                        changed = true;
                        Console.Out.WriteLine($"    Suppressed only conflicting generated assembly attributes in {Path.GetFileName(cp)}");
                    }
                }

                if (changed)
                {
                    File.WriteAllText(cp, body);
                    patched++;
                }
            }
            if (csprojs.Count == 0)
            {
                Console.Out.WriteLine("    No WinUI 3 .csproj found at target — did you run 'dotnet new winui' first?");
            }
            else if (patched == 0 && ridAlreadyPatched > 0)
            {
                Console.Out.WriteLine($"    RuntimeIdentifier already patched in {ridAlreadyPatched} .csproj file(s) — no change");
            }
            return patched;
        }

        private static List<string> FindConflictingAssemblyAttributes(string text)
        {
            var root = CSharpPlatformIdentity.Parse(text);
            return root.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeListSyntax>()
                .Where(list => list.Target?.Identifier.ValueText == "assembly")
                .SelectMany(list => list.Attributes)
                .SelectMany(attribute => StandardAssemblyAttributes.Where(name =>
                    CSharpPlatformIdentity.IsPlatformType(attribute.Name, "System.Reflection." + name + "Attribute")))
                .Distinct(StringComparer.Ordinal).ToList();
        }

        private static readonly string[] StandardAssemblyAttributes =
        [
            "AssemblyTitle", "AssemblyDescription", "AssemblyCompany", "AssemblyProduct", "AssemblyCopyright",
            "AssemblyTrademark", "AssemblyVersion", "AssemblyFileVersion", "AssemblyInformationalVersion", "AssemblyConfiguration"
        ];

        // ───────────────────────────── 3 ───────────────────────────────────────
        internal static int RewriteNamespaces(string targetRoot)
        {
            var roots = ReadCSharpRoots(targetRoot).Values;
            var files = EnumerateFiles(targetRoot)
                .Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
                .ToList();
            int changed = 0;
            foreach (var f in files)
            {
                EncodedTextFile sourceFile;
                try
                {
                    sourceFile = ReadTextFile(f);
                }

                catch (DecoderFallbackException)
                {
                    continue;
                }
                var orig = sourceFile.Content;
                var updated = f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                    ? CSharpPlatformIdentity.RewriteNamespace(orig, roots)
                    : roots.All(root => CSharpPlatformIdentity.HasPlatformNamespace(root, "Windows.UI.Xaml"))
                        ? RewriteXamlNamespaceDeclarations(orig) : orig;
                if (updated != orig)
                {
                    WriteTextFile(f, updated, sourceFile.Encoding);
                    changed++;
                }
            }
            Console.Out.WriteLine($"    Rewrote Windows.UI.Xaml -> Microsoft.UI.Xaml in {changed} of {files.Count} .cs/.xaml files");
            return changed;
        }


    }

    // ───────────────────────── source-gen regexes ──────────────────────────────
    [GeneratedRegex(@"(?m)^(?<indent>\s*)<RuntimeIdentifier\s+Condition=""'\$\(RuntimeIdentifier\)'\s*==\s*''"">win-\$\(\[System\.Runtime\.InteropServices\.RuntimeInformation\][^<]+</RuntimeIdentifier>\s*$")]
    private static partial Regex HostArchRuntimeIdentifier();

    [GeneratedRegex(@"(?m)^(?<indent>[ \t]*)<PropertyGroup(?:\s[^>]*)?>[ \t]*(?=\r?$)")]
    private static partial Regex FirstPropertyGroup();

    [GeneratedRegex(@"\bDispatcher\s*\.\s*HasThreadAccess\b")]
    private static partial Regex DispatcherHasThreadAccess();

    [GeneratedRegex(@"\bclass\s+\w+[^{:]*:\s*[^{]*\bPage\b")]
    private static partial Regex PageClassDeclaration();

    [GeneratedRegex(@"\bDispatcher\s*\.\s*RunAsync\b")]
    private static partial Regex DispatcherRunAsync();

    [GeneratedRegex(@"\bWindow\s*\.\s*Current\b")]
    private static partial Regex WindowCurrent();

    [GeneratedRegex(@"\bWindow\s*\.\s*Current\s*\.\s*Bounds\b")]
    private static partial Regex WindowCurrentBounds();

    [GeneratedRegex(@"\bDisplayInformation\s*\.\s*GetForCurrentView\s*\(")]
    private static partial Regex DisplayInformationGetForCurrentView();

    [GeneratedRegex(@"[^A-Za-z0-9_.-]+")]
    private static partial Regex InvalidProjectNameCharacter();

    [GeneratedRegex(
        """<\?xml[^>]*\bencoding\s*=\s*["'](?<name>[^"']+)["']""",
        RegexOptions.IgnoreCase)]
    private static partial Regex XmlEncodingDeclaration();
}

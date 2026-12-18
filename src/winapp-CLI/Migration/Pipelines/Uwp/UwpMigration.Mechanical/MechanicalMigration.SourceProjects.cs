// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using UwpMigration.Contracts;

namespace UwpMigration.Mechanical;

public static partial class MechanicalMigration
{
    public sealed partial class Engine
    {
        private const string MigratedProjectsDirectory = ".migration-projects";

        private static readonly HashSet<string> TargetOwnedSourceProperties = new(
            ["OutputType", "UseWinUI", "UseWPF", "UseWindowsForms", "StartupObject",
                "TargetFramework", "TargetFrameworks", "TargetFrameworkIdentifier", "TargetFrameworkVersion",
                "TargetFrameworkProfile", "TargetPlatformIdentifier", "TargetPlatformVersion",
                "TargetPlatformMinVersion", "SupportedOSPlatformVersion", "WindowsPackageType",
                "ApplicationManifest", "ApplicationIcon", "Configuration", "Platform", "Platforms",
                "PlatformTarget", "RuntimeIdentifier", "RuntimeIdentifiers"],
            StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> LibraryDefaultItemControlProperties = new(
            ["DefaultItemExcludes", "DefaultItemExcludesInProjectFolder", "DefaultExcludesInProjectFolder",
                "DisableDefaultItemsInProjectFolder", "DefaultLanguageSourceExtension",
                "BaseOutputPath", "BaseIntermediateOutputPath", "OutputPath", "IntermediateOutputPath",
                "PublishDir", "UseArtifactsOutput", "ArtifactsPath"],
            StringComparer.OrdinalIgnoreCase);

        private static bool TryResolveSourceWorkspace(
            string sourceRoot, DirectoryInfo? requested, out string workspace, out string error)
        {
            workspace = sourceRoot;
            error = string.Empty;
            if (requested is null)
            {
                for (var directory = new DirectoryInfo(sourceRoot); directory is not null; directory = directory.Parent)
                {
                    if (File.Exists(Path.Combine(directory.FullName, ".git"))
                        || Directory.Exists(Path.Combine(directory.FullName, ".git")))
                    {
                        workspace = directory.FullName;
                        break;
                    }
                }
            }
            else
            {
                workspace = requested.FullName;
            }

            if (!Directory.Exists(workspace)
                || !MigrationPathResolver.TryCanonicalizeRoot(workspace, out workspace, out error))
            {
                error = $"The source workspace must be an existing literal directory without reparse points. {error}";
                return false;
            }
            if (!workspace.Equals(sourceRoot, StringComparison.OrdinalIgnoreCase)
                && !MigrationPathResolver.TryResolveContainedAbsolutePath(workspace, sourceRoot, out _, out _, out error))
            {
                error = $"The entry project must be inside the source workspace. {error}";
                return false;
            }
            return true;
        }

        private static void PlanSourceProjects(
            string sourceRoot, string sourceProject, MigrationDependencyAnalysis analysis)
        {
            foreach (var project in analysis.Projects)
            {
                var path = Path.GetFullPath(project.Path, sourceRoot);
                if (path.Equals(sourceProject, StringComparison.OrdinalIgnoreCase))
                {
                    project.MigrationStatus = "entry-project";
                    continue;
                }
                try
                {
                    var document = XDocument.Load(path);
                    var sdk = (string?)document.Root?.Attribute("Sdk");
                    var uap = ReadProjectProperty(document, "TargetPlatformIdentifier") == "UAP"
                        || project.TargetFrameworks.Any(framework => framework.StartsWith("uap", StringComparison.OrdinalIgnoreCase));
                    var outputTypes = document.Descendants().Where(element => element.Name.LocalName == "OutputType").ToList();
                    if (!path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
                        || !IsProjectRoot(document.Root)
                        || document.Descendants().Any(element => element.Name.Namespace != document.Root!.Name.Namespace)
                        || sdk is not (null or "Microsoft.NET.Sdk")
                        || !uap && project.TargetFrameworks.Count == 0 && ClassicLibraryFramework(document) is null
                        || !uap && document.Descendants().Any(element => element.Name.LocalName == "Page"
                            || element.Name.LocalName is "UseWPF" or "UseWindowsForms"
                                && !element.Value.Trim().Equals("false", StringComparison.OrdinalIgnoreCase))
                        || outputTypes.Any(element => !element.Value.Trim().Equals("Library", StringComparison.OrdinalIgnoreCase))
                        || document.Descendants().Any(element => element.Name.LocalName == "ApplicationDefinition")
                        || Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.csproj").Count() != 1
                        || Path.GetDirectoryName(path)!.Equals(sourceRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        project.MigrationStatus = "review-required";
                        project.RemainingWork.Add("Project type, XML namespace, output kind or shared directory does not have a supported independent C# library conversion. Port it explicitly; no application scaffold was generated for this dependency.");
                        continue;
                    }
                    var relative = Path.GetRelativePath(analysis.SourceWorkspace!, path);
                    project.TargetProject = NormalizePath(Path.Combine(MigratedProjectsDirectory, relative));
                    project.MigrationStatus = "planned";
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or XmlException)
                {
                    project.MigrationStatus = "review-required";
                    project.RemainingWork.Add($"Project inspection failed: {exception.Message}");
                }
            }
        }

        private static string? ClassicLibraryFramework(XDocument document)
        {
            if (document.Root?.Attribute("Sdk") is not null
                || !string.IsNullOrWhiteSpace(ReadProjectProperty(document, "TargetFrameworkProfile"))
                || ReadProjectProperty(document, "TargetFrameworkIdentifier") is { } identifier && identifier != ".NETFramework")
            {
                return null;
            }

            var versions = document.Descendants().Where(element => element.Name.LocalName == "TargetFrameworkVersion").ToList();
            return versions.Count == 1 && !HasConditionalOrChooseContext(versions[0])
                && ClassicLibraryFrameworkVersion().IsMatch(versions[0].Value.Trim())
                ? "net" + versions[0].Value.Trim()[1..].Replace(".", "", StringComparison.Ordinal) : null;
        }

        private static List<string> ExcludeOtherSourceProjects(
            string root, string project, IReadOnlyList<string> files)
        {
            var otherDirectories = files.Where(file => file.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
                && !file.Equals(project, StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetDirectoryName).Where(directory => directory is not null
                    && !directory.Equals(root, StringComparison.OrdinalIgnoreCase)).ToList();
            return files.Where(file => !otherDirectories.Any(directory =>
                file.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))).ToList();
        }

        private static void MigrateSourceLibraries(
            string sourceRoot, string targetRoot, string targetProject, MigrationDependencyAnalysis analysis)
        {
            var entryDocument = XDocument.Load(targetProject);
            var framework = ReadProjectProperty(entryDocument, "TargetFramework");
            var workspaceRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(analysis.SourceWorkspace!));
            foreach (var project in analysis.Projects.Where(project => project.MigrationStatus == "planned"))
            {
                var sourceProject = Path.GetFullPath(project.Path, sourceRoot);
                var librarySource = Path.GetDirectoryName(sourceProject)!;
                var libraryTargetProject = Path.Combine(targetRoot, project.TargetProject!);
                var libraryTarget = Path.GetDirectoryName(libraryTargetProject)!;
                Directory.CreateDirectory(libraryTarget);
                var source = XDocument.Load(sourceProject, LoadOptions.SetLineInfo);
                var files = CreateSourceFileInventory(librarySource, out var uninspected);
                files = ExcludeOtherSourceProjects(librarySource, sourceProject, files);
                var sdk = (string?)source.Root!.Attribute("Sdk") == "Microsoft.NET.Sdk";
                var uap = project.TargetPlatformIdentifier == "UAP"
                    || project.TargetFrameworks.Any(value => value.StartsWith("uap", StringComparison.OrdinalIgnoreCase));
                var target = new XDocument(new XElement("Project", new XAttribute("Sdk", "Microsoft.NET.Sdk")));
                var properties = new XElement("PropertyGroup",
                    new XElement("OutputType", "Library"),
                    new XElement("EnableDefaultItems", "false"),
                    new XElement("EnableDefaultCompileItems", "false"),
                    new XElement("EnableDefaultEmbeddedResourceItems", "false"),
                    new XElement("EnableDefaultPageItems", "false"),
                    new XElement("EnableDefaultApplicationDefinition", "false"),
                    new XElement("EnableDefaultPriItems", "false"));
                target.Root!.Add(properties);
                var declarations = new Dictionary<XElement, XElement>();
                if (uap)
                {
                    if (string.IsNullOrWhiteSpace(framework))
                    {
                        throw new InvalidDataException("The WinUI scaffold did not declare a target framework for UWP library conversion.");
                    }

                    properties.Add(new XElement("TargetFramework", framework));
                    properties.Add(new XElement("UseWinUI", "true"));
                    foreach (var name in new[] { "TargetPlatformMinVersion", "SupportedOSPlatformVersion" })
                    {
                        if (entryDocument.Descendants().FirstOrDefault(element => element.Name.LocalName == name
                            && !HasConditionalOrChooseContext(element)) is { } profileProperty)
                        {
                            properties.Add(CloneProjectElement(profileProperty));
                        }
                    }

                    var appSdk = entryDocument.Descendants().FirstOrDefault(element =>
                        element.Name.LocalName == "PackageReference"
                        && (string?)element.Attribute("Include") == "Microsoft.WindowsAppSDK");
                    if (appSdk is not null)
                    {
                        target.Root.Add(new XElement("ItemGroup", CloneProjectElement(appSdk)));
                    }

                    project.RemainingWork.Add("Review the scaffold-derived Windows target framework, SDK version, minimum OS and retained package compatibility against this library's source contracts.");
                }
                else
                {
                    if (ClassicLibraryFramework(source) is { } classicFramework)
                    {
                        properties.Add(new XElement("TargetFramework", classicFramework));
                        project.RemainingWork.Add($"The classic CLR framework was retained as '{classicFramework}'. Resolve entry-to-library framework compatibility explicitly; the tool did not silently retarget this library.");
                    }
                    foreach (var name in new[] { "TargetFramework", "TargetFrameworks", "UseWinUI" })
                    {
                        foreach (var element in source.Descendants().Where(element => element.Name.LocalName == name))
                        {
                            declarations[element] = CloneProjectElement(element);
                        }
                    }
                }
                CopyLibraryProperties(source, target, declarations, project, referencesOnly: false);
                var sharedFiles = PlanSharedFiles(sourceRoot, sourceProject, libraryTarget, source, target, analysis, project);
                foreach (var shared in sharedFiles)
                {
                    declarations[shared.SourceItem] = shared.TargetItem;
                }

                foreach (var item in source.Descendants().Where(element =>
                    element.Parent?.Name.LocalName == "ItemGroup"
                    && element.Name.LocalName != "ProjectReference"))
                {
                    var kind = item.Name.LocalName;
                    if (declarations.ContainsKey(item))
                    {
                        continue;
                    }

                    if (item.Ancestors().Any(element => element.Name.LocalName == "Target"))
                    {
                        project.RemainingWork.Add($"Review target-generated {kind} declaration at line {LineNumber(item)}; build targets were not executed or copied.");
                        continue;
                    }
                    if (kind == "PackageReference")
                    {
                        if ((string?)item.Attribute("Include") == "Microsoft.NETCore.UniversalWindowsPlatform")
                        {
                            project.RemainingWork.Add("The UWP platform package is replaced by the target SDK, not copied as a desktop dependency.");
                            continue;
                        }
                        declarations[item] = CloneProjectElement(item);
                        continue;
                    }
                    var spec = (string?)(item.Attribute("Include") ?? item.Attribute("Update") ?? item.Attribute("Remove"));
                    if (kind is not ("Compile" or "Page" or "Content" or "None" or "PRIResource" or "EmbeddedResource")
                        || spec is null || ContainsMsBuildExpression(spec)
                        || spec.IndexOfAny([';', '%']) >= 0 || Path.IsPathRooted(spec)
                        || item.Attribute("Exclude") is { } exclude && ContainsMsBuildExpression(exclude.Value)
                        || spec.Split('\\', '/').Any(segment => segment == "..")
                        || item.Ancestors().Any(element => element.Name.LocalName == "Target"))
                    {
                        project.RemainingWork.Add($"Review omitted {kind} declaration at line {LineNumber(item)}: {item.ToString(SaveOptions.DisableFormatting)}");
                        continue;
                    }
                    declarations[item] = CloneProjectElement(item);
                    if (item.Attribute("Include") is { } include && spec.IndexOfAny(['*', '?']) < 0
                        && !File.Exists(Path.Combine(librarySource, include.Value)))
                    {
                        project.RemainingWork.Add($"Source {kind} input '{include.Value}' at line {LineNumber(item)} is missing; the declaration was retained, not verified.");
                    }
                }
                var inheritedBuildControls = false;
                for (var directory = Directory.GetParent(librarySource);
                    directory is not null && (directory.FullName.Equals(workspaceRoot, StringComparison.OrdinalIgnoreCase)
                        || MigrationPathResolver.TryResolveContainedAbsolutePath(
                            workspaceRoot, directory.FullName, out _, out _, out _));
                    directory = directory.Parent)
                {
                    foreach (var name in SharedFileBuildControls)
                    {
                        if (File.Exists(Path.Combine(directory.FullName, name)))
                        {
                            inheritedBuildControls = true;
                            project.RemainingWork.Add($"Review inherited source build control '{Path.GetRelativePath(librarySource, Path.Combine(directory.FullName, name))}'; source imports were not executed or activated in the target.");
                        }
                    }
                }

                var defaultOwnershipKnown = sdk && !inheritedBuildControls
                    && !files.Any(file => SharedFileBuildControls.Contains(Path.GetFileName(file), StringComparer.OrdinalIgnoreCase))
                    && !source.Descendants().Any(element =>
                        LibraryDefaultItemControlProperties.Contains(element.Name.LocalName)
                        || element.Name.LocalName.Equals("EnableDefaultItems", StringComparison.OrdinalIgnoreCase)
                            && (HasConditionalOrChooseContext(element) || !element.Value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase))
                        || element.Name.LocalName == "Import" && !IsKnownUwpInfrastructureImport(element));
                bool DefaultsKnown(string property) => defaultOwnershipKnown
                    && !source.Descendants().Any(element => element.Name.LocalName.Equals(property, StringComparison.OrdinalIgnoreCase)
                        && (HasConditionalOrChooseContext(element) || !element.Value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase)));
                var defaultCompileKnown = DefaultsKnown("EnableDefaultCompileItems");
                var defaultResourcesKnown = DefaultsKnown("EnableDefaultEmbeddedResourceItems");
                var explicitItems = declarations.Keys.Where(item => item.Attribute("Include") is not null).ToList();
                var defaultItems = new XElement("ItemGroup");
                var inventory = new MigrationFileInventory { SourceFiles = files.Count, UninspectedSourcePaths = uninspected,
                    CoverageStatus = uninspected.Count == 0 ? "complete" : "partial" };
                foreach (var file in files)
                {
                    var relative = Path.GetRelativePath(librarySource, file);
                    var buildFile = IsActiveBuildFile(file);
                    var kind = file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? "Compile" : "Page";
                    var explicitOwner = explicitItems.Any(item => item.Name.LocalName == kind && LibraryItemMatchesFile(item, relative));
                    var defaultPathKnown = !relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                        .SkipLast(1).Any(segment => segment.StartsWith('.'));
                    var defaultOwner = defaultCompileKnown && defaultPathKnown && kind == "Compile";
                    if (file.Equals(sourceProject, StringComparison.OrdinalIgnoreCase)
                        || Path.GetExtension(file).Equals(".props", StringComparison.OrdinalIgnoreCase)
                        || Path.GetExtension(file).Equals(".targets", StringComparison.OrdinalIgnoreCase)
                        || buildFile && !explicitOwner && !defaultOwner)
                    {
                        PreserveSourceFile(librarySource, libraryTarget, relative);
                        inventory.PreservedReferenceFiles++;
                        if (!file.Equals(sourceProject, StringComparison.OrdinalIgnoreCase))
                        {
                            project.RemainingWork.Add($"Reconcile inactive or uncertain build input preserved as reference: {relative}.");
                        }
                    }
                    else if (!ShouldCopy(file))
                    {
                        inventory.IntentionallyExcludedFiles++;
                    }
                    else
                    {
                        CopyInto(file, Path.Combine(libraryTarget, relative));
                        project.CopiedPaths.Add(NormalizePath(relative));
                        inventory.CopiedFiles++;
                        if (defaultOwner)
                        {
                            defaultItems.Add(new XElement("Compile", new XAttribute("Include", relative)));
                        }

                        if (defaultResourcesKnown && defaultPathKnown && file.EndsWith(".resx", StringComparison.OrdinalIgnoreCase))
                        {
                            defaultItems.Add(new XElement("EmbeddedResource", new XAttribute("Include", relative)));
                        }
                    }
                }
                if (defaultItems.HasElements)
                {
                    target.Root.Add(defaultItems);
                }

                AddMappedSourceReferences(source, declarations, project, sourceRoot, targetRoot, libraryTargetProject, analysis);
                foreach (var branch in CopyProjectItemTrees(source.Root, declarations))
                {
                    target.Root.Add(branch);
                }

                CopySharedFiles(sourceProject, analysis.SourceWorkspace!, libraryTarget, sharedFiles, project);
                if (sharedFiles.Count > 0)
                {
                    target.Root.Add(SharedFileExcludes());
                }

                inventory.ClassifiedFiles = inventory.CopiedFiles + inventory.PreservedReferenceFiles + inventory.IntentionallyExcludedFiles;
                project.Inventory = inventory;
                foreach (var path in uninspected)
                {
                    project.RemainingWork.Add($"Source path '{path}' was not inspected because reparse points are not followed.");
                }

                foreach (var import in source.Descendants().Where(element =>
                    element.Name.LocalName is "Target" or "UsingTask" or "ItemDefinitionGroup"
                    || element.Name.LocalName == "Import" && !IsKnownUwpInfrastructureImport(element)))
                {
                    project.RemainingWork.Add($"Reconcile source build logic at line {LineNumber(import)}: {DependencyExcerpt(import.ToString(SaveOptions.DisableFormatting), 600)}");
                }

                project.RemainingWork = project.RemainingWork.Distinct(StringComparer.Ordinal).ToList();
                project.MigrationStatus = "mechanically-migrated";
                target.Save(libraryTargetProject);
            }
            foreach (var project in analysis.Projects.Where(project => project.MigrationStatus == "entry-project"))
            {
                var sourceProject = Path.GetFullPath(project.Path, sourceRoot);
                var targetPath = Path.Combine(targetRoot, project.TargetProject!);
                var source = XDocument.Load(sourceProject, LoadOptions.SetLineInfo);
                var target = XDocument.Load(targetPath);
                var references = new Dictionary<XElement, XElement>();
                var sharedFiles = PlanSharedFiles(sourceRoot, sourceProject, targetRoot, source, target, analysis, project);
                foreach (var shared in sharedFiles)
                {
                    references[shared.SourceItem] = shared.TargetItem;
                }

                AddMappedSourceReferences(source, references, project, sourceRoot, targetRoot, targetPath, analysis);
                CopyLibraryProperties(source, target, references, project, referencesOnly: true);
                foreach (var branch in CopyProjectItemTrees(source.Root!, references))
                {
                    target.Root!.Add(branch);
                }

                CopySharedFiles(sourceProject, analysis.SourceWorkspace!, targetRoot, sharedFiles, project);
                if (sharedFiles.Count > 0)
                {
                    target.Root!.Add(SharedFileExcludes());
                }

                if (analysis.Projects.Any(candidate => candidate.MigrationStatus == "mechanically-migrated"))
                {
                    target.Root!.Add(new XElement("PropertyGroup", new XElement("DefaultItemExcludes",
                        $"$(DefaultItemExcludes);{MigratedProjectsDirectory}\\**\\*")));
                }

                target.Save(targetPath);
            }
        }

        private static XElement SharedFileExcludes() =>
            new("PropertyGroup", new XElement("DefaultItemExcludes", $"$(DefaultItemExcludes);{SharedFilesDirectory}\\**\\*"));

        private static bool LibraryItemMatchesFile(XElement item, string relative)
        {
            static bool Matches(string pattern, string path) =>
                !ContainsMsBuildExpression(pattern) && !pattern.Contains('%')
                && Regex.IsMatch(NormalizePath(path), "^" + Regex.Escape(NormalizePath(pattern))
                    .Replace(@"\*\*/", "(?:.*/)?", StringComparison.Ordinal)
                    .Replace(@"\*", "[^/]*", StringComparison.Ordinal)
                    .Replace(@"\?", "[^/]", StringComparison.Ordinal) + "$",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return Matches((string)item.Attribute("Include")!, relative)
                && !(((string?)item.Attribute("Exclude"))?.Split(';').Any(pattern => Matches(pattern, relative)) ?? false);
        }

        private static void AddMappedSourceReferences(
            XDocument source, Dictionary<XElement, XElement> declarations, MigrationDependencyProject project,
            string sourceRoot, string targetRoot, string targetPath, MigrationDependencyAnalysis analysis)
        {
            var sourceProject = Path.GetFullPath(project.Path, sourceRoot);
            foreach (var reference in source.Descendants().Where(element => element.Name.LocalName == "ProjectReference"))
            {
                var operation = reference.Attribute("Include") ?? reference.Attribute("Update") ?? reference.Attribute("Remove");
                var resolved = ResolveProjectReference(sourceProject, operation?.Value ?? "");
                var mapped = resolved is null ? null : analysis.Projects.FirstOrDefault(candidate =>
                    Path.GetFullPath(candidate.Path, sourceRoot).Equals(resolved, StringComparison.OrdinalIgnoreCase));
                if (mapped?.TargetProject is null || !IsProjectElement(reference, "ProjectReference")
                    || reference.Parent is null || !IsProjectElement(reference.Parent, "ItemGroup")
                    || reference.DescendantsAndSelf().Any(element => element.Name.Namespace != source.Root!.Name.Namespace)
                    || reference.Ancestors().Any(element => element.Name.LocalName == "Target"))
                {
                    project.RemainingWork.Add($"Resolve project reference at line {LineNumber(reference)}; no target reference was enabled: {reference.ToString(SaveOptions.DisableFormatting)}");
                    continue;
                }
                var clone = CloneProjectElement(reference);
                clone.SetAttributeValue(operation!.Name, Path.GetRelativePath(Path.GetDirectoryName(targetPath)!,
                    Path.Combine(targetRoot, mapped.TargetProject)));
                declarations[reference] = clone;
                if (reference.AncestorsAndSelf().Any(element =>
                    ((string?)element.Attribute("Condition"))?.Contains("Exists(", StringComparison.OrdinalIgnoreCase) == true))
                {
                    project.RemainingWork.Add($"Review path-dependent reference conditions after relocation at line {LineNumber(reference)}; original conditions were retained.");
                }
            }
        }

        private static XElement CloneProjectElement(XElement element) =>
            new(element.Name.LocalName,
                element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration).Select(attribute => new XAttribute(attribute)),
                element.Nodes().Select(node => node is XElement child ? CloneProjectElement(child) : node));

        private static IEnumerable<XElement> CopyProjectItemTrees(
            XElement source, IReadOnlyDictionary<XElement, XElement> declarations)
        {
            foreach (var element in source.Elements())
            {
                if (!IsProjectElement(element, element.Name.LocalName))
                {
                    continue;
                }

                if (declarations.TryGetValue(element, out var replacement))
                {
                    yield return replacement;
                }
                else if (element.Name.LocalName is "PropertyGroup" or "ItemGroup" or "Choose" or "When" or "Otherwise")
                {
                    var children = CopyProjectItemTrees(element, declarations).ToList();
                    if (children.Count > 0 || element.Name.LocalName is "When" or "Otherwise")
                    {
                        yield return new XElement(element.Name.LocalName,
                            element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration), children);
                    }
                }
            }
        }

        private static void CopyLibraryProperties(
            XDocument source, XDocument target, Dictionary<XElement, XElement> declarations,
            MigrationDependencyProject project, bool referencesOnly)
        {
            var targetOwnedProperties = target.Descendants()
                .Where(element => element.Parent?.Name.LocalName == "PropertyGroup")
                .Select(element => element.Name.LocalName)
                .Concat(TargetOwnedSourceProperties)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var conditionProperties = source.Descendants().Attributes().Select(attribute => attribute.Value)
                .Concat(source.Descendants().Where(element => !element.HasElements).Select(element => element.Value))
                .SelectMany(value => SourcePropertyReference().Matches(value).Select(match => match.Groups[1].Value))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var property in source.Descendants().Where(element => IsProjectElement(element, element.Name.LocalName)
                && element.Parent is { } parent && IsProjectElement(parent, "PropertyGroup")))
            {
                var name = property.Name.LocalName;
                var known = name is "AssemblyName" or "RootNamespace" or "LangVersion" or "Nullable"
                    or "AllowUnsafeBlocks" or "DefineConstants" or "GenerateAssemblyInfo"
                    or "GenerateDocumentationFile" or "NoWarn" or "WarningsAsErrors" or "TreatWarningsAsErrors";
                var custom = conditionProperties.Contains(name)
                    && !name.StartsWith("MSBuild", StringComparison.OrdinalIgnoreCase)
                    && !targetOwnedProperties.Contains(name)
                    && !LibraryDefaultItemControlProperties.Contains(name)
                    && !name.EndsWith("Path", StringComparison.OrdinalIgnoreCase)
                    && !name.EndsWith("Directory", StringComparison.OrdinalIgnoreCase)
                    && !name.StartsWith("EnableDefault", StringComparison.OrdinalIgnoreCase)
                    && !ContainsMsBuildExpression(property.Value) && property.Value.IndexOfAny(['\\', '/', ':']) < 0;
                if ((!referencesOnly && known || custom)
                    && !property.Ancestors().Any(element => element.Name.LocalName == "Target"))
                {
                    declarations[property] = CloneProjectElement(property);
                }
                else if (targetOwnedProperties.Contains(name) && conditionProperties.Contains(name)
                    && !declarations.ContainsKey(property))
                {
                    project.RemainingWork.Add($"Review source expressions based on target-owned property '{name}' at line {LineNumber(property)}; the target configuration was retained instead of copying the source value.");
                }
                else if ((!referencesOnly || conditionProperties.Contains(name))
                    && name is not ("TargetFramework" or "TargetFrameworks" or "UseWinUI"))
                {
                    project.RemainingWork.Add($"Review source property '{name}' at line {LineNumber(property)}; it was not blindly copied.");
                }
            }
        }

        private static void AddSourceProjectGuidance(string targetRoot, MigrationReport report)
        {
            var projects = report.DependencyAnalysis.Projects.Where(project =>
                project.RemainingWork.Count > 0 || project.MigrationStatus == "mechanically-migrated").ToList();
            if (projects.Count == 0)
            {
                return;
            }

            var locations = projects.Where(project => project.TargetProject is not null).Select(project => new MigrationLocation
            {
                Path = NormalizePath(Path.Combine(Path.GetDirectoryName(project.TargetProject!)!, ".uwp-source",
                    Path.GetFileName(project.Path) + ".reference"))
            }).Where(location => File.Exists(Path.Combine(targetRoot, location.Path))).ToList();
            var todo = report.Todos.FirstOrDefault(todo => todo.Id == "UWMIG018");
            if (todo is null)
            {
                todo = CreateSourceBuildContractTodo(locations);
                report.Todos.Add(todo);
            }
            todo.Guidance!.Facts.RemoveAll(fact => fact.Id.StartsWith("source-project:", StringComparison.Ordinal));
            todo.Locations = todo.Locations.Concat(locations).DistinctBy(location => (location.Path, location.Line)).ToList();
            foreach (var project in projects)
            {
                todo.Guidance!.Facts.Add(new MigrationGuidanceFact
                {
                    Id = $"source-project:{project.Path}",
                    Summary = $"Source '{project.Path}' -> '{project.TargetProject ?? "<not-migrated>"}': {project.MigrationStatus}. "
                        + $"Copied {project.Inventory?.CopiedFiles ?? 0} local files and "
                        + $"{project.SharedFileItems.Select(item => item.TargetPath).Distinct(StringComparer.OrdinalIgnoreCase).Count()} shared files; "
                        + $"preserved {project.Inventory?.PreservedReferenceFiles ?? 0} references. "
                        + string.Join(" ", project.RemainingWork)
                        + " Candidate discovery does not enable conditional references or verify all build configurations.",
                    Locations = locations.Where(location => project.TargetProject is not null
                        && Path.GetDirectoryName(location.Path.Replace('/', Path.DirectorySeparatorChar))?.Equals(
                            Path.Combine(Path.GetDirectoryName(project.TargetProject.Replace('/', Path.DirectorySeparatorChar))!, ".uwp-source"),
                            StringComparison.OrdinalIgnoreCase) == true).ToList()
                });
            }
        }

        private static void RefreshSourceProjects(
            string sourceRoot, string? sourceProject, string targetRoot, string targetProject, MigrationReport report)
        {
            if (sourceProject is null)
            {
                return;
            }

            var requestedWorkspace = report.DependencyAnalysis.SourceWorkspace is { } recordedWorkspace
                ? new DirectoryInfo(recordedWorkspace) : null;
            if (!TryResolveSourceWorkspace(sourceRoot, requestedWorkspace,
                out var workspace, out var error))
            {
                throw new InvalidDataException(error);
            }

            var current = AnalyzeSourceDependencies(sourceRoot, sourceProject, workspace);
            var previousAnalysis = report.DependencyAnalysis;
            var unchanged = current.Projects.Select(project => (project.Path, Frameworks: string.Join(';', project.TargetFrameworks),
                    project.TargetPlatformIdentifier, project.TargetPlatformVersion, project.TargetPlatformMinVersion))
                    .SequenceEqual(previousAnalysis.Projects.Select(project => (project.Path, Frameworks: string.Join(';', project.TargetFrameworks),
                        project.TargetPlatformIdentifier, project.TargetPlatformVersion, project.TargetPlatformMinVersion)))
                && current.ProjectReferences.Select(reference => (reference.SourceProject, reference.SourceDeclaration, reference.SourceContext, reference.ResolutionStatus))
                    .SequenceEqual(previousAnalysis.ProjectReferences.Select(reference => (reference.SourceProject, reference.SourceDeclaration, reference.SourceContext, reference.ResolutionStatus)))
                && current.PackageReferences.Select(package => (package.SourceProject, package.Id, package.Version, package.Condition, package.ResolutionStatus))
                    .SequenceEqual(previousAnalysis.PackageReferences.Select(package => (package.SourceProject, package.Id, package.Version, package.Condition, package.ResolutionStatus)))
                && current.Issues.Select(issue => (issue.SourceProject, issue.Kind, issue.Reason))
                    .SequenceEqual(previousAnalysis.Issues.Select(issue => (issue.SourceProject, issue.Kind, issue.Reason)));
            foreach (var project in current.Projects)
            {
                var previous = report.DependencyAnalysis.Projects.FirstOrDefault(candidate =>
                    candidate.Path.Equals(project.Path, StringComparison.OrdinalIgnoreCase));
                if (Path.GetFullPath(project.Path, sourceRoot).Equals(sourceProject, StringComparison.OrdinalIgnoreCase))
                {
                    project.MigrationStatus = "entry-project";
                    project.TargetProject = NormalizePath(Path.GetRelativePath(targetRoot, targetProject));
                    if (previous is not null)
                    {
                        previous.TargetProject = project.TargetProject;
                        previous.MigrationStatus = project.MigrationStatus;
                        project.RemainingWork = previous.RemainingWork;
                        project.CopiedPaths = previous.CopiedPaths;
                        project.SharedFileItems = previous.SharedFileItems;
                    }
                    continue;
                }
                if (previous is null)
                {
                    project.MigrationStatus = "review-required";
                    project.RemainingWork.Add("Newly discovered candidate project has not been mechanically migrated. Review its source and add a contained independent target; verification does not create projects.");
                    continue;
                }
                project.TargetProject = previous.TargetProject;
                project.MigrationStatus = previous.MigrationStatus;
                project.Inventory = previous.Inventory;
                project.CopiedPaths = previous.CopiedPaths;
                project.SharedFileItems = previous.SharedFileItems;
                project.RemainingWork = previous.RemainingWork;
            }
            if (unchanged)
            {
                previousAnalysis.SourceWorkspace = current.SourceWorkspace;
                return;
            }
            report.DependencyAnalysis = current;
            report.Todos.RemoveAll(todo => todo.Id == "UWMIG003");
            report.Todos.Add(CreateProjectDependenciesTodo(sourceRoot, targetRoot,
                CreateSourceFileInventory(sourceRoot, out _), [sourceProject], current));
            AddSourceProjectGuidance(targetRoot, report);
        }

        private static void CheckSourceProjectMappings(
            string targetRoot, MigrationReport report, MigrationTargetProjectGraphVerification graph)
        {
            foreach (var project in report.DependencyAnalysis.Projects.Where(project => project.TargetProject is not null))
            {
                if (!MigrationPathResolver.TryResolveContainedRelativePath(targetRoot, project.TargetProject,
                        out var targetProject, out _, out _) || !File.Exists(targetProject))
                {
                    graph.Issues.Add(CreateTargetGraphIssue("target-project-graph-incomplete", "review-required",
                        graph.EntryProject!, null, ["ProjectReference"], [project.TargetProject!], [],
                        $"The mechanically mapped target for '{project.Path}' is missing or unsafe."));
                    graph.Status = "incomplete";
                    continue;
                }
                var root = Path.GetDirectoryName(targetProject)!;
                HashSet<string> declaredInputs;
                try
                {
                    declaredInputs = XDocument.Load(targetProject).Descendants()
                        .Where(item => item.Parent?.Name.LocalName == "ItemGroup" && item.Attribute("Include") is not null)
                        .Select(item => NormalizePath((string)item.Attribute("Include")!))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                }
                catch (Exception exception) when (exception is XmlException or IOException or UnauthorizedAccessException)
                {
                    graph.Issues.Add(CreateTargetGraphIssue("target-project-graph-incomplete", "review-required",
                        graph.EntryProject!, null, [], [project.TargetProject!], [], exception.Message));
                    graph.Status = "incomplete";
                    continue;
                }
                var missing = project.CopiedPaths.Where(path =>
                    declaredInputs.Contains(NormalizePath(path))
                    && (!MigrationPathResolver.TryResolveContainedRelativePath(root, path, out var file, out _, out _)
                        || !File.Exists(file))).Take(8).ToList();
                if (missing.Count > 0)
                {
                    graph.Issues.Add(CreateTargetGraphIssue("target-project-graph-incomplete", "review-required",
                        graph.EntryProject!, null, [], missing, [],
                        $"Copied inputs of source project '{project.Path}' are missing or unsafe. Reconcile the migrated project instead of silently dropping those inputs."));
                    graph.Status = "incomplete";
                }
            }
        }

        [GeneratedRegex(@"^v[1-4]\.\d(?:\.\d)?$")]
        private static partial Regex ClassicLibraryFrameworkVersion();

        [GeneratedRegex(@"\$\(([A-Za-z_]\w*)\)")]
        private static partial Regex SourcePropertyReference();
    }
}

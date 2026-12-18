// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using UwpMigration.Contracts;

namespace UwpMigration.Mechanical;

public static partial class MechanicalMigration
{
    public sealed partial class Engine
    {
        private const string SharedFilesDirectory = ".migration-files";

        private static readonly HashSet<string> SharedFileItemKinds = new(
            ["Compile", "Page", "Content", "PRIResource", "EmbeddedResource", "None"],
            StringComparer.Ordinal);

        private static readonly HashSet<string> SharedFileMetadata = new(
            ["Link", "TargetPath", "DependentUpon", "Generator", "SubType", "CopyToOutputDirectory",
                "CopyToPublishDirectory", "LogicalName", "ManifestResourceName", "Visible", "AutoGen",
                "DesignTime", "DesignTimeSharedInput", "Culture", "WithCulture"],
            StringComparer.Ordinal);

        private static readonly string[] SharedFileBuildControls =
            ["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"];

        private sealed record SharedFilePlan(
            XElement SourceItem,
            XElement TargetItem,
            MigrationSharedFileItem Mapping);

        private static List<SharedFilePlan> PlanSharedFiles(
            string sourceRoot, string sourceProject, string targetDirectory,
            XDocument source, XDocument target, MigrationDependencyAnalysis analysis,
            MigrationDependencyProject project)
        {
            var items = source.Descendants().Where(item => IsProjectElement(item, item.Name.LocalName)
                && SharedFileItemKinds.Contains(item.Name.LocalName) && item.Attribute("Include") is not null).ToList();
            var ids = CreateStableProjectItemIds(sourceRoot, sourceProject, items);
            var plans = new List<SharedFilePlan>();
            foreach (var item in items)
            {
                var include = (string)item.Attribute("Include")!;
                if (!include.Replace('/', '\\').Split('\\').Contains("..", StringComparer.Ordinal))
                {
                    continue;
                }

                var error = SharedFileReviewReason(sourceProject, analysis.SourceWorkspace!, source, item);
                if (error is null && TryResolveSharedFile(sourceProject, analysis.SourceWorkspace!, include,
                    out var sourceFile, out var relative, out error))
                {
                    var targetPath = NormalizePath(Path.Combine(SharedFilesDirectory, relative));
                    var clone = CloneProjectElement(item);
                    clone.SetAttributeValue("Include", targetPath.Replace('/', Path.DirectorySeparatorChar));
                    if (item.Name.LocalName == "Compile" && SharedCompilationNeedsReview(sourceFile))
                    {
                        project.RemainingWork.Add($"Review shared Compile input '{include}': startup/window identities or undecodable source require explicit integration.");
                        continue;
                    }
                    if (MigrationPathResolver.TryResolveContainedRelativePath(targetDirectory, targetPath,
                            out var destination, out _, out error)
                        && !File.Exists(destination) && !Directory.Exists(destination))
                    {
                        plans.Add(new(item, clone, new()
                        {
                            Id = ids[item], Kind = item.Name.LocalName, SourcePath = relative, TargetPath = targetPath
                        }));
                        continue;
                    }
                    if (string.IsNullOrEmpty(error))
                    {
                        error = "The shared-file destination already exists; no file was overwritten.";
                    }
                }
                project.RemainingWork.Add($"Review shared {item.Name.LocalName} input '{include}' at line {LineNumber(item)}: {error}");
            }

            var conflicts = plans.Where(plan =>
            {
                var logical = SharedLogicalPath(plan.SourceItem, targetDirectory);
                return logical is not null
                    && (items.Any(other => !ReferenceEquals(other, plan.SourceItem)
                            && string.Equals(logical, SharedLogicalPath(other, targetDirectory), StringComparison.OrdinalIgnoreCase)
                            && !MutuallyExclusiveChooseBranches(plan.SourceItem, other))
                        || !logical.StartsWith("resource:", StringComparison.Ordinal)
                            && (File.Exists(Path.Combine(targetDirectory, logical)) || Directory.Exists(Path.Combine(targetDirectory, logical)))
                        || target.Descendants().Any(other => other.Attribute("Include") is not null
                            && SharedFileItemKinds.Contains(other.Name.LocalName)
                            && string.Equals(logical, SharedLogicalPath(other, targetDirectory), StringComparison.OrdinalIgnoreCase)));
            }).ToList();
            foreach (var plan in conflicts)
            {
                plans.Remove(plan);
                project.RemainingWork.Add($"Review shared {plan.Mapping.Kind} input '{(string?)plan.SourceItem.Attribute("Include")}': logical path '{SharedLogicalPath(plan.SourceItem, targetDirectory)}' conflicts with another declaration or existing file; no replacement was made.");
            }
            return plans;
        }

        private static string? SharedFileReviewReason(
            string sourceProject, string workspace, XDocument document, XElement item)
        {
            workspace = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace));
            if (item.Parent is not { } group || !IsProjectElement(group, "ItemGroup")
                || item.Ancestors().Any(ancestor => !IsProjectElement(ancestor, ancestor.Name.LocalName)
                    || ancestor.Name.LocalName is not ("Project" or "ItemGroup" or "Choose" or "When" or "Otherwise"))
                || document.Root!.Attribute("Condition") is not null
                || item.DescendantsAndSelf().Any(element => element.Name.Namespace != document.Root.Name.Namespace))
            {
                return "The declaration does not have a supported project/Choose context.";
            }

            if (item.Attributes().Any(attribute => !attribute.IsNamespaceDeclaration
                    && (attribute.Name.NamespaceName.Length > 0
                        || attribute.Name.LocalName is not ("Include" or "Condition")
                            && !SharedFileMetadata.Contains(attribute.Name.LocalName)))
                || item.Elements().Any(metadata => !SharedFileMetadata.Contains(metadata.Name.LocalName)
                    || metadata.HasElements || metadata.Attributes().Any(attribute => attribute.Name != "Condition"))
                || ReadProjectItemMetadata(item).GroupBy(metadata => metadata.Name, StringComparer.OrdinalIgnoreCase)
                    .Any(grouping => grouping.Count() > 1))
            {
                return "Metadata or item operations require explicit review.";
            }

            if (item.Attributes().Where(attribute => attribute.Name != "Condition")
                    .Select(attribute => attribute.Value).Concat(item.Elements().Select(element => element.Value))
                    .Any(value => ContainsRawProjectExpression(value) || value.Contains('%'))
                || item.AncestorsAndSelf().Concat(item.Descendants()).Attributes("Condition").Any(attribute =>
                    UnsafeSharedFileCondition().IsMatch(attribute.Value)))
            {
                return "Expressions or path-dependent conditions are not resolved by mechanical copying.";
            }

            if (document.Descendants().Any(other => IsProjectElement(other, item.Name.LocalName)
                    && (other.Attribute("Update") is not null || other.Attribute("Remove") is not null
                        || other.Attribute("RemoveMetadata") is not null || other.Parent?.Name.LocalName == "ItemDefinitionGroup")))
            {
                return "Other operations or item definitions can change this item's ownership or metadata.";
            }

            if (document.Descendants().Any(element => IsProjectElement(element, "Import")
                    && !IsKnownUwpInfrastructureImport(element)
                    && (string?)element.Attribute("Project") != @"$(MSBuildToolsPath)\Microsoft.CSharp.targets"))
            {
                return "Custom source imports were not executed; their effect on shared items is unknown.";
            }

            for (var directory = new DirectoryInfo(Path.GetDirectoryName(sourceProject)!);
                directory is not null && (directory.FullName.Equals(workspace, StringComparison.OrdinalIgnoreCase)
                    || MigrationPathResolver.TryResolveContainedAbsolutePath(workspace, directory.FullName, out _, out _, out _));
                directory = directory.Parent)
            {
                if (SharedFileBuildControls
                    .Any(name => File.Exists(Path.Combine(directory.FullName, name))))
                {
                    return "Inherited source build controls require explicit shared-item review.";
                }
            }

            foreach (var metadata in ReadProjectItemMetadata(item).Where(metadata => metadata.Name is "Link" or "TargetPath" or "DependentUpon"))
            {
                if (!TryNormalizeDeterministicTargetPath(Path.GetDirectoryName(sourceProject)!, metadata.Value, out _))
                {
                    return $"Metadata '{metadata.Name}' is not a contained literal logical path.";
                }
            }

            if (item.Elements().Any(metadata => metadata.Name.LocalName is "Link" or "TargetPath" or "LogicalName" or "ManifestResourceName"
                    && metadata.Attribute("Condition") is not null))
            {
                return "Conditional resource/output identities require explicit review.";
            }

            var link = item.Attribute("Link")?.Value ?? item.Element(item.Name.Namespace + "Link")?.Value;
            var targetPath = item.Attribute("TargetPath")?.Value ?? item.Element(item.Name.Namespace + "TargetPath")?.Value;
            if (item.Name.LocalName is "Page" or "PRIResource" && string.IsNullOrWhiteSpace(link)
                || item.Name.LocalName is "Content" or "None" && string.IsNullOrWhiteSpace(link) && string.IsNullOrWhiteSpace(targetPath)
                || item.Name.LocalName == "EmbeddedResource"
                    && !ReadProjectItemMetadata(item).Any(metadata => metadata.Name is "LogicalName" or "ManifestResourceName"))
            {
                return "The logical resource/output identity is not explicit; it was not inferred from a relocated physical path.";
            }

            if (IsScaffoldStartupFile(Path.GetFileName(((string)item.Attribute("Include")!).Replace('/', Path.DirectorySeparatorChar)))
                || link is not null && IsScaffoldStartupFile(link.Replace('/', Path.DirectorySeparatorChar)))
            {
                return "The scaffold owns application/window startup; shared startup files were not activated.";
            }

            return null;
        }

        private static bool SharedCompilationNeedsReview(string file)
        {
            if (!file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            try
            {
                var syntax = CSharpSyntaxTree.ParseText(ReadTextFile(file).Content).GetRoot();
                return syntax.DescendantTokens().Any(token =>
                        token.RawKind == (int)SyntaxKind.IdentifierToken && token.ValueText == "MainWindow")
                    || syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax>()
                        .Any(type => type.Identifier.ValueText == "App");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
            {
                return true;
            }
        }

        private static bool TryResolveSharedFile(
            string sourceProject, string workspace, string include,
            out string sourceFile, out string relative, out string? error)
        {
            sourceFile = relative = string.Empty;
            error = "Only one literal relative file inside the source workspace can be copied.";
            if (string.IsNullOrWhiteSpace(include) || Path.IsPathRooted(include)
                || include.IndexOfAny([';', '%', ':', '*', '?']) >= 0 || ContainsRawProjectExpression(include))
            {
                return false;
            }

            var normalized = include.Replace('/', Path.DirectorySeparatorChar);
            if (normalized.Split(Path.DirectorySeparatorChar).Any(segment =>
                    segment is not ("." or "..") && (segment.EndsWith(' ') || segment.EndsWith('.'))))
            {
                return false;
            }

            string candidate;
            try { candidate = Path.GetFullPath(normalized, Path.GetDirectoryName(sourceProject)!); }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException)
            {
                error = exception.Message;
                return false;
            }
            if (!MigrationPathResolver.TryResolveContainedAbsolutePath(workspace, candidate,
                    out sourceFile, out relative, out var pathError)
                || !File.Exists(sourceFile) || !ShouldCopy(sourceFile)
                || Path.GetExtension(sourceFile).ToLowerInvariant() is ".props" or ".targets" or ".projitems"
                    or ".proj" or ".fsproj" or ".vbproj" or ".vcxproj" or ".shproj")
            {
                error = $"The source is missing, unsafe, excluded or a build-control file. {pathError}";
                return false;
            }
            error = null;
            return true;
        }

        private static string? SharedLogicalPath(XElement item, string targetDirectory)
        {
            var metadata = ReadProjectItemMetadata(item);
            if (item.Name.LocalName == "EmbeddedResource")
            {
                var name = metadata.FirstOrDefault(value => value.Name == "LogicalName")?.Value
                    ?? metadata.FirstOrDefault(value => value.Name == "ManifestResourceName")?.Value;
                return name is null || ContainsRawProjectExpression(name) ? null : "resource:" + name;
            }
            var path = metadata.FirstOrDefault(value => value.Name == "TargetPath")?.Value
                ?? metadata.FirstOrDefault(value => value.Name == "Link")?.Value
                ?? (item.Name.LocalName == "Compile" ? null : (string?)item.Attribute("Include"));
            return TryNormalizeDeterministicTargetPath(targetDirectory, path, out var normalized) ? normalized : null;
        }

        private static bool MutuallyExclusiveChooseBranches(XElement first, XElement second) =>
            first.Ancestors().Where(element => element.Name.LocalName is "When" or "Otherwise")
                .Any(branch => second.Ancestors().Any(other =>
                    other.Name.LocalName is "When" or "Otherwise"
                    && !ReferenceEquals(branch, other) && ReferenceEquals(branch.Parent, other.Parent)));

        private static void CopySharedFiles(
            string sourceProject, string workspace, string targetDirectory,
            IReadOnlyList<SharedFilePlan> plans, MigrationDependencyProject project)
        {
            foreach (var plan in plans.DistinctBy(plan => plan.Mapping.TargetPath, StringComparer.OrdinalIgnoreCase))
            {
                if (!TryResolveSharedFile(sourceProject, workspace, (string)plan.SourceItem.Attribute("Include")!,
                        out var source, out var relative, out var error)
                    || !relative.Equals(plan.Mapping.SourcePath, StringComparison.OrdinalIgnoreCase)
                    || !MigrationPathResolver.TryResolveContainedRelativePath(targetDirectory, plan.Mapping.TargetPath,
                        out var destination, out _, out error))
                {
                    throw new InvalidDataException($"Shared-file copy is no longer safe: {error}");
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(source, destination, overwrite: false);
                project.CopiedPaths.Add(plan.Mapping.TargetPath);
            }
            project.SharedFileItems.AddRange(plans.Select(plan => plan.Mapping));
        }

        private static bool SharedDeclarationMatches(XElement source, XElement target, string targetPath)
        {
            static XElement Canonical(XElement element) => new(element.Name.LocalName,
                element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration)
                    .OrderBy(attribute => attribute.Name.ToString(), StringComparer.Ordinal)
                    .Select(attribute => new XAttribute(attribute)),
                element.HasElements ? element.Elements().Select(Canonical) : element.Value);
            static string Context(XElement element) => string.Join("\n", element.Ancestors().Reverse()
                .Where(ancestor => ancestor.Name.LocalName != "Project")
                .Select(ancestor => ancestor.Name.LocalName + ":" + string.Join(";", ancestor.Attributes()
                    .Where(attribute => !attribute.IsNamespaceDeclaration)
                    .OrderBy(attribute => attribute.Name.ToString(), StringComparer.Ordinal)
                    .Select(attribute => $"{attribute.Name}={attribute.Value}"))
                    + (ancestor.Name.LocalName == "Choose" ? ":" + string.Join(";", ancestor.Elements()
                        .Select(branch => $"{branch.Name.LocalName}:{(string?)branch.Attribute("Condition")}")) : "")));
            var expected = CloneProjectElement(source);
            expected.SetAttributeValue("Include", targetPath.Replace('/', Path.DirectorySeparatorChar));
            return XNode.DeepEquals(Canonical(expected), Canonical(target)) && Context(source) == Context(target);
        }

        private static bool SharedFileIsAccounted(
            string sourceProject, string workspace, string targetDirectory, XDocument target,
            XElement sourceItem, MigrationSharedFileItem mapping, bool applyChanges,
            ProjectItemEvaluationContext? evaluation)
        {
            if (mapping.Kind != sourceItem.Name.LocalName
                || !TryResolveSharedFile(sourceProject, workspace, (string)sourceItem.Attribute("Include")!,
                    out _, out var relative, out _)
                || !relative.Equals(mapping.SourcePath, StringComparison.OrdinalIgnoreCase)
                || !NormalizePath(Path.Combine(SharedFilesDirectory, relative)).Equals(mapping.TargetPath, StringComparison.OrdinalIgnoreCase)
                || !MigrationPathResolver.TryResolveContainedRelativePath(targetDirectory, mapping.TargetPath,
                    out var file, out _, out _) || !File.Exists(file)
                || target.Descendants().Count(item => item.Name.LocalName == mapping.Kind
                    && SharedDeclarationMatches(sourceItem, item, mapping.TargetPath)) != 1)
            {
                return false;
            }

            if (applyChanges)
            {
                return true;
            }

            if (evaluation?.Succeeded != true)
            {
                return false;
            }
            // Inactive candidates retain their declaration and file without claiming active ownership.
            return HasRawCondition(sourceItem) || HasChooseAncestry(sourceItem)
                || sourceItem.Descendants().Any(metadata => metadata.Attribute("Condition") is not null)
                || evaluation.Items.Any(item => item.Kind == mapping.Kind
                    && item.FullPath.Equals(file, StringComparison.OrdinalIgnoreCase)
                    && MetadataMatches(ReadProjectItemMetadata(sourceItem), item.Metadata, out _));
        }

        [GeneratedRegex(@"[\\/:]|@\(|%\(|\$\(\[|\b(?:Exists|HasTrailingSlash)\s*\(|\$\((?:MSBuild\w*|\w*(?:Path|Dir|Directory))\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex UnsafeSharedFileCondition();
    }
}

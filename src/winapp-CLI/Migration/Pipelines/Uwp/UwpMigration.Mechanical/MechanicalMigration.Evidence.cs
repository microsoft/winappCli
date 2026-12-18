// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using UwpMigration.Contracts;

namespace UwpMigration.Mechanical;

public static partial class MechanicalMigration
{
    public sealed partial class Engine
    {
        private static void AddAssetDependencyEvidence(string sourceRoot, IReadOnlyList<string> files, MigrationReport report)
        {
            foreach (var file in files.Where(file => Path.GetExtension(file).ToLowerInvariant() is ".dll" or ".exe" or ".lib" or ".cer"))
            {
                var certificate = file.EndsWith(".cer", StringComparison.OrdinalIgnoreCase);
                report.DependencyAnalysis.Issues.Add(new()
                {
                    Kind = certificate ? "public-certificate-use-review" : "excluded-binary-asset-review",
                    SourceProject = report.Source.ProjectFile ?? "Package.appxmanifest",
                    Reason = $"Original source-root asset '{NormalizePath(Path.GetRelativePath(sourceRoot, file))}' "
                        + (certificate ? "is a public certificate, not private signing material; it was preserved as content, but trust/signing/runtime use requires review."
                            : "was intentionally not copied. Determine runtime loading, native deployment or assembly-reference obligations; do not indiscriminately copy or silently substitute binaries.")
                });
            }
            if (report.DependencyAnalysis.Issues.Count > 0)
            {
                report.DependencyAnalysis.Status = "incomplete";
            }
        }

        private static void AddTargetProfileEvidence(string sourceRoot, string targetRoot, string project, MigrationReport report)
        {
            var document = XDocument.Load(project);
            string Property(string name) => document.Descendants().FirstOrDefault(element => element.Name.LocalName == name)?.Value
                ?? "<template/build-owned; not statically resolved>";
            var package = document.Descendants().FirstOrDefault(element => element.Name.LocalName == "PackageReference"
                && (string?)element.Attribute("Include") == "Microsoft.WindowsAppSDK");
            var sdkVersion = (string?)package?.Attribute("Version")
                ?? package?.Elements().FirstOrDefault(element => element.Name.LocalName == "Version")?.Value
                ?? Property("WindowsAppSDKVersion");
            var location = new MigrationLocation { Path = NormalizePath(Path.GetRelativePath(targetRoot, project)) };
            var todo = CreateTargetSupportProfileTodo(
                location,
                Property("TargetFramework"),
                Property("TargetPlatformMinVersion"),
                sdkVersion,
                Property("WindowsPackageType"),
                File.Exists(Path.Combine(targetRoot, "Package.appxmanifest")));
            foreach (var relative in new[] { report.Source.ProjectFile, report.ActivationAnalysis.SourceManifest }
                .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var sourceFile = Path.Combine(sourceRoot, relative);
                var fact = new MigrationGuidanceFact
                {
                    Id = $"source-support-constraints:{todo.Guidance!.Facts.Count}",
                    Authority = "provisional-detection",
                    Summary = $"Original source '{relative}' could not be inspected; its support constraints remain unresolved."
                };
                todo.Guidance.Facts.Add(fact);
                if (IsOutsideRoot(relative) || TryFindReparsePointAncestor(sourceFile, out _))
                {
                    continue;
                }

                try
                {
                    var original = XDocument.Load(sourceFile, LoadOptions.SetLineInfo);
                    var sourceProject = relative.Equals(report.Source.ProjectFile, StringComparison.OrdinalIgnoreCase);
                    XNamespace foundation = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
                    var declarations = original.Descendants().Where(element => sourceProject
                        ? element.Parent?.Name.LocalName == "PropertyGroup"
                            && element.Name.LocalName is "TargetFramework" or "TargetFrameworks" or "TargetPlatformIdentifier"
                                or "TargetPlatformVersion" or "TargetPlatformMinVersion"
                        : element.Name == foundation + "TargetDeviceFamily").ToList();
                    var samples = declarations.Take(8).ToList();
                    fact.Summary = $"Original source '{relative}': showing {samples.Count} of {declarations.Count} direct support-profile declaration(s). "
                        + string.Join("; ", samples.Select(element => sourceProject
                            ? $"{element.Name.LocalName}='{DependencyExcerpt(element.Value, 240)}' (conditional/Choose={HasConditionalOrChooseContext(element)})"
                            : $"TargetDeviceFamily Name='{DependencyExcerpt((string?)element.Attribute("Name") ?? "<absent>", 120)}', MinVersion='{DependencyExcerpt((string?)element.Attribute("MinVersion") ?? "<absent>", 240)}', MaxVersionTested='{DependencyExcerpt((string?)element.Attribute("MaxVersionTested") ?? "<absent>", 240)}'"))
                        + ". Declarations are unevaluated; conditions, expressions, imports, referenced projects and missing/omitted declarations require inspection of the full source evidence. Excerpts may be truncated where marked."
                        + " Project SDK/target versions and manifest MaxVersionTested are not interchangeable with minimum-OS requirements; reconcile conflicts explicitly rather than automatically taking a maximum or retaining the scaffold minimum.";
                    var evidence = PreserveDependencyContext(sourceRoot, targetRoot, sourceFile, null);
                    fact.Locations = samples.Count == 0 ? [evidence] : samples
                        .Select(element => new MigrationLocation { Path = evidence.Path, Line = LineNumber(element) }).ToList();
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or XmlException)
                {
                    fact.Summary = $"Original source '{relative}' support-profile inspection was incomplete ({exception.GetType().Name}); its constraints remain unresolved.";
                }
            }
            report.Todos.Add(todo);
        }

        private static void RefreshUncertainNamespaceTextTodo(string root, MigrationReport report)
        {
            var previous = report.Todos.FirstOrDefault(todo => todo.Id == "UWMIG019");
            report.Todos.RemoveAll(todo => todo.Id == "UWMIG019");
            var locations = new List<MigrationLocation>();
            var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in EnumerateContainedVerificationFiles(root, out _, skipReparsePoints: true).Where(file => Path.GetExtension(file).ToLowerInvariant()
                is ".cs" or ".json" or ".config" or ".resw"))
            {
                if (Path.GetFileName(file).Equals("migration-report.json", StringComparison.OrdinalIgnoreCase)
                    || !TryReadInspectableText(file, out var text))
                {
                    continue;
                }

                hashes[NormalizePath(Path.GetRelativePath(root, file))] =
                    Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
                if (file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                {
                    var mask = MaskCSharpNonCode(text);
                    foreach (var token in CSharpPlatformIdentity.Parse(text).DescendantTokens().Where(token =>
                        token.ValueText.Contains("Windows.UI.Xaml", StringComparison.Ordinal)))
                    {
                        if (!mask.AsSpan(token.SpanStart, token.Span.Length).Contains("Windows.UI.Xaml", StringComparison.Ordinal))
                        {
                            locations.Add(new() { Path = NormalizePath(Path.GetRelativePath(root, file)), Line = 1 + text.AsSpan(0, token.SpanStart).Count('\n') });
                        }
                    }
                }
                else if (text.Contains("Windows.UI.Xaml", StringComparison.Ordinal))
                {
                    locations.Add(new() { Path = NormalizePath(Path.GetRelativePath(root, file)) });
                }
            }
            if (locations.Count == 0)
            {
                return;
            }

            var fingerprint = string.Join("; ", locations.Select(location => location.Path).Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.Ordinal).Select(path => $"{path}:{hashes[path]}"));
            report.Todos.Add(CreateUncertainNamespaceTextTodo(locations, fingerprint, previous));
        }

        private static void RefreshUnresolvedApiIdentityTodo(string root, MigrationReport report)
        {
            const int maxUseHints = 32;
            var previous = report.Todos.FirstOrDefault(todo => todo.Id == "UWMIG023");
            report.Todos.RemoveAll(todo => todo.Id == "UWMIG023");
            var roots = ReadCSharpRoots(root);
            var locations = new List<MigrationLocation>();
            var facts = new List<MigrationGuidanceFact>();
            var contexts = new Dictionary<(string File, int TypeStart), string>();
            foreach (var (file, syntax) in roots)
            {
                foreach (var access in syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MemberAccessExpressionSyntax>()
                    .Where(access => access.Name.Identifier.ValueText is "Current" or "GetForCurrentView"
                        && access.Expression is Microsoft.CodeAnalysis.CSharp.Syntax.IdentifierNameSyntax))
                {
                    var name = ((Microsoft.CodeAnalysis.CSharp.Syntax.IdentifierNameSyntax)access.Expression).Identifier.ValueText;
                    if (!KnownCurrentViewTypes.Any(type => type.EndsWith("." + name, StringComparison.Ordinal))
                        || KnownCurrentViewTypes.Any(type => CSharpPlatformIdentity.IsPlatformType(access.Expression, type, roots.Values))
                        || roots.Values.Any(candidate => candidate.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.BaseTypeDeclarationSyntax>()
                            .Any(type => type.Identifier.ValueText == name)))
                    {
                        continue;
                    }

                    var location = new MigrationLocation { Path = NormalizePath(Path.GetRelativePath(root, file)), Line = 1 + syntax.ToFullString().AsSpan(0, access.SpanStart).Count('\n') };
                    locations.Add(location);
                    if (locations.Count > maxUseHints)
                    {
                        continue;
                    }

                    var owner = access.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
                    var key = (file, owner?.SpanStart ?? -1);
                    if (!contexts.TryGetValue(key, out var contextId))
                    {
                        contextId = $"api-identity-context:{contexts.Count}";
                        contexts.Add(key, contextId);
                        facts.Add(CreateApiIdentityContextFact(access, owner, roots.Values.ToArray(), location.Path, contextId));
                    }
                    facts.Add(CreateApiIdentityUseFact(access, owner, location, contextId, locations.Count - 1));
                }
            }

            if (locations.Count == 0)
            {
                return;
            }

            facts.Add(new()
            {
                Id = "api-identity-scope",
                Authority = "provisional-detection",
                Summary = $"Current target syntax hints cover {Math.Min(locations.Count, maxUseHints)} of {locations.Count} unresolved sites."
                    + " All detected locations remain listed; omitted sites still require inspection."
                    + " Context samples the enclosing declaration and applicable using directives; local hints show at most six same-block direct-result member uses before a syntactically visible reassignment."
                    + " Excerpts are truncated where marked. Nested functions, indirect aliases, other partial declarations and interprocedural flows are not followed."
                    + " Global using directives may be declared in another target file; imports, aliases, hiding/inherited members and referenced dependencies still require resolution."
                    + " Missing hints do not prove absence of consumers; names and proximity do not select an owning window."
                    + " This is not a binding proof, original-source identity proof, evaluated project-membership check, owner selection or runtime verification."
            });
            report.Todos.Add(CreateUnresolvedApiIdentityTodo(locations, facts, previous?.Status));
        }

        private static MigrationGuidanceFact CreateApiIdentityContextFact(
            MemberAccessExpressionSyntax access, TypeDeclarationSyntax? owner,
            IReadOnlyList<CompilationUnitSyntax> roots, string path, string id)
        {
            var imports = CSharpPlatformIdentity.ApplicableUsings(access, roots)
                .OrderByDescending(item => item.Alias is not null)
                .ThenByDescending(item => item.GlobalKeyword.RawKind != 0)
                .ThenByDescending(item => item.Name is { } name && KnownCurrentViewTypes.Any(type =>
                    type[..type.LastIndexOf('.')] == name.ToString().Replace("global::", "", StringComparison.Ordinal)))
                .ThenBy(item => item.Name?.ToString().StartsWith("System", StringComparison.Ordinal) == true)
                .Select(item => item.ToString()).Distinct(StringComparer.Ordinal);
            var declarations = owner?.Members.SelectMany(member => member switch
            {
                FieldDeclarationSyntax field => field.Declaration.Variables
                    .Where(variable => WindowSpelledType(field.Declaration.Type) || variable.Identifier.ValueText == "Window")
                    .Select(variable => $"{field.Declaration.Type} {variable.Identifier.ValueText}"),
                PropertyDeclarationSyntax property when WindowSpelledType(property.Type) || property.Identifier.ValueText == "Window"
                    => [$"{property.Type} {property.Identifier.ValueText}"],
                _ => Enumerable.Empty<string>()
            }) ?? [];
            return new()
            {
                Id = id,
                Authority = "provisional-detection",
                Summary = $"Current target enclosing type '{DependencyExcerpt(owner is null ? "<top-level>" : CSharpPlatformIdentity.QualifiedTypeName(owner), 160)}':"
                    + $" applicable using directives [{DependencyExcerpt(string.Join(" ", imports), 600)}];"
                    + $" declared bases [{DependencyExcerpt(owner?.BaseList?.ToString() ?? "<none>", 160)}];"
                    + $" Window-spelled declarations [{DependencyExcerpt(string.Join("; ", declarations), 240)}] are not owner proof.",
                Locations = [new() { Path = path, Line = (owner?.GetLocation() ?? access.GetLocation()).GetLineSpan().StartLinePosition.Line + 1 }]
            };

            static bool WindowSpelledType(TypeSyntax type) =>
                type.ToString().TrimEnd('?').Split('.')[^1] is "Window" or "AppWindow" or "XamlRoot";
        }

        private static MigrationGuidanceFact CreateApiIdentityUseFact(
            MemberAccessExpressionSyntax access, TypeDeclarationSyntax? owner,
            MigrationLocation location, string contextId, int index)
        {
            var member = access.Ancestors().FirstOrDefault(node =>
                node is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or BasePropertyDeclarationSyntax);
            var memberName = member switch
            {
                MethodDeclarationSyntax method => method.Identifier.ValueText,
                ConstructorDeclarationSyntax constructor => constructor.Identifier.ValueText,
                LocalFunctionStatementSyntax function => function.Identifier.ValueText,
                PropertyDeclarationSyntax property => property.Identifier.ValueText,
                IndexerDeclarationSyntax => "this[]",
                _ => "<initializer or top-level>"
            };
            var parameters = member switch
            {
                BaseMethodDeclarationSyntax method => method.ParameterList.ToString(),
                LocalFunctionStatementSyntax function => function.ParameterList.ToString(),
                IndexerDeclarationSyntax indexer => indexer.ParameterList.ToString(),
                _ => "<none>"
            };
            var operation = ApiIdentityOperation(access);
            var uses = ApiIdentityLocalUses(operation);
            var useText = string.Join("; ", uses.Take(6).Select(use => ApiIdentityOperationText(ApiIdentityOperation(use))));
            if (uses.Count > 6)
            {
                useText += "; ... [truncated]";
            }

            return new()
            {
                Id = $"api-identity-use:{index}",
                Authority = "provisional-detection",
                Summary = $"Current target '{DependencyExcerpt(access.ToString(), 100)}' in"
                    + $" '{DependencyExcerpt(owner is null ? "<top-level>" : CSharpPlatformIdentity.QualifiedTypeName(owner), 160)}.{DependencyExcerpt(memberName, 100)}'"
                    + (parameters is "()" or "<none>" ? "" : $" parameters {DependencyExcerpt(parameters, 180)}")
                    + $"; operation [{DependencyExcerpt(ApiIdentityOperationText(operation), 240)}]"
                    + (uses.Count == 0 ? "" : $"; direct-result local member uses [{DependencyExcerpt(useText, 320)}]")
                    + $"; context={contextId}.",
                Locations = new[] { location }.Concat(uses.Take(6).Select(use => new MigrationLocation
                {
                    Path = location.Path,
                    Line = use.GetLocation().GetLineSpan().StartLinePosition.Line + 1
                })).DistinctBy(item => item.Line).ToList()
            };
        }

        private static SyntaxNode ApiIdentityOperation(SyntaxNode node)
        {
            while (node.Parent is MemberAccessExpressionSyntax member && member.Expression == node
                || node.Parent is InvocationExpressionSyntax invocation && invocation.Expression == node
                || node.Parent is ElementAccessExpressionSyntax element && element.Expression == node
                || node.Parent is ConditionalAccessExpressionSyntax conditional && conditional.Expression == node
                || node.Parent is ParenthesizedExpressionSyntax parentheses && parentheses.Expression == node)
            {
                node = node.Parent;
            }

            return node;
        }

        private static string ApiIdentityOperationText(SyntaxNode operation) =>
            operation.Parent switch
            {
                AssignmentExpressionSyntax assignment when assignment.Left == operation => assignment.ToString(),
                ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax invocation } => invocation.ToString(),
                _ => operation.ToString()
            };

        private static List<MemberAccessExpressionSyntax> ApiIdentityLocalUses(SyntaxNode operation)
        {
            if (operation.Parent is not EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax variable }
                || variable.Parent?.Parent is not LocalDeclarationStatementSyntax { Parent: BlockSyntax block })
            {
                return [];
            }

            var nodes = block.DescendantNodes(node => node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
                .Where(node => node.SpanStart > variable.Span.End).ToList();
            var nextAssignment = nodes.OfType<AssignmentExpressionSyntax>()
                .Where(assignment => assignment.Left is IdentifierNameSyntax name && name.Identifier.ValueText == variable.Identifier.ValueText)
                .Select(assignment => assignment.SpanStart).DefaultIfEmpty(int.MaxValue).Min();
            return nodes.OfType<MemberAccessExpressionSyntax>()
                .Where(use => use.SpanStart < nextAssignment
                    && use.Expression is IdentifierNameSyntax name && name.Identifier.ValueText == variable.Identifier.ValueText
                    && use.Ancestors().OfType<BlockSyntax>().FirstOrDefault() == block)
                .Take(7).ToList();
        }
    }
}

// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Security.Cryptography;
using System.Text;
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
        private static readonly string[] DependencyFrameworkNamespaces = ["System", "Windows", "Microsoft.UI"];
        private static readonly string[] DependencyBrowserTypes =
        [
            "Windows.UI.Xaml.Controls.WebView",
            "Windows.UI.Xaml.Controls.WebViewNewWindowRequestedEventArgs",
            "Microsoft.UI.Xaml.Controls.WebView2",
            "Microsoft.Web.WebView2.Core.CoreWebView2",
            "Microsoft.Web.WebView2.Core.CoreWebView2NewWindowRequestedEventArgs"
        ];
        private static readonly HashSet<string> DependencyFrameworkTypeNames =
            DependencyFrameworkTypeNameData.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Concat(DependencyBrowserTypes.Select(type => type[(type.LastIndexOf('.') + 1)..]))
                .ToHashSet(StringComparer.Ordinal);

        private sealed record DependencyConsumerEvidence(
            List<MigrationGuidanceFact> Facts, IReadOnlyList<string> BrowserAssociatedTypes);

        private sealed record DependencyCodeConsumer(
            string File, string Type, SyntaxNode Site, SyntaxNode Scope, List<string> Uses)
        {
            public int Priority { get; set; }
        }

        private static List<MigrationLocation> DependencyDeclarationLocations(
            string sourceRoot, string targetRoot, string relativeProject, int? line)
        {
            var sourcePath = Path.GetFullPath(Path.Combine(sourceRoot, relativeProject));
            if (!File.Exists(sourcePath) || TryFindReparsePointAncestor(sourcePath, out _))
            {
                Console.Out.WriteLine($"[WARN] Dependency declaration evidence is unavailable: {relativeProject}");
                return [];
            }
            return [PreserveDependencyContext(sourceRoot, targetRoot, sourcePath, line)];
        }

        private static MigrationLocation PreserveDependencyContext(
            string sourceRoot, string targetRoot, string sourcePath, int? line)
        {
            var relative = NormalizePath(Path.GetRelativePath(sourceRoot, sourcePath));
            var existing = IsOutsideRoot(relative) ? null : SourceProjectEvidencePath(relative);
            if (existing is not null && File.Exists(Path.Combine(targetRoot, existing)))
            {
                return new() { Path = existing, Line = line };
            }

            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(relative)));
            var evidence = Path.Combine(".uwp-source", "dependency-context", hash + ".reference");
            var destination = Path.Combine(targetRoot, evidence);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(sourcePath, destination, overwrite: true);
            return new() { Path = NormalizePath(evidence), Line = line };
        }

        private static DependencyConsumerEvidence CreateDependencyConsumerFacts(
            string sourceRoot, string targetRoot, IReadOnlyList<string> sourceFiles)
        {
            const int maxXamlConsumers = 8;
            const int maxCallbackMethods = 8;
            const int maxCodeConsumers = 8;
            var facts = new List<MigrationGuidanceFact>();
            var roots = new Dictionary<string, CompilationUnitSyntax>(StringComparer.OrdinalIgnoreCase);
            sourceFiles = sourceFiles.Where(file =>
            {
                if (!IsOutsideRoot(NormalizePath(Path.GetRelativePath(sourceRoot, file)))
                    && !TryFindReparsePointAncestor(file, out _))
                {
                    return true;
                }

                InspectionIssue(file, "Outside the source root or behind a reparse point; not read.");
                return false;
            }).ToList();
            foreach (var file in sourceFiles.Where(file => file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)))
            {
                if (!TryReadInspectableText(file, out var text))
                {
                    InspectionIssue(file, "C# text could not be read.");
                    continue;
                }
                var syntax = CSharpPlatformIdentity.Parse(text);
                if (syntax.GetDiagnostics().Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
                {
                    InspectionIssue(file, "C# syntax could not be parsed completely.");
                    continue;
                }
                roots.Add(file, syntax);
            }

            var localTypes = roots.Values.SelectMany(root => root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
                .Select(CSharpPlatformIdentity.QualifiedTypeName).ToHashSet(StringComparer.Ordinal);
            var xamlNames = new HashSet<string>(StringComparer.Ordinal);
            var methods = roots.SelectMany(pair => pair.Value.DescendantNodes().OfType<ClassDeclarationSyntax>()
                .SelectMany(type => type.Members.OfType<MethodDeclarationSyntax>()
                    .Select(method => (File: pair.Key, Type: CSharpPlatformIdentity.QualifiedTypeName(type), Method: method))))
                .ToList();
            var consumers = new List<(string File, XElement Element, string Type, string? Name,
                List<(string File, MethodDeclarationSyntax Method, bool Callback)> Methods)>();
            XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
            foreach (var file in sourceFiles.Where(file => file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)))
            {
                XDocument document;
                try
                {
                    document = XDocument.Parse(ReadTextFile(file).Content, LoadOptions.SetLineInfo);
                }
                catch (Exception exception) when (exception is XmlException or DecoderFallbackException
                    or IOException or UnauthorizedAccessException)
                {
                    InspectionIssue(file, exception.Message);
                    continue;
                }
                var className = (string?)document.Root?.Attribute(xaml + "Class");
                foreach (var element in document.Root?.DescendantsAndSelf() ?? [])
                {
                    var name = (string?)element.Attribute(xaml + "Name") ?? (string?)element.Attribute("Name");
                    if (name is not null)
                    {
                        xamlNames.Add(name);
                    }

                    var ns = element.Name.NamespaceName;
                    if (!ns.StartsWith("using:", StringComparison.Ordinal)
                        || IsFrameworkNamespace(ns[6..])
                        || localTypes.Contains(ns[6..] + "." + element.Name.LocalName)
                        || element.Name.LocalName.Contains('.', StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var callbacks = element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration
                            && attribute.Name.NamespaceName.Length == 0
                            && Microsoft.CodeAnalysis.CSharp.SyntaxFacts.IsValidIdentifier(attribute.Value))
                        .Select(attribute => attribute.Value).ToHashSet(StringComparer.Ordinal);
                    var relatedMethods = methods.Where(method => method.Type == className
                            && (callbacks.Contains(method.Method.Identifier.ValueText)
                                || name is not null && method.Method.DescendantNodes()
                                    .OfType<MemberAccessExpressionSyntax>().Any(access =>
                                        access.Expression.ToString() == name || access.Expression.ToString() == "this." + name)))
                        .OrderByDescending(method => callbacks.Contains(method.Method.Identifier.ValueText))
                        .ThenBy(method => method.File, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(method => method.Method.SpanStart)
                        .Select(method => (method.File, method.Method, callbacks.Contains(method.Method.Identifier.ValueText))).ToList();
                    consumers.Add((file, element, ns[6..] + "." + element.Name.LocalName, name, relatedMethods));
                }
            }

            var browserTypes = consumers.Where(consumer => consumer.Methods.Any(method =>
                    HasAssociatedBrowserApi(method.Method, roots.Values.ToArray())))
                .Select(consumer => consumer.Type).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var selected = SelectDependencyGroups(consumers.OrderByDescending(consumer => browserTypes.Contains(consumer.Type))
                .ThenByDescending(consumer => consumer.Methods.Count > 0)
                .ThenByDescending(consumer =>
                    consumer.Element.Attributes().Count(attribute => attribute.Value.Contains('{')) * 4
                    + consumer.Methods.Count * 2)
                .ThenBy(consumer => consumer.File, StringComparer.OrdinalIgnoreCase)
                .ThenBy(consumer => LineNumber(consumer.Element)), consumer => consumer.Type, maxXamlConsumers);
            browserTypes = browserTypes.Where(type => selected.Any(consumer => consumer.Type == type)).ToList();
            foreach (var consumer in selected)
            {
                var attributes = string.Join("; ", consumer.Element.Attributes()
                    .Where(attribute => !attribute.IsNamespaceDeclaration)
                    .Select(attribute => $"{attribute.Name.LocalName}=\"{attribute.Value}\""));
                ConsumerFact(
                    $"Source '{NormalizePath(Path.GetRelativePath(sourceRoot, consumer.File))}' uses '{consumer.Type}'"
                    + $" (name '{consumer.Name ?? "<unnamed>"}'): {DependencyExcerpt(attributes, 900)}",
                    consumer.File, LineNumber(consumer.Element));
            }
            var related = selected.SelectMany(consumer => consumer.Methods)
                .GroupBy(method => (method.File, method.Method.SpanStart))
                .OrderByDescending(group => HasAssociatedBrowserApi(group.First().Method, roots.Values.ToArray()))
                .ThenByDescending(group => group.Any(method => method.Callback))
                .Select(group => group.First()).ToList();
            foreach (var (file, method, _) in related.Take(maxCallbackMethods))
            {
                var calls = method.DescendantNodes().OfType<InvocationExpressionSyntax>()
                    .Select(call => (call.Parent is AwaitExpressionSyntax ? "await " : "") + call.Expression)
                    .Distinct(StringComparer.Ordinal);
                var assignments = method.DescendantNodes().OfType<AssignmentExpressionSyntax>()
                    .Select(assignment => assignment.ToString()).Distinct(StringComparer.Ordinal);
                var members = method.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
                    .Select(access => access.ToString()).Distinct(StringComparer.Ordinal);
                var line = method.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                ConsumerFact(
                    $"Source '{NormalizePath(Path.GetRelativePath(sourceRoot, file))}' callback/consumer"
                    + $" '{method.Identifier.ValueText}{method.ParameterList}':"
                    + $" calls [{DependencyExcerpt(string.Join("; ", calls), 240)}];"
                    + $" assignments [{DependencyExcerpt(string.Join("; ", assignments), 400)}];"
                    + $" member accesses [{DependencyExcerpt(string.Join("; ", members), 200)}]."
                    + " Inspect the cited body for full ordering, awaiting and lifetime semantics.",
                    file, line);
            }

            var codeConsumers = FindDependencyCodeConsumers(roots, localTypes, xamlNames);
            var selectedCode = SelectDependencyGroups(codeConsumers.OrderByDescending(consumer => consumer.Priority)
                .ThenByDescending(consumer => consumer.Uses.Count).ThenBy(consumer => consumer.Type, StringComparer.Ordinal)
                .ThenBy(consumer => consumer.File, StringComparer.OrdinalIgnoreCase)
                .ThenBy(consumer => consumer.Site.SpanStart), consumer => consumer.Type, maxCodeConsumers);
            foreach (var consumer in selectedCode)
            {
                var owner = consumer.Scope is MethodDeclarationSyntax method ? method.Identifier.ValueText : "<type/initializer>";
                ConsumerFact(
                    $"Source '{NormalizePath(Path.GetRelativePath(sourceRoot, consumer.File))}' C# consumer"
                    + $" in '{owner}' has dependency type/namespace candidate '{DependencyExcerpt(consumer.Type, 400)}':"
                    + $" consumed construction/members [{DependencyExcerpt(string.Join("; ", consumer.Uses), 700)}]."
                    + " Import/qualified/alias syntax is provisional; inspect competing imports and declarations before assigning a package or project origin.",
                    consumer.File, consumer.Site.GetLocation().GetLineSpan().StartLinePosition.Line + 1);
            }
            if (browserTypes.Count > 0)
            {
                facts.Add(new()
                {
                    Id = "dependency-browser-association",
                    Authority = "provisional-detection",
                    Summary = $"Associated callbacks for [{DependencyExcerpt(string.Join("; ", browserTypes), 400)}]"
                        + " consume browser API type syntax. This supports the browser-port investigation for these consumers only;"
                        + " it does not prove package binding, runtime backing, readiness or bridge compatibility."
                });
            }
            facts.Add(new()
            {
                Id = "dependency-consumer-scope",
                Authority = "provisional-detection",
                Summary = $"Bounded source hints select {selected.Count} of {consumers.Count} candidate XAML uses"
                    + $" and {Math.Min(related.Count, maxCallbackMethods)} of {related.Count} associated callback/member-use methods."
                    + $" C# independently selects {selectedCode.Count} of {codeConsumers.Count} type/member-use groups."
                    + " XAML and C# have separate finite budgets, with at most two samples per type/namespace group; omitted groups still require inspection."
                    + " These are namespace/name syntax associations, not proven package/type bindings, active project membership or runtime reachability."
                    + " Only safely inventoried entry-source C#/XAML is sampled; unresolved receivers, linked/external source, dependency internals, generated code and omitted uses still require inspection."
                    + " Unqualified names colliding with source declarations or the framework type catalog are conservatively omitted."
                    + " Excerpts are truncated where marked; use the preserved source files for complete contracts."
            });
            return new(facts, browserTypes);

            void ConsumerFact(string summary, string file, int? line) => facts.Add(new()
            {
                Id = $"dependency-consumer:{facts.Count}",
                Authority = "provisional-detection",
                Summary = summary,
                Locations = [PreserveDependencyContext(sourceRoot, targetRoot, file, line)]
            });

            void InspectionIssue(string file, string reason)
            {
                var relative = NormalizePath(Path.GetRelativePath(sourceRoot, file));
                Console.Out.WriteLine($"[WARN] Dependency consumer inspection: {relative}: {reason}");
                facts.Add(new()
                {
                    Id = $"dependency-consumer-inspection:{facts.Count}",
                    Authority = "provisional-detection",
                    Summary = $"Source '{relative}' was not inspected for dependency consumers: {DependencyExcerpt(reason, 300)}"
                });
            }
        }

        private static List<T> SelectDependencyGroups<T>(IEnumerable<T> ranked, Func<T, string> key, int limit)
        {
            var groups = ranked.GroupBy(key, StringComparer.Ordinal).Select(group => group.Take(2).ToList()).ToList();
            return Enumerable.Range(0, 2).SelectMany(index => groups.Where(group => group.Count > index)
                .Select(group => group[index])).Take(limit).ToList();
        }

        private static bool HasAssociatedBrowserApi(MethodDeclarationSyntax method, IReadOnlyList<CompilationUnitSyntax> roots)
        {
            return method.DescendantNodes().OfType<TypeSyntax>().Where(type =>
                    type.Parent is ParameterSyntax or VariableDeclarationSyntax or ObjectCreationExpressionSyntax
                        or CastExpressionSyntax)
                .Any(type => DependencyBrowserTypes.Any(browserType =>
                {
                    if (CSharpPlatformIdentity.IsPlatformType(type, browserType, roots))
                    {
                        return true;
                    }

                    var shortName = browserType[(browserType.LastIndexOf('.') + 1)..];
                    if (type.ToString() != shortName
                        || roots.Any(root => root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>()
                            .Any(declaration => declaration.Identifier.ValueText == shortName))
                        || type.Ancestors().OfType<TypeDeclarationSyntax>().Any(owner =>
                            owner.TypeParameterList?.Parameters.Any(parameter => parameter.Identifier.ValueText == shortName) == true))
                    {
                        return false;
                    }
                    // Competing library imports prevent a symbol proof, but an explicit
                    // browser import in a linked callback is useful provisional evidence.
                    return CSharpPlatformIdentity.ApplicableUsings(type, roots).Any(import =>
                        import.Alias is null && import.Name?.ToString().Replace("global::", "", StringComparison.Ordinal)
                            == browserType[..browserType.LastIndexOf('.')]);
                }));
        }

        private static List<DependencyCodeConsumer> FindDependencyCodeConsumers(
            Dictionary<string, CompilationUnitSyntax> roots, HashSet<string> localTypes, HashSet<string> xamlNames)
        {
            var result = new Dictionary<(string File, string Type, int Scope), DependencyCodeConsumer>();
            var allRoots = roots.Values.ToArray();
            var localNames = allRoots.SelectMany(root => root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
                .Select(type => type.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
            var localNamespaces = allRoots.SelectMany(root => root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>())
                .Select(ns => string.Join(".", ns.AncestorsAndSelf().OfType<BaseNamespaceDeclarationSyntax>()
                    .Reverse().Select(parent => parent.Name.ToString()))).ToHashSet(StringComparer.Ordinal);
            foreach (var (file, root) in roots)
            {
                foreach (var creation in root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>())
                {
                    Add(file, creation.Type, creation, creation.ToString());
                }

                foreach (var access in root.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
                    .Where(access => access.Parent is not MemberAccessExpressionSyntax))
                {
                    var scope = ConsumerScope(access);
                    var receiver = access.Expression.ToString().Replace("this.", "", StringComparison.Ordinal);
                    var firstReceiver = receiver.Split('.')[0];
                    var owner = access.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
                    var declarations = scope.DescendantNodes().Concat(owner?.Members.OfType<FieldDeclarationSyntax>()
                        .SelectMany(field => field.DescendantNodes()) ?? []);
                    var variable = declarations.OfType<VariableDeclaratorSyntax>()
                        .FirstOrDefault(value => value.Identifier.ValueText == receiver);
                    var parameter = scope.DescendantNodes().OfType<ParameterSyntax>()
                        .FirstOrDefault(value => value.Identifier.ValueText == receiver);
                    var property = owner?.Members.OfType<PropertyDeclarationSyntax>()
                        .FirstOrDefault(value => value.Identifier.ValueText == receiver);
                    var type = variable?.Parent is VariableDeclarationSyntax declaration
                        ? declaration.Type.IsVar ? (variable.Initializer?.Value as ObjectCreationExpressionSyntax)?.Type : declaration.Type
                        : parameter?.Type ?? property?.Type;
                    if (type is not null)
                    {
                        Add(file, type, access, access.ToString());
                    }
                    else if (variable is null && parameter is null && property is null
                        && access.Expression is NameSyntax or MemberAccessExpressionSyntax
                        && receiver.Length > 0 && char.IsUpper(receiver[0])
                        && !xamlNames.Contains(firstReceiver)
                        && !declarations.OfType<VariableDeclaratorSyntax>().Any(value => value.Identifier.ValueText == firstReceiver)
                        && !scope.DescendantNodes().OfType<ParameterSyntax>().Any(value => value.Identifier.ValueText == firstReceiver)
                        && owner?.Members.OfType<PropertyDeclarationSyntax>().Any(value => value.Identifier.ValueText == firstReceiver) != true
                        && (receiver.Contains('.', StringComparison.Ordinal) || receiver.Contains("::", StringComparison.Ordinal)
                            || CSharpPlatformIdentity.ApplicableUsings(access, allRoots).Any(item =>
                                item.Alias?.Name.Identifier.ValueText == receiver)
                            || root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>()
                                .Any(creation => creation.Type.ToString() == receiver)))
                    {
                        Add(file, access.Expression, access, access.ToString());
                    }
                }
                foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>()
                    .Where(invocation => invocation.Expression is IdentifierNameSyntax))
                {
                    foreach (var import in CSharpPlatformIdentity.ApplicableUsings(invocation, allRoots)
                        .Where(import => import.StaticKeyword.RawKind != 0 && import.Name is not null))
                    {
                        Add(file, import.Name!, invocation, invocation.ToString());
                    }
                }
            }
            return result.Values.ToList();

            void Add(string file, SyntaxNode type, SyntaxNode site, string use)
            {
                var candidates = Candidates(type);
                if (candidates.Count == 0)
                {
                    return;
                }

                var scope = ConsumerScope(site);
                var key = (file, string.Join(" | ", candidates), scope.SpanStart);
                if (!result.TryGetValue(key, out var consumer))
                {
                    consumer = new(file, key.Item2, site, scope, []);
                    result.Add(key, consumer);
                }
                if (!consumer.Uses.Contains(use, StringComparer.Ordinal))
                {
                    consumer.Uses.Add(use);
                }

                consumer.Priority = Math.Max(consumer.Priority, site is ObjectCreationExpressionSyntax creation
                    ? creation.Initializer is not null ? 5 : 3
                    : type.ToString().Contains('.', StringComparison.Ordinal) || type.ToString().Contains("::", StringComparison.Ordinal)
                        ? 4 : 2);
            }

            List<string> Candidates(SyntaxNode reference)
            {
                var spelling = string.Concat(reference.DescendantTokens().Select(token => token.Text))
                    .Replace("global::", "", StringComparison.Ordinal).Replace("::", ".", StringComparison.Ordinal);
                if (spelling.Length == 0 || spelling.Contains('<', StringComparison.Ordinal)
                    || spelling.Contains('[', StringComparison.Ordinal) || spelling.Contains('?', StringComparison.Ordinal) || spelling == "var")
                {
                    return [];
                }

                var imports = CSharpPlatformIdentity.ApplicableUsings(reference, allRoots);
                var first = spelling.Split('.')[0];
                var alias = imports.FirstOrDefault(item => item.Alias?.Name.Identifier.ValueText == first);
                if (alias?.Name is { } aliasName)
                {
                    spelling = aliasName.ToString().Replace("global::", "", StringComparison.Ordinal) + spelling[first.Length..];
                }
                else if (localNames.Contains(first) || DependencyFrameworkTypeNames.Contains(first)
                    || reference.Ancestors().OfType<TypeDeclarationSyntax>().Any(owner =>
                        owner.TypeParameterList?.Parameters.Any(parameter => parameter.Identifier.ValueText == first) == true))
                {
                    return [];
                }

                if (localTypes.Contains(spelling) || IsFrameworkNamespace(spelling))
                {
                    return [];
                }

                if (spelling.Contains('.', StringComparison.Ordinal))
                {
                    return localNamespaces.Contains(spelling) ? [] : [spelling];
                }

                if (!char.IsUpper(spelling[0])
                    || DependencyFrameworkTypeNames.Contains(spelling))
                {
                    return [];
                }

                return imports.Where(item => item.Alias is null && item.StaticKeyword.RawKind == 0 && item.Name is not null)
                    .Select(item => item.Name!.ToString().Replace("global::", "", StringComparison.Ordinal))
                    .Where(ns => !IsFrameworkNamespace(ns) && !localNamespaces.Contains(ns))
                    .Select(ns => ns + "." + spelling).Where(name => !localTypes.Contains(name))
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            }
        }

        private static SyntaxNode ConsumerScope(SyntaxNode node) =>
            node.Ancestors().FirstOrDefault(parent => parent is MethodDeclarationSyntax or ConstructorDeclarationSyntax
                or AccessorDeclarationSyntax or PropertyDeclarationSyntax or FieldDeclarationSyntax)
            ?? node.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault() ?? node.SyntaxTree.GetRoot();

        private static bool IsFrameworkNamespace(string ns) =>
            DependencyFrameworkNamespaces.Any(prefix =>
                ns == prefix || ns.StartsWith(prefix + ".", StringComparison.Ordinal));

        private static string DependencyExcerpt(string value, int limit)
        {
            var compact = string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return compact.Length <= limit ? compact : compact[..limit] + " ... [truncated]";
        }
    }
}

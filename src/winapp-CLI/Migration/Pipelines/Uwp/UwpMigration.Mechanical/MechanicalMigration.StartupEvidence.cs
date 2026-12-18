// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using UwpMigration.Contracts;

namespace UwpMigration.Mechanical;

public static partial class MechanicalMigration
{
    public sealed partial class Engine
    {
        private enum StartupGuidanceCaseKind
        {
            Bootstrap,
            ActivationPayload,
            AsyncOwnerLifetime,
            SessionPersistence,
            NativeCallbackContext,
            Unresolved
        }

        private sealed record StartupGuidanceCase(StartupGuidanceCaseKind Kind, List<string> FactIds);
        private sealed record StartupSourceType(string File, TypeDeclarationSyntax Declaration);
        private sealed record StartupSourceLink(string Owner, string Target, string File, int Line, string Kind);
        private sealed record StartupSourceHint(
            StartupSourceType Owner, MemberDeclarationSyntax Member,
            List<StartupGuidanceCaseKind> Kinds, int Priority);

        private static readonly string[] StartupActivationArgumentTypes =
        [
            "IActivatedEventArgs", "FileActivatedEventArgs", "IFileActivatedEventArgs",
            "ProtocolActivatedEventArgs", "IProtocolActivatedEventArgs",
            "ShareTargetActivatedEventArgs", "IShareTargetActivatedEventArgs"
        ];
        private static readonly string[] StartupCallbackArgumentTypes =
        [
            "WindowActivatedEventArgs", "WindowClosedEventArgs", "SuspendingEventArgs",
            "EnteredBackgroundEventArgs", "LeavingBackgroundEventArgs"
        ];
        private static readonly string[] StartupCallbackEvents =
            ["Activated", "Deactivated", "Suspending", "Resuming", "EnteredBackground", "LeavingBackground", "Closing", "Closed"];
        private static readonly string[] StartupStateOperationPrefixes =
            ["SaveState", "RestoreState", "SaveSession", "RestoreSession"];

        private static List<StartupGuidanceCase> AnalyzeStartupGuidanceCases(
            string sourceRoot, string targetRoot, IReadOnlyList<string> sourceFiles,
            IReadOnlyList<string> preservedStartup, List<MigrationGuidanceFact> facts)
        {
            const int maxFilesPerLanguage = 128;
            const int maxAssociatedTypes = 24;
            const int maxAssociationDepth = 3;
            const int maxHintsPerCase = 2;
            var issues = new List<string>();
            var nestedProjects = sourceFiles.Where(file => file.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(Path.GetDirectoryName(file), sourceRoot, StringComparison.OrdinalIgnoreCase))
                .Select(file => Path.GetDirectoryName(file)!).ToArray();
            var files = sourceFiles.Where(file =>
                    !IsOutsideRoot(NormalizePath(Path.GetRelativePath(sourceRoot, file)))
                    && !TryFindReparsePointAncestor(file, out _)
                    && !nestedProjects.Any(directory => file.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(file => preservedStartup.Contains(Path.GetRelativePath(sourceRoot, file), StringComparer.OrdinalIgnoreCase))
                .ThenBy(file => file, StringComparer.OrdinalIgnoreCase).ToList();
            var codeFiles = files.Where(file => file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).ToList();
            var markupFiles = files.Where(file => file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)).ToList();
            var roots = new Dictionary<string, CompilationUnitSyntax>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in codeFiles.Take(maxFilesPerLanguage))
            {
                if (!TryReadStartupText(file, out var text))
                {
                    issues.Add($"{Relative(file)}: unreadable or larger than 256 KiB");
                    continue;
                }
                var root = CSharpPlatformIdentity.Parse(text);
                if (root.GetDiagnostics().Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
                {
                    issues.Add($"{Relative(file)}: incomplete C# syntax");
                    continue;
                }
                roots.Add(file, root);
            }
            var declarations = roots.SelectMany(pair => pair.Value.DescendantNodes().OfType<TypeDeclarationSyntax>()
                .Select(type => new StartupSourceType(pair.Key, type))).ToList();
            var types = declarations.GroupBy(item => CSharpPlatformIdentity.QualifiedTypeName(item.Declaration))
                .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
            var markupLinks = new List<StartupSourceLink>();
            var inspectedMarkup = 0;
            XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
            foreach (var file in markupFiles.Take(maxFilesPerLanguage))
            {
                if (!TryReadStartupText(file, out var text))
                {
                    issues.Add($"{Relative(file)}: unreadable or larger than 256 KiB");
                    continue;
                }
                try
                {
                    var document = XDocument.Parse(text, LoadOptions.SetLineInfo);
                    inspectedMarkup++;
                    if ((string?)document.Root?.Attribute(xaml + "Class") is not { } owner)
                    {
                        continue;
                    }

                    foreach (var element in document.Root!.DescendantsAndSelf())
                    {
                        var ns = element.Name.NamespaceName;
                        if (ns.StartsWith("using:", StringComparison.Ordinal)
                            && types.ContainsKey(ns[6..] + "." + element.Name.LocalName))
                        {
                            markupLinks.Add(new(owner, ns[6..] + "." + element.Name.LocalName,
                                file, LineNumber(element) ?? 1, "XAML type use"));
                        }
                    }
                }
                catch (XmlException)
                {
                    issues.Add($"{Relative(file)}: incomplete XAML syntax");
                }
            }
            if (codeFiles.Count > maxFilesPerLanguage || markupFiles.Count > maxFilesPerLanguage)
            {
                issues.Add("source-file inspection budget reached");
            }

            var entryTypes = declarations.Where(item => preservedStartup.Contains(Relative(item.File), StringComparer.OrdinalIgnoreCase))
                .Select(item => CSharpPlatformIdentity.QualifiedTypeName(item.Declaration)).Distinct(StringComparer.Ordinal).ToList();
            var pending = new Queue<(string Type, int Depth)>(entryTypes.Select(type => (type, 0)));
            var associated = new HashSet<string>(StringComparer.Ordinal);
            var incoming = new Dictionary<string, StartupSourceLink>(StringComparer.Ordinal);
            var hints = new List<StartupSourceHint>();
            var unresolvedLinks = 0;
            while (pending.TryDequeue(out var next))
            {
                if (associated.Contains(next.Type))
                {
                    continue;
                }

                if (associated.Count >= maxAssociatedTypes)
                {
                    issues.Add("associated-type inspection budget reached");
                    break;
                }
                associated.Add(next.Type);
                var links = new List<StartupSourceLink>(markupLinks.Where(link => link.Owner == next.Type));
                foreach (var type in types[next.Type])
                {
                    foreach (var reference in StartupTypeReferences(type.Declaration))
                    {
                        var matches = ResolveStartupSourceTypes(reference, roots.Values.ToArray(), types);
                        if (matches.Count == 1)
                        {
                            links.Add(new(next.Type, matches[0], type.File,
                                reference.GetLocation().GetLineSpan().StartLinePosition.Line + 1, "C# type use"));
                        }
                        else if (matches.Count > 1)
                        {
                            unresolvedLinks++;
                        }
                    }
                    foreach (var member in type.Declaration.Members)
                    {
                        var kinds = ClassifyStartupMember(member, entryTypes.Contains(next.Type, StringComparer.Ordinal));
                        if (kinds.Count > 0)
                        {
                            hints.Add(new(type, member, kinds, StartupHintPriority(member)));
                        }
                    }
                }
                foreach (var link in links.DistinctBy(link => link.Target))
                {
                    if (associated.Contains(link.Target))
                    {
                        continue;
                    }

                    if (next.Depth >= maxAssociationDepth)
                    {
                        issues.Add("type-association depth budget reached");
                        continue;
                    }
                    incoming.TryAdd(link.Target, link);
                    pending.Enqueue((link.Target, next.Depth + 1));
                }
            }
            if (entryTypes.Count == 0)
            {
                issues.Add("no inspectable preserved startup type");
            }

            if (unresolvedLinks > 0)
            {
                issues.Add($"{unresolvedLinks} ambiguous source-type associations were not followed");
            }

            var selections = Enum.GetValues<StartupGuidanceCaseKind>().Where(kind => kind != StartupGuidanceCaseKind.Unresolved)
                .Select(kind => (Kind: kind, Hints: hints.Where(hint => hint.Kinds.Contains(kind))
                    .OrderByDescending(hint => StartupCasePriority(kind, hint)).ThenBy(hint => hint.Owner.File, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(hint => hint.Member.SpanStart).Take(maxHintsPerCase).ToList())).ToList();
            var selected = selections.SelectMany(selection => selection.Hints).Distinct().ToList();
            var ids = new Dictionary<StartupSourceHint, string>();
            foreach (var hint in selected)
            {
                var owner = CSharpPlatformIdentity.QualifiedTypeName(hint.Owner.Declaration);
                incoming.TryGetValue(owner, out var link);
                var id = $"startup-source:{ids.Count}";
                ids.Add(hint, id);
                var locations = new List<MigrationLocation> { Location(hint.Owner.File, hint.Member.GetLocation().GetLineSpan().StartLinePosition.Line + 1) };
                if (link is not null)
                {
                    locations.Add(Location(link.File, link.Line));
                }

                facts.Add(new()
                {
                    Id = id,
                    Authority = "provisional-detection",
                    Summary = $"Source '{NormalizePath(Relative(hint.Owner.File))}' syntax candidate '{owner}.{StartupMemberName(hint.Member)}'"
                        + (link is null ? " in preserved startup" : $" associated from '{link.Owner}' by {link.Kind} (not a proven call/ownership edge)")
                        + $": {StartupMemberOperations(hint.Member)}",
                    Locations = locations.DistinctBy(location => (location.Path, location.Line)).ToList()
                });
            }
            facts.Add(new()
            {
                Id = "startup-source-scope",
                Authority = "provisional-detection",
                Summary = $"Inspected {roots.Count}/{codeFiles.Count} entry-inventory C# files and {inspectedMarkup}/{markupFiles.Count} XAML files;"
                    + $" associated {associated.Count} types; selected {selected.Count}/{hints.Count} member hints, at most {maxHintsPerCase} per case."
                    + $" Limits: {maxFilesPerLanguage} files per language, 256 KiB per file, {maxAssociatedTypes} associated types, depth {maxAssociationDepth}."
                    + " Type/import/XAML associations and member-name hints are provisional, not semantic binding, evaluated project membership, a complete call graph or proven ownership/reachability."
                    + " Conditional/inactive, generated, linked/external and nested-project source, reflection, unresolved receivers and omitted members still require inspection; missing hints do not prove a contract absent."
                    + (issues.Count == 0 ? "" : $" Unresolved: {DependencyExcerpt(string.Join("; ", issues.Distinct(StringComparer.Ordinal)), 500)}.")
            });
            var cases = selections.Where(selection => selection.Hints.Count > 0)
                .Select(selection => new StartupGuidanceCase(selection.Kind, selection.Hints.Select(hint => ids[hint]).ToList())).ToList();
            if (issues.Count > 0)
            {
                cases.Add(new(StartupGuidanceCaseKind.Unresolved, ["startup-source-scope"]));
            }

            return cases;

            string Relative(string file) => Path.GetRelativePath(sourceRoot, file);

            MigrationLocation Location(string file, int line)
            {
                var relative = Relative(file);
                var evidence = SourceProjectEvidencePath(relative);
                // PreserveUwpReferences writes startup snapshots after dependency guidance selects its own evidence.
                if (preservedStartup.Contains(relative, StringComparer.OrdinalIgnoreCase))
                {
                    return new() { Path = evidence, Line = line };
                }

                if (!File.Exists(Path.Combine(targetRoot, evidence)))
                {
                    var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(NormalizePath(relative))));
                    evidence = NormalizePath(Path.Combine(".uwp-source", "startup-context", hash + ".reference"));
                }
                var destination = Path.Combine(targetRoot, evidence);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination, overwrite: true);
                return new() { Path = evidence, Line = line };
            }
        }

        private static bool TryReadStartupText(string file, out string text)
        {
            text = string.Empty;
            try
            {
                return new FileInfo(file).Length <= 256 * 1024 && TryReadInspectableText(file, out text);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
            {
                return false;
            }
        }

        private static IEnumerable<TypeSyntax> StartupTypeReferences(TypeDeclarationSyntax owner, bool includeReceivers = true) =>
            owner.DescendantNodes().Where(node => node.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault() == owner)
                .SelectMany(node => node switch
                {
                    ObjectCreationExpressionSyntax creation => new[] { creation.Type },
                    TypeOfExpressionSyntax typeOf => [typeOf.Type],
                    VariableDeclarationSyntax variable => [variable.Type],
                    ParameterSyntax { Type: { } type } => [type],
                    PropertyDeclarationSyntax property => [property.Type],
                    SimpleBaseTypeSyntax baseType => [baseType.Type],
                    CastExpressionSyntax cast => [cast.Type],
                    DeclarationPatternSyntax pattern => [pattern.Type],
                    TypeArgumentListSyntax arguments => arguments.Arguments,
                    MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax name } when includeReceivers => [name],
                    _ => Enumerable.Empty<TypeSyntax>()
                });

        private static List<string> ResolveStartupSourceTypes(
            TypeSyntax reference, IReadOnlyList<CompilationUnitSyntax> roots,
            Dictionary<string, List<StartupSourceType>> types)
        {
            var rawSpelling = reference.ToString();
            var spelling = rawSpelling.Replace("global::", "", StringComparison.Ordinal);
            if (rawSpelling.StartsWith("global::", StringComparison.Ordinal))
            {
                return types.ContainsKey(spelling) ? [spelling] : [];
            }

            if (reference is GenericNameSyntax generic)
            {
                spelling = generic.Identifier.ValueText;
            }

            var imports = CSharpPlatformIdentity.ApplicableUsings(reference, roots);
            var first = spelling.Split('.')[0];
            var alias = imports.FirstOrDefault(item => item.Alias?.Name.Identifier.ValueText == first);
            if (alias?.Name is { } aliasName)
            {
                var target = aliasName.ToString().Replace("global::", "", StringComparison.Ordinal) + spelling[first.Length..];
                return types.ContainsKey(target) ? [target] : [];
            }
            var names = new HashSet<string>(StringComparer.Ordinal) { spelling };
            var owner = reference.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
            var prefix = owner is null ? "" : CSharpPlatformIdentity.QualifiedTypeName(owner);
            while (prefix.LastIndexOf('.') is var separator && separator >= 0)
            {
                prefix = prefix[..separator];
                names.Add(prefix + "." + spelling);
            }
            foreach (var import in imports.Where(item => item.Alias is null && item.StaticKeyword.RawKind == 0 && item.Name is not null))
            {
                names.Add(import.Name!.ToString().Replace("global::", "", StringComparison.Ordinal) + "." + spelling);
            }

            return names.Where(types.ContainsKey).Order(StringComparer.Ordinal).ToList();
        }

        private static List<StartupGuidanceCaseKind> ClassifyStartupMember(MemberDeclarationSyntax member, bool entryType)
        {
            var kinds = new List<StartupGuidanceCaseKind>();
            if (member is not (BaseMethodDeclarationSyntax or PropertyDeclarationSyntax or FieldDeclarationSyntax))
            {
                return kinds;
            }

            var method = member as MethodDeclarationSyntax;
            var nodes = member.DescendantNodes().ToList();
            var calls = nodes.OfType<InvocationExpressionSyntax>().Select(StartupCallName).ToList();
            var parameterTypes = nodes.OfType<ParameterSyntax>().Where(parameter => parameter.Type is not null)
                .SelectMany(parameter => parameter.Type!.DescendantNodesAndSelf().OfType<SimpleNameSyntax>())
                .Select(name => name.Identifier.ValueText).ToList();
            var activation = method is not null && method.Modifiers.Any(SyntaxKind.OverrideKeyword)
                    && method.Identifier.ValueText is "OnActivated" or "OnFileActivated" or "OnShareTargetActivated"
                || parameterTypes.Any(StartupActivationArgumentTypes.Contains);
            var subscriptions = nodes.OfType<AssignmentExpressionSyntax>()
                .Where(assignment => assignment.IsKind(SyntaxKind.AddAssignmentExpression)
                    || assignment.IsKind(SyntaxKind.SubtractAssignmentExpression)).ToList();
            if (entryType && member is BaseMethodDeclarationSyntax)
            {
                kinds.Add(StartupGuidanceCaseKind.Bootstrap);
            }

            if (activation)
            {
                kinds.Add(StartupGuidanceCaseKind.ActivationPayload);
            }

            if (nodes.OfType<AwaitExpressionSyntax>().Any()
                || method?.Modifiers.Any(SyntaxKind.AsyncKeyword) == true
                || calls.Any(name => name.Contains("Initialize", StringComparison.Ordinal)
                    || name.Contains("Register", StringComparison.Ordinal) && name.Contains("Provider", StringComparison.Ordinal)
                    || name is "Dispose" or "DisposeAsync" or "Cancel"))
            {
                kinds.Add(StartupGuidanceCaseKind.AsyncOwnerLifetime);
            }

            if (calls.Any(name => StartupStateOperationPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)))
                || nodes.OfType<MemberAccessExpressionSyntax>().Any(access =>
                    access.Name.Identifier.ValueText is "LocalFolder" or "RoamingFolder" or "LocalSettings" or "RoamingSettings"))
            {
                kinds.Add(StartupGuidanceCaseKind.SessionPersistence);
            }

            if (activation || parameterTypes.Any(StartupCallbackArgumentTypes.Contains)
                || subscriptions.Any(assignment => StartupCallbackEvents.Contains(assignment.Left.GetLastToken().ValueText, StringComparer.Ordinal)))
            {
                kinds.Add(StartupGuidanceCaseKind.NativeCallbackContext);
            }

            return kinds;
        }

        private static string StartupCallName(InvocationExpressionSyntax call) =>
            call.Expression switch
            {
                MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
                SimpleNameSyntax name => name.Identifier.ValueText,
                _ => ""
            };

        private static int StartupHintPriority(MemberDeclarationSyntax member)
        {
            var names = member.DescendantNodes().OfType<InvocationExpressionSyntax>().Select(StartupCallName).ToList();
            return (member is MethodDeclarationSyntax method && method.Identifier.ValueText == "OnLaunched" ? 20 : 0)
                + (names.Any(name => name.Contains("Provider", StringComparison.Ordinal)) ? 16 : 0)
                + (names.Any(name => name.Contains("Initialize", StringComparison.Ordinal)) ? 8 : 0)
                + (names.Any(name => name.StartsWith("Restore", StringComparison.Ordinal) || name.StartsWith("Save", StringComparison.Ordinal)) ? 4 : 0)
                + (member.DescendantNodes().OfType<AwaitExpressionSyntax>().Any() ? 2 : 0);
        }

        private static int StartupCasePriority(StartupGuidanceCaseKind kind, StartupSourceHint hint)
        {
            var nodes = hint.Member.DescendantNodes().ToList();
            var stateEndpoint = kind == StartupGuidanceCaseKind.SessionPersistence
                && hint.Member is MethodDeclarationSyntax stateMethod
                && StartupStateOperationPrefixes.Any(prefix => stateMethod.Identifier.ValueText.StartsWith(prefix, StringComparison.Ordinal));
            return hint.Priority + (stateEndpoint ? 200 : 0) + (kind switch
            {
                StartupGuidanceCaseKind.SessionPersistence when nodes.OfType<MemberAccessExpressionSyntax>().Any(access =>
                    access.Name.Identifier.ValueText is "LocalFolder" or "RoamingFolder" or "LocalSettings" or "RoamingSettings") => 100,
                StartupGuidanceCaseKind.NativeCallbackContext when hint.Member is MethodDeclarationSyntax method
                    && method.ParameterList.Parameters.Any(parameter => parameter.Type?.DescendantNodesAndSelf().OfType<SimpleNameSyntax>()
                        .Any(name => StartupCallbackArgumentTypes.Contains(name.Identifier.ValueText, StringComparer.Ordinal)
                            || StartupActivationArgumentTypes.Contains(name.Identifier.ValueText, StringComparer.Ordinal)) == true) => 100,
                _ => 0
            });
        }

        private static string StartupMemberName(MemberDeclarationSyntax member) => member switch
        {
            MethodDeclarationSyntax method => method.Identifier.ValueText + DependencyExcerpt(method.ParameterList.ToString(), 100),
            ConstructorDeclarationSyntax constructor => constructor.Identifier.ValueText + DependencyExcerpt(constructor.ParameterList.ToString(), 100),
            PropertyDeclarationSyntax property => property.Identifier.ValueText,
            FieldDeclarationSyntax field => string.Join(", ", field.Declaration.Variables.Select(variable => variable.Identifier.ValueText)),
            _ => "<member>"
        };

        private static string StartupMemberOperations(MemberDeclarationSyntax member)
        {
            var nodes = member.DescendantNodes().ToList();
            var calls = nodes.OfType<InvocationExpressionSyntax>().Select(call =>
                (call.Parent is AwaitExpressionSyntax ? "await " : "") + call.Expression).Distinct(StringComparer.Ordinal);
            var subscriptions = nodes.OfType<AssignmentExpressionSyntax>()
                .Where(assignment => assignment.IsKind(SyntaxKind.AddAssignmentExpression)
                    || assignment.IsKind(SyntaxKind.SubtractAssignmentExpression))
                .Select(assignment => $"{assignment.Left} {assignment.OperatorToken} "
                    + (assignment.Right is NameSyntax or MemberAccessExpressionSyntax ? assignment.Right.ToString() : "<callback>"));
            var references = StartupTypeReferences(member.Ancestors().OfType<TypeDeclarationSyntax>().First(), includeReceivers: false)
                .Where(reference => member.Span.Contains(reference.Span)).Select(reference => reference.ToString()).Distinct(StringComparer.Ordinal);
            return $"calls [{DependencyExcerpt(string.Join("; ", calls), 200)}];"
                + $" subscriptions [{DependencyExcerpt(string.Join("; ", subscriptions), 120)}];"
                + $" type uses [{DependencyExcerpt(string.Join("; ", references), 120)}]. Inspect cited bodies for full ordering and ownership.";
        }
    }
}

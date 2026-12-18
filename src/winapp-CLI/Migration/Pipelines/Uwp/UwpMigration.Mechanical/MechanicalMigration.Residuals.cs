// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using UwpMigration.Contracts;

namespace UwpMigration.Mechanical;

public static partial class MechanicalMigration
{
    public sealed partial class Engine
    {
        private static string MaskCSharpNonCode(string text) => CSharpPlatformIdentity.MaskNonCode(text);

        internal static int RewriteDispatcherAccess(string targetRoot)
        {
            var changedFiles = 0;
            var roots = ReadCSharpRoots(targetRoot);
            foreach (var (file, syntax) in roots)
            {
                if (!file.EndsWith(".xaml.cs", StringComparison.OrdinalIgnoreCase) || !File.Exists(file[..^3]))
                {
                    continue;
                }

                var encoded = ReadTextFile(file);
                var updated = new StringBuilder(encoded.Content);
                foreach (var access in syntax.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
                    .Where(access => access.Name.Identifier.ValueText == "HasThreadAccess"
                        && access.Expression is IdentifierNameSyntax { Identifier.ValueText: "Dispatcher" }
                            or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name.Identifier.ValueText: "Dispatcher" })
                    .OrderByDescending(access => access.SpanStart))
                {
                    var owner = access.Ancestors().OfType<ClassDeclarationSyntax>().FirstOrDefault();
                    if (owner?.BaseList?.Types.Any(type => CSharpPlatformIdentity.IsPlatformType(
                            type.Type, "Microsoft.UI.Xaml.Controls.Page", roots.Values)) != true
                        || roots.Values.Any(root => root.DescendantNodes().OfType<ClassDeclarationSyntax>()
                            .Where(type => CSharpPlatformIdentity.QualifiedTypeName(type) == CSharpPlatformIdentity.QualifiedTypeName(owner))
                            .SelectMany(type => type.DescendantNodes()).Any(node => node switch
                            {
                                VariableDeclaratorSyntax value => value.Identifier.ValueText is "Dispatcher" or "DispatcherQueue",
                                PropertyDeclarationSyntax value => value.Identifier.ValueText is "Dispatcher" or "DispatcherQueue",
                                ParameterSyntax value => value.Identifier.ValueText is "Dispatcher" or "DispatcherQueue",
                                MethodDeclarationSyntax value => value.Identifier.ValueText is "Dispatcher" or "DispatcherQueue",
                                LocalFunctionStatementSyntax value => value.Identifier.ValueText is "Dispatcher" or "DispatcherQueue",
                                BaseTypeDeclarationSyntax value => value.Identifier.ValueText is "Dispatcher" or "DispatcherQueue",
                                TypeParameterSyntax value => value.Identifier.ValueText is "Dispatcher" or "DispatcherQueue",
                                _ => false
                            })))
                    {
                        continue;
                    }

                    var name = access.Expression is IdentifierNameSyntax direct ? direct
                        : ((MemberAccessExpressionSyntax)access.Expression).Name;
                    updated.Remove(name.SpanStart, name.Span.Length);
                    updated.Insert(name.SpanStart, "DispatcherQueue");
                }
                if (updated.ToString() == encoded.Content)
                {
                    continue;
                }

                File.WriteAllText(file, updated.ToString(), encoded.Encoding);
                changedFiles++;
            }
            Console.Out.WriteLine($"    Rewrote Dispatcher.HasThreadAccess in {changedFiles} .cs file(s)");
            return changedFiles;
        }

        private static Dictionary<string, CompilationUnitSyntax> ReadCSharpRoots(string root) =>
            EnumerateContainedVerificationFiles(root, out _, skipReparsePoints: true)
                .Where(file => file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                .Select(file => (file, text: TryReadInspectableText(file, out var text) ? text : null))
                .Where(pair => pair.text is not null).ToDictionary(pair => pair.file,
                    pair => CSharpPlatformIdentity.Parse(pair.text!), StringComparer.OrdinalIgnoreCase);

        private static void AddDispatcherResidualTodo(string targetRoot, MigrationReport report)
        {
            var locations = FindSourceLocations(targetRoot, line =>
                DispatcherRunAsync().IsMatch(line) || DispatcherHasThreadAccess().IsMatch(line)
                || line.Contains("CoreDispatcherPriority", StringComparison.Ordinal));
            if (locations.Count == 0)
            {
                return;
            }

            report.Todos.Add(CreateDispatcherResidualTodo(locations));
        }

        private static List<WindowCurrentUse> FindWindowUses(string root, bool bounds)
        {
            var roots = ReadCSharpRoots(root);
            return roots.SelectMany(pair => pair.Value.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
                .Where(access => access.Name.Identifier.ValueText == "Current"
                    && (CSharpPlatformIdentity.IsPlatformType(access.Expression, "Microsoft.UI.Xaml.Window", roots.Values)
                        || CSharpPlatformIdentity.IsPlatformType(access.Expression, "Windows.UI.Xaml.Window", roots.Values))
                    && (access.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Bounds" }) == bounds)
                .Select(access => new WindowCurrentUse(access, new MigrationLocation
                {
                    Path = NormalizePath(Path.GetRelativePath(root, pair.Key)),
                    Line = 1 + access.SyntaxTree.GetText().ToString()[..access.SpanStart].Count(character => character == '\n')
                }))).ToList();
        }

        private static void AddWindowingResidualTodo(string targetRoot, MigrationReport report)
        {
            var sizing = FindWindowUses(targetRoot, bounds: true);
            if (sizing.Count > 0)
            {
                report.Todos.Add(CreateWindowSizingResidualTodo(sizing.Select(use => use.Location).ToList()));
            }

            var others = FindWindowUses(targetRoot, bounds: false);
            if (others.Count > 0)
            {
                report.Todos.Add(CreateWindowingResidualTodo(others));
            }
        }

        private static void AddDisplayInformationResidualTodo(string targetRoot, MigrationReport report)
        {
            var locations = FindSourceLocations(targetRoot, line => DisplayInformationGetForCurrentView().IsMatch(line));
            if (locations.Count == 0)
            {
                return;
            }

            report.Todos.Add(CreateDisplayInformationResidualTodo(locations));
        }

        private static void AddPickerResidualTodo(string targetRoot, MigrationReport report)
        {
            var locations = FindSourceLocations(targetRoot, line => line.Contains("Windows.Storage.Pickers", StringComparison.Ordinal)
                || line.Contains("FileOpenPicker", StringComparison.Ordinal) || line.Contains("FileSavePicker", StringComparison.Ordinal)
                || line.Contains("FolderPicker", StringComparison.Ordinal));
            if (locations.Count == 0)
            {
                return;
            }

            report.Todos.Add(CreatePickerResidualTodo(locations));
        }

        private static List<MigrationLocation> FindSourceLocations(string targetRoot, Func<string, bool> matches)
        {
            var locations = new List<MigrationLocation>();
            foreach (var (file, root) in ReadCSharpRoots(targetRoot))
            {
                var lines = MaskCSharpNonCode(root.ToFullString()).Split(["\r\n", "\n"], StringSplitOptions.None);
                for (var index = 0; index < lines.Length; index++)
                {
                    if (matches(lines[index]))
                    {
                        locations.Add(new MigrationLocation { Path = NormalizePath(Path.GetRelativePath(targetRoot, file)), Line = index + 1 });
                    }
                }
            }
            return locations;
        }
    }
}

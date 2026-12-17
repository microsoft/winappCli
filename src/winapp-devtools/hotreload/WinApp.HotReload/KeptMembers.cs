// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace WinApp.HotReload;

/// <summary>
/// What the XAML compiler's code no longer declares after a save (an x:Name field, a connection's fields, a
/// DataTemplate's bindings class): .NET hot reload can't remove a field or a class from a running app, so they go back
/// in the generated file they came from, in the same class. In the same file, .NET sees the member as unchanged and a
/// new one as added; in another file it would see a rename (ENC0020).
/// </summary>
internal static class KeptMembers
{
    private const string Comment = "// Kept by winapp hot reload: the running app has it, and the markup no longer declares it.";

    /// <summary>
    /// The generated files of <paramref name="after"/> (the project as saved) that get back what <paramref name="before"/>
    /// (the running app's code) declared there and the save removed, by path, with their new text. Null when a removed
    /// name is still used in the app's own code: the save is then that code's error, as in a build. A restart reason when
    /// something can't go back (its class's file is gone, or it doesn't compile even with code that does nothing).
    /// </summary>
    public static (Dictionary<string, string>? Texts, string? Restart) Texts(Compilation before, Compilation after, Func<string?, bool> isGenerated)
    {
        // By file, where each member goes back (the end of its class's declaration there).
        // A member's code: as it was, or (stub) with code that does nothing.
        var kept = new Dictionary<string, List<(int Position, string Name, Func<bool, string> Code)>>(StringComparer.OrdinalIgnoreCase);
        string? Keep(INamedTypeSymbol owner, ISymbol removed, Func<bool, string> code)
        {
            var path = removed.DeclaringSyntaxReferences[0].SyntaxTree.FilePath;
            var declaration = owner.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).OfType<TypeDeclarationSyntax>()
                .OrderBy(d => string.Equals(d.SyntaxTree.FilePath, path, StringComparison.OrdinalIgnoreCase) ? 0 : 1).FirstOrDefault(d => isGenerated(d.SyntaxTree.FilePath));
            if (declaration is null)
            {
                return $"{Path.GetFileName(path)}: this change removes {owner.Name}.{removed.Name}, which the running app has; it takes effect when the app restarts";
            }
            (kept.TryGetValue(declaration.SyntaxTree.FilePath, out var list) ? list : kept[declaration.SyntaxTree.FilePath] = [])
                .Add((declaration.CloseBraceToken.SpanStart, removed.Name, code));
            return null;
        }
        foreach (var type in Types(before.Assembly.GlobalNamespace).Where(t => t.DeclaringSyntaxReferences.Length > 0))
        {
            var now = after.GetTypeByMetadataName(MetadataName(type));
            if (now is null)
            {
                // A generated class the markup no longer has, in a class that is still there (an outer one that's gone carries it).
                if (type.DeclaringSyntaxReferences.All(r => isGenerated(r.SyntaxTree.FilePath)) && type.ContainingType is { } outer &&
                    after.GetTypeByMetadataName(MetadataName(outer)) is { } owner &&
                    Keep(owner, type, stub => string.Join("\n", type.DeclaringSyntaxReferences.Select(r => stub ? Stubbed(r.GetSyntax()) : r.GetSyntax().ToString()))) is { } restart)
                {
                    return (null, restart);
                }
                continue;
            }
            foreach (var field in type.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsImplicitlyDeclared && f.DeclaringSyntaxReferences.Length > 0 &&
                f.DeclaringSyntaxReferences.All(r => isGenerated(r.SyntaxTree.FilePath)) && now.GetMembers(f.Name).IsEmpty))
            {
                var declaration = (FieldDeclarationSyntax)field.DeclaringSyntaxReferences[0].GetSyntax().Parent!.Parent!;
                var code = $"{declaration.AttributeLists.ToString().Trim()} {declaration.Modifiers} {field.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)} {field.Name};".Trim();
                if (Keep(now, field, _ => code) is { } restart)
                {
                    return (null, restart);
                }
            }
        }
        if (kept.Count == 0)
        {
            return ([], null);
        }
        if (InUse(after, [.. kept.Values.SelectMany(k => k.Select(m => m.Name))], isGenerated))
        {
            return (null, null);
        }
        // A removed class's old code can refer to what the markup no longer generates (a removed element's update method):
        // then it goes back with code that does nothing, as nothing new uses it. Only a restart applies what still doesn't compile.
        Diagnostic? error = null;
        foreach (var stub in new[] { false, true })
        {
            var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var compilation = after;
            var inserted = new List<(SyntaxTree Tree, TextSpan Span)>();
            foreach (var (path, members) in kept)
            {
                var tree = after.SyntaxTrees.First(t => string.Equals(t.FilePath, path, StringComparison.OrdinalIgnoreCase));
                var old = tree.GetText().ToString();
                var text = new StringBuilder();
                var spans = new List<TextSpan>();
                var at = 0;
                foreach (var (position, _, code) in members.OrderBy(m => m.Position).ThenBy(m => m.Name, StringComparer.Ordinal))
                {
                    text.Append(old, at, position - at);
                    var member = $"    {Comment}\n    {code(stub)}\n";
                    spans.Add(new TextSpan(text.Length, member.Length));
                    text.Append(member);
                    at = position;
                }
                text.Append(old, at, old.Length - at);
                texts[path] = text.ToString();
                var newTree = tree.WithChangedText(SourceText.From(texts[path]));
                compilation = compilation.ReplaceSyntaxTree(tree, newTree);
                inserted.AddRange(spans.Select(s => (newTree, s)));
            }
            error = inserted.Select(i => i.Tree).Distinct().SelectMany(t => compilation.GetSemanticModel(t).GetDiagnostics())
                .FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error && inserted.Any(i => i.Tree == d.Location.SourceTree && i.Span.Contains(d.Location.SourceSpan)));
            if (error is null)
            {
                return (texts, null);
            }
        }
        var removed = kept.Values.SelectMany(k => k.Select(m => m.Name)).Distinct();
        return (null, $"this change removes {string.Join(", ", removed.Take(3))}, which the running app has, and keeping it doesn't compile ({error!.Id}); it takes effect when the app restarts");
    }

    private static string Stubbed(SyntaxNode type) => new Stub().Visit(type).NormalizeWhitespace().ToString();

    /// <summary>A class with its fields and declarations, and code that does nothing: methods return default, initializers go.</summary>
    private sealed class Stub : CSharpSyntaxRewriter
    {
        private static BlockSyntax Body(bool value) => value ? SyntaxFactory.Block(SyntaxFactory.ParseStatement("return default!;")) : SyntaxFactory.Block();

        public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node) => node.Body is null && node.ExpressionBody is null ? node
            : node.WithExpressionBody(null).WithSemicolonToken(default).WithBody(Body(node.ReturnType.ToString() != "void"));

        public override SyntaxNode? VisitConstructorDeclaration(ConstructorDeclarationSyntax node) =>
            node.WithExpressionBody(null).WithSemicolonToken(default).WithBody(Body(false));

        public override SyntaxNode? VisitAccessorDeclaration(AccessorDeclarationSyntax node) => node.Body is null && node.ExpressionBody is null ? node
            : node.WithExpressionBody(null).WithSemicolonToken(default).WithBody(Body(node.IsKind(SyntaxKind.GetAccessorDeclaration)));

        public override SyntaxNode? VisitPropertyDeclaration(PropertyDeclarationSyntax node) => node.ExpressionBody is null
            ? ((PropertyDeclarationSyntax)base.VisitPropertyDeclaration(node)!).WithInitializer(null).WithSemicolonToken(default)
            : node.WithExpressionBody(null).WithSemicolonToken(default)
                .WithAccessorList(SyntaxFactory.AccessorList([SyntaxFactory.AccessorDeclaration(SyntaxKind.GetAccessorDeclaration, Body(true))]));

        public override SyntaxNode? VisitVariableDeclarator(VariableDeclaratorSyntax node) =>
            node.Parent?.Parent is FieldDeclarationSyntax field && !field.Modifiers.Any(SyntaxKind.ConstKeyword) ? node.WithInitializer(null) : node;
    }

    /// <summary>Whether the app's own code (not generated) still uses one of the removed names: a build would fail.</summary>
    private static bool InUse(Compilation after, HashSet<string> names, Func<string?, bool> isGenerated) =>
        after.SyntaxTrees.Where(t => !isGenerated(t.FilePath) && t.GetRoot().DescendantTokens().Any(k => k.IsKind(SyntaxKind.IdentifierToken) && names.Contains(k.ValueText)))
            .Any(t => after.GetSemanticModel(t).GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error));

    private static IEnumerable<INamedTypeSymbol> Types(INamespaceSymbol ns) =>
        ns.GetNamespaceMembers().SelectMany(Types).Concat(ns.GetTypeMembers().SelectMany(Nested));

    private static IEnumerable<INamedTypeSymbol> Nested(INamedTypeSymbol type) => type.GetTypeMembers().SelectMany(Nested).Prepend(type);

    /// <summary>The name .NET knows a type by (Outer+Inner), which <see cref="Compilation.GetTypeByMetadataName"/> takes.</summary>
    internal static string MetadataName(INamedTypeSymbol type) => type.ContainingType is { } outer ? $"{MetadataName(outer)}+{type.MetadataName}"
        : type.ContainingNamespace.IsGlobalNamespace ? type.MetadataName : $"{type.ContainingNamespace.ToDisplayString()}.{type.MetadataName}";
}

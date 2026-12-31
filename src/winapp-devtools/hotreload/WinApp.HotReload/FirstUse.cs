// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace WinApp.HotReload;

/// <summary>
/// A new instance field or get-only auto-property with an initializer, on a class whose objects the app already made:
/// .NET adds it to those objects as null, because their constructors already ran. For a small safe set, each existing
/// object sets it up the first time it uses it instead: every read becomes <c>WinAppHotReloadFirstUse.Get(in field,
/// () =&gt; initializer)</c> (a property's getter, for a property), which runs the initializer once when the field is
/// still null. Objects made after the save run their constructor, so the field isn't null and the initializer runs once.
/// The safe set: a reference type the member is never assigned outside its declaration (so null means "not set up
/// yet"), and an initializer that only makes a .NET collection or object from constants (no app code runs, on any
/// thread). The rewrite stays in the workspace for the rest of the session; the files on disk don't change.
/// </summary>
internal sealed class FirstUse
{
    private const string Helper = "WinAppHotReloadFirstUse";

    internal const string HelperDocument = $$"""
        internal static class {{Helper}}
        {
            internal static T Get<T>(in T value, global::System.Func<T> make) where T : class =>
                value ?? global::System.Threading.Interlocked.CompareExchange(ref global::System.Runtime.CompilerServices.Unsafe.AsRef(in value), make(), null) ?? value;
        }
        """;

    /// <summary>The members set up on first use (their display names), and their initializers.</summary>
    private readonly Dictionary<string, string> _members = new(StringComparer.Ordinal);

    /// <summary>Each file this class rewrote: the text it made, and the saved text it made it from.</summary>
    private readonly Dictionary<string, (string Rewritten, string Saved)> _texts = new(StringComparer.OrdinalIgnoreCase);

    public bool Has(string member) => _members.ContainsKey(member);

    /// <summary>The saved text a document's <paramref name="current"/> text was made from, when this class rewrote it.</summary>
    public string? Saved(string path, string current) => _texts.TryGetValue(path, out var text) && text.Rewritten == current ? text.Saved : null;

    /// <summary>
    /// Takes the new members of this save that are in the safe set, then guards every read of every member taken this
    /// session. Returns why the save restarts when a read can't be guarded.
    /// </summary>
    public async Task<(Solution Solution, string? Restart)> GuardAsync(Solution solution, Solution committed, CancellationToken cancellationToken)
    {
        foreach (var changes in solution.GetChanges(committed).GetProjectChanges().ToList())
        {
            var before = (await changes.OldProject.GetCompilationAsync(cancellationToken).ConfigureAwait(false))!;
            var project = solution.GetProject(changes.ProjectId)!;
            var after = (await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false))!;
            var field = ((CSharpParseOptions)project.ParseOptions!).LanguageVersion >= (LanguageVersion)1400;
            foreach (var id in changes.GetChangedDocuments().Concat(changes.GetAddedDocuments()))
            {
                var tree = (await project.GetDocument(id)!.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false))!;
                var model = after.GetSemanticModel(tree);
                foreach (var (member, value) in tree.GetRoot(cancellationToken).DescendantNodes().Select(n => Candidate(n, model, field, cancellationToken)).OfType<(ISymbol, ExpressionSyntax)>())
                {
                    if (before.GetTypeByMetadataName(KeptMembers.MetadataName(member.ContainingType)) is { } existing && existing.GetMembers(member.Name).IsEmpty && !IsUi(existing))
                    {
                        _members[member.ToDisplayString()] = value.ToString();
                    }
                }
            }
            if (_members.Count == 0)
            {
                continue;
            }
            (solution, var restart) = await RewriteAsync(solution, changes.ProjectId, field, cancellationToken).ConfigureAwait(false);
            if (restart is not null)
            {
                return (solution, restart);
            }
        }
        return (solution, null);
    }

    /// <summary>A member declared by <paramref name="node"/> that may be set up on first use, with its initializer.</summary>
    private static (ISymbol, ExpressionSyntax)? Candidate(SyntaxNode node, SemanticModel model, bool fieldKeyword, CancellationToken cancellationToken) => node switch
    {
        VariableDeclaratorSyntax { Initializer.Value: var value } declarator when declarator.Parent?.Parent is FieldDeclarationSyntax { AttributeLists.Count: 0 } &&
            model.GetDeclaredSymbol(declarator, cancellationToken) is IFieldSymbol { IsStatic: false, IsConst: false, DeclaredAccessibility: Accessibility.Private } symbol &&
            Safe(symbol.Type, value, model, cancellationToken) => (symbol, value),
        PropertyDeclarationSyntax { Initializer.Value: var value, AttributeLists.Count: 0, AccessorList.Accessors: [{ Keyword.ValueText: "get", Body: null, ExpressionBody: null }] } property when fieldKeyword &&
            model.GetDeclaredSymbol(property, cancellationToken) is IPropertySymbol { IsStatic: false, IsVirtual: false, IsOverride: false, IsAbstract: false } symbol &&
            Safe(symbol.Type, value, model, cancellationToken) => (symbol, value),
        _ => null,
    };

    /// <summary>Whether the initializer only makes a .NET object from constants: nothing of the app runs, on any thread.</summary>
    private static bool Safe(ITypeSymbol type, ExpressionSyntax value, SemanticModel model, CancellationToken cancellationToken)
    {
        bool Constant(ExpressionSyntax e) => model.GetConstantValue(e, cancellationToken).HasValue;
        // On one line, so the rewritten file keeps the saved file's lines.
        return type is INamedTypeSymbol { TypeKind: TypeKind.Class, SpecialType: not SpecialType.System_String } && FromDotNet(type) && !value.ToString().Contains('\n') && value switch
        {
            BaseObjectCreationExpressionSyntax creation => FromDotNet(model.GetTypeInfo(creation, cancellationToken).Type) &&
                (creation.ArgumentList?.Arguments.All(a => a.RefKindKeyword.IsKind(SyntaxKind.None) && Constant(a.Expression)) ?? true) &&
                (creation.Initializer is null || (creation.Initializer.IsKind(SyntaxKind.CollectionInitializerExpression) && creation.Initializer.Expressions.All(Constant))),
            CollectionExpressionSyntax collection => collection.Elements.All(e => e is ExpressionElementSyntax element && Constant(element.Expression)),
            _ => false,
        };
    }

    /// <summary>A type from .NET itself (its collections, object): making one runs no app or UI code.</summary>
    private static bool FromDotNet(ITypeSymbol? type) => type?.ContainingAssembly?.Name is { } name && (name == "System" || name.StartsWith("System.", StringComparison.Ordinal) ||
        name is "mscorlib" or "netstandard");

    private static bool IsUi(INamedTypeSymbol? type) => type is not null && (type.ToDisplayString() is "Microsoft.UI.Xaml.Controls.Page" or "Microsoft.UI.Xaml.Controls.UserControl" || IsUi(type.BaseType));

    /// <summary>Guards the reads of the project's first-use members, then checks that no read is left unguarded.</summary>
    private async Task<(Solution, string?)> RewriteAsync(Solution solution, ProjectId projectId, bool fieldKeyword, CancellationToken cancellationToken)
    {
        var project = solution.GetProject(projectId)!;
        var compilation = (await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false))!;
        var names = _members.Keys.Select(k => k[(k.LastIndexOf('.') + 1)..]).ToHashSet(StringComparer.Ordinal);
        foreach (var document in project.Documents.ToList())
        {
            var tree = (await document.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false))!;
            var root = tree.GetRoot(cancellationToken);
            var model = compilation.GetSemanticModel(tree);
            var reads = root.DescendantNodes().OfType<IdentifierNameSyntax>().Where(n => names.Contains(n.Identifier.ValueText))
                .Select(n => (Node: n, Symbol: model.GetSymbolInfo(n, cancellationToken).Symbol))
                .Where(r => r.Symbol is IFieldSymbol && _members.ContainsKey(r.Symbol.ToDisplayString()) &&
                    // Another object's field ("other._items") isn't guarded: the check below restarts for it.
                    !(r.Node.Parent is MemberAccessExpressionSyntax { Expression: not ThisExpressionSyntax } other && other.Name == r.Node) && r.Node.Parent is not MemberBindingExpressionSyntax)
                .Select(r => r.Node.Parent is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } access && access.Name == r.Node ? (ExpressionSyntax)access : r.Node)
                .Where(e => !Guarded(e) && !InNameOf(e) && IsRead(e) && !InExpressionTree(e, model, cancellationToken)).ToList();
            var getters = root.DescendantNodes().OfType<PropertyDeclarationSyntax>()
                .Where(p => names.Contains(p.Identifier.ValueText) && p.AccessorList?.Accessors is [{ Body: null, ExpressionBody: null }] &&
                    model.GetDeclaredSymbol(p, cancellationToken) is { } symbol && _members.ContainsKey(symbol.ToDisplayString())).ToList();
            if (reads.Count == 0 && getters.Count == 0)
            {
                continue;
            }
            var saved = (await document.GetTextAsync(cancellationToken).ConfigureAwait(false)).ToString();
            root = root.ReplaceNodes(reads.Cast<SyntaxNode>().Concat(getters), (original, _) => original switch
            {
                PropertyDeclarationSyntax p => p.WithAccessorList(p.AccessorList!.WithAccessors([SyntaxFactory.AccessorDeclaration(SyntaxKind.GetAccessorDeclaration)
                    .WithExpressionBody(SyntaxFactory.ArrowExpressionClause(Guard(SyntaxFactory.ParseExpression("field"), Initializer(model.GetDeclaredSymbol(p, cancellationToken)!))))
                    .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken)).NormalizeWhitespace().WithLeadingTrivia(SyntaxFactory.Space).WithTrailingTrivia(SyntaxFactory.Space)])),
                ExpressionSyntax e => Guard(e.WithoutTrivia(), Initializer(model.GetSymbolInfo(e, cancellationToken).Symbol!)).WithTriviaFrom(e),
                _ => original,
            });
            var rewritten = root.ToFullString();
            _texts[document.FilePath!] = (rewritten, Saved(document.FilePath!, saved) ?? saved);
            solution = await SavedText.ApplyAsync(solution, document.Id, rewritten, cancellationToken).ConfigureAwait(false);
        }
        if (!solution.GetProject(projectId)!.Documents.Any(d => d.Name == Helper + ".cs"))
        {
            var obj = Path.Combine(Path.GetDirectoryName(project.FilePath)!, "obj", Helper + ".cs");
            solution = solution.AddDocument(DocumentId.CreateNewId(projectId), Helper + ".cs", SavedText.From(HelperDocument), filePath: obj);
        }
        // Any read left (a write, ref or out, another object's field, code a source generator writes) would see null.
        compilation = (await solution.GetProject(projectId)!.GetCompilationAsync(cancellationToken).ConfigureAwait(false))!;
        foreach (var tree in compilation.SyntaxTrees)
        {
            var model = compilation.GetSemanticModel(tree);
            // A property assigned in a constructor ("Items = null") could hold null as its value.
            var left = tree.GetRoot(cancellationToken).DescendantNodes().OfType<IdentifierNameSyntax>().Where(n => names.Contains(n.Identifier.ValueText))
                .FirstOrDefault(n => model.GetSymbolInfo(n, cancellationToken).Symbol is { } s && _members.ContainsKey(s.ToDisplayString()) && !InNameOf(n) && s switch
                {
                    IFieldSymbol => n.Parent is not VariableDeclaratorSyntax && !Guarded(n.Parent is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } a ? a : n),
                    _ => !IsRead(n.Parent is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } p && p.Name == n ? p : n),
                });
            // An error on a line the rewrite changed is the rewrite's, not the developer's.
            var changed = _texts.TryGetValue(tree.FilePath, out var text) && text.Rewritten == tree.ToString() ? ChangedLines(text.Saved, text.Rewritten) : [];
            var broken = model.GetDiagnostics(cancellationToken: cancellationToken).FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error &&
                changed.Contains(d.Location.GetLineSpan().StartLinePosition.Line));
            if (broken is not null && await SavedHasErrorAsync(solution, tree, broken.Location.GetLineSpan().StartLinePosition.Line, cancellationToken).ConfigureAwait(false))
            {
                broken = null;
            }
            if ((left ?? (SyntaxNode?)broken?.Location.SourceTree?.GetRoot(cancellationToken).FindNode(broken.Location.SourceSpan)) is { } node)
            {
                var symbol = left is not null ? model.GetSymbolInfo(left, cancellationToken).Symbol! : null;
                var span = node.GetLocation().GetLineSpan();
                return (solution, $"{symbol?.ContainingType.Name}.{symbol?.Name ?? "a new member"} is new, and objects that already exist would have it null; " +
                    $"{Path.GetFileName(span.Path)}({span.StartLinePosition.Line + 1}) uses it in a way hot reload can't set up on first use; it takes effect when the app restarts");
            }
        }
        return (solution, null);
    }

    private string Initializer(ISymbol member) => _members[member.ToDisplayString()];

    /// <summary>Whether the saved file (without the rewrite) has an error on that line too: then it's the developer's.</summary>
    private async Task<bool> SavedHasErrorAsync(Solution solution, SyntaxTree tree, int line, CancellationToken cancellationToken)
    {
        var document = solution.GetDocumentId(tree)!;
        var saved = solution.WithDocumentText(document, SavedText.From(_texts[tree.FilePath].Saved));
        var model = await saved.GetDocument(document)!.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        return model!.GetDiagnostics(cancellationToken: cancellationToken).Any(d => d.Severity == DiagnosticSeverity.Error && d.Location.GetLineSpan().StartLinePosition.Line == line);
    }

    /// <summary>Inside a lambda that becomes an expression tree: a library reading the tree would see the guard.</summary>
    private static bool InExpressionTree(SyntaxNode node, SemanticModel model, CancellationToken cancellationToken) =>
        node.Ancestors().OfType<LambdaExpressionSyntax>().Any(l => model.GetTypeInfo(l, cancellationToken).ConvertedType?.Name == "Expression");

    private static HashSet<int> ChangedLines(string saved, string rewritten)
    {
        var before = saved.Split('\n');
        return [.. rewritten.Split('\n').Select((line, i) => (line, i)).Where(l => l.i >= before.Length || before[l.i] != l.line).Select(l => l.i)];
    }

    private static ExpressionSyntax Guard(ExpressionSyntax read, string initializer) =>
        // In parentheses: inside an interpolated string, "global::" would start a format.
        SyntaxFactory.ParseExpression($"(global::{Helper}.Get(in {read}, () => {initializer}))");

    private static bool IsGuard(SyntaxNode node) => node is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Get", Expression: var helper } } &&
        helper.ToString().EndsWith(Helper, StringComparison.Ordinal);

    /// <summary>Already the first argument of a guard.</summary>
    private static bool Guarded(ExpressionSyntax read) => read.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: var call } list } argument &&
        list.Arguments.IndexOf(argument) == 0 && IsGuard(call!);

    private static bool InNameOf(SyntaxNode node) => node.Ancestors().OfType<InvocationExpressionSyntax>().Any(i => i.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" });

    /// <summary>A plain read: not assigned, not passed by ref or out, not incremented, not its address.</summary>
    private static bool IsRead(ExpressionSyntax read) => read.Parent switch
    {
        AssignmentExpressionSyntax assignment => assignment.Right == read,
        ArgumentSyntax argument => argument.RefKindKeyword.IsKind(SyntaxKind.None),
        PrefixUnaryExpressionSyntax p => !p.IsKind(SyntaxKind.PreIncrementExpression) && !p.IsKind(SyntaxKind.PreDecrementExpression) && !p.IsKind(SyntaxKind.AddressOfExpression),
        PostfixUnaryExpressionSyntax p => !p.IsKind(SyntaxKind.PostIncrementExpression) && !p.IsKind(SyntaxKind.PostDecrementExpression),
        RefExpressionSyntax => false,
        _ => true,
    };
}

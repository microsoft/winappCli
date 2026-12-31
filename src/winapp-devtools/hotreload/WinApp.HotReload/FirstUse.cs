// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace WinApp.HotReload;

/// <summary>
/// A new instance field or auto-property with an initializer, on a class whose objects the app already made: those
/// objects get it with its default value, because their constructors already ran. Each existing object sets it up the
/// first time it uses it instead. Next to the member goes a hidden marker, <c>bool WinAppHotReloadSet_x = true;</c>:
/// objects made after the save run its initializer, and objects that existed have it false. Reads and writes go
/// through <c>WinAppHotReloadFirstUse</c>: a read while the marker is false runs the member's initializer once; a write
/// sets the marker, so it wins over the initializer. A plain field's other uses (+=, ++, ref, out, another object's
/// field, an expression tree) can't be guarded and restart the app. The initializer must only make a .NET value from
/// constants: no app code runs, on any thread. The rewrite is made again from the saved files at every save; the files
/// on disk don't change.
/// </summary>
internal sealed class FirstUse
{
    private const string Helper = "WinAppHotReloadFirstUse";
    private const string Marker = "WinAppHotReloadSet_";

    internal const string HelperDocument = $$"""
        internal static class {{Helper}}
        {
            private static readonly object s_gate = new();

            internal static T Get<T>(ref bool set, ref T value, global::System.Func<T> make)
            {
                if (!global::System.Threading.Volatile.Read(ref set))
                {
                    lock (s_gate)
                    {
                        if (!set)
                        {
                            value = make();
                            global::System.Threading.Volatile.Write(ref set, true);
                        }
                    }
                }
                return value;
            }

            internal static T Set<T>(ref bool set, ref T value, T now)
            {
                if (!global::System.Threading.Volatile.Read(ref set))
                {
                    lock (s_gate)
                    {
                        value = now;
                        global::System.Threading.Volatile.Write(ref set, true);
                        return now;
                    }
                }
                return value = now;
            }
        }
        """;

    private sealed record Member(ISymbol Symbol, SyntaxNode Declaration, string Make)
    {
        public string Key => Of(Symbol);
        public string MarkerName => Marker + Symbol.Name;
    }

    /// <summary>The members whose marker the running app has, by project: their saves were applied.</summary>
    private readonly Dictionary<ProjectId, HashSet<string>> _accepted = [];

    /// <summary>The members the last save guarded, by project: accepted once the app takes the update.</summary>
    private Dictionary<ProjectId, HashSet<string>> _pending = [];

    /// <summary>
    /// The files rewritten since the app last took an update: each text made, and the saved text it was made from. The
    /// running app's (committed) rewrite stays known until the next one replaces it.
    /// </summary>
    private readonly Dictionary<string, Dictionary<string, string>> _texts = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsMarker(ISymbol member) => member.Name.StartsWith(Marker, StringComparison.Ordinal);

    /// <summary>Whether the last save set the member up on first use.</summary>
    public bool Has(ISymbol member) => _pending.Values.Any(p => p.Contains(Of(member)));

    /// <summary>The saved text a document's <paramref name="current"/> text was made from, when this class rewrote it.</summary>
    public string? Saved(string path, string current) => _texts.GetValueOrDefault(path)?.GetValueOrDefault(current);

    /// <summary>The app took the last update: its guarded members have their markers; older rewrites are no longer needed.</summary>
    public void Accept(Solution committed)
    {
        foreach (var (project, members) in _pending)
        {
            _accepted[project] = members;
        }
        foreach (var (path, texts) in _texts)
        {
            var current = committed.Projects.SelectMany(p => p.Documents).FirstOrDefault(d => string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase));
            var text = current is not null && current.TryGetText(out var t) ? t.ToString() : null;
            foreach (var old in texts.Keys.Where(k => k != text).ToList())
            {
                texts.Remove(old);
            }
        }
    }

    /// <summary>
    /// Guards the members of each changed project: the new ones of this save that are in the safe set, and those the
    /// app already has a marker for. Returns why the save restarts when a use can't be guarded.
    /// </summary>
    public async Task<(Solution Solution, string? Restart)> GuardAsync(Solution solution, Solution committed, CancellationToken cancellationToken)
    {
        _pending = [];
        foreach (var changes in solution.GetChanges(committed).GetProjectChanges().ToList())
        {
            // From the files as saved: a member, its initializer or its uses may have changed since the last rewrite.
            foreach (var document in solution.GetProject(changes.ProjectId)!.Documents.ToList())
            {
                if (document.FilePath is { } path && (await document.GetTextAsync(cancellationToken).ConfigureAwait(false)).ToString() is var text && Saved(path, text) is { } saved)
                {
                    solution = await SavedText.ApplyAsync(solution, document.Id, saved, cancellationToken).ConfigureAwait(false);
                }
            }
            var project = solution.GetProject(changes.ProjectId)!;
            var before = (await changes.OldProject.GetCompilationAsync(cancellationToken).ConfigureAwait(false))!;
            var after = (await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false))!;
            var accepted = _accepted.GetValueOrDefault(project.Id) ?? [];
            var members = new List<Member>();
            // Every changed project gets an entry: one whose members were removed no longer has them.
            _pending[project.Id] = [];
            foreach (var type in Types(after.Assembly.GlobalNamespace).Where(t => t.TypeKind == TypeKind.Class && !IsUi(t)))
            {
                var existing = before.GetTypeByMetadataName(KeptMembers.MetadataName(type));
                foreach (var symbol in type.GetMembers().Where(m => !m.IsStatic && !m.IsImplicitlyDeclared && m is IFieldSymbol or IPropertySymbol))
                {
                    var known = accepted.Contains(Of(symbol));
                    if (!known && (existing is null || !existing.GetMembers(symbol.Name).IsEmpty))
                    {
                        continue;
                    }
                    var member = Candidate(symbol, after, cancellationToken);
                    if (member is null && known)
                    {
                        return (solution, $"{type.Name}.{symbol.Name}: objects that existed before it was added set it up on first use, and this change makes that " +
                            $"impossible (an attribute, a value made by app code, or another kind of member){RoslynEngine.RestartsTheApp}");
                    }
                    if (member is not null && (known || member.Make != "default!"))
                    {
                        members.Add(member);
                    }
                }
            }
            if (members.Count == 0)
            {
                continue;
            }
            _pending[project.Id] = [.. members.Select(m => m.Key)];
            (solution, var restart) = await RewriteAsync(solution, project.Id, members, after, cancellationToken).ConfigureAwait(false);
            if (restart is not null)
            {
                return (solution, restart);
            }
        }
        return (solution, null);
    }

    /// <summary>The member as one this class can guard, with its initializer ("default!" without one), or null.</summary>
    private static Member? Candidate(ISymbol symbol, Compilation compilation, CancellationToken cancellationToken)
    {
        var syntax = symbol.DeclaringSyntaxReferences is [var reference] ? reference.GetSyntax(cancellationToken) : null;
        var (type, value, ok) = (symbol, syntax) switch
        {
            (IFieldSymbol { DeclaredAccessibility: Accessibility.Private } f, VariableDeclaratorSyntax { Parent.Parent: FieldDeclarationSyntax { AttributeLists.Count: 0, Declaration.Variables.Count: 1 } } v) =>
                (f.Type, v.Initializer?.Value, true),
            (IPropertySymbol { IsVirtual: false, IsOverride: false, IsAbstract: false, ExplicitInterfaceImplementations.Length: 0 } p,
                PropertyDeclarationSyntax { AttributeLists.Count: 0, AccessorList.Accessors: var accessors } d) when
                accessors.All(a => a.Body is null && a.ExpressionBody is null && a.AttributeLists.Count == 0) &&
                ((CSharpParseOptions)d.SyntaxTree.Options).LanguageVersion >= (LanguageVersion)1400 => (p.Type, d.Initializer?.Value, true),
            _ => (null, null, false),
        };
        if (!ok || !ValueTypeIsSafe(type!))
        {
            return null;
        }
        var model = compilation.GetSemanticModel(syntax!.SyntaxTree);
        if (value is null || value is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.DefaultLiteralExpression } ||
            model.GetConstantValue(value, cancellationToken) is { HasValue: true, Value: null })
        {
            return new Member(symbol, syntax, "default!");
        }
        return Safe(value, model, cancellationToken) && !value.ToString().Contains('\n') ? new Member(symbol, syntax, value.ToString()) : null;
    }

    /// <summary>A value type whose copy (what a guarded read gives) can't be changed by mistake: a primitive, an enum, a readonly struct.</summary>
    private static bool ValueTypeIsSafe(ITypeSymbol type) => !type.IsValueType || type.SpecialType != SpecialType.None || type.TypeKind == TypeKind.Enum ||
        type.IsReadOnly || (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments: [var inner] } && ValueTypeIsSafe(inner));

    /// <summary>Whether the initializer only makes a .NET value from constants: nothing of the app runs, on any thread.</summary>
    private static bool Safe(ExpressionSyntax value, SemanticModel model, CancellationToken cancellationToken)
    {
        bool Constant(ExpressionSyntax e) => model.GetConstantValue(e, cancellationToken).HasValue ||
            model.GetSymbolInfo(e, cancellationToken).Symbol?.ToDisplayString() == "string.Empty";
        return Constant(value) || value switch
        {
            BaseObjectCreationExpressionSyntax creation => FromDotNet(model.GetTypeInfo(creation, cancellationToken).Type) &&
                (creation.ArgumentList?.Arguments.All(a => a.RefKindKeyword.IsKind(SyntaxKind.None) && Constant(a.Expression)) ?? true) &&
                (creation.Initializer is null || (creation.Initializer.IsKind(SyntaxKind.CollectionInitializerExpression) && creation.Initializer.Expressions.All(Constant))),
            CollectionExpressionSyntax collection => FromDotNet(model.GetTypeInfo(collection, cancellationToken).ConvertedType) &&
                collection.Elements.All(e => e is ExpressionElementSyntax element && Constant(element.Expression)),
            _ => false,
        };
    }

    /// <summary>A type from .NET itself (its collections, object): making one runs no app or UI code.</summary>
    private static bool FromDotNet(ITypeSymbol? type) => type?.ContainingAssembly?.Name is { } name && (name == "System" || name.StartsWith("System.", StringComparison.Ordinal) ||
        name is "mscorlib" or "netstandard");

    private static bool IsUi(INamedTypeSymbol? type) => type is not null && (type.ToDisplayString() is "Microsoft.UI.Xaml.Controls.Page" or "Microsoft.UI.Xaml.Controls.UserControl" || IsUi(type.BaseType));

    private static IEnumerable<INamedTypeSymbol> Types(INamespaceSymbol ns) =>
        ns.GetNamespaceMembers().SelectMany(Types).Concat(ns.GetTypeMembers().SelectMany(Nested));

    private static IEnumerable<INamedTypeSymbol> Nested(INamedTypeSymbol type) => type.GetTypeMembers().SelectMany(Nested).Prepend(type);

    private static string Of(ISymbol member) => $"{KeptMembers.MetadataName(member.ContainingType)}.{member.Name}";

    /// <summary>Adds the markers, guards the accessors and the uses of the fields, then checks that nothing is left unguarded.</summary>
    private async Task<(Solution, string?)> RewriteAsync(Solution solution, ProjectId projectId, List<Member> members, Compilation saved, CancellationToken cancellationToken)
    {
        var byKey = members.ToDictionary(m => m.Key);
        var project = solution.GetProject(projectId)!;
        var compilation = (await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false))!;
        foreach (var document in project.Documents.ToList())
        {
            var tree = (await document.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false))!;
            var root = tree.GetRoot(cancellationToken);
            var model = compilation.GetSemanticModel(tree);
            Member? Of(SyntaxNode node) => model.GetSymbolInfo(node, cancellationToken).Symbol is IFieldSymbol f && byKey.TryGetValue(FirstUse.Of(f), out var m) ? m : null;
            var uses = root.DescendantNodes().OfType<IdentifierNameSyntax>().Where(n => members.Any(m => m.Symbol.Name == n.Identifier.ValueText) && Of(n) is not null)
                .Select(n => n.Parent is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } access && access.Name == n ? (ExpressionSyntax)access : n)
                // Another object's field ("other._x", "other?._x") isn't guarded: it restarts below.
                .Where(e => e is MemberAccessExpressionSyntax || !(e.Parent is MemberAccessExpressionSyntax other && other.Name == e) && e.Parent is not MemberBindingExpressionSyntax)
                .Where(e => !InNameOf(e) && !InConstructor(e) && !InExpressionTree(e, model, cancellationToken)).ToList();
            var reads = uses.Where(IsRead).ToList();
            var writes = uses.Select(e => e.Parent).OfType<AssignmentExpressionSyntax>().Where(a => a.IsKind(SyntaxKind.SimpleAssignmentExpression) && uses.Contains(a.Left)).ToList();
            var declared = members.Where(m => m.Declaration.SyntaxTree == tree).ToList();
            var properties = declared.Select(m => m.Declaration).OfType<PropertyDeclarationSyntax>().SelectMany(p => p.AccessorList!.Accessors).ToList();
            var ends = declared.Select(m => m.Declaration is VariableDeclaratorSyntax v ? v.Parent!.Parent! : m.Declaration).ToList();
            if (reads.Count + writes.Count + ends.Count == 0)
            {
                continue;
            }
            var savedText = (await document.GetTextAsync(cancellationToken).ConfigureAwait(false)).ToString();
            root = root.ReplaceNodes(reads.Concat<SyntaxNode>(writes).Concat(properties).Concat(ends), (original, rewritten) => original switch
            {
                AssignmentExpressionSyntax a => Wrap(a, Call("Set", Of(a.Left)!, $"this.{Of(a.Left)!.Symbol.Name}", ((AssignmentExpressionSyntax)rewritten).Right.ToString())),
                ExpressionSyntax e => Wrap(e, Call("Get", Of(e)!, $"this.{Of(e)!.Symbol.Name}", null)),
                AccessorDeclarationSyntax a => a.WithExpressionBody(SyntaxFactory.ArrowExpressionClause(Call(a.Keyword.ValueText == "get" ? "Get" : "Set",
                    byKey[FirstUse.Of(model.GetDeclaredSymbol((PropertyDeclarationSyntax)original.Parent!.Parent!, cancellationToken)!)], "field", a.Keyword.ValueText == "get" ? null : "value"))
                    .WithLeadingTrivia(SyntaxFactory.Space)).WithSemicolonToken(a.SemicolonToken),
                // The marker goes on the member's last line, after it: the file keeps its lines.
                // (In a comment first, which the text below turns into code.)
                MemberDeclarationSyntax m => rewritten.WithTrailingTrivia(rewritten.GetTrailingTrivia().Insert(0, SyntaxFactory.Comment(
                    $"/*{Helper} private bool {Marker}{(m is PropertyDeclarationSyntax p ? p.Identifier : ((FieldDeclarationSyntax)m).Declaration.Variables[0].Identifier).ValueText} = true; {Helper}*/"))),
                _ => rewritten,
            });
            var rewrittenText = root.ToFullString().Replace($"/*{Helper} ", " ").Replace($" {Helper}*/", "");
            (_texts.TryGetValue(document.FilePath!, out var texts) ? texts : _texts[document.FilePath!] = [])[rewrittenText] = savedText;
            solution = await SavedText.ApplyAsync(solution, document.Id, rewrittenText, cancellationToken).ConfigureAwait(false);
        }
        if (!solution.GetProject(projectId)!.Documents.Any(d => d.Name == Helper + ".cs"))
        {
            var obj = Path.Combine(Path.GetDirectoryName(project.FilePath)!, "obj", Helper + ".cs");
            solution = solution.AddDocument(DocumentId.CreateNewId(projectId), Helper + ".cs", SavedText.From(HelperDocument), filePath: obj);
        }
        return (solution, await LeftAsync(solution, projectId, byKey, saved, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Why the save restarts: a use of a guarded field that isn't guarded, or an error the rewrite made (one the saved
    /// files don't have: the developer's own errors are reported as errors).
    /// </summary>
    private static async Task<string?> LeftAsync(Solution solution, ProjectId projectId, Dictionary<string, Member> byKey, Compilation saved, CancellationToken cancellationToken)
    {
        var compilation = (await solution.GetProject(projectId)!.GetCompilationAsync(cancellationToken).ConfigureAwait(false))!;
        var names = byKey.Values.Select(m => m.Symbol.Name).ToList();
        foreach (var tree in compilation.SyntaxTrees.Where(t => names.Any(t.ToString().Contains)))
        {
            var model = compilation.GetSemanticModel(tree);
            var left = tree.GetRoot(cancellationToken).DescendantNodes().OfType<IdentifierNameSyntax>()
                .FirstOrDefault(n => model.GetSymbolInfo(n, cancellationToken).Symbol is IFieldSymbol f && byKey.ContainsKey(Of(f)) &&
                    !InNameOf(n) && !InConstructor(n) && !Guarded(n));
            var before = saved.SyntaxTrees.FirstOrDefault(t => string.Equals(t.FilePath, tree.FilePath, StringComparison.OrdinalIgnoreCase)) is { } savedTree
                ? saved.GetSemanticModel(savedTree).GetDiagnostics(cancellationToken: cancellationToken).Select(Where).ToHashSet() : [];
            var broken = model.GetDiagnostics(cancellationToken: cancellationToken).FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error && !before.Contains(Where(d)));
            if ((left ?? (SyntaxNode?)broken?.Location.SourceTree?.GetRoot(cancellationToken).FindNode(broken.Location.SourceSpan)) is { } node)
            {
                var symbol = left is not null ? model.GetSymbolInfo(left, cancellationToken).Symbol! : null;
                var span = node.GetLocation().GetLineSpan();
                return $"{symbol?.ContainingType.Name}.{symbol?.Name ?? "a new member"} is new, and objects that already exist don't have its value; " +
                    $"{Path.GetFileName(span.Path)}({span.StartLinePosition.Line + 1}) uses it in a way hot reload can't set up on first use{RoslynEngine.RestartsTheApp}";
            }
        }
        return null;
    }

    /// <summary>A guarded use: <c>WinAppHotReloadFirstUse.Get(ref this.marker, ref Unsafe.AsRef(in this.member), ...)</c>.</summary>
    private static ExpressionSyntax Call(string method, Member member, string target, string? value) => SyntaxFactory.ParseExpression(
        $"global::{Helper}.{method}(ref this.{member.MarkerName}, ref global::System.Runtime.CompilerServices.Unsafe.AsRef(in {target}), " +
        (value ?? $"static () => {member.Make}") + ")");

    /// <summary>The guard in place of <paramref name="original"/>: in parentheses in an interpolated string, where "global::" would start a format.</summary>
    private static ExpressionSyntax Wrap(SyntaxNode original, ExpressionSyntax call) =>
        (original.Ancestors().Any(a => a is InterpolationSyntax) ? SyntaxFactory.ParenthesizedExpression(call) : call).WithTriviaFrom(original);


    private static bool IsGuard(SyntaxNode node) => node is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Get" or "Set", Expression: var helper } } &&
        helper.ToString().EndsWith(Helper, StringComparison.Ordinal);

    /// <summary>The member a guard reads or writes (its second argument), not something in the value it writes.</summary>
    private static bool Guarded(SyntaxNode node) => node.Ancestors().OfType<ArgumentSyntax>().FirstOrDefault(a => a.Parent?.Parent is { } call && IsGuard(call)) is { } argument &&
        ((ArgumentListSyntax)argument.Parent!).Arguments.IndexOf(argument) == 1;

    private static bool InNameOf(SyntaxNode node) => node.Ancestors().OfType<InvocationExpressionSyntax>().Any(i => i.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" });

    /// <summary>In a constructor of its class: it runs only for objects made after the save, whose marker is set.</summary>
    private static bool InConstructor(SyntaxNode node) => node.Ancestors().OfType<ConstructorDeclarationSyntax>().Any(c => !c.Modifiers.Any(SyntaxKind.StaticKeyword));

    /// <summary>Inside a lambda that becomes an expression tree: a library reading the tree would see the guard.</summary>
    private static bool InExpressionTree(SyntaxNode node, SemanticModel model, CancellationToken cancellationToken) =>
        node.Ancestors().OfType<LambdaExpressionSyntax>().Any(l => model.GetTypeInfo(l, cancellationToken).ConvertedType?.Name == "Expression");

    /// <summary>A plain read: not assigned, not passed by ref, out or in, not incremented, not its address.</summary>
    private static bool IsRead(ExpressionSyntax read) => read.Parent switch
    {
        AssignmentExpressionSyntax assignment => assignment.Right == read,
        ArgumentSyntax argument => argument.RefKindKeyword.IsKind(SyntaxKind.None),
        PrefixUnaryExpressionSyntax p => !p.IsKind(SyntaxKind.PreIncrementExpression) && !p.IsKind(SyntaxKind.PreDecrementExpression) && !p.IsKind(SyntaxKind.AddressOfExpression),
        PostfixUnaryExpressionSyntax p => !p.IsKind(SyntaxKind.PostIncrementExpression) && !p.IsKind(SyntaxKind.PostDecrementExpression),
        RefExpressionSyntax => false,
        _ => true,
    };

    /// <summary>An error by its line and ID: the rewrite keeps the lines, and moves columns.</summary>
    private static (int, string) Where(Diagnostic d) => (d.Location.GetLineSpan().StartLinePosition.Line, d.Id);
}

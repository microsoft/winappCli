// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Editing;

namespace Microsoft.WindowsAppSDK.Analyzers.CodeFixes;

/// <summary>
/// Code fix provider (with Fix All support) for UWP namespace <c>using</c> directives
/// reported by <see cref="DiagnosticIds.UwpXamlNamespace"/> (WUI0001) and
/// <see cref="DiagnosticIds.ApiMappingMatch"/> (WUI1001):
/// <list type="bullet">
///   <item><c>Windows.UI.Xaml[.Sub]</c> → <c>Microsoft.UI.Xaml[.Sub]</c></item>
///   <item><c>Windows.UI.Composition[.Sub]</c> → <c>Microsoft.UI.Composition[.Sub]</c></item>
/// </list>
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(UwpNamespaceCodeFixProvider))]
[Shared]
public sealed class UwpNamespaceCodeFixProvider : CodeFixProvider
{
    internal const string EquivalenceKey = nameof(UwpNamespaceCodeFixProvider) + ".MigrateUwpNamespace";
    internal const string FixAllTitle = "Migrate UWP namespaces to Windows App SDK";

    private static readonly ImmutableArray<string> SupportedDiagnosticIds = ImmutableArray.Create(
        DiagnosticIds.UwpXamlNamespace,
        DiagnosticIds.ApiMappingMatch);

    private static readonly (string UwpPrefix, string WinAppSdkPrefix, bool AllowForWui0001)[] NamespaceMappings =
    {
        ("Windows.UI.Xaml", "Microsoft.UI.Xaml", true),
        ("Windows.UI.Composition", "Microsoft.UI.Composition", false),
    };

    private readonly FixAllProvider _fixAllProvider;

    public UwpNamespaceCodeFixProvider()
    {
        _fixAllProvider = new DocumentBatchFixAllProvider(
            FixAllTitle,
            EquivalenceKey,
            FixDocumentAsync);
    }

    public override ImmutableArray<string> FixableDiagnosticIds => SupportedDiagnosticIds;

    public override FixAllProvider GetFixAllProvider() => _fixAllProvider;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        var compilation = await context.Document.Project.GetCompilationAsync(context.CancellationToken).ConfigureAwait(false);

        // Group overlapping diagnostics (e.g. WUI0001 + WUI1001 on `using Windows.UI.Xaml;`)
        // so the editor shows a single lightbulb action instead of duplicates.
        var groupedByUsing = new Dictionary<UsingDirectiveSyntax, (List<Diagnostic> Diagnostics, (string TargetNamespace, bool HasGlobalAlias) Replacement)>();
        foreach (var diagnostic in context.Diagnostics)
        {
            if (!TryResolveUsingDirective(root, compilation, diagnostic, out var usingDirective, out var replacement))
            {
                continue;
            }

            if (!groupedByUsing.TryGetValue(usingDirective!, out var entry))
            {
                entry = (new List<Diagnostic>(), replacement);
                groupedByUsing[usingDirective!] = entry;
            }

            entry.Diagnostics.Add(diagnostic);
        }

        foreach (var pair in groupedByUsing)
        {
            var usingDirective = pair.Key;
            var (diagnosticList, (targetNamespace, _)) = pair.Value;

            // Keep WUI0001 deterministic as the primary diagnostic when WUI0001 and WUI1001
            // overlap on `using Windows.UI.Xaml;`.
            diagnosticList.Sort((a, b) =>
                string.Equals(a.Id, b.Id, StringComparison.Ordinal)
                    ? 0
                    : string.Equals(a.Id, DiagnosticIds.UwpXamlNamespace, StringComparison.Ordinal) ? -1 : 1);
            var diagnostics = diagnosticList.ToImmutableArray();

            var isDuplicate = IsAlreadyImportedInScope(usingDirective, targetNamespace);
            var title = isDuplicate
                ? $"Remove redundant 'using {CodeFixHelpers.NormalizeName(usingDirective.Name!.ToString())}'"
                : $"Use '{targetNamespace}'";

            context.RegisterCodeFix(
                CodeAction.Create(
                    title: title,
                    createChangedDocument: ct => FixDocumentAsync(context.Document, diagnostics, ct),
                    equivalenceKey: EquivalenceKey),
                diagnostics);
        }
    }

    private static async Task<Document> FixDocumentAsync(
        Document document,
        ImmutableArray<Diagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        var compilation = await document.Project.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
        var editor = new SyntaxEditor(root, document.Project.Solution.Workspace.Services);
        if (!ApplyUsingEdits(editor, root, compilation, diagnostics))
        {
            return document;
        }

        return document.WithSyntaxRoot(editor.GetChangedRoot());
    }

    private static bool ApplyUsingEdits(
        SyntaxEditor editor,
        SyntaxNode root,
        Compilation? compilation,
        ImmutableArray<Diagnostic> diagnostics)
    {
        // Collect unique target using directives and their replacement info.
        var targetsByUsing = new Dictionary<UsingDirectiveSyntax, (string TargetNamespace, bool HasGlobalAlias)>();
        foreach (var diagnostic in diagnostics)
        {
            if (TryResolveUsingDirective(root, compilation, diagnostic, out var usingDirective, out var replacement)
                && !targetsByUsing.ContainsKey(usingDirective!))
            {
                targetsByUsing[usingDirective!] = replacement;
            }
        }

        if (targetsByUsing.Count == 0)
        {
            return false;
        }

        var newline = CodeFixHelpers.DetectNewLine(root);

        // Process each scope's usings in source order so deduplication and consecutive-removal
        // trivia transfer (e.g. `#region` / `#nullable` / leading and trailing comments on
        // removed duplicate usings) behave identically for single fixes and Fix All.
        var scopes = targetsByUsing.Keys
            .Select(u => u.Parent)
            .Distinct()
            .ToList();

        foreach (var scope in scopes)
        {
            if (scope is null)
            {
                continue;
            }

            var scopeUsings = GetScopeUsings(scope);
            var canDeduplicate = !HasConditionalCompilationDirectives(scopeUsings);
            var seenKeys = new HashSet<(bool IsGlobal, bool IsStatic, string Alias, string NamespaceName)>();
            var targetsByIndex = new Dictionary<int, (string TargetNamespace, bool HasGlobalAlias)>();

            for (var i = 0; i < scopeUsings.Count; i++)
            {
                var u = scopeUsings[i];
                if (targetsByUsing.TryGetValue(u, out var replacement))
                {
                    targetsByIndex[i] = replacement;
                }
                else if (canDeduplicate && u.Name is not null)
                {
                    seenKeys.Add(CreateUsingKey(u, CodeFixHelpers.NormalizeName(u.Name.ToString())));
                }
            }

            editor.ReplaceNode(
                scope,
                (currentScope, _) => RewriteScopeUsings(currentScope, targetsByIndex, canDeduplicate, seenKeys, newline));
        }

        return true;
    }

    private static SyntaxNode RewriteScopeUsings(
        SyntaxNode scope,
        Dictionary<int, (string TargetNamespace, bool HasGlobalAlias)> targetsByIndex,
        bool canDeduplicate,
        HashSet<(bool IsGlobal, bool IsStatic, string Alias, string NamespaceName)> initialSeenKeys,
        string newline)
    {
        var scopeUsings = GetScopeUsings(scope);
        var seenKeys = new HashSet<(bool IsGlobal, bool IsStatic, string Alias, string NamespaceName)>(initialSeenKeys);
        var newUsings = new List<UsingDirectiveSyntax>(scopeUsings.Count);
        var pendingTrivia = new List<SyntaxTrivia>();

        for (var i = 0; i < scopeUsings.Count; i++)
        {
            var usingDirective = scopeUsings[i];
            if (!targetsByIndex.TryGetValue(i, out var replacement))
            {
                if (pendingTrivia.Count > 0)
                {
                    usingDirective = usingDirective.WithLeadingTrivia(
                        SyntaxFactory.TriviaList(pendingTrivia).AddRange(usingDirective.GetLeadingTrivia()));
                    pendingTrivia.Clear();
                }

                newUsings.Add(usingDirective);
                continue;
            }

            var (targetNamespace, hasGlobalAlias) = replacement;
            var targetKey = CreateUsingKey(usingDirective, targetNamespace);
            if (canDeduplicate && !seenKeys.Add(targetKey))
            {
                if (HasMeaningfulTrivia(usingDirective.GetLeadingTrivia()))
                {
                    pendingTrivia.AddRange(usingDirective.GetLeadingTrivia());
                }

                AppendMeaningfulTrailingTrivia(usingDirective, newline, pendingTrivia);
            }
            else
            {
                var newName = BuildNameSyntax(targetNamespace, hasGlobalAlias)
                    .WithTriviaFrom(usingDirective.Name!);
                var updated = usingDirective.ReplaceNode(usingDirective.Name!, newName);
                if (pendingTrivia.Count > 0)
                {
                    updated = updated.WithLeadingTrivia(
                        SyntaxFactory.TriviaList(pendingTrivia).AddRange(updated.GetLeadingTrivia()));
                    pendingTrivia.Clear();
                }

                newUsings.Add(updated);
            }
        }

        var updatedScope = WithScopeUsings(scope, SyntaxFactory.List(newUsings));
        if (pendingTrivia.Count > 0)
        {
            updatedScope = PrependTriviaAfterScopeUsings(updatedScope, SyntaxFactory.TriviaList(pendingTrivia));
        }

        return updatedScope;
    }

    private static SyntaxNode WithScopeUsings(SyntaxNode scope, SyntaxList<UsingDirectiveSyntax> usings) => scope switch
    {
        CompilationUnitSyntax cu => cu.WithUsings(usings),
        NamespaceDeclarationSyntax ns => ns.WithUsings(usings),
        FileScopedNamespaceDeclarationSyntax fsns => fsns.WithUsings(usings),
        _ => scope,
    };

    private static bool TryResolveUsingDirective(
        SyntaxNode root,
        Compilation? compilation,
        Diagnostic diagnostic,
        out UsingDirectiveSyntax? usingDirective,
        out (string TargetNamespace, bool HasGlobalAlias) replacement)
    {
        usingDirective = null;
        replacement = default;

        if (!string.Equals(diagnostic.Id, DiagnosticIds.UwpXamlNamespace, StringComparison.Ordinal)
            && !string.Equals(diagnostic.Id, DiagnosticIds.ApiMappingMatch, StringComparison.Ordinal))
        {
            return false;
        }

        var node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
        var found = node.FirstAncestorOrSelf<UsingDirectiveSyntax>();
        if (found?.Name is null)
        {
            return false;
        }

        if (!TryGetReplacementNamespace(found, compilation, diagnostic.Id, out var targetNamespace, out var hasGlobalAlias))
        {
            return false;
        }

        usingDirective = found;
        replacement = (targetNamespace, hasGlobalAlias);
        return true;
    }

    private static bool TryGetReplacementNamespace(
        UsingDirectiveSyntax usingDirective,
        Compilation? compilation,
        string diagnosticId,
        out string targetNamespace,
        out bool hasGlobalAlias)
    {
        targetNamespace = string.Empty;
        hasGlobalAlias = false;

        if (usingDirective.Name is null)
        {
            return false;
        }

        var raw = CodeFixHelpers.NormalizeName(usingDirective.Name.ToString(), out hasGlobalAlias);

        var isWui0001 = string.Equals(diagnosticId, DiagnosticIds.UwpXamlNamespace, StringComparison.Ordinal);
        foreach (var (uwpPrefix, winAppSdkPrefix, allowForWui0001) in NamespaceMappings)
        {
            if (isWui0001 && !allowForWui0001)
            {
                continue;
            }

            if (string.Equals(raw, uwpPrefix, StringComparison.Ordinal))
            {
                targetNamespace = winAppSdkPrefix;
                return true;
            }

            if (raw.Length > uwpPrefix.Length
                && raw.StartsWith(uwpPrefix, StringComparison.Ordinal)
                && raw[uwpPrefix.Length] == '.')
            {
                var candidate = winAppSdkPrefix + raw.Substring(uwpPrefix.Length);
                if (HasConflictingExactApiMapping(raw, uwpPrefix.Length, candidate))
                {
                    return false;
                }

                if (!IsTargetNamespaceAvailable(compilation, usingDirective, winAppSdkPrefix, candidate))
                {
                    return false;
                }

                targetNamespace = candidate;
                return true;
            }
        }

        return false;
    }

    private static bool IsTargetNamespaceAvailable(
        Compilation? compilation,
        UsingDirectiveSyntax usingDirective,
        string winAppSdkPrefix,
        string targetNamespace)
    {
        if (compilation is null || !NamespaceExists(compilation.GlobalNamespace, winAppSdkPrefix))
        {
            return true;
        }

        if (NamespaceExists(compilation.GlobalNamespace, targetNamespace))
        {
            return true;
        }

        if ((usingDirective.Alias is not null || !usingDirective.StaticKeyword.IsKind(SyntaxKind.None))
            && compilation.GetTypeByMetadataName(targetNamespace) is not null)
        {
            return true;
        }

        return false;
    }

    private static bool NamespaceExists(INamespaceSymbol globalNamespace, string qualifiedNamespace)
    {
        var current = globalNamespace;
        var start = 0;
        while (start < qualifiedNamespace.Length)
        {
            var dot = qualifiedNamespace.IndexOf('.', start);
            var segment = dot < 0
                ? qualifiedNamespace.Substring(start)
                : qualifiedNamespace.Substring(start, dot - start);

            INamespaceSymbol? next = null;
            foreach (var ns in current.GetNamespaceMembers())
            {
                if (string.Equals(ns.Name, segment, StringComparison.Ordinal))
                {
                    next = ns;
                    break;
                }
            }

            if (next is null)
            {
                return false;
            }

            current = next;
            if (dot < 0)
            {
                break;
            }

            start = dot + 1;
        }

        return true;
    }

    private static bool HasConflictingExactApiMapping(string raw, int prefixLength, string candidate)
    {
        var current = raw;
        while (current.Length > prefixLength)
        {
            if (ApiMappings.ByQualifiedName.TryGetValue(current, out var mapping))
            {
                var expectedReplacement = current.Length == raw.Length
                    ? candidate
                    : candidate.Substring(0, candidate.Length - (raw.Length - current.Length));
                if (!string.Equals(mapping.WinAppSdkReplacement, expectedReplacement, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            var lastDot = current.LastIndexOf('.');
            if (lastDot <= prefixLength)
            {
                break;
            }

            current = current.Substring(0, lastDot);
        }

        return false;
    }

    private static NameSyntax BuildNameSyntax(string namespaceName, bool hasGlobalAlias)
    {
        var text = hasGlobalAlias ? "global::" + namespaceName : namespaceName;
        return SyntaxFactory.ParseName(text);
    }

    private static bool IsAlreadyImportedInScope(UsingDirectiveSyntax usingDirective, string targetNamespace)
    {
        if (usingDirective.Parent is null)
        {
            return false;
        }

        var scopeUsings = GetScopeUsings(usingDirective.Parent);
        if (HasConditionalCompilationDirectives(scopeUsings))
        {
            return false;
        }

        var targetKey = CreateUsingKey(usingDirective, targetNamespace);
        foreach (var existing in scopeUsings)
        {
            if (existing == usingDirective || existing.Name is null)
            {
                continue;
            }

            var existingKey = CreateUsingKey(existing, CodeFixHelpers.NormalizeName(existing.Name.ToString()));
            if (existingKey.Equals(targetKey))
            {
                return true;
            }
        }

        return false;
    }

    private static SyntaxList<UsingDirectiveSyntax> GetScopeUsings(SyntaxNode scope) => scope switch
    {
        CompilationUnitSyntax cu => cu.Usings,
        BaseNamespaceDeclarationSyntax ns => ns.Usings,
        _ => default,
    };

    private static bool HasConditionalCompilationDirectives(SyntaxList<UsingDirectiveSyntax> usings)
    {
        foreach (var u in usings)
        {
            if (!u.ContainsDirectives)
            {
                continue;
            }

            foreach (var trivia in u.DescendantTrivia())
            {
                if (trivia.Kind() is SyntaxKind.IfDirectiveTrivia
                    or SyntaxKind.ElifDirectiveTrivia
                    or SyntaxKind.ElseDirectiveTrivia
                    or SyntaxKind.EndIfDirectiveTrivia)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasMeaningfulTrivia(SyntaxTriviaList triviaList)
    {
        foreach (var trivia in triviaList)
        {
            if (!trivia.IsKind(SyntaxKind.WhitespaceTrivia) && !trivia.IsKind(SyntaxKind.EndOfLineTrivia))
            {
                return true;
            }
        }

        return false;
    }

    private static void AppendMeaningfulTrailingTrivia(
        UsingDirectiveSyntax usingDirective,
        string newline,
        List<SyntaxTrivia> destination)
    {
        var trailing = usingDirective.GetTrailingTrivia();
        if (!HasMeaningfulTrivia(trailing))
        {
            return;
        }

        var leading = usingDirective.GetLeadingTrivia();
        if (leading.Count > 0 && leading[leading.Count - 1].IsKind(SyntaxKind.WhitespaceTrivia))
        {
            destination.Add(leading[leading.Count - 1]);
        }

        var started = false;
        var endsWithNewline = false;
        foreach (var trivia in trailing)
        {
            if (!started)
            {
                if (trivia.IsKind(SyntaxKind.WhitespaceTrivia))
                {
                    continue;
                }

                started = true;
            }

            destination.Add(trivia);
            endsWithNewline = trivia.IsKind(SyntaxKind.EndOfLineTrivia);
        }

        if (started && !endsWithNewline)
        {
            destination.Add(SyntaxFactory.EndOfLine(newline));
        }
    }

    private static SyntaxNode PrependTriviaAfterScopeUsings(SyntaxNode scope, SyntaxTriviaList trivia)
    {
        var usings = GetScopeUsings(scope);
        SyntaxToken targetToken;
        if (usings.Count > 0)
        {
            targetToken = usings[usings.Count - 1].GetLastToken().GetNextToken(includeZeroWidth: true);
        }
        else
        {
            targetToken = scope switch
            {
                CompilationUnitSyntax cu => cu.Externs.Count > 0
                    ? cu.Externs[cu.Externs.Count - 1].GetLastToken().GetNextToken(includeZeroWidth: true)
                    : cu.GetFirstToken(includeZeroWidth: true),
                NamespaceDeclarationSyntax ns => ns.Externs.Count > 0
                    ? ns.Externs[ns.Externs.Count - 1].GetLastToken().GetNextToken(includeZeroWidth: true)
                    : ns.OpenBraceToken.GetNextToken(includeZeroWidth: true),
                FileScopedNamespaceDeclarationSyntax fsns => fsns.Externs.Count > 0
                    ? fsns.Externs[fsns.Externs.Count - 1].GetLastToken().GetNextToken(includeZeroWidth: true)
                    : fsns.SemicolonToken.GetNextToken(includeZeroWidth: true),
                _ => default,
            };
        }

        if (targetToken == default)
        {
            return scope;
        }

        return scope.ReplaceToken(
            targetToken,
            targetToken.WithLeadingTrivia(trivia.AddRange(targetToken.LeadingTrivia)));
    }

    private static (bool IsGlobal, bool IsStatic, string Alias, string NamespaceName) CreateUsingKey(
        UsingDirectiveSyntax u,
        string normalizedNamespace) =>
        (
            !u.GlobalKeyword.IsKind(SyntaxKind.None),
            !u.StaticKeyword.IsKind(SyntaxKind.None),
            u.Alias?.Name.Identifier.ValueText ?? string.Empty,
            normalizedNamespace);
}

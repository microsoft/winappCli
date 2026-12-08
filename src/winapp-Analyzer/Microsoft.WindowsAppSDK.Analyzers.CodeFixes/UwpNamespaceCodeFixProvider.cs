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
///   <item><c>Windows.ApplicationModel.Resources.Core[.Sub]</c> → <c>Microsoft.Windows.ApplicationModel.Resources[.Sub]</c></item>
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
        ("Windows.ApplicationModel.Resources.Core", "Microsoft.Windows.ApplicationModel.Resources", false),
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

        // Group overlapping diagnostics (e.g. WUI0001 + WUI1001 on `using Windows.UI.Xaml;`)
        // so the editor shows a single lightbulb action instead of duplicates.
        var groupedByUsing = new Dictionary<UsingDirectiveSyntax, (List<Diagnostic> Diagnostics, (string TargetNamespace, bool HasGlobalAlias) Replacement)>();
        foreach (var diagnostic in context.Diagnostics)
        {
            if (!TryResolveUsingDirective(root, diagnostic, out var usingDirective, out var replacement))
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

        var editor = new SyntaxEditor(root, document.Project.Solution.Workspace.Services);
        if (!ApplyUsingEdits(editor, root, diagnostics))
        {
            return document;
        }

        return document.WithSyntaxRoot(editor.GetChangedRoot());
    }

    private static bool ApplyUsingEdits(
        SyntaxEditor editor,
        SyntaxNode root,
        ImmutableArray<Diagnostic> diagnostics)
    {
        // Collect unique target using directives and their replacement info.
        var targetsByUsing = new Dictionary<UsingDirectiveSyntax, (string TargetNamespace, bool HasGlobalAlias)>();
        foreach (var diagnostic in diagnostics)
        {
            if (TryResolveUsingDirective(root, diagnostic, out var usingDirective, out var replacement)
                && !targetsByUsing.ContainsKey(usingDirective!))
            {
                targetsByUsing[usingDirective!] = replacement;
            }
        }

        if (targetsByUsing.Count == 0)
        {
            return false;
        }

        // Process each scope's usings in source order so deduplication and consecutive-removal
        // trivia transfer (e.g. `#region` / `#nullable` / comments on the first of two adjacent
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

            if (canDeduplicate)
            {
                foreach (var u in scopeUsings)
                {
                    if (!targetsByUsing.ContainsKey(u) && u.Name is not null)
                    {
                        seenKeys.Add(CreateUsingKey(u, CodeFixHelpers.NormalizeName(u.Name.ToString())));
                    }
                }
            }

            var carryingTrivia = false;
            foreach (var usingDirective in scopeUsings)
            {
                if (!targetsByUsing.TryGetValue(usingDirective, out var replacement))
                {
                    carryingTrivia = false;
                    continue;
                }

                var (targetNamespace, hasGlobalAlias) = replacement;
                var targetKey = CreateUsingKey(usingDirective, targetNamespace);
                if (canDeduplicate && !seenKeys.Add(targetKey))
                {
                    // If this removed using has meaningful leading trivia OR follows another
                    // removed using that carried leading trivia onto it, keep leading trivia so
                    // directives/comments propagate past consecutive removals instead of being lost.
                    var keepTrivia = carryingTrivia || HasMeaningfulLeadingTrivia(usingDirective);
                    editor.RemoveNode(
                        usingDirective,
                        keepTrivia ? SyntaxRemoveOptions.KeepLeadingTrivia : SyntaxRemoveOptions.KeepNoTrivia);
                    carryingTrivia = keepTrivia;
                }
                else
                {
                    var newName = BuildNameSyntax(targetNamespace, hasGlobalAlias)
                        .WithTriviaFrom(usingDirective.Name!);
                    editor.ReplaceNode(usingDirective.Name!, newName);
                    carryingTrivia = false;
                }
            }
        }

        return true;
    }

    private static bool TryResolveUsingDirective(
        SyntaxNode root,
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

        if (!TryGetReplacementNamespace(found, diagnostic.Id, out var targetNamespace, out var hasGlobalAlias))
        {
            return false;
        }

        usingDirective = found;
        replacement = (targetNamespace, hasGlobalAlias);
        return true;
    }

    private static bool TryGetReplacementNamespace(
        UsingDirectiveSyntax usingDirective,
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
                // Importing Microsoft.Windows.ApplicationModel.Resources alongside
                // Windows.ApplicationModel.Resources makes unqualified ResourceLoader ambiguous (CS0104).
                if (string.Equals(uwpPrefix, "Windows.ApplicationModel.Resources.Core", StringComparison.Ordinal)
                    && usingDirective.Alias is null
                    && usingDirective.StaticKeyword.IsKind(SyntaxKind.None)
                    && HasEnclosingPlainUsing(usingDirective, "Windows.ApplicationModel.Resources"))
                {
                    return false;
                }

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

                targetNamespace = candidate;
                return true;
            }
        }

        return false;
    }

    private static bool HasEnclosingPlainUsing(UsingDirectiveSyntax usingDirective, string namespaceName)
    {
        for (var scope = usingDirective.Parent; scope is not null; scope = scope.Parent)
        {
            if (CodeFixHelpers.HasPlainUsingDirective(GetScopeUsings(scope), namespaceName))
            {
                return true;
            }
        }

        return false;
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

    private static bool HasMeaningfulLeadingTrivia(UsingDirectiveSyntax usingDirective)
    {
        foreach (var trivia in usingDirective.GetLeadingTrivia())
        {
            if (!trivia.IsKind(SyntaxKind.WhitespaceTrivia) && !trivia.IsKind(SyntaxKind.EndOfLineTrivia))
            {
                return true;
            }
        }

        return false;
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

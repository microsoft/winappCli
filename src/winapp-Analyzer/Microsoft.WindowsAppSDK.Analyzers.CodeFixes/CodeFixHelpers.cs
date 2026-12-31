// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Microsoft.WindowsAppSDK.Analyzers.CodeFixes;

internal static class CodeFixHelpers
{
    public const string DispatchingNamespace = "Microsoft.UI.Dispatching";
    public const string DispatcherQueuePriorityTypeName = "DispatcherQueuePriority";
    public const string DispatcherQueuePriorityMetadataName = DispatchingNamespace + "." + DispatcherQueuePriorityTypeName;

    public static bool TryGetValidatedTargetPriority(
        IOperation operation,
        SemanticModel semanticModel,
        int position,
        out string? priorityName)
    {
        priorityName = null;
        while (operation is IConversionOperation { IsImplicit: true } conv)
        {
            operation = conv.Operand;
        }

        if (operation is not IFieldReferenceOperation fieldOp
            || !fieldOp.Field.IsStatic
            || !fieldOp.Field.HasConstantValue
            || !HasMetadataName(fieldOp.Field.ContainingType, "Windows.UI.Core", "CoreDispatcherPriority"))
        {
            return false;
        }

        var name = fieldOp.Field.Name;
        if (!IsSupportedPriorityName(name))
        {
            return false;
        }

        var targetEnumType = semanticModel.Compilation.GetTypeByMetadataName(DispatcherQueuePriorityMetadataName);
        if (targetEnumType is null || !HasAccessibleStaticField(semanticModel, position, targetEnumType, name))
        {
            return false;
        }

        priorityName = name;
        return true;
    }

    public static bool IsSupportedPriorityName(string name) =>
        string.Equals(name, "Low", StringComparison.Ordinal)
        || string.Equals(name, "Normal", StringComparison.Ordinal)
        || string.Equals(name, "High", StringComparison.Ordinal);

    public static bool HasAccessibleStaticField(
        SemanticModel semanticModel,
        int position,
        INamedTypeSymbol enumType,
        string fieldName)
    {
        foreach (var member in enumType.GetMembers(fieldName))
        {
            if (member is IFieldSymbol { IsStatic: true, HasConstantValue: true } field
                && semanticModel.IsAccessible(position, field))
            {
                return true;
            }
        }

        return false;
    }

    public static ExpressionSyntax BuildPriorityTypeExpression(
        ExpressionSyntax originalTypeExpression,
        SemanticModel semanticModel,
        int position,
        out bool needsUsing)
    {
        needsUsing = false;

        if (originalTypeExpression is not IdentifierNameSyntax)
        {
            NormalizeName(originalTypeExpression.ToString(), out var hasGlobal);
            var useGlobal = hasGlobal || NeedsGlobalQualification(semanticModel, position, "Microsoft");
            return SyntaxFactory.ParseName(
                useGlobal ? "global::" + DispatcherQueuePriorityMetadataName : DispatcherQueuePriorityMetadataName);
        }

        if (CanUseUnqualifiedType(
            semanticModel,
            position,
            DispatchingNamespace,
            DispatcherQueuePriorityTypeName,
            out needsUsing))
        {
            return SyntaxFactory.IdentifierName(DispatcherQueuePriorityTypeName);
        }

        var fallbackGlobal = NeedsGlobalQualification(semanticModel, position, "Microsoft");
        return SyntaxFactory.ParseName(
            fallbackGlobal ? "global::" + DispatcherQueuePriorityMetadataName : DispatcherQueuePriorityMetadataName);
    }

    private static bool NeedsGlobalQualification(SemanticModel semanticModel, int position, string rootNamespace)
    {
        var symbols = semanticModel.LookupSymbols(position, name: rootNamespace);
        return !(symbols.Length == 1
            && symbols[0] is INamespaceSymbol ns
            && ns.ContainingNamespace is { IsGlobalNamespace: true });
    }

    public static bool IsInsideNameOf(IOperation operation)
    {
        for (var current = operation.Parent; current is not null; current = current.Parent)
        {
            if (current is INameOfOperation)
            {
                return true;
            }
        }

        return false;
    }

    public static bool HasMetadataName(ITypeSymbol? type, string expectedNamespace, string expectedTypeName) =>
        type is INamedTypeSymbol named
        && named.Arity == 0
        && named.ContainingType is null
        && string.Equals(named.Name, expectedTypeName, StringComparison.Ordinal)
        && string.Equals(named.ContainingNamespace?.ToDisplayString(), expectedNamespace, StringComparison.Ordinal);

    public static bool CanUseUnqualifiedType(
        SemanticModel semanticModel,
        int position,
        string expectedNamespace,
        string expectedTypeName,
        out bool needsUsingDirective)
    {
        // Fall back to a qualified name whenever conditional directives guard the using section
        // (e.g. `#if DEBUG` / `#if WINDOWS`), even if the namespace is in scope for the active
        // configuration — otherwise applying the fix in Debug can emit a name that fails in Release.
        if (semanticModel.SyntaxTree.GetRoot() is CompilationUnitSyntax compilationUnit
            && HasConditionalDirectivesInUsingArea(compilationUnit))
        {
            needsUsingDirective = false;
            return false;
        }

        var existingSymbols = semanticModel.LookupSymbols(position, name: expectedTypeName);
        if (existingSymbols.Length == 1
            && existingSymbols[0] is INamedTypeSymbol existingType
            && HasMetadataName(existingType, expectedNamespace, expectedTypeName))
        {
            needsUsingDirective = false;
            return HasUnconditionalImport(semanticModel, position, expectedNamespace, expectedTypeName);
        }

        if (existingSymbols.Length > 0)
        {
            // Shadowed by a local, member, or different type with the same name.
            needsUsingDirective = false;
            return false;
        }

        // Check whether adding `using <expectedNamespace>;` at file scope would still be
        // unambiguous at this position (i.e. no enclosing namespace declares a same-named type).
        var enclosingSymbol = semanticModel.GetEnclosingSymbol(position);
        for (var ns = enclosingSymbol?.ContainingNamespace; ns is not null && !ns.IsGlobalNamespace; ns = ns.ContainingNamespace)
        {
            if (!ns.GetTypeMembers(expectedTypeName).IsEmpty)
            {
                needsUsingDirective = false;
                return false;
            }
        }

        if (WouldUsingCauseAmbiguity(semanticModel, position, expectedNamespace))
        {
            needsUsingDirective = false;
            return false;
        }

        needsUsingDirective = true;
        return true;
    }

    public static SyntaxNode EnsureUsingDirective(SyntaxNode root, string namespaceName)
    {
        if (root is not CompilationUnitSyntax compilationUnit
            || HasPlainUsingDirective(compilationUnit.Usings, namespaceName))
        {
            return root;
        }

        var newline = DetectNewLine(compilationUnit);
        var updatedUsings = compilationUnit.Usings;
        var newUsing = SyntaxFactory.UsingDirective(SyntaxFactory.ParseName(namespaceName))
            .WithUsingKeyword(SyntaxFactory.Token(SyntaxKind.UsingKeyword).WithTrailingTrivia(SyntaxFactory.Space))
            .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken).WithTrailingTrivia(SyntaxFactory.EndOfLine(newline)));

        if (updatedUsings.Count == 0)
        {
            if (compilationUnit.Externs.Count == 0)
            {
                // Preserve file-header trivia (copyright headers, #nullable, #pragma) before any XML
                // doc comment or region directive by moving only that prefix onto the new using.
                var firstToken = compilationUnit.GetFirstToken(includeZeroWidth: true);
                if (firstToken.HasLeadingTrivia)
                {
                    SplitLeadingTrivia(
                        firstToken.LeadingTrivia,
                        stopAtDocComments: true,
                        out var headerTrivia,
                        out var remainingTrivia);

                    if (headerTrivia.Count > 0)
                    {
                        newUsing = newUsing.WithLeadingTrivia(headerTrivia);
                        compilationUnit = compilationUnit.ReplaceToken(
                            firstToken,
                            firstToken.WithLeadingTrivia(remainingTrivia));
                    }
                }
            }

            newUsing = newUsing.WithTrailingTrivia(
                SyntaxFactory.EndOfLine(newline),
                SyntaxFactory.EndOfLine(newline));
            updatedUsings = updatedUsings.Add(newUsing);
        }
        else
        {
            var insertIndex = FindUsingInsertIndex(updatedUsings, namespaceName);
            if (insertIndex == 0 && updatedUsings[0].HasLeadingTrivia)
            {
                SplitLeadingTrivia(
                    updatedUsings[0].GetLeadingTrivia(),
                    stopAtDocComments: false,
                    out var headerTrivia,
                    out var remainingTrivia);

                if (headerTrivia.Count > 0)
                {
                    newUsing = newUsing.WithLeadingTrivia(headerTrivia);
                    updatedUsings = updatedUsings.Replace(
                        updatedUsings[0],
                        updatedUsings[0].WithLeadingTrivia(remainingTrivia));
                }
            }

            updatedUsings = updatedUsings.Insert(insertIndex, newUsing);
        }

        return compilationUnit.WithUsings(updatedUsings);
    }

    public static bool HasPlainUsingDirective(SyntaxList<UsingDirectiveSyntax> usings, string namespaceName)
    {
        foreach (var u in usings)
        {
            if (u.Alias is null
                && u.StaticKeyword.IsKind(SyntaxKind.None)
                && u.Name is not null
                && string.Equals(NormalizeName(u.Name.ToString()), namespaceName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static string NormalizeName(string name) => NormalizeName(name, out _);

    public static string NormalizeName(string name, out bool hasGlobalAlias)
    {
        var trimmed = name.Replace(" ", string.Empty);
        if (trimmed.StartsWith("global::", StringComparison.Ordinal))
        {
            hasGlobalAlias = true;
            return trimmed.Substring("global::".Length);
        }

        hasGlobalAlias = false;
        return trimmed;
    }

    public static string DetectNewLine(SyntaxNode root)
    {
        foreach (var trivia in root.DescendantTrivia())
        {
            if (trivia.IsKind(SyntaxKind.EndOfLineTrivia))
            {
                return trivia.ToFullString();
            }
        }

        // Files whose only line break sits inside structured trivia (e.g., a leading `///` doc
        // comment on a one-line declaration) have no top-level EndOfLineTrivia.
        var fullText = root.ToFullString();
        var lfIndex = fullText.IndexOf('\n');
        if (lfIndex >= 0)
        {
            return lfIndex > 0 && fullText[lfIndex - 1] == '\r' ? "\r\n" : "\n";
        }

        return "\r\n";
    }

    private static bool HasUnconditionalImport(
        SemanticModel semanticModel,
        int position,
        string expectedNamespace,
        string expectedTypeName)
    {
        var enclosingSymbol = semanticModel.GetEnclosingSymbol(position);
        for (var ns = enclosingSymbol?.ContainingNamespace; ns is not null && !ns.IsGlobalNamespace; ns = ns.ContainingNamespace)
        {
            if (string.Equals(ns.ToDisplayString(), expectedNamespace, StringComparison.Ordinal))
            {
                return true;
            }
        }

        foreach (var scope in semanticModel.GetImportScopes(position))
        {
            foreach (var import in scope.Imports)
            {
                if (import.NamespaceOrType is INamespaceSymbol importedNs
                    && string.Equals(importedNs.ToDisplayString(), expectedNamespace, StringComparison.Ordinal))
                {
                    if (import.DeclaringSyntaxReference is null)
                    {
                        return true;
                    }

                    var syntax = import.DeclaringSyntaxReference.GetSyntax();
                    if (!IsInsideConditionalDirective(syntax))
                    {
                        return true;
                    }
                }
            }

            foreach (var alias in scope.Aliases)
            {
                if (string.Equals(alias.Name, expectedTypeName, StringComparison.Ordinal)
                    && alias.Target is INamedTypeSymbol targetType
                    && HasMetadataName(targetType, expectedNamespace, expectedTypeName))
                {
                    if (alias.DeclaringSyntaxReferences.IsEmpty)
                    {
                        return true;
                    }

                    foreach (var syntaxRef in alias.DeclaringSyntaxReferences)
                    {
                        if (!IsInsideConditionalDirective(syntaxRef.GetSyntax()))
                        {
                            return true;
                        }
                    }
                }
            }
        }

        return false;
    }

    private static bool IsInsideConditionalDirective(SyntaxNode node)
    {
        var root = node.SyntaxTree.GetRoot();
        if (!root.ContainsDirectives)
        {
            return false;
        }

        var depth = 0;
        var targetStart = node.SpanStart;
        for (var directive = root.GetFirstDirective(); directive is not null; directive = directive.GetNextDirective())
        {
            if (directive.SpanStart >= targetStart)
            {
                break;
            }

            switch (directive.Kind())
            {
                case SyntaxKind.IfDirectiveTrivia:
                    depth++;
                    break;
                case SyntaxKind.EndIfDirectiveTrivia:
                    if (depth > 0)
                    {
                        depth--;
                    }

                    break;
            }
        }

        return depth > 0;
    }

    private static bool HasConditionalDirectivesInUsingArea(CompilationUnitSyntax compilationUnit)
    {
        if (compilationUnit.Usings.Count == 0)
        {
            var firstToken = compilationUnit.GetFirstToken(includeZeroWidth: true);
            return HasConditionalCompilationDirective(firstToken.LeadingTrivia, includeIf: true);
        }

        foreach (var u in compilationUnit.Usings)
        {
            if (u.ContainsDirectives && HasConditionalCompilationDirective(u.DescendantTrivia(), includeIf: true))
            {
                return true;
            }
        }

        var nextToken = compilationUnit.Usings[compilationUnit.Usings.Count - 1]
            .GetLastToken()
            .GetNextToken(includeZeroWidth: true);
        return nextToken.HasLeadingTrivia
            && HasConditionalCompilationDirective(nextToken.LeadingTrivia, includeIf: false);
    }

    private static bool HasConditionalCompilationDirective(IEnumerable<SyntaxTrivia> triviaList, bool includeIf)
    {
        foreach (var trivia in triviaList)
        {
            var kind = trivia.Kind();
            if ((includeIf && kind == SyntaxKind.IfDirectiveTrivia)
                || kind is SyntaxKind.ElifDirectiveTrivia
                    or SyntaxKind.ElseDirectiveTrivia
                    or SyntaxKind.EndIfDirectiveTrivia)
            {
                return true;
            }
        }

        return false;
    }

    private static bool WouldUsingCauseAmbiguity(
        SemanticModel semanticModel,
        int position,
        string targetNamespaceName)
    {
        var targetType = semanticModel.Compilation.GetTypeByMetadataName(DispatcherQueuePriorityMetadataName);
        var targetNs = targetType?.ContainingNamespace;
        if (targetNs is null
            || !string.Equals(targetNs.ToDisplayString(), targetNamespaceName, StringComparison.Ordinal))
        {
            return false;
        }

        var targetTypeNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in targetNs.GetTypeMembers())
        {
            if (member.DeclaredAccessibility == Accessibility.Public)
            {
                targetTypeNames.Add(member.Name);
            }
        }

        if (targetTypeNames.Count == 0)
        {
            return false;
        }

        var collidingNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scope in semanticModel.GetImportScopes(position))
        {
            foreach (var import in scope.Imports)
            {
                if (import.NamespaceOrType is INamespaceSymbol importedNs
                    && !SymbolEqualityComparer.Default.Equals(importedNs, targetNs))
                {
                    foreach (var name in targetTypeNames)
                    {
                        if (!importedNs.GetTypeMembers(name).IsEmpty)
                        {
                            collidingNames.Add(name);
                        }
                    }
                }
            }
        }

        if (collidingNames.Count == 0)
        {
            return false;
        }

        var root = semanticModel.SyntaxTree.GetRoot();
        foreach (var token in root.DescendantTokens())
        {
            if (token.IsKind(SyntaxKind.IdentifierToken) && collidingNames.Contains(token.ValueText))
            {
                return true;
            }
        }

        return false;
    }

    private static void SplitLeadingTrivia(
        SyntaxTriviaList triviaList,
        bool stopAtDocComments,
        out SyntaxTriviaList headerTrivia,
        out SyntaxTriviaList remainingTrivia)
    {
        var splitIndex = triviaList.Count;
        for (var i = 0; i < triviaList.Count; i++)
        {
            var kind = triviaList[i].Kind();
            if (kind is SyntaxKind.RegionDirectiveTrivia or SyntaxKind.EndRegionDirectiveTrivia
                || (stopAtDocComments
                    && kind is SyntaxKind.SingleLineDocumentationCommentTrivia
                        or SyntaxKind.MultiLineDocumentationCommentTrivia))
            {
                splitIndex = i;
                break;
            }
        }

        if (splitIndex == 0)
        {
            headerTrivia = SyntaxTriviaList.Empty;
            remainingTrivia = triviaList;
            return;
        }

        if (splitIndex == triviaList.Count)
        {
            headerTrivia = triviaList;
            remainingTrivia = SyntaxTriviaList.Empty;
            return;
        }

        headerTrivia = SyntaxFactory.TriviaList(triviaList.Take(splitIndex));
        remainingTrivia = SyntaxFactory.TriviaList(triviaList.Skip(splitIndex));
    }

    private static int FindUsingInsertIndex(SyntaxList<UsingDirectiveSyntax> usings, string namespaceName)
    {
        for (var i = 0; i < usings.Count; i++)
        {
            var u = usings[i];
            if (!u.GlobalKeyword.IsKind(SyntaxKind.None))
            {
                continue;
            }

            if (u.Alias is not null || !u.StaticKeyword.IsKind(SyntaxKind.None))
            {
                return i;
            }

            var existingName = u.Name is null ? string.Empty : NormalizeName(u.Name.ToString());
            if (string.Compare(namespaceName, existingName, StringComparison.Ordinal) < 0)
            {
                return i;
            }
        }

        return usings.Count;
    }
}

/// <summary>
/// Reusable per-document batch <see cref="FixAllProvider"/> built on Roslyn's
/// <see cref="DocumentBasedFixAllProvider"/> that:
/// <list type="bullet">
///   <item>Applies all eligible edits in a document in one pass so multiple fixes can safely
///   share file-level changes (such as adding a <c>using</c> directive once or deduplicating
///   <c>using</c> directives).</item>
///   <item>Handles <c>dotnet format</c> passing a <c>null</c>
///   <see cref="FixAllContext.CodeActionEquivalenceKey"/> when the first diagnostic of a
///   partially-fixable diagnostic ID is non-fixable.</item>
/// </list>
/// </summary>
internal sealed class DocumentBatchFixAllProvider : DocumentBasedFixAllProvider
{
    private readonly string _title;
    private readonly string _equivalenceKey;
    private readonly Func<Document, ImmutableArray<Diagnostic>, CancellationToken, Task<Document>> _fixDocumentAsync;

    public DocumentBatchFixAllProvider(
        string title,
        string equivalenceKey,
        Func<Document, ImmutableArray<Diagnostic>, CancellationToken, Task<Document>> fixDocumentAsync)
    {
        _title = title;
        _equivalenceKey = equivalenceKey;
        _fixDocumentAsync = fixDocumentAsync;
    }

    protected override string GetFixAllTitle(FixAllContext fixAllContext) => _title;

    protected override async Task<Document?> FixAllAsync(
        FixAllContext fixAllContext,
        Document document,
        ImmutableArray<Diagnostic> diagnostics)
    {
        if (diagnostics.IsDefaultOrEmpty)
        {
            return null;
        }

        if (fixAllContext.CodeActionEquivalenceKey is not null
            && !string.Equals(fixAllContext.CodeActionEquivalenceKey, _equivalenceKey, StringComparison.Ordinal))
        {
            return null;
        }

        var fixedDocument = await _fixDocumentAsync(document, diagnostics, fixAllContext.CancellationToken)
            .ConfigureAwait(false);
        return ReferenceEquals(fixedDocument, document) ? null : fixedDocument;
    }
}

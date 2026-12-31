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
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Microsoft.WindowsAppSDK.Analyzers.CodeFixes;

/// <summary>
/// Code fix for <see cref="DiagnosticIds.CoreDispatcher"/> (WUI0003) that replaces:
/// <list type="bullet">
///   <item><c>Dispatcher.HasThreadAccess</c> → <c>DispatcherQueue.HasThreadAccess</c></item>
///   <item>Unawaited <c>Dispatcher.RunAsync(CoreDispatcherPriority.{Normal,Low,High}, callback)</c>
///   → <c>DispatcherQueue.TryEnqueue(...)</c></item>
/// </list>
/// when both properties and target members resolve semantically to the WinUI 3 APIs with
/// no name shadowing.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(DispatcherCodeFixProvider))]
[Shared]
public sealed class DispatcherCodeFixProvider : CodeFixProvider
{
    internal const string CodeFixTitle = "Use DispatcherQueue";
    internal const string RunAsyncCodeFixTitle = "Use DispatcherQueue.TryEnqueue";
    internal const string EquivalenceKey = nameof(DispatcherCodeFixProvider) + ".UseDispatcherQueue";

    private readonly FixAllProvider _fixAllProvider;

    public DispatcherCodeFixProvider()
    {
        _fixAllProvider = new DocumentBatchFixAllProvider(
            CodeFixTitle,
            EquivalenceKey,
            FixDocumentAsync);
    }

    public override ImmutableArray<string> FixableDiagnosticIds =>
        ImmutableArray.Create(DiagnosticIds.CoreDispatcher);

    public override FixAllProvider GetFixAllProvider() => _fixAllProvider;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        var semanticModel = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (semanticModel is null)
        {
            return;
        }

        foreach (var diagnostic in context.Diagnostics)
        {
            if (!string.Equals(diagnostic.Id, DiagnosticIds.CoreDispatcher, StringComparison.Ordinal))
            {
                continue;
            }

            var plan = TryPlanFix(root, semanticModel, diagnostic.Location.SourceSpan, context.CancellationToken);
            if (plan is null)
            {
                continue;
            }

            context.RegisterCodeFix(
                CodeAction.Create(
                    title: plan.Title,
                    createChangedDocument: ct => ApplyPlansAsync(context.Document, new[] { plan }, ct),
                    equivalenceKey: EquivalenceKey),
                diagnostic);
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

        var semanticModel = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (semanticModel is null)
        {
            return document;
        }

        var plans = new List<DispatcherFixPlan>();
        var seenTargets = new HashSet<SyntaxNode>();

        foreach (var diagnostic in diagnostics)
        {
            if (!string.Equals(diagnostic.Id, DiagnosticIds.CoreDispatcher, StringComparison.Ordinal))
            {
                continue;
            }

            var plan = TryPlanFix(root, semanticModel, diagnostic.Location.SourceSpan, cancellationToken);
            if (plan is not null && seenTargets.Add(plan.PrimaryNode))
            {
                plans.Add(plan);
            }
        }

        if (plans.Count == 0)
        {
            return document;
        }

        return await ApplyPlansAsync(document, plans, cancellationToken).ConfigureAwait(false);
    }

    private static DispatcherFixPlan? TryPlanFix(
        SyntaxNode root,
        SemanticModel semanticModel,
        TextSpan diagnosticSpan,
        CancellationToken cancellationToken)
    {
        var targetNode = root.FindNode(diagnosticSpan, getInnermostNodeForTie: true);
        if (targetNode.Parent is not MemberAccessExpressionSyntax outerMemberAccess
            || !outerMemberAccess.IsKind(SyntaxKind.SimpleMemberAccessExpression)
            || outerMemberAccess.Expression != targetNode
            || outerMemberAccess.Name is not IdentifierNameSyntax memberName)
        {
            return null;
        }

        var nameText = memberName.Identifier.ValueText;
        if (!string.Equals(nameText, "HasThreadAccess", StringComparison.Ordinal)
            && !string.Equals(nameText, "RunAsync", StringComparison.Ordinal))
        {
            return null;
        }

        if (!TryVerifyDispatcherAndQueue(
            targetNode,
            semanticModel,
            cancellationToken,
            out var dispatcherIdentifier,
            out var queuePropertyType))
        {
            return null;
        }

        if (string.Equals(nameText, "HasThreadAccess", StringComparison.Ordinal))
        {
            return TryPlanHasThreadAccessFix(
                outerMemberAccess,
                dispatcherIdentifier!,
                queuePropertyType!,
                semanticModel,
                cancellationToken);
        }

        return TryPlanRunAsyncFix(
            outerMemberAccess,
            dispatcherIdentifier!,
            queuePropertyType!,
            semanticModel,
            cancellationToken);
    }

    private static bool TryVerifyDispatcherAndQueue(
        SyntaxNode targetNode,
        SemanticModel semanticModel,
        CancellationToken cancellationToken,
        out IdentifierNameSyntax? dispatcherIdentifier,
        out ITypeSymbol? queuePropertyType)
    {
        dispatcherIdentifier = null;
        queuePropertyType = null;

        bool isQualified;
        switch (targetNode)
        {
            case IdentifierNameSyntax id:
                dispatcherIdentifier = id;
                isQualified = false;
                break;

            case MemberAccessExpressionSyntax ma
                when ma.IsKind(SyntaxKind.SimpleMemberAccessExpression)
                && ma.Name is IdentifierNameSyntax id:
                dispatcherIdentifier = id;
                isQualified = true;
                break;

            case MemberBindingExpressionSyntax mb
                when mb.Name is IdentifierNameSyntax id:
                dispatcherIdentifier = id;
                isQualified = true;
                break;

            default:
                return false;
        }

        if (!string.Equals(dispatcherIdentifier.Identifier.ValueText, "Dispatcher", StringComparison.Ordinal))
        {
            return false;
        }

        // Semantic verification: only fix real instance property accesses on WinUI 3
        // DependencyObject / Window (skips unresolved loose source, nameof(...), and custom types).
        if (semanticModel.GetOperation(targetNode, cancellationToken) is not IPropertyReferenceOperation dispatcherOp
            || dispatcherOp.Instance is null)
        {
            return false;
        }

        var dispatcherProp = dispatcherOp.Property;
        if (dispatcherProp.IsStatic
            || !string.Equals(dispatcherProp.Name, "Dispatcher", StringComparison.Ordinal)
            || !CodeFixHelpers.HasMetadataName(dispatcherProp.Type, "Windows.UI.Core", "CoreDispatcher")
            || (!CodeFixHelpers.HasMetadataName(dispatcherProp.ContainingType, "Microsoft.UI.Xaml", "DependencyObject")
                && !CodeFixHelpers.HasMetadataName(dispatcherProp.ContainingType, "Microsoft.UI.Xaml", "Window")))
        {
            return false;
        }

        // Confirm DispatcherQueue resolves cleanly at this exact site with no shadowing.
        ImmutableArray<ISymbol> queueCandidates;
        if (isQualified)
        {
            var receiverType = dispatcherOp.Instance.Type;
            if (receiverType is null)
            {
                return false;
            }

            queueCandidates = semanticModel.LookupSymbols(
                targetNode.SpanStart,
                container: receiverType,
                name: "DispatcherQueue");
        }
        else
        {
            queueCandidates = semanticModel.LookupSymbols(
                targetNode.SpanStart,
                name: "DispatcherQueue");
        }

        if (queueCandidates.Length != 1
            || queueCandidates[0] is not IPropertySymbol queueProp
            || queueProp.IsStatic
            || queueProp.GetMethod is null
            || !semanticModel.IsAccessible(targetNode.SpanStart, queueProp.GetMethod)
            || !SymbolEqualityComparer.Default.Equals(queueProp.ContainingType, dispatcherProp.ContainingType)
            || !CodeFixHelpers.HasMetadataName(queueProp.Type, CodeFixHelpers.DispatchingNamespace, "DispatcherQueue"))
        {
            return false;
        }

        queuePropertyType = queueProp.Type;
        return true;
    }

    private static DispatcherFixPlan? TryPlanHasThreadAccessFix(
        MemberAccessExpressionSyntax outerMemberAccess,
        IdentifierNameSyntax dispatcherIdentifier,
        ITypeSymbol queuePropertyType,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        if (semanticModel.GetOperation(outerMemberAccess, cancellationToken) is not IPropertyReferenceOperation hasThreadAccessOp
            || hasThreadAccessOp.Property.IsStatic
            || !string.Equals(hasThreadAccessOp.Property.Name, "HasThreadAccess", StringComparison.Ordinal)
            || hasThreadAccessOp.Property.Type.SpecialType != SpecialType.System_Boolean
            || CodeFixHelpers.IsInsideNameOf(hasThreadAccessOp))
        {
            return null;
        }

        var replacementMemberCandidates = semanticModel.LookupSymbols(
            outerMemberAccess.SpanStart,
            container: queuePropertyType,
            name: "HasThreadAccess");

        if (replacementMemberCandidates.Length != 1
            || replacementMemberCandidates[0] is not IPropertySymbol replacementHasThreadAccess
            || replacementHasThreadAccess.IsStatic
            || replacementHasThreadAccess.GetMethod is null
            || !semanticModel.IsAccessible(outerMemberAccess.SpanStart, replacementHasThreadAccess.GetMethod)
            || replacementHasThreadAccess.Type.SpecialType != SpecialType.System_Boolean)
        {
            return null;
        }

        return DispatcherFixPlan.ForHasThreadAccess(dispatcherIdentifier);
    }

    private static DispatcherFixPlan? TryPlanRunAsyncFix(
        MemberAccessExpressionSyntax outerMemberAccess,
        IdentifierNameSyntax dispatcherIdentifier,
        ITypeSymbol queuePropertyType,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        if (outerMemberAccess.Parent is not InvocationExpressionSyntax invocation
            || invocation.Expression != outerMemberAccess)
        {
            return null;
        }

        if (semanticModel.GetOperation(invocation, cancellationToken) is not IInvocationOperation invocationOp
            || CodeFixHelpers.IsInsideNameOf(invocationOp))
        {
            return null;
        }

        var targetMethod = invocationOp.TargetMethod;
        if (targetMethod.IsStatic
            || !string.Equals(targetMethod.Name, "RunAsync", StringComparison.Ordinal)
            || !CodeFixHelpers.HasMetadataName(targetMethod.ContainingType, "Windows.UI.Core", "CoreDispatcher")
            || targetMethod.Parameters.Length != 2
            || !CodeFixHelpers.HasMetadataName(targetMethod.Parameters[0].Type, "Windows.UI.Core", "CoreDispatcherPriority")
            || !CodeFixHelpers.HasMetadataName(targetMethod.Parameters[1].Type, "Windows.UI.Core", "DispatchedHandler"))
        {
            return null;
        }

        // Only rewrite calls whose IAsyncAction return value is unused (statement expression,
        // discard assignment `_ = ...;`, or void-returning arrow/lambda). Awaited or captured
        // calls cannot be replaced mechanically because TryEnqueue returns bool.
        if (!TryGetUnusedResultContext(
            invocation,
            semanticModel,
            cancellationToken,
            out var discardAssignment,
            out var expressionLambda))
        {
            return null;
        }

        if (invocation.ContainsDirectives || invocation.ArgumentList.Arguments.Count != 2)
        {
            return null;
        }

        IArgumentOperation? priorityArgOp = null;
        IArgumentOperation? callbackArgOp = null;
        foreach (var arg in invocationOp.Arguments)
        {
            if (arg.Parameter is null)
            {
                continue;
            }

            if (arg.Parameter.Ordinal == 0)
            {
                priorityArgOp = arg;
            }
            else if (arg.Parameter.Ordinal == 1)
            {
                callbackArgOp = arg;
            }
        }

        if (priorityArgOp?.Syntax is not ArgumentSyntax priorityArgSyntax
            || callbackArgOp?.Syntax is not ArgumentSyntax callbackArgSyntax)
        {
            return null;
        }

        // Priority must be an explicit CoreDispatcherPriority.{Normal,Low,High} field.
        // Skip Idle (no DispatcherQueuePriority equivalent) and dynamic expressions.
        if (!CodeFixHelpers.TryGetValidatedTargetPriority(
            priorityArgOp.Value,
            semanticModel,
            invocation.SpanStart,
            out var priorityName))
        {
            return null;
        }

        // Callback must be convertible to DispatcherQueueHandler (lambda, anonymous method,
        // parameterless void method group, or `new DispatchedHandler(...)` / cast wrapping one).
        if (!TryExtractCompatibleCallbackExpression(callbackArgOp.Value, out var callbackExpression, out var callbackTriviaSource))
        {
            return null;
        }

        if (priorityArgSyntax.NameColon is not null && HasCommentTrivia(priorityArgSyntax.NameColon)
            || callbackArgSyntax.NameColon is not null && HasCommentTrivia(callbackArgSyntax.NameColon))
        {
            return null;
        }

        var originalArgs = invocation.ArgumentList.Arguments;
        var argsReordered = originalArgs[0] != priorityArgSyntax;
        var originalComma = originalArgs.SeparatorCount > 0 ? originalArgs.GetSeparator(0) : default;

        if (argsReordered && HasCommentTrivia(originalComma))
        {
            return null;
        }

        // For Normal priority without comments on the priority argument or comma separator, prefer
        // the idiomatic 1-arg TryEnqueue(callback) overload. For Low/High (or Normal with
        // comments), use the 2-arg TryEnqueue(DispatcherQueuePriority, callback) overload.
        var useOneArgOverload = string.Equals(priorityName, "Normal", StringComparison.Ordinal)
            && !HasCommentTrivia(priorityArgSyntax)
            && !HasCommentTrivia(originalComma);

        if (useOneArgOverload)
        {
            if (!HasTryEnqueueOverload(semanticModel, invocation.SpanStart, queuePropertyType, includePriority: false))
            {
                return null;
            }

            return DispatcherFixPlan.ForRunAsync(
                invocation,
                dispatcherIdentifier,
                (IdentifierNameSyntax)outerMemberAccess.Name,
                discardAssignment,
                expressionLambda,
                priorityExpression: null,
                callbackExpression: callbackExpression!,
                callbackTriviaSource: callbackTriviaSource!,
                originalComma: default,
                argsReordered: false,
                needsDispatchingUsing: false);
        }

        if (!HasTryEnqueueOverload(semanticModel, invocation.SpanStart, queuePropertyType, includePriority: true))
        {
            return null;
        }

        var originalPriorityTypeExpr = priorityArgSyntax.Expression is MemberAccessExpressionSyntax priorityMemberAccess
            ? priorityMemberAccess.Expression
            : priorityArgSyntax.Expression;
        var priorityTypeExpr = CodeFixHelpers.BuildPriorityTypeExpression(
            originalPriorityTypeExpr,
            semanticModel,
            invocation.SpanStart,
            out var needsUsing);

        var priorityAccess = SyntaxFactory.MemberAccessExpression(
            SyntaxKind.SimpleMemberAccessExpression,
            priorityTypeExpr,
            SyntaxFactory.IdentifierName(priorityName!))
            .WithTriviaFrom(priorityArgSyntax.Expression);

        return DispatcherFixPlan.ForRunAsync(
            invocation,
            dispatcherIdentifier,
            (IdentifierNameSyntax)outerMemberAccess.Name,
            discardAssignment,
            expressionLambda,
            priorityExpression: priorityAccess,
            callbackExpression: callbackExpression!,
            callbackTriviaSource: callbackTriviaSource!,
            originalComma: originalComma,
            argsReordered: argsReordered,
            needsDispatchingUsing: needsUsing);
    }

    private static bool TryGetUnusedResultContext(
        InvocationExpressionSyntax invocation,
        SemanticModel semanticModel,
        CancellationToken cancellationToken,
        out AssignmentExpressionSyntax? discardAssignment,
        out LambdaExpressionSyntax? expressionLambda)
    {
        discardAssignment = null;
        expressionLambda = null;

        ExpressionSyntax outerExpr = invocation;
        while (outerExpr.Parent is ConditionalAccessExpressionSyntax conditional
            && conditional.WhenNotNull == outerExpr)
        {
            outerExpr = conditional;
        }

        switch (outerExpr.Parent)
        {
            case ExpressionStatementSyntax:
                return true;

            case AssignmentExpressionSyntax assign
                when assign.IsKind(SyntaxKind.SimpleAssignmentExpression)
                && assign.Right == outerExpr
                && assign.Parent is ExpressionStatementSyntax
                && semanticModel.GetOperation(assign, cancellationToken) is ISimpleAssignmentOperation
                {
                    Target: IDiscardOperation
                }:
                discardAssignment = assign;
                return true;

            case ArrowExpressionClauseSyntax arrow
                when arrow.Parent is MethodDeclarationSyntax or LocalFunctionStatementSyntax
                && semanticModel.GetDeclaredSymbol(arrow.Parent, cancellationToken) is IMethodSymbol
                {
                    ReturnsVoid: true
                }:
                return true;

            case LambdaExpressionSyntax lambda
                when lambda.ExpressionBody == outerExpr
                && semanticModel.GetOperation(lambda, cancellationToken) is IAnonymousFunctionOperation
                {
                    Symbol.ReturnsVoid: true
                }
                && !IsInsideExpressionTree(lambda, semanticModel, cancellationToken):
                // Statement-body the lambda so changing the expression's type from IAsyncAction
                // to bool cannot silently switch overload resolution from Action to Func<bool>.
                // Skip expression trees (Expression<TDelegate>), which disallow statement bodies (CS0834).
                expressionLambda = lambda;
                return true;

            default:
                return false;
        }
    }

    private static bool IsInsideExpressionTree(
        LambdaExpressionSyntax lambda,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        for (SyntaxNode? current = lambda; current is not null; current = current.Parent)
        {
            if (current is LambdaExpressionSyntax ancestorLambda
                && semanticModel.GetTypeInfo(ancestorLambda, cancellationToken).ConvertedType?.TypeKind != TypeKind.Delegate)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryExtractCompatibleCallbackExpression(
        IOperation operation,
        out ExpressionSyntax? callbackExpression,
        out ExpressionSyntax? callbackTriviaSource)
    {
        callbackExpression = null;
        callbackTriviaSource = null;
        while (operation is IConversionOperation { IsImplicit: true } conv)
        {
            operation = conv.Operand;
        }

        if (operation is not IDelegateCreationOperation delegateCreation)
        {
            return false;
        }

        var target = delegateCreation.Target;
        if (target is not IAnonymousFunctionOperation && target is not IMethodReferenceOperation)
        {
            return false;
        }

        if (delegateCreation.Syntax is not ExpressionSyntax outerSyntax)
        {
            return false;
        }

        SyntaxNode unwrapped = outerSyntax;
        while (unwrapped is ParenthesizedExpressionSyntax outerParen)
        {
            unwrapped = outerParen.Expression;
        }

        // Unwrap `new DispatchedHandler(inner)`, `new(inner)`, and `(DispatchedHandler)inner`
        // so the callback binds to DispatcherQueueHandler instead of causing CS1503.
        // Leave commented wrappers unchanged rather than deleting user-written comments.
        if (unwrapped is ObjectCreationExpressionSyntax creation
            && creation.ArgumentList is { Arguments.Count: 1 })
        {
            var inner = creation.ArgumentList.Arguments[0].Expression;
            if (HasCommentsOutsideInnerExpression(outerSyntax, inner))
            {
                return false;
            }

            callbackExpression = inner;
            callbackTriviaSource = outerSyntax;
            return true;
        }

        if (unwrapped is ImplicitObjectCreationExpressionSyntax implicitCreation
            && implicitCreation.ArgumentList is { Arguments.Count: 1 })
        {
            var inner = implicitCreation.ArgumentList.Arguments[0].Expression;
            if (HasCommentsOutsideInnerExpression(outerSyntax, inner))
            {
                return false;
            }

            callbackExpression = inner;
            callbackTriviaSource = outerSyntax;
            return true;
        }

        if (unwrapped is CastExpressionSyntax cast)
        {
            var inner = cast.Expression;
            while (inner is ParenthesizedExpressionSyntax paren)
            {
                inner = paren.Expression;
            }

            if (HasCommentsOutsideInnerExpression(outerSyntax, inner))
            {
                return false;
            }

            callbackExpression = inner;
            callbackTriviaSource = outerSyntax;
            return true;
        }

        if (unwrapped is AnonymousFunctionExpressionSyntax
            or IdentifierNameSyntax
            or MemberAccessExpressionSyntax
            or GenericNameSyntax)
        {
            if (unwrapped != outerSyntax && HasCommentsOutsideInnerExpression(outerSyntax, unwrapped))
            {
                return false;
            }

            callbackExpression = (ExpressionSyntax)unwrapped;
            callbackTriviaSource = outerSyntax;
            return true;
        }

        return false;
    }

    private static bool HasCommentsOutsideInnerExpression(SyntaxNode outer, SyntaxNode inner)
    {
        var outerSpan = outer.Span;
        var innerSpan = inner.Span;
        foreach (var trivia in outer.DescendantTrivia())
        {
            if (!trivia.IsKind(SyntaxKind.SingleLineCommentTrivia)
                && !trivia.IsKind(SyntaxKind.MultiLineCommentTrivia))
            {
                continue;
            }

            // Outer leading/trailing trivia are preserved via WithTriviaFrom(outer), and trivia
            // inside inner.Span stay with the inner expression. Only comments between outer's
            // tokens and inner's tokens would be dropped by unwrapping.
            if (outerSpan.Contains(trivia.Span) && !innerSpan.Contains(trivia.Span))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasTryEnqueueOverload(
        SemanticModel semanticModel,
        int position,
        ITypeSymbol queuePropertyType,
        bool includePriority)
    {
        var candidates = semanticModel.LookupSymbols(position, container: queuePropertyType, name: "TryEnqueue");
        foreach (var candidate in candidates)
        {
            if (candidate is not IMethodSymbol method
                || method.IsStatic
                || !semanticModel.IsAccessible(position, method))
            {
                continue;
            }

            if (!includePriority
                && method.Parameters.Length == 1
                && CodeFixHelpers.HasMetadataName(method.Parameters[0].Type, CodeFixHelpers.DispatchingNamespace, "DispatcherQueueHandler"))
            {
                return true;
            }

            if (includePriority
                && method.Parameters.Length == 2
                && CodeFixHelpers.HasMetadataName(
                    method.Parameters[0].Type,
                    CodeFixHelpers.DispatchingNamespace,
                    CodeFixHelpers.DispatcherQueuePriorityTypeName)
                && CodeFixHelpers.HasMetadataName(method.Parameters[1].Type, CodeFixHelpers.DispatchingNamespace, "DispatcherQueueHandler"))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasCommentTrivia(SyntaxNode node)
    {
        foreach (var trivia in node.DescendantTrivia())
        {
            if (trivia.IsKind(SyntaxKind.SingleLineCommentTrivia)
                || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasCommentTrivia(SyntaxToken token)
    {
        foreach (var trivia in token.LeadingTrivia)
        {
            if (trivia.IsKind(SyntaxKind.SingleLineCommentTrivia)
                || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia))
            {
                return true;
            }
        }

        foreach (var trivia in token.TrailingTrivia)
        {
            if (trivia.IsKind(SyntaxKind.SingleLineCommentTrivia)
                || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia))
            {
                return true;
            }
        }

        return false;
    }

    private static async Task<Document> ApplyPlansAsync(
        Document document,
        IReadOnlyList<DispatcherFixPlan> plans,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        var editor = new SyntaxEditor(root, document.Project.Solution.Workspace.Services);
        var needsDispatchingUsing = false;

        // Track RunAsync invocations and their inner identifiers/callbacks with annotations so
        // nested fixes (e.g. `Dispatcher.HasThreadAccess` inside a `Dispatcher.RunAsync` lambda)
        // compose cleanly in a single SyntaxEditor pass.
        foreach (var plan in plans)
        {
            if (plan.IsHasThreadAccess)
            {
                editor.ReplaceNode(
                    plan.DispatcherIdentifier,
                    (current, _) => SyntaxFactory.IdentifierName("DispatcherQueue").WithTriviaFrom(current));
                continue;
            }

            if (plan.NeedsDispatchingUsing)
            {
                needsDispatchingUsing = true;
            }

            editor.ReplaceNode(
                plan.DispatcherIdentifier,
                (current, _) => SyntaxFactory.IdentifierName("DispatcherQueue").WithTriviaFrom(current));

            editor.ReplaceNode(
                plan.RunAsyncIdentifier!,
                (current, _) => SyntaxFactory.IdentifierName("TryEnqueue").WithTriviaFrom(current));

            var callbackAnnotation = new SyntaxAnnotation();
            editor.ReplaceNode(
                plan.CallbackExpression!,
                (current, _) => current.WithAdditionalAnnotations(callbackAnnotation));

            var priorityExpr = plan.PriorityExpression;
            var triviaSource = plan.CallbackTriviaSource!;
            var originalComma = plan.OriginalComma;
            var argsReordered = plan.ArgsReordered;
            editor.ReplaceNode(
                plan.Invocation!,
                (currentNode, _) =>
                {
                    var currentInvocation = (InvocationExpressionSyntax)currentNode;
                    var updatedCallback = currentInvocation.GetAnnotatedNodes(callbackAnnotation)
                        .OfType<ExpressionSyntax>()
                        .FirstOrDefault() ?? plan.CallbackExpression!;
                    updatedCallback = updatedCallback.WithoutAnnotations(callbackAnnotation)
                        .WithTriviaFrom(triviaSource);

                    SeparatedSyntaxList<ArgumentSyntax> newArgs;
                    if (priorityExpr is null)
                    {
                        var openParenHasNewline = currentInvocation.ArgumentList.OpenParenToken.TrailingTrivia
                            .Any(t => t.IsKind(SyntaxKind.EndOfLineTrivia));
                        var leading = updatedCallback.GetLeadingTrivia();
                        var hasNewline = leading.Any(t => t.IsKind(SyntaxKind.EndOfLineTrivia));
                        var cleanedCallback = openParenHasNewline || hasNewline
                            ? updatedCallback
                            : updatedCallback.WithLeadingTrivia(
                                leading.Where(t => !t.IsKind(SyntaxKind.WhitespaceTrivia)));
                        newArgs = SyntaxFactory.SeparatedList(new[]
                        {
                            SyntaxFactory.Argument(cleanedCallback)
                        });
                    }
                    else
                    {
                        var commaToken = !argsReordered && originalComma.IsKind(SyntaxKind.CommaToken)
                            ? originalComma
                            : SyntaxFactory.Token(SyntaxKind.CommaToken);
                        var callbackForTwoArg = updatedCallback.HasLeadingTrivia || commaToken.HasTrailingTrivia
                            ? updatedCallback
                            : updatedCallback.WithLeadingTrivia(SyntaxFactory.Space);
                        newArgs = SyntaxFactory.SeparatedList(
                            new[]
                            {
                                SyntaxFactory.Argument(priorityExpr),
                                SyntaxFactory.Argument(callbackForTwoArg)
                            },
                            new[] { commaToken });
                    }

                    var newArgList = currentInvocation.ArgumentList.WithArguments(newArgs);
                    return currentInvocation.WithArgumentList(newArgList);
                });

            if (plan.DiscardAssignment is not null)
            {
                editor.ReplaceNode(
                    plan.DiscardAssignment,
                    (currentNode, _) =>
                    {
                        var currentAssign = (AssignmentExpressionSyntax)currentNode;
                        return currentAssign.Right.WithTriviaFrom(currentAssign);
                    });
            }

            if (plan.ExpressionLambda is not null)
            {
                editor.ReplaceNode(
                    plan.ExpressionLambda,
                    (currentNode, _) =>
                    {
                        var currentLambda = (LambdaExpressionSyntax)currentNode;
                        if (currentLambda.ExpressionBody is null)
                        {
                            return currentLambda;
                        }

                        var exprBody = currentLambda.ExpressionBody;
                        var stmt = SyntaxFactory.ExpressionStatement(exprBody.WithoutTrivia())
                            .WithTrailingTrivia(SyntaxFactory.Space);
                        var block = SyntaxFactory.Block(
                            SyntaxFactory.Token(SyntaxKind.OpenBraceToken).WithTrailingTrivia(SyntaxFactory.Space),
                            SyntaxFactory.SingletonList<StatementSyntax>(stmt),
                            SyntaxFactory.Token(SyntaxKind.CloseBraceToken))
                            .WithLeadingTrivia(exprBody.GetLeadingTrivia())
                            .WithTrailingTrivia(exprBody.GetTrailingTrivia());
                        return currentLambda.WithExpressionBody(null).WithBlock(block);
                    });
            }
        }

        var newRoot = editor.GetChangedRoot();
        if (needsDispatchingUsing)
        {
            newRoot = CodeFixHelpers.EnsureUsingDirective(newRoot, CodeFixHelpers.DispatchingNamespace);
        }

        return document.WithSyntaxRoot(newRoot);
    }

    private sealed class DispatcherFixPlan
    {
        private DispatcherFixPlan(
            string title,
            SyntaxNode primaryNode,
            IdentifierNameSyntax dispatcherIdentifier,
            IdentifierNameSyntax? runAsyncIdentifier,
            InvocationExpressionSyntax? invocation,
            AssignmentExpressionSyntax? discardAssignment,
            LambdaExpressionSyntax? expressionLambda,
            ExpressionSyntax? priorityExpression,
            ExpressionSyntax? callbackExpression,
            ExpressionSyntax? callbackTriviaSource,
            SyntaxToken originalComma,
            bool argsReordered,
            bool needsDispatchingUsing)
        {
            Title = title;
            PrimaryNode = primaryNode;
            DispatcherIdentifier = dispatcherIdentifier;
            RunAsyncIdentifier = runAsyncIdentifier;
            Invocation = invocation;
            DiscardAssignment = discardAssignment;
            ExpressionLambda = expressionLambda;
            PriorityExpression = priorityExpression;
            CallbackExpression = callbackExpression;
            CallbackTriviaSource = callbackTriviaSource;
            OriginalComma = originalComma;
            ArgsReordered = argsReordered;
            NeedsDispatchingUsing = needsDispatchingUsing;
        }

        public string Title { get; }
        public SyntaxNode PrimaryNode { get; }
        public IdentifierNameSyntax DispatcherIdentifier { get; }
        public IdentifierNameSyntax? RunAsyncIdentifier { get; }
        public InvocationExpressionSyntax? Invocation { get; }
        public AssignmentExpressionSyntax? DiscardAssignment { get; }
        public LambdaExpressionSyntax? ExpressionLambda { get; }
        public ExpressionSyntax? PriorityExpression { get; }
        public ExpressionSyntax? CallbackExpression { get; }
        public ExpressionSyntax? CallbackTriviaSource { get; }
        public SyntaxToken OriginalComma { get; }
        public bool ArgsReordered { get; }
        public bool NeedsDispatchingUsing { get; }
        public bool IsHasThreadAccess => Invocation is null;

        public static DispatcherFixPlan ForHasThreadAccess(IdentifierNameSyntax dispatcherIdentifier) =>
            new(
                CodeFixTitle,
                dispatcherIdentifier,
                dispatcherIdentifier,
                runAsyncIdentifier: null,
                invocation: null,
                discardAssignment: null,
                expressionLambda: null,
                priorityExpression: null,
                callbackExpression: null,
                callbackTriviaSource: null,
                originalComma: default,
                argsReordered: false,
                needsDispatchingUsing: false);

        public static DispatcherFixPlan ForRunAsync(
            InvocationExpressionSyntax invocation,
            IdentifierNameSyntax dispatcherIdentifier,
            IdentifierNameSyntax runAsyncIdentifier,
            AssignmentExpressionSyntax? discardAssignment,
            LambdaExpressionSyntax? expressionLambda,
            ExpressionSyntax? priorityExpression,
            ExpressionSyntax callbackExpression,
            ExpressionSyntax callbackTriviaSource,
            SyntaxToken originalComma,
            bool argsReordered,
            bool needsDispatchingUsing) =>
            new(
                RunAsyncCodeFixTitle,
                invocation,
                dispatcherIdentifier,
                runAsyncIdentifier,
                invocation,
                discardAssignment,
                expressionLambda,
                priorityExpression,
                callbackExpression,
                callbackTriviaSource,
                originalComma,
                argsReordered,
                needsDispatchingUsing);
    }
}

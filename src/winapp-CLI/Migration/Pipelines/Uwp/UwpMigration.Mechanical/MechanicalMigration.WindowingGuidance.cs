// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using UwpMigration.Contracts;

namespace UwpMigration.Mechanical;

public static partial class MechanicalMigration
{
    public sealed partial class Engine
    {
        private sealed record WindowCurrentUse(MemberAccessExpressionSyntax Access, MigrationLocation Location);

        private enum WindowingOperationKind { Composition, ContentAndActivation, DispatcherOwner, Other }

        private static MigrationRepairGuidance CreateWindowingRepairGuidance(List<WindowCurrentUse> uses)
        {
            const int maxSamples = 2;
            var guidance = new MigrationRepairGuidance
            {
                ReasonCode = "window-current-requires-explicit-owner",
                Facts = [new()
                {
                    Id = "window-current-residual-detected",
                    Summary = "Target source contains a confirmed platform Window.Current receiver.",
                    Locations = uses.Select(use => use.Location).ToList()
                }],
                Classification = new()
                {
                    Status = "provisional",
                    Summary = "Confirmed platform receivers are grouped by their immediate member syntax, not by an inferred owner or proven application behavior.",
                    DiscriminatingTests =
                    [
                        "Read every listed operation and its actual consumers in the live target; establish the required owner, thread and lifetime before choosing a replacement.",
                        "An existing Visual, element, Window or parameter is an ownership candidate only after its connection to the affected operation is established; names and lexical proximity are not proof."
                    ]
                },
                CandidateStrategiesExhaustive = false,
                ForbiddenShortcuts =
                [
                    "Do not introduce a process-wide Window singleton unless the application is proven to be permanently single-window.",
                    "Do not select an arbitrary active window when ownership is ambiguous.",
                    "Do not impose a new navigation/MVVM architecture or add Window parameters everywhere when an existing object already supplies the required contract."
                ],
                CompletionConditions =
                [
                    "No incompatible platform Window.Current remains.",
                    "Every affected path uses its actual live owner and preserves lifecycle behavior."
                ]
            };
            foreach (var group in uses.GroupBy(use => WindowingOperation(use.Access)).OrderBy(group => group.Key))
            {
                var items = group.OrderBy(use => use.Location.Path, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(use => use.Access.SpanStart).ToList();
                var factId = $"window-current-use:{group.Key}";
                guidance.Facts.Add(new()
                {
                    Id = factId,
                    Authority = "provisional-detection",
                    Summary = $"Immediate-member group '{group.Key}' contains {items.Count} site(s); showing {Math.Min(maxSamples, items.Count)} of {items.Count}: "
                        + string.Join("; ", items.Take(maxSamples).Select(WindowingUseDescription)),
                    Locations = items.Take(maxSamples).Select(use => use.Location).ToList()
                });
                guidance.Classification.Candidates.Add(new()
                {
                    Type = $"window-owner:{group.Key}",
                    Confidence = "medium",
                    Reason = $"Fact '{factId}' selects an operation-specific investigation, not a proven owner."
                });
                var strategyStart = guidance.CandidateStrategies.Count;
                AppendWindowingOperationGuidance(guidance, group.Key, factId);
                if (items.Any(use => WindowingInitializer(use.Access) is not null))
                {
                    foreach (var strategy in guidance.CandidateStrategies.Skip(strategyStart))
                    {
                        strategy.Actions.Add(
                            "Review the cited field/property initializer timing before using instance or window state. Initialize owner-bound objects only when the actual owner is available; preserve required ordering and lifetime. Do not blindly substitute App.MainWindow or move every operation to Loaded.");
                    }
                }
            }
            var initializers = uses.Where(use => WindowingInitializer(use.Access) is not null)
                .OrderBy(use => use.Location.Path, StringComparer.OrdinalIgnoreCase).ThenBy(use => use.Access.SpanStart).ToList();
            if (initializers.Count > 0)
            {
                guidance.Facts.Add(new()
                {
                    Id = "window-current-initializers",
                    Authority = "provisional-detection",
                    Summary = $"Field/property initializer syntax contains {initializers.Count} site(s): "
                        + $"{initializers.Count(use => WindowingInitializer(use.Access)!.StartsWith("static", StringComparison.Ordinal))} static, "
                        + $"{initializers.Count(use => WindowingInitializer(use.Access)!.StartsWith("instance", StringComparison.Ordinal))} instance; "
                        + $"showing {Math.Min(maxSamples, initializers.Count)} of {initializers.Count}: "
                        + string.Join("; ", initializers.Take(maxSamples).Select(WindowingUseDescription)),
                    Locations = initializers.Take(maxSamples).Select(use => use.Location).ToList()
                });
            }

            guidance.Facts.Add(new()
            {
                Id = "window-current-use-scope",
                Authority = "provisional-detection",
                Summary = $"Operation groups account for all {uses.Count} detected site(s); all locations remain listed. Each group and the initializer summary show at most {maxSamples} bounded examples."
                    + " These are generation-time target syntax hints, not a binding proof for later-edited code, evaluated project membership, reachability, owner selection or runtime verification."
                    + " Indirect aliases and interprocedural flows are not followed. Initializer hints stop at lambdas, local functions and method bodies; execution timing is not proven."
                    + " Inspect the live target before editing; missing or omitted examples do not establish absence of other consumers. Bounds remains a separate UWMIG008 investigation."
            });
            return guidance;
        }

        private static WindowingOperationKind WindowingOperation(MemberAccessExpressionSyntax access) =>
            (access.Parent as MemberAccessExpressionSyntax)?.Name.Identifier.ValueText switch
            {
                "Compositor" => WindowingOperationKind.Composition,
                "Content" or "Activate" => WindowingOperationKind.ContentAndActivation,
                "Dispatcher" or "DispatcherQueue" => WindowingOperationKind.DispatcherOwner,
                "CoreWindow" when access.Parent?.Parent is MemberAccessExpressionSyntax
                { Name.Identifier.ValueText: "Dispatcher" } => WindowingOperationKind.DispatcherOwner,
                _ => WindowingOperationKind.Other
            };

        private static string WindowingUseDescription(WindowCurrentUse use)
        {
            var owner = use.Access.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
            var member = use.Access.Ancestors().FirstOrDefault(node =>
                node is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or BasePropertyDeclarationSyntax or FieldDeclarationSyntax);
            var name = member switch
            {
                MethodDeclarationSyntax method => method.Identifier.ValueText,
                ConstructorDeclarationSyntax constructor => constructor.Identifier.ValueText,
                LocalFunctionStatementSyntax function => function.Identifier.ValueText,
                PropertyDeclarationSyntax property => property.Identifier.ValueText,
                IndexerDeclarationSyntax => "this[]",
                FieldDeclarationSyntax field => field.Declaration.Variables.FirstOrDefault(variable => variable.Span.Contains(use.Access.Span))?.Identifier.ValueText ?? "<field>",
                _ => "<top-level>"
            };
            var initializer = WindowingInitializer(use.Access);
            return $"{DependencyExcerpt(owner is null ? "<top-level>" : CSharpPlatformIdentity.QualifiedTypeName(owner), 120)}.{DependencyExcerpt(name, 80)}"
                + $": [{DependencyExcerpt(ApiIdentityOperationText(ApiIdentityOperation(use.Access)), 180)}]"
                + (initializer is null ? "" : $" ({initializer})");
        }

        private static string? WindowingInitializer(MemberAccessExpressionSyntax access)
        {
            foreach (var ancestor in access.Ancestors())
            {
                switch (ancestor)
                {
                    case AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or BaseMethodDeclarationSyntax:
                        return null;
                    case FieldDeclarationSyntax field:
                        return field.Declaration.Variables.Any(variable => variable.Initializer?.Value.Span.Contains(access.Span) == true)
                            ? (field.Modifiers.Any(SyntaxKind.StaticKeyword) ? "static" : "instance") + " field initializer" : null;
                    case PropertyDeclarationSyntax property:
                        return property.Initializer?.Value.Span.Contains(access.Span) == true
                            ? (property.Modifiers.Any(SyntaxKind.StaticKeyword) ? "static" : "instance") + " property initializer" : null;
                }
            }

            return null;
        }

        private static void AppendWindowingOperationGuidance(
            MigrationRepairGuidance guidance, WindowingOperationKind kind, string factId)
        {
            switch (kind)
            {
                case WindowingOperationKind.Composition:
                    guidance.CandidateStrategies.Add(new()
                    {
                        Id = "use-owned-compositor",
                        Summary = "Resolve the compositor from the affected composition object or owning element instead of introducing a global window dependency.",
                        Preconditions = [$"Inspect '{factId}' and establish which Visual, CompositionObject or UIElement owns the affected composition graph."],
                        Actions =
                        [
                            "Check existing Visual/CompositionObject fields, constructor inputs and connected-element callbacks for the actual composition owner. Reuse its Compositor where that relationship is proven; use an owning element's visual where appropriate rather than threading a Window through unrelated callers.",
                            "Create and use animations, easing functions, brushes and lights on the correct UI thread and compatible compositor. Preserve the source's initialization, connection/disconnection and disposal ordering; do not share owner-bound objects across unrelated compositors."
                        ],
                        Risks = ["A convenient nearby visual or a static cached compositor can belong to a different graph, thread or lifetime."]
                    });
                    break;
                case WindowingOperationKind.ContentAndActivation:
                    guidance.CandidateStrategies.Add(new()
                    {
                        Id = "bind-window-content-and-activation",
                        Summary = "Connect content reads/writes and activation to the actual live window or root used by that flow.",
                        Preconditions = [$"Inspect '{factId}', its consumers and the relevant creation/navigation/lifetime path."],
                        Actions =
                        [
                            "Distinguish Content reads used for navigation, theming or another consumer from Content assignment and Activate calls. Resolve the appropriate existing root/Frame or explicit window from that consumer instead of assuming every Content is a Frame.",
                            "For a new-window flow, align content assignment, activation and lifetime tracking with the window actually created for that flow; do not route these operations to the main window by default. Preserve initialization ordering, navigation payloads, theme scope and source-required activation behavior."
                        ],
                        Risks = ["Replacing all occurrences with App.MainWindow can mutate or activate the wrong window while leaving the intended window empty."]
                    });
                    break;
                case WindowingOperationKind.DispatcherOwner:
                    guidance.CandidateStrategies.Add(new()
                    {
                        Id = "resolve-window-dispatcher-owner",
                        Summary = "Resolve the dispatcher or queue from the window/UI object that actually owns the scheduled work.",
                        Preconditions = [$"Inspect '{factId}' and establish the source queue's intended owner and thread."],
                        Actions =
                        [
                            "Carry or obtain the queue from the actual initiating/receiving window or UI object at the appropriate lifetime boundary, not from an arbitrary active or process-wide window.",
                            "If dispatch operations also need migration, reuse the applicable UWMIG005 investigation for completion, ordering, priority, exceptions and enqueue rejection. Resolving queue ownership alone does not establish scheduling equivalence."
                        ],
                        Risks = ["A live but unrelated window can supply a valid queue for the wrong thread or lifetime."]
                    });
                    break;
                default:
                    guidance.CandidateStrategies.Add(new()
                    {
                        Id = "pass-owning-window",
                        Summary = "Carry the owning Window through the existing composition boundary.",
                        Preconditions = [$"Inspect '{factId}' and establish the affected UI flow's actual owner and consumer."],
                        Actions = ["Resolve indirect or otherwise unclassified uses, then pass the live owner without imposing a new navigation/MVVM architecture."],
                        Risks = ["A cached stale Window retains closed UI or routes work to the wrong window."]
                    });
                    guidance.CandidateStrategies.Add(new()
                    {
                        Id = "use-app-window-or-xaml-root",
                        Summary = "Choose a narrower AppWindow, HWND or XamlRoot contract only when it matches the actual operation.",
                        Preconditions = [$"The required behavior of '{factId}' and its owner are established."],
                        Actions = ["Resolve the narrower contract from the actual owner; do not infer its suitability from Window.Current spelling alone."],
                        Risks = ["These contracts are not interchangeable."]
                    });
                    break;
            }
        }
    }
}

// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using UwpMigration.Contracts;

namespace UwpMigration.Mechanical;

public static partial class MechanicalMigration
{
    public sealed partial class Engine
    {
        private static MigrationRepairGuidance CreateStartupRepairGuidance(
            string sourceRoot, string targetRoot, IReadOnlyList<string> sourceFiles,
            IReadOnlyList<string> preservedStartup, bool hasSourceProject, List<MigrationLocation> locations)
        {
            var facts = locations.Select(location => new MigrationGuidanceFact
            {
                Id = $"preserved-startup-reference:{location.Path}",
                Summary = $"Original startup is preserved at {location.Path}; port its required behavior without replacing the target-owned bootstrap.",
                Locations = [location]
            }).Append(new MigrationGuidanceFact
            {
                Id = "target-startup-ownership",
                Summary = hasSourceProject
                    ? "The target template owns App.xaml.cs and MainWindow; dependency preparation may proceed independently, while integrated startup verification waits for dependency integration."
                    : "The target template owns App.xaml.cs and MainWindow."
            }).ToList();
            var cases = AnalyzeStartupGuidanceCases(sourceRoot, targetRoot, sourceFiles, preservedStartup, facts);
            var guidance = new MigrationRepairGuidance
            {
                ReasonCode = "preserved-uwp-startup-contract-requires-port",
                Facts = facts,
                Classification = new()
                {
                    Status = cases.Any(item => item.Kind == StartupGuidanceCaseKind.Unresolved) ? "ambiguous" : "provisional",
                    Summary = "Preserved startup is authoritative. Bounded source syntax selects separate implementation investigations; it does not prove binding, reachability, ownership or application defects.",
                    DiscriminatingTests =
                    [
                        "Read cited original bodies and their callers before editing. Map source entry -> initialization/services -> actual page/content -> owned work/state -> permanent shutdown, including source-required sizing and side effects.",
                        "Resolve imports, partial declarations, conditional/project ownership and omitted edges against original source. No sampled hint is proof that an unlisted contract is absent."
                    ]
                },
                CandidateStrategiesExhaustive = false,
                ForbiddenShortcuts =
                [
                    "Do not overwrite the WinUI App.xaml.cs or MainWindow bootstrap with preserved UWP startup, or discard source content/callers because a scaffold window opens.",
                    "Do not treat a successful build/startup, UIA structure or caught errors as proof of source-required behavior.",
                    "Do not turn syntax/name associations into a proven call graph or infer missing behavior absent from this bounded sample."
                ],
                CompletionConditions =
                [
                    "Implement the source-required startup path in the target-owned bootstrap, with explicit target owners, required initialization ordering, real initial content and side effects; include directly necessary callers rather than only App.xaml.cs.",
                    "Review the complete applicable source-to-target contract and owned-instance chain in code, not just sampled facts; unresolved source inputs or implementation gaps remain explicitly unfinished.",
                    "Record minimal checks actually performed and their observations separately from implementation review. Leave unexercised activation, race, callback and restore behavior explicitly unverified; complex automated UI acceptance or a fault-injection matrix is not a completion requirement."
                ],
                CompletionChecks =
                [
                    new()
                    {
                        Id = "source-startup-contract-review",
                        Summary = "Review source-required startup, applicable payload consumers, owner lifetimes and state ordering. Separate implemented code, minimal observed behavior and unverified behavior; no complex automated UI acceptance is required.",
                        VerificationKind = "implementation-review", Target = "UWMIG004", Expected = "source-contract-preserved"
                    }
                ]
            };
            AppendStartupBootstrapGuidance(guidance, cases.FirstOrDefault(item => item.Kind == StartupGuidanceCaseKind.Bootstrap)?.FactIds ?? []);
            foreach (var item in cases)
            {
                switch (item.Kind)
                {
                    case StartupGuidanceCaseKind.ActivationPayload:
                        AppendStartupActivationGuidance(guidance, item);
                        break;
                    case StartupGuidanceCaseKind.AsyncOwnerLifetime:
                        AppendStartupOwnerLifetimeGuidance(guidance, item);
                        break;
                    case StartupGuidanceCaseKind.SessionPersistence:
                        AppendStartupPersistenceGuidance(guidance, item);
                        break;
                    case StartupGuidanceCaseKind.NativeCallbackContext:
                        AppendStartupCallbackGuidance(guidance, item);
                        break;
                    case StartupGuidanceCaseKind.Unresolved:
                        AppendUnresolvedStartupGuidance(guidance, item);
                        break;
                }
            }

            return guidance;
        }

        private static void AppendStartupBootstrapGuidance(MigrationRepairGuidance guidance, List<string> factIds)
        {
            guidance.Classification!.Candidates.Add(new()
            {
                Type = "startup-lifecycle-port", Confidence = "high",
                Reason = "Preserved entry source must be integrated into the target-owned desktop bootstrap."
            });
            guidance.CandidateStrategies.Add(new()
            {
                Id = "port-startup-contract",
                Summary = "Port the actual initial-content and initialization chain, not the scaffold placeholder.",
                Preconditions = [$"Inspect target-startup-ownership, preserved-startup-reference facts and startup-source-scope; entry hints [{string.Join(", ", factIds)}] are not a complete call graph."],
                Actions =
                [
                    "Follow the preserved entry handlers and cited initialization calls to dependency setup, awaited readiness, page/frame/content creation, sizing and lifecycle subscriptions. Name the target owner and required order of each source side effect before editing.",
                    "Integrate that whole applicable path using the target-owned App/MainWindow. If source MainWindow is a Page, integrate or rename it and update x:Class, code-behind and callers together; do not copy it over the desktop Window.",
                    "Use actual source evidence to decide single-instance/redirection and entry routing; do not add a custom Program, STA/message pump or activation API workaround solely because another application needed one."
                ],
                Risks = ["A valid scaffold launch can conceal missing real content, unawaited initialization or a source Page silently rebound to the desktop Window."]
            });
        }

        private static void AppendStartupActivationGuidance(MigrationRepairGuidance guidance, StartupGuidanceCase item)
        {
            AddStartupCandidate(guidance, "activation-payload-consumers", item,
                "Activation argument/override syntax identifies candidate entry and consumer paths, not proven platform binding.");
            guidance.CandidateStrategies.Add(new()
            {
                Id = "port-activation-payload-consumers",
                Summary = "Port source-required activation delivery through the actual consumer.",
                Preconditions = [$"Resolve activation candidate facts [{string.Join(", ", item.FactIds)}] and their actual payload/consumer contracts."],
                Actions =
                [
                    "Trace each source-required entry payload through dispatch, initialization and the actual page/document consumer, including delivery to an already-running instance where the source requires it. Preserve payload ownership, ordering, exactly-once handoff and source-required side effects; a handler stub or launched process is not consumption.",
                    "Coordinate queued activation with pending initialization and permanent closure; await required work and preserve errors instead of dropping late payloads or opening a new blank window.",
                    "For any bounded real replay, follow the selected API's payload ownership/marshaling contract: keep caller-owned activation payloads and the originating COM apartment alive only where that contract requires their continued lifetime. Do not require extra caller/apartment keepalive after a completed copied/serialized handoff that no longer depends on caller-owned objects; launcher acceptance is not target handling, so verify target consumption separately."
                ],
                Risks = ["Activation argument spellings do not prove a platform API contract; invalid replay plumbing can misdiagnose correct application code."]
            });
            guidance.Classification!.DiscriminatingTests.Add(
                "Compare implemented payload delivery with source consumers; record any minimal replay actually observed and leave cold/warm paths not exercised unverified. API replay prerequisites are prerequisites for that observation, not an application repair or evidence that unexercised source behavior was verified.");
            guidance.ForbiddenShortcuts.Add(
                "Do not treat launcher acceptance, a replacement PID or an invalid activation harness as proof of warm target handling, an application defect or validated source behavior.");
        }

        private static void AppendStartupOwnerLifetimeGuidance(MigrationRepairGuidance guidance, StartupGuidanceCase item)
        {
            AddStartupCandidate(guidance, "async-owner-lifetimes", item,
                "Associated source members contain asynchronous work, initialization, provider registration or disposal; actual ownership still needs tracing.");
            guidance.CandidateStrategies.Add(new()
            {
                Id = "coordinate-initialization-teardown",
                Summary = "Implement the complete owned-instance lifecycle in the first pass.",
                Preconditions = [$"Inspect asynchronous/initialization/disposal candidates [{string.Join(", ", item.FactIds)}]; establish which work is actually tied to a page, document, editor or window."],
                Actions =
                [
                    "Trace actual consumed readiness signals and provider registration callbacks through their callers, awaited completion, cancellation tokens, subscriptions and owning document/editor/window; control creation alone does not establish readiness.",
                    "Inventory every owned live page/document/editor instance, including navigated-away or cached pages and outstanding callback owners, not just the current visible page. Connect creation/registration and release to the same explicit owner registry or an equivalent complete ownership mechanism.",
                    "Capture and persist source-required document/session state before disposing document/editor owners. Establish actual permanent teardown, reject late owner-bound callbacks, and cancel/drain appropriate owner-bound work before destroying its HWND; coordinate in-flight initialization/registration so it cannot revive closed UI.",
                    "Distinguish deactivation, temporary unload and picker return from permanent closure. Treat initialization cancellation as intentional teardown cancellation only after actual permanent teardown is established; preserve other errors and awaited completion."
                ],
                Risks = ["Current-page-only cleanup misses navigated-away owners; closing while initialization is pending can lose state or access disposed native/editor owners."]
            });
            guidance.ForbiddenShortcuts.Add(
                "Do not prescribe Task.Yield as a universal readiness fix, swallow arbitrary initialization/native callback exceptions, equate temporary deactivation/unload/picker cancellation with permanent teardown, or clean up only the current page.");
        }

        private static void AppendStartupPersistenceGuidance(MigrationRepairGuidance guidance, StartupGuidanceCase item)
        {
            AddStartupCandidate(guidance, "session-persistence-contract", item,
                "Associated source members call state/session serialization or access persistent app storage; inspect the actual saved data and restore consumers.");
            guidance.CandidateStrategies.Add(new()
            {
                Id = "preserve-session-restore-contract",
                Summary = "Preserve source-required save/restore semantics and state-before-dispose ordering.",
                Preconditions = [$"Resolve persistence candidates [{string.Join(", ", item.FactIds)}]; a source persistence/restore contract must be established before choosing a document/session implementation."],
                Actions =
                [
                    "Trace state producer -> serialization/storage -> restore selection -> actual consumer. Capture source-required state from every applicable owned instance before disposing owners; preserve source-required document ordering, active selection and fallback behavior.",
                    "Distinguish valid empty document content from missing entries and legacy sentinel entries using the source format and behavior; do not use content emptiness alone to decide whether an entry survives.",
                    "Review source handling of no surviving entries, an absent active entry, an explicit active entry including one that does not survive restore, and multi-document sessions. Record existing source defects separately from migration regressions instead of demanding arbitrary application modernization."
                ],
                Risks = ["Changing filtering/active-entry assumptions or saving after disposal can silently lose content; storage syntax alone does not establish a document-session contract."]
            });
            guidance.Classification!.DiscriminatingTests.Add(
                "Review state ordering and meaningful restore boundaries in code. If a normal save/close/restart is observed, report that bounded observation; do not claim unexercised restore boundaries passed or require an automated restore matrix.");
        }

        private static void AppendStartupCallbackGuidance(MigrationRepairGuidance guidance, StartupGuidanceCase item)
        {
            AddStartupCandidate(guidance, "native-callback-context", item,
                "Associated source members expose activation/lifecycle callback syntax; that alone does not establish native reentrancy restrictions.");
            guidance.CandidateStrategies.Add(new()
            {
                Id = "respect-native-callback-context",
                Summary = "Choose direct execution or deferral from the actual callback/service contract.",
                Preconditions = [$"Resolve callback candidates [{string.Join(", ", item.FactIds)}]; deferral applies only when their actual services are non-reentrant in synchronous input/COM callback contexts."],
                Actions =
                [
                    "Inspect the actual handler context and call chain, including logging session recreation, persistence and browser/native COM where consumed; being on the owning UI thread alone does not prove reentrancy is safe.",
                    "Where that context requires deferral, use the owning window's queue and preserve ordering, awaited completion and errors. Handle enqueue rejection and closing/closed-owner guards both before scheduling and when the callback runs; do not turn required work into unobserved fire-and-forget.",
                    "Reuse existing UWMIG005 dispatch, UWMIG007 window ownership and UWMIG016 picker investigations where present; connect picker cancellation/reactivation to the same lifecycle owner rather than creating duplicate TODOs."
                ],
                Risks = ["Blind deferral can reorder source-required effects or execute after closure; callback names do not prove the called service is non-reentrant."]
            });
            guidance.ForbiddenShortcuts.Add(
                "Do not require all Activated callbacks or all COM calls to be deferred, or prescribe a universal Task.Yield reentrancy fix; inspect actual callback context, consumed services and ownership.");
        }

        private static void AppendUnresolvedStartupGuidance(MigrationRepairGuidance guidance, StartupGuidanceCase item)
        {
            AddStartupCandidate(guidance, "unresolved-startup-source", item,
                "Source inspection or association was incomplete; missing hints cannot select or exclude an implementation contract.");
            guidance.CandidateStrategies.Add(new()
            {
                Id = "resolve-startup-source-evidence",
                Summary = "Resolve omitted or ambiguous source before making a startup decision.",
                Preconditions = ["startup-source-scope reports unreadable/unparsed input, an inspection limit, ambiguous type links or no inspectable preserved entry type."],
                Actions =
                [
                    "Inspect the reported source gaps and actual project/conditional ownership. Follow unresolved callers, runtime-created pages, payload consumers and owner chains directly; use preserved originals where available.",
                    "Record remaining source gaps explicitly rather than inventing browser, activation, session restore or callback repairs from names or from another application."
                ],
                Risks = ["A bounded syntax inventory is not evidence that omitted source behavior is unnecessary."]
            });
        }

        private static void AddStartupCandidate(
            MigrationRepairGuidance guidance, string type, StartupGuidanceCase item, string reason) =>
            guidance.Classification!.Candidates.Add(new()
            {
                Type = type, Confidence = "medium",
                Reason = $"{reason} Evidence: [{string.Join(", ", item.FactIds)}]."
            });
    }
}

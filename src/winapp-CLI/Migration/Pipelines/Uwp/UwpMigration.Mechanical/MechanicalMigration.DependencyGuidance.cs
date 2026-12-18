// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using UwpMigration.Contracts;

namespace UwpMigration.Mechanical;

public static partial class MechanicalMigration
{
    public sealed partial class Engine
    {
        private enum DependencyGuidanceCaseKind
        {
            PackageCompatibility,
            SourceLibraryPort,
            BrowserControlContract,
            Unresolved
        }

        private sealed record DependencyGuidanceCase(
            DependencyGuidanceCaseKind Kind, string Subject, string FactId);

        private static MigrationRepairGuidance CreateDependencyRepairGuidance(
            string sourceRoot,
            string targetRoot,
            IReadOnlyList<string> sourceFiles,
            MigrationDependencyAnalysis analysis,
            List<MigrationLocation> locations)
        {
            var facts = new List<MigrationGuidanceFact>();
            var cases = AnalyzeDependencyGuidanceCases(sourceRoot, targetRoot, analysis, facts);
            if (analysis.PackageReferences.Count == 0 && analysis.ProjectReferences.Count == 0 && analysis.Issues.Count == 0)
            {
                facts.Add(new()
                {
                    Id = "source-project-inventory",
                    Summary = $"Dependency analysis inspected {analysis.Projects.Count} source project(s) and found no package/project references or inspection issues.",
                    Locations = locations
                });
            }
            if (analysis.PackageReferences.Count > 0 || analysis.ProjectReferences.Count > 0)
            {
                var consumers = CreateDependencyConsumerFacts(sourceRoot, targetRoot, sourceFiles);
                facts.AddRange(consumers.Facts);
                cases.AddRange(consumers.BrowserAssociatedTypes.Select(type =>
                    new DependencyGuidanceCase(DependencyGuidanceCaseKind.BrowserControlContract,
                        type, "dependency-browser-association")));
            }

            var guidance = new MigrationRepairGuidance
            {
                ReasonCode = "source-dependency-contract-requires-decision",
                Facts = facts,
                Classification = new()
                {
                    Status = cases.Any(item => item.Kind == DependencyGuidanceCaseKind.Unresolved)
                        ? "ambiguous" : "provisional",
                    Summary = "Dependency declarations are authoritative; declaration resolution and consumed-contract compatibility are separate decisions. Consumer syntax does not prove package/project binding or runtime reachability."
                },
                CandidateStrategiesExhaustive = false,
                ForbiddenShortcuts =
                [
                    "Do not delete a dependency or linked item solely to obtain a clean build.",
                    "Do not substitute a similarly named package without comparing the consumed contract.",
                    "Do not keep target project references to source-checkout or machine-specific paths.",
                    "Do not replace a real dependency with an empty feature, no-op implementation or type-shaped shim.",
                    "Missing sampled consumers do not prove a dependency unused; inspect omitted and unresolved uses before recording a no-reference decision."
                ],
                CompletionConditions =
                [
                    "Every source package and project reference has a recorded target compatibility decision; unresolved declarations remain explicitly unfinished rather than being treated as absent.",
                    "The selected target dependency, adapter or source port preserves its actual consumed contract; review the cited source and directly necessary call sites.",
                    "The target project graph has contained references and the required dependency assets; review the current mechanical ownership checks.",
                    "After recording the integrated first implementation pass, use the development commands for the analyzer-enabled build and record its actual result separately.",
                    "Build success and UIA reachability alone do not prove behavior correctness. Record minimal checks actually performed and behavior not exercised as an explicit unverified handoff; complex automated UI acceptance is not a completion requirement."
                ],
                CompletionChecks =
                [
                    new()
                    {
                        Id = "dependency-contract-review",
                        Summary = "Review the target implementation of each consumed source dependency contract.",
                        VerificationKind = "dependency-contract-review",
                        Target = "dependencyAnalysis",
                        Expected = "Record declaration decisions and review consumed members, events, errors and ownership against source evidence; source declarations remain unchanged. Report behavior not exercised separately, without requiring complex automated UI acceptance."
                    },
                    new()
                    {
                        Id = "target-project-graph-contained",
                        Summary = "The target project graph has no incomplete ownership or portability issue.",
                        VerificationKind = "report-field",
                        Target = "mechanicalVerification.targetProjectGraph.status",
                        Expected = "passed or not-required"
                    }
                ]
            };
            foreach (var group in cases.GroupBy(item => item.Kind))
            {
                var items = group.ToList();
                switch (group.Key)
                {
                    case DependencyGuidanceCaseKind.PackageCompatibility:
                        AppendPackageDependencyGuidance(guidance, items);
                        break;
                    case DependencyGuidanceCaseKind.SourceLibraryPort:
                        AppendSourceLibraryGuidance(guidance, items);
                        break;
                    case DependencyGuidanceCaseKind.BrowserControlContract:
                        AppendBrowserControlGuidance(guidance, items);
                        break;
                    case DependencyGuidanceCaseKind.Unresolved:
                        AppendUnresolvedDependencyGuidance(guidance, items);
                        break;
                }
            }
            if (cases.Count == 0)
            {
                guidance.CandidateStrategies.Add(new()
                {
                    Id = "confirm-source-dependency-inventory",
                    Summary = "Confirm the inspected source inventory without inventing a dependency replacement.",
                    Preconditions = ["The source inventory reports no package/project references or inspection issues."],
                    Actions =
                    [
                        "Confirm that dependencyAnalysis.projects covers the intended source entry project. No dependency replacement or library port follows from this inventory alone.",
                        "Record the inventory review without adding unnecessary target dependencies; report any missing source inputs rather than assuming they were inspected."
                    ],
                    Risks = ["An empty declaration inventory is not proof that all runtime or externally supplied dependencies were discovered."]
                });
            }
            if (!cases.Any(item => item.Kind == DependencyGuidanceCaseKind.BrowserControlContract)
                && facts.Any(fact => fact.Id.StartsWith("dependency-consumer:", StringComparison.Ordinal)))
            {
                guidance.Classification.DiscriminatingTests.Add(
                    "If a consumed control's backing is unknown, inspect its associated implementation and runtime assets. A package/control name, or an unrelated WebView elsewhere in the application, does not establish browser backing.");
            }
            return guidance;
        }

        private static List<DependencyGuidanceCase> AnalyzeDependencyGuidanceCases(
            string sourceRoot, string targetRoot, MigrationDependencyAnalysis analysis,
            List<MigrationGuidanceFact> facts)
        {
            var cases = new List<DependencyGuidanceCase>();
            var packages = analysis.PackageReferences
                .OrderBy(package => package.SourceProject, StringComparer.Ordinal)
                .ThenBy(package => package.Id, StringComparer.Ordinal)
                .ThenBy(package => package.Version, StringComparer.Ordinal)
                .GroupBy(package => (package.Id, package.Version, package.Condition,
                    package.ResolutionStatus, package.CompatibilityStatus,
                    UnresolvedDeclaration: package.ResolutionStatus == "declared" ? null : package));
            foreach (var (group, index) in packages.Select((group, index) => (group, index)))
            {
                var package = group.First();
                var sources = string.Join("', '", group.Select(item => item.SourceProject).Distinct(StringComparer.Ordinal));
                var id = $"package-reference:{index}";
                facts.Add(new()
                {
                    Id = id,
                    Summary = $"Package '{package.Id}' version '{package.Version ?? "<unspecified>"}' is declared by '{sources}' with resolution '{package.ResolutionStatus}' and compatibility '{package.CompatibilityStatus}'"
                        + (string.IsNullOrWhiteSpace(package.Condition) ? "." : $" under condition '{package.Condition}'."),
                    Locations = group.SelectMany(item => DependencyDeclarationLocations(
                        sourceRoot, targetRoot, item.SourceProject, item.Line)).ToList()
                });
                cases.Add(new(package.ResolutionStatus == "declared"
                        ? DependencyGuidanceCaseKind.PackageCompatibility : DependencyGuidanceCaseKind.Unresolved,
                    package.Id, id));
            }
            foreach (var (reference, index) in analysis.ProjectReferences
                .OrderBy(reference => reference.SourceProject, StringComparer.Ordinal)
                .ThenBy(reference => reference.Include, StringComparer.Ordinal)
                .Select((reference, index) => (reference, index)))
            {
                var id = $"project-reference:{index}";
                facts.Add(new()
                {
                    Id = id,
                    Summary = $"Project reference '{reference.Include}' from '{reference.SourceProject}' resolves as '{reference.ResolvedPath ?? "<unresolved>"}' with resolution '{reference.ResolutionStatus}', compatibility '{reference.CompatibilityStatus}', and outsideSourceRoot={reference.OutsideSourceRoot.ToString().ToLowerInvariant()}. "
                        + $"Condition '{reference.Condition ?? "<none>"}'; declaration context '{reference.SourceContext}'. This is a candidate declaration, not proof that the reference is enabled.",
                    Locations = DependencyDeclarationLocations(sourceRoot, targetRoot, reference.SourceProject, reference.Line)
                });
                var inspected = reference.ResolutionStatus == "resolved"
                    && analysis.Projects.Any(project => string.Equals(project.Path, reference.ResolvedPath, StringComparison.OrdinalIgnoreCase));
                cases.Add(new(inspected ? DependencyGuidanceCaseKind.SourceLibraryPort : DependencyGuidanceCaseKind.Unresolved,
                    reference.ResolvedPath ?? reference.Include, id));
            }
            foreach (var project in analysis.Projects.Where(project => project.TargetProject is not null
                || project.RemainingWork.Count > 0))
            {
                facts.Add(new()
                {
                    Id = $"source-project-migration:{project.Path}",
                    Summary = $"Candidate source project '{project.Path}': {project.MigrationStatus}; target '{project.TargetProject ?? "<not-migrated>"}'. "
                        + $"Copied {project.Inventory?.CopiedFiles ?? 0} local files and "
                        + $"{project.SharedFileItems.Select(item => item.TargetPath).Distinct(StringComparer.OrdinalIgnoreCase).Count()} shared files. "
                        + string.Join(" ", project.RemainingWork)
                        + " Review the mechanically prepared project instead of porting it again; retained conditions are not proof that every configuration was evaluated.",
                    Locations = project.TargetProject is null ? [] : [new() { Path = project.TargetProject }]
                });
            }

            foreach (var (issue, index) in analysis.Issues.OrderBy(issue => issue.SourceProject, StringComparer.Ordinal)
                .ThenBy(issue => issue.Kind, StringComparer.Ordinal).Select((issue, index) => (issue, index)))
            {
                var id = $"dependency-inspection-issue:{index}";
                facts.Add(new()
                {
                    Id = id,
                    Summary = $"Dependency inspection issue '{issue.Kind}' affects '{issue.SourceProject}': {issue.Reason}",
                    Locations = DependencyDeclarationLocations(sourceRoot, targetRoot, issue.SourceProject, null)
                });
                cases.Add(new(DependencyGuidanceCaseKind.Unresolved, $"{issue.SourceProject} ({issue.Kind})", id));
            }
            return cases;
        }

        private static string DependencyCaseScope(IReadOnlyList<DependencyGuidanceCase> cases) =>
            string.Join("; ", cases.GroupBy(item => item.Subject, StringComparer.Ordinal)
                .Select(group => $"'{group.Key}' [{string.Join(", ", group.Select(item => item.FactId).Distinct(StringComparer.Ordinal))}]"));

        private static void AppendPackageDependencyGuidance(
            MigrationRepairGuidance guidance, IReadOnlyList<DependencyGuidanceCase> cases)
        {
            guidance.Classification!.Candidates.Add(new()
            {
                Type = "target-compatible-dependency", Confidence = "medium",
                Reason = "A declared source package may have a target-compatible release; the consumed contract must be compared before choosing it."
            });
            guidance.Classification.Candidates.Add(new()
            {
                Type = "target-owned-adapter-or-port", Confidence = "medium",
                Reason = "An incompatible package may require a target-owned adapter, maintainable source port or equivalent implementation."
            });
            guidance.Classification.DiscriminatingTests.Add(
                "For declared packages, compare supported target frameworks, assets and the exact consumed API contract; package names and sampled imports alone are not compatibility proof.");
            guidance.CandidateStrategies.Add(new()
            {
                Id = "use-compatible-target-dependency",
                Summary = "Review the declared packages for compatible target dependencies.",
                Preconditions =
                [
                    $"Declared package scope: {DependencyCaseScope(cases)}.",
                    "A target-compatible release exists and its actual consumed contract is compatible."
                ],
                Actions =
                [
                    "Use each package declaration and preserved consumer source to identify actual members and required runtime assets. Consumer hints are bounded and do not establish which package owns a type.",
                    "Compare target framework, architecture, managed/native assets and consumed values/events/results before choosing a release; preserve source versions and conditions as evidence rather than copying UWP package references blindly.",
                    "Update only the necessary target package references and directly affected call sites; retain existing feature code where its contract is already compatible."
                ],
                Risks = ["A matching name or a successful restore does not prove API or runtime compatibility."]
            });
            guidance.CandidateStrategies.Add(new()
            {
                Id = "create-target-owned-compatibility-boundary",
                Summary = "Adapt or port an incompatible declared package's consumed contract.",
                Preconditions = ["A package in the declared package scope lacks a compatible target implementation; its actual consumed contract and ownership are known."],
                Actions =
                [
                    "Limit the target-owned adapter, source port or equivalent to the consumed contract identified from the cited C#/XAML and necessary omitted uses.",
                    "Preserve consumed values, events, awaited results, synchronous returns, errors and ownership where present; do not replace the dependency with matching signatures and empty behavior.",
                    "Integrate the boundary through directly necessary consumers and include required resources/native assets in the target."
                ],
                Risks = ["An adapter that compiles can still discard state changes, errors or lifetime behavior."]
            });
        }

        private static void AppendSourceLibraryGuidance(
            MigrationRepairGuidance guidance, IReadOnlyList<DependencyGuidanceCase> cases)
        {
            guidance.Classification!.Candidates.Add(new()
            {
                Type = "source-library-compatibility", Confidence = "medium",
                Reason = "An inspected referenced library needs its own framework and consumed-contract decision, not a package-name substitution."
            });
            guidance.CandidateStrategies.Add(new()
            {
                Id = "port-source-library",
                Summary = "Resolve compatibility and target ownership for the inspected source libraries.",
                Preconditions = [$"Inspected library scope: {DependencyCaseScope(cases)}; inspected source is not proof of target compatibility."],
                Actions =
                [
                    "Follow the cited project-reference edges and dependencyAnalysis.projects. Determine each library's required consumers, frameworks, package dependencies and resource ownership; resolve leaf dependencies before integrating their dependents.",
                    "Use a proven compatible library when available; otherwise port the required source and resources into a target-owned library or the target assembly. Do not activate the source UWP projects unchanged.",
                    "Inspect library-internal UWP APIs as well as entry-project consumer hints, especially initialization, package/assembly discovery, resource lookup and dispatcher/lifetime assumptions. Entry-source sampling does not cover library internals.",
                    "Update target-relative references and necessary consumers without duplicate source/resource ownership; include the integrated libraries in the selected implementation's analyzer-enabled build."
                ],
                Risks = ["Mechanical namespace replacement alone can leave library initialization and desktop resource discovery incompatible even when compilation succeeds."]
            });
        }

        private static void AppendBrowserControlGuidance(
            MigrationRepairGuidance guidance, IReadOnlyList<DependencyGuidanceCase> cases)
        {
            guidance.CandidateStrategies.Add(new()
            {
                Id = "port-browser-backed-control",
                Summary = "Preserve the associated browser control's actual consumed contract when a compatible target implementation is unavailable.",
                Preconditions =
                [
                    $"Associated browser API syntax was found for {DependencyCaseScope(cases)}; confirm these controls' backing and dependency/asset ownership before selecting this route.",
                    "This route is not required for unrelated dependencies; a package or editor name alone is not browser evidence."
                ],
                Actions =
                [
                    "Initialization/assets: preserve the associated control's real runtime assets and resolve target-owned deployed paths from fresh build output. For WinUI WebView2, await the inserted child control's Loaded event and EnsureCoreWebView2Async on its owning UI thread before navigation/messaging; do not block with Result or Wait. See https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/webview2.",
                    "State/providers: trace the cited bindings and callbacks in both directions. Preserve initial state, awaited provider registration/results, ordering, error propagation and loop prevention where consumed; do not report readiness before these contracts are usable.",
                    "Projection decision: identify the actual .NET or WinRT WebView2 projection before selecting a bridge. Raw managed IDispatch host support is not interchangeable between routes. ComVisible, DispId or successful AddHostObjectToScript registration do not establish GetTypeInfo/GetIDsOfNames/Invoke compatibility; DISPID_VALUE (0) is not a universal COM fix. Do not use projected wrapper reference identity as proof that a callback belongs to the current document. See https://learn.microsoft.com/en-us/microsoft-edge/webview2/how-to/winrt-from-js.",
                    "Synchronous results: preserve combined Handled/cancellation instead of overwriting an earlier handler's decision. Asynchronous messages cannot directly return a synchronous result. Do not re-enter WebView2 or synchronously wait for script before the host callback returns; defer native actions on the owning dispatcher. Preserve browser default actions for unhandled input.",
                    "Lifetime/errors: scope readiness, subscriptions and pending provider work to the live document. Cancel and detach on close/replacement, reject stale callbacks and queued work, and handle expected owner cancellation without hiding real initialization or bridge errors.",
                    "Review these source contracts and perform only minimal applicable checks. Record behavior not exercised as unverified; do not create a complex automated UI acceptance or business-flow replay."
                ],
                Risks = ["A visible browser shell, registered host object or ready event does not prove the consumed state, callback, input or lifetime contract."]
            });
            guidance.ForbiddenShortcuts.AddRange(
            [
                "Do not silently replace synchronous cancellation or return semantics with fire-and-forget asynchronous messages.",
                "Do not treat ComVisible/IDispatch declarations or successful AddHostObjectToScript registration as proof that the selected projection can invoke the bridge.",
                "Do not swallow a bridge error, return fabricated success or remove a consumed callback merely to keep the application running."
            ]);
        }

        private static void AppendUnresolvedDependencyGuidance(
            MigrationRepairGuidance guidance, IReadOnlyList<DependencyGuidanceCase> cases)
        {
            guidance.Classification!.Candidates.Add(new()
            {
                Type = "unresolved-source-dependency", Confidence = "high",
                Reason = "A declaration is conditional, unresolved, missing or uninspectable; no target replacement or source-port choice follows from that evidence."
            });
            guidance.Classification.DiscriminatingTests.Add(
                "Resolve the cited declaration's properties, conditions, imports, file availability or binary identity before deciding whether it is active and which target contract it requires.");
            guidance.CandidateStrategies.Add(new()
            {
                Id = "resolve-source-dependency",
                Summary = "Resolve incomplete source dependency evidence before choosing a migration route.",
                Preconditions = [$"Unresolved scope: {DependencyCaseScope(cases)}."],
                Actions =
                [
                    "Read the cited declaration and inspection issue. Establish actual properties/conditions and required project or binary inputs without changing the original source.",
                    "A false-looking or unevaluated condition, missing file or failed inspection is not proof that the dependency is unused. Do not traverse or port a conditional project as though it were active.",
                    "After resolution, record the active package/library compatibility decision. If required evidence is unavailable, report the exact blocker and leave that obligation unfinished rather than inventing a replacement."
                ],
                Risks = ["Choosing a package or source port before resolving the declaration can silently migrate the wrong configuration or omit required behavior."]
            });
        }
    }
}

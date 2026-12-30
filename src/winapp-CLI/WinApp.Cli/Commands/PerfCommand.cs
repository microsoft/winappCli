// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.CommandLine;
using System.Diagnostics;
using System.Text.Json;
using Spectre.Console;
using WinApp.Cli.Helpers;
using WinApp.Cli.Services.Performance;

namespace WinApp.Cli.Commands;

internal sealed class PerfCommand : Command, IShortDescription
{
    public string ShortDescription => "Record WinUI timings, GC context, and process counters";

    public PerfCommand(PerfCaptureService service, IUiTargetResolver targetResolver, IAnsiConsole console)
        : base("perf", "Record PID-scoped WinUI 3 ETW, app-side composition activity, and process resource counters without elevation, then query compact offline performance evidence. Raw ETL can contain app data; elapsed timings are not CPU/GPU measurements or display latency.")
    {
        Options.Add(WinAppRootCommand.JsonOption);
        SetAction(parse =>
        {
            EmitError(parse.GetValue(WinAppRootCommand.JsonOption), "invalid_arguments",
                "Choose a perf operation: start, status, mark, stop, or analyze.");
            return 1;
        });
        var start = new Command("start", "Start a bounded private ETW worker and return after provider/control readiness.");
        var app = new Option<string>("--app", "-a") { Description = "Target WinUI 3 app (process name, window title, or PID).", Required = true };
        var output = new Option<string>("--output") { Description = "Empty capture directory to create.", Required = true };
        var duration = new Option<int>("--duration-sec") { Description = "Capture duration: 1-300 seconds.", DefaultValueFactory = _ => 30 };
        var size = new Option<int>("--max-size-mib") { Description = "Maximum raw ETL size: 1-1024 MiB.", DefaultValueFactory = _ => 512 };
        var stacks = new Option<string>("--stacks")
        {
            Description = "Opt-in .NET execution samples: none (default) or managed. Counts are not exact function CPU time.",
            DefaultValueFactory = _ => PerfStackModes.None,
        }.AcceptOnlyFromAmong(PerfStackModes.None, PerfStackModes.Managed);
        start.Options.Add(app);
        start.Options.Add(output);
        start.Options.Add(duration);
        start.Options.Add(size);
        start.Options.Add(stacks);
        Configure(start);
        start.SetAction(async (parse, token) => await ExecuteAsync(parse, async () =>
        {
            var resolved = await targetResolver.ResolveProcessAsync(parse.GetRequiredValue(app), token);
            using var target = Process.GetProcessById(resolved.ProcessId);
            var identity = PerfProcessIdentity.Read(target);
            var registration = await service.PrepareAsync(parse.GetRequiredValue(output), parse.GetValue(duration), parse.GetValue(size), PerfProfileModes.Attach, token, parse.GetValue(stacks)!);
            var capture = await PerfCaptureService.BindAsync(registration, identity, "attached; startup not recorded", false, token);
            PrintCapture(capture, parse.GetValue(WinAppRootCommand.JsonOption), console, "start");
            return 0;
        }));
        Subcommands.Add(start);

        foreach (var operation in new[] { "status", "mark", "stop" })
        {
            var command = new Command(operation, operation switch
            {
                "status" => "Read current or final capture status. Readiness is not proof of decoded coverage.",
                "mark" => "Record a uniquely named marker using the worker's QPC clock.",
                _ => "Finalize an owned capture without closing the app; repeated stops are safe.",
            });
            var id = new Argument<string>("capture-id") { Description = "ID returned by perf start." };
            var name = new Option<string>("--name") { Description = "Unique marker name (1-128 characters).", Required = true };
            command.Arguments.Add(id);
            if (operation == "mark")
            {
                command.Options.Add(name);
            }
            Configure(command);
            command.SetAction(async (parse, token) => await ExecuteAsync(parse, async () =>
            {
                var markerName = operation == "mark" ? parse.GetRequiredValue(name) : null;
                var capture = await service.ControlAsync(parse.GetRequiredValue(id), operation, markerName, token);
                PrintCapture(capture, parse.GetValue(WinAppRootCommand.JsonOption), console, operation, markerName);
                if (capture.State == "failed")
                {
                    EmitError(parse.GetValue(WinAppRootCommand.JsonOption), "capture_incomplete", capture.Error ?? "Capture failed.", true);
                    return 1;
                }
                return 0;
            }));
            Subcommands.Add(command);
        }

        var analyze = new Command("analyze", "Query a finalized winapp capture directory. ETL stays authoritative; derived NDJSON is cached locally. Partial evidence is returned with nonzero exit status.");
        var directory = new Argument<string>("directory") { Description = "Capture directory containing capture.json and its ETL files." };
        var view = new Option<string>("--view") { Description = "summary, parsing, elements, element, frames, hotspots, events, calls, call, gc, resources, components, or managed-cpu.", DefaultValueFactory = _ => "summary" };
        var limit = new Option<int>("--limit") { Description = "Rows per page, 1-100.", DefaultValueFactory = _ => 10 };
        var offset = new Option<int>("--offset") { Description = "Zero-based row offset.", DefaultValueFactory = _ => 0 };
        var maxBytes = new Option<int>("--max-bytes") { Description = "Whole JSON response byte budget, 4096-1048576.", DefaultValueFactory = _ => 16384 };
        var from = new Option<double?>("--from-ms") { Description = "Range start relative to capture readiness." };
        var to = new Option<double?>("--to-ms") { Description = "Range end relative to capture readiness." };
        var fromMarker = new Option<string?>("--from-marker") { Description = "Range start at a recorded marker." };
        var toMarker = new Option<string?>("--to-marker") { Description = "Range end at a recorded marker." };
        var elementId = new Option<string?>("--id") { Description = "Trace-local ID for --view element or --view call; optional interval ID for --view gc." };
        var type = new Option<string?>("--type") { Description = "Observed type substring for elements/element views." };
        var elementFilter = new Option<string?>("--element") { Description = "Trace-local element ID for the events view." };
        var thread = new Option<uint?>("--thread") { Description = "Restrict to an OS thread ID." };
        var provider = new Option<string?>("--provider") { Description = "Provider GUID for the events view." };
        var eventFilter = new Option<string?>("--event") { Description = "Exact event name or evidence ID for the events view." };
        var sort = new Option<string>("--sort") { Description = "self/inclusive/count for rankings; duration for gc. Stack views: Self counts sampled leaves; Inclusive counts each function once per sample; count ranks recorded call paths. Counts are samples, not calls. Inclusive rows overlap.", DefaultValueFactory = _ => "self" };
        var depth = new Option<int?>("--depth") { Description = "Expansion depth, 0-4. Defaults: call 2, element 0. Call trees show instrumented operations, not CPU stacks." };
        var family = new Option<string?>("--family") { Description = "Exact operation family for --view calls, for example layout, frames, composition, input, or initialization." };
        var minFrameMs = new Option<double?>("--min-frame-ms") { Description = "Minimum complete Frame or Reactor render-pass duration for --view hotspots. Default: 16.67 ms." };
        analyze.Arguments.Add(directory);
        foreach (var option in new Option[] { view, limit, offset, maxBytes, from, to, fromMarker, toMarker,
            elementId, type, elementFilter, thread, provider, eventFilter, sort, depth, family, minFrameMs })
        {
            analyze.Options.Add(option);
        }
        Configure(analyze);
        analyze.SetAction(async (parse, token) => await ExecuteAsync(parse, () =>
        {
            var options = new PerfQueryOptions(parse.GetRequiredValue(view), parse.GetValue(limit), parse.GetValue(offset),
                parse.GetValue(maxBytes), parse.GetValue(from), parse.GetValue(to), parse.GetValue(fromMarker),
                parse.GetValue(toMarker), parse.GetValue(elementId), parse.GetValue(type), parse.GetValue(elementFilter),
                parse.GetValue(thread), parse.GetValue(provider), parse.GetValue(eventFilter), parse.GetRequiredValue(sort),
                parse.GetValue(depth), parse.GetValue(family), parse.GetValue(minFrameMs));
            PerfQuery.Validate(options);
            if (parse.GetResult(sort) is { Implicit: false } &&
                !(options.View is "summary" or "elements" or "element" or "components" && options.Sort is "self" or "inclusive" or "count") &&
                !(PerfStackQuery.IsStackView(options.View) && options.Sort is "self" or "inclusive" or "count") &&
                !(options.View == "gc" && options.Sort == "duration"))
            {
                throw new ArgumentException("--sort accepts self/inclusive/count for summary, element, component, and stack rankings, or duration for GC. Calls, frames, and hotspots are longest-first; events and unsorted GC intervals are chronological.");
            }
            var json = parse.GetValue(WinAppRootCommand.JsonOption);
            var result = PerfStackQuery.IsStackView(options.View)
                ? PerfStackQuery.Execute(PerfCaptureDocument.Load(parse.GetRequiredValue(directory)), options)
                : options.View == "resources"
                ? PerfQuery.ExecuteResources(PerfCaptureDocument.Load(parse.GetRequiredValue(directory)), options)
                : PerfQuery.Execute(PerfAnalysisStore.Open(parse.GetRequiredValue(directory), token), options);
            if (json)
            {
                Console.Out.WriteLine(JsonSerializer.Serialize(result, PerfJsonContext.Default.PerfQueryResult));
            }
            else
            {
                var threadDescription = result.PrimaryUiThread is { } primaryThread
                    ? $", primary UI thread {primaryThread}"
                    : "";
                console.MarkupLineInterpolated($"[dim]Capture {result.CaptureId}: {result.View}{threadDescription}, {result.Range.FromMs:F2}-{result.Range.ToMs:F2} ms[/]");
                if (result.DirectCompositionProvider is { } composition &&
                    (options.View == "summary" || options.Family == "composition" ||
                        options.Provider is not null && Guid.Parse(options.Provider) == PerfProviders.DirectComposition))
                {
                    console.WriteLine($"DirectComposition provider: {composition.State}. {composition.Error}");
                }
                if (result.ProcessResources is { } processResources)
                {
                    PrintResources(console, processResources);
                }
                if (result.WindowExperience is { } window)
                {
                    WriteSection(console, "Window experience");
                    if (window.Status == "not-recorded")
                    {
                        console.WriteLine("Window evidence was not recorded for this capture.");
                    }
                    else if (window.Status == "not-observed")
                    {
                        console.WriteLine("No target top-level window was observed in the selected range.");
                    }
                    else
                    {
                        console.WriteLine($"First window observed: {Timing(window.FirstWindowObservedMs)} ms");
                        console.WriteLine($"First visible observation: {Timing(window.FirstVisibleMs)} ms");
                        console.WriteLine($"First responsive observation: {Timing(window.FirstResponsiveMs)} ms");
                        console.WriteLine(
                            $"Response delays: {window.ResponseDelayCount}; " +
                            $"longest sampled interval: {Timing(window.LongestObservedResponseDelayMs)} ms; " +
                            $"unrecovered: {window.UnrecoveredResponseDelayCount}");
                        console.WriteLine(
                            $"Sampling cadence: {window.RequestedCadenceMs} ms; " +
                            $"response-probe timeout: {window.ProbeTimeoutMs} ms");
                        if (window.ProbeErrorCount > 0)
                        {
                            console.WriteLine($"Response probe errors: {window.ProbeErrorCount}");
                        }
                        if (window.ResponseDelays.Count > 0)
                        {
                            console.WriteLine("Longest sampled response intervals (times relative to recording readiness):");
                            foreach (var delay in window.ResponseDelays)
                            {
                                console.WriteLine(FormattableString.Invariant(
                                    $"  {delay.FromMs:F3}-{delay.ToMs:F3} ms ({delay.DurationMs:F3} ms); window {delay.WindowHandle}; thread {delay.ThreadId}; {(delay.Recovered ? "recovered" : "unrecovered")} ({delay.EndReason})"));
                                if (delay.FromMs != delay.ObservedFromMs || delay.ToMs != delay.ObservedToMs)
                                {
                                    console.WriteLine(FormattableString.Invariant(
                                        $"    Observed span: {delay.ObservedFromMs:F3}-{(delay.ObservedToMs is { } end ? end.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) : "not recovered")} ms; clipped to the selected range."));
                                }
                            }
                            console.WriteLine("Use --from-ms and --to-ms with an interval above to query its XAML/GC evidence.");
                        }
                        if (window.ResponseDelaysOmitted > 0)
                        {
                            console.WriteLine($"{window.ResponseDelaysOmitted} more response intervals; narrow the time range or increase --max-bytes.");
                        }
                    }
                }
                if (result.Activity is { } activity)
                {
                    WriteSection(console, "Observed UI-thread activity");
                    console.MarkupLine("[dim]Elapsed occupancy, not CPU utilization[/]");
                    console.MarkupLineInterpolated($"[grey]{"Category",-28} {"Observed ms",11} {"Range %",8}[/]");
                    foreach (var category in activity)
                    {
                        console.WriteLine($"{category.Category,-28} {category.ObservedMs,11:F3} {(category.RangePercent is { } percent ? percent.ToString("F1") : "n/a"),8}");
                    }
                    if (result.ParsingResources is { Count: > 0 } resources)
                    {
                        WriteSection(console, "Parsing by resource");
                        console.MarkupLineInterpolated($"[grey]{"Resource",-42} {"Observed ms",11} {"Count",7}[/]");
                        foreach (var resource in resources)
                        {
                            console.WriteLine($"{ResourceLabel(resource.Resource, 42),-42} {resource.ObservedMs,11:F3} {resource.Count,7}");
                        }
                        if (result.ParsingResourcesOmitted is > 0)
                        {
                            console.WriteLine($"{result.ParsingResourcesOmitted} more resources; use --view parsing for the complete pageable list.");
                        }
                    }
                    WriteSection(console, "Detailed summary");
                }
                if (result.ReactorPasses is { } passes)
                {
                    WriteSection(console, "Reactor render passes");
                    console.WriteLine($"{Passes(passes.Count)}, {passes.TotalMs:F3} ms total; mean={Timing(passes.MeanMs)}; max={Timing(passes.MaxMs)}; p95={Timing(passes.P95Ms)} ms");
                    if (passes.LongestPasses.Count > 0)
                    {
                        console.WriteLine("Longest passes (expand with --view call --id <id>):");
                        foreach (var pass in passes.LongestPasses)
                        {
                            console.WriteLine($"  {pass.Id} {pass.DurationMs:F3} ms" +
                                (ReactorPassRequest(pass.RequesterId, pass.RequesterName, pass.RequestCount) is { } request ? "; " + request : ""));
                        }
                    }
                    if (passes.Requesters is { } requesters)
                    {
                        console.WriteLine("Passes requested by:" + (requesters.Count == 0 ? " no component" : ""));
                        foreach (var requester in requesters)
                        {
                            console.WriteLine($"  {requester.Name}: {Passes(requester.Passes)} ({requester.TotalMs:F3} ms), " +
                                RendersPerPass(requester.Renders, requester.Passes) +
                                (requester.WastedRenders is { } wastedRenders ? $" ({PerPass(wastedRenders, requester.Passes)} wasted)" : ""));
                        }
                        if (passes.UnrequestedPasses is > 0 and var unrequested)
                        {
                            console.WriteLine($"  not requested by a component: {Passes(unrequested)}");
                        }
                    }
                    if (passes.ReconcileEdits is { } edits)
                    {
                        console.WriteLine("Reconcile edits: " + string.Join(", ", edits.Select(edit => $"{edit.Key} {edit.Value}")));
                    }
                    if (passes.WastedWork is { } waste)
                    {
                        console.WriteLine($"Updates that changed nothing: {waste.WastedRenders} of {waste.Updates}; " +
                            (waste.MemoHitRate is { } hitRate
                                ? $"memo hit rate {Percent(hitRate)} ({waste.MemoSkips} skipped, {waste.MemoMisses} rendered past the memo); "
                                : "no memo gate ran; ") +
                            $"setState calls in renders and effects: {waste.StateSets}");
                        foreach (var insight in waste.Insights)
                        {
                            console.WriteLine(insight.Kind == "wasted-renders"
                                ? $"  Wasted renders: {insight.Component}, {insight.WastedRenders} of {insight.Updates} updates changed nothing"
                                : $"  SetState fan-out: {insight.Component}, {insight.MaxStateSets} setState calls in one render or effects run ({insight.StateSets} in range)");
                        }
                    }
                    if (passes.OutsidePassReconciles > 0)
                    {
                        console.WriteLine($"Rows reconciled outside a pass (for example, virtualized list realization): {passes.OutsidePassReconciles}, {passes.OutsidePassReconcileMs:F3} ms");
                    }
                    WriteSection(console, "Components");
                }
                if (result.StackSamples is { } stackSummary)
                {
                    console.WriteLine($"{stackSummary.Source}: {stackSummary.RankedSamples} ranked samples of " +
                        $"{stackSummary.SelectedObservations} selected observations; " +
                        $"{stackSummary.ExternalSamplesExcluded} external observations excluded.");
                    console.WriteLine($"Threads: {options.Thread?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "all recorded threads"}; " +
                        $"sorted by: {options.Sort}; coverage: {(result.Coverage.Complete ? "complete" : "incomplete")}.");
                    console.WriteLine("Sample %: all ranked managed samples in this range/thread, not CPU usage.");
                    if (options.Sort != "count" && result.Rows.Any(row => row.StackSelfSamples is null || row.StackInclusiveSamples is null))
                    {
                        console.WriteLine("n/a: sample counts unavailable after the distinct-row limit; narrow the range or select a thread.");
                    }
                }
                var columnHeaders = PerfStackQuery.IsStackView(result.View)
                    ? options.Sort == "count"
                        ? $"{"Samples",9} {"Managed %",10}  Call path"
                        : $"{"Self",9} {"Self %",8} {"Inclusive",10} {"Incl. %",8}  Function"
                    : result.View == "resources"
                    ? $"{"Time ms",10} {"User CPU ms",12} {"Kernel CPU ms",14} {"Private MiB",12} {"Working MiB",12} {"Threads",8} {"Handles",8}"
                    : result.View == "parsing"
                    ? $"{"Resource",-42} {"Observed ms",11} {"Count",7}"
                    : result.View == "components"
                    ? $"{"Component",-42} {"Inclusive",9} {"Exclusive",10} {"Renders",9}"
                    : $"{"Operation / element",-42} {"Elapsed ms",9} {"Exclusive",10} {"Elem self",9}";
                console.MarkupLineInterpolated($"[grey]{columnHeaders}[/]");
                foreach (var row in result.Rows)
                {
                    if (PerfStackQuery.IsStackView(result.View))
                    {
                        var total = result.StackSamples!.RankedSamples;
                        console.WriteLine(options.Sort == "count"
                            ? $"{row.Count,9} {SamplePercent(row.Count, total),10}  {StackLabel(row.Name!)}"
                            : $"{row.StackSelfSamples?.ToString() ?? "n/a",9} {SamplePercent(row.StackSelfSamples, total),8} " +
                                $"{row.StackInclusiveSamples?.ToString() ?? "n/a",10} {SamplePercent(row.StackInclusiveSamples, total),8}  " +
                                ResourceLabel(StackLabel(row.Name!), Math.Max(24, console.Profile.Width - 41)));
                        continue;
                    }
                    if (row.ResourceSample is { } sample)
                    {
                        console.WriteLine($"{row.TimeMs,10:F2} {sample.UserCpuMs,12:F2} {sample.KernelCpuMs,14:F2} {sample.Values.PrivateBytes / 1048576.0,12:F2} {sample.Values.WorkingSetBytes / 1048576.0,12:F2} {sample.Values.ThreadCount,8} {sample.Values.HandleCount,8}");
                        continue;
                    }
                    if (result.View == "parsing")
                    {
                        console.WriteLine($"{ResourceLabel(row.Name ?? row.Id, 42),-42} {row.InclusiveMs,11:F3} {row.Count,7}");
                        continue;
                    }
                    if (row.Kind == "component")
                    {
                        console.WriteLine($"{ResourceLabel(row.Name ?? row.Id, 42),-42} {Timing(row.InclusiveMs),9} {Timing(row.ExclusiveMs),10} {row.Count,9}");
                        console.WriteLine($"  mean={Timing(row.MeanMs)}; max={Timing(row.MaxMs)}; p95={Timing(row.P95Ms)} ms; instances={row.Instances}; elements created={row.CreatedElements}");
                        if (row.Reasons is { Count: > 0 } reasons)
                        {
                            console.WriteLine("  reasons: " + string.Join(", ", reasons.Select(reason => $"{reason.Key} {reason.Value}")));
                        }
                        if (row.CallSites is { Length: > 0 } sites)
                        {
                            console.WriteLine("  created at: " + string.Join(", ", sites));
                        }
                        if (row.WastedRenders is { } wasted)
                        {
                            console.WriteLine($"  changed nothing={wasted}; " +
                                (row.MemoHitRate is { } hitRate ? $"memo hit rate={Percent(hitRate)} ({row.MemoSkips} skipped, {row.MemoMisses} rendered past the memo); " : "") +
                                $"setState calls={row.StateSets} (max {row.MaxStateSets} in one run)");
                        }
                        if (row.BoundaryOverlaps is > 0)
                        {
                            console.WriteLine($"  boundary overlaps={row.BoundaryOverlaps}; clipped overlap={Timing(row.ClippedOverlapMs)} ms");
                        }
                        if (row.Evidence.Length > 0)
                        {
                            console.WriteLine("  evidence: " + string.Join(", ", row.Evidence));
                        }
                        continue;
                    }
                    var indent = new string(' ', (row.Depth ?? 0) * 2);
                    var label = indent + row.Id + " " +
                        (row.Name ?? row.Event?.Name ?? row.Element?.Type);
                    if (label.Length > 42)
                    {
                        label = label[..39] + "...";
                    }
                    console.WriteLine($"{label,-42} {Timing(row.InclusiveMs),9} {Timing(row.ExclusiveMs),10} {Timing(row.SelfMs),9}");
                    if (row.Call is { } call)
                    {
                        console.WriteLine($"{indent}  thread {call.Thread}, {call.Status}, parent {call.ParentCallId ?? "none"}, {row.ChildCount?.ToString() ?? "unknown"} children");
                        if (ReactorDetail(call.Name, call.Attributes) is { } reactorDetail)
                        {
                            console.WriteLine($"{indent}  {reactorDetail}");
                        }
                        if (row.ClippedOverlapMs != call.DurationMs)
                        {
                            console.WriteLine($"{indent}  overlap with query: {Timing(row.ClippedOverlapMs)} ms");
                        }
                    }
                    if (row.Element is { } element)
                    {
                        console.WriteLine($"{indent}  {element.Id} {element.Type ?? "type not observed"} {element.Source}:{element.Line}" +
                            (element.Component is { } component
                                ? $" (created by Reactor component {component}" +
                                    (element.ComponentCallSite is { } site ? $" at {site})" : ")")
                                : ""));
                    }
                    if (result.View != "summary" && row.Count is { } count)
                    {
                        console.WriteLine($"  count={count}; mean={Timing(row.MeanMs)}; max={Timing(row.MaxMs)}; p95={Timing(row.P95Ms)} ms");
                    }
                    if (row.BoundaryOverlaps is > 0)
                    {
                        console.WriteLine($"  boundary overlaps={row.BoundaryOverlaps}; clipped overlap={Timing(row.ClippedOverlapMs)} ms");
                    }
                    if (row.Event is { } perfEvent)
                    {
                        console.WriteLine($"  time={perfEvent.TimeMs:F3} ms; phase={perfEvent.Phase}; thread={perfEvent.Thread}");
                        if (perfEvent.Fields.Count > 0)
                        {
                            console.WriteLine("  fields: " + string.Join(", ",
                                perfEvent.Fields.OrderBy(field => field.Key, StringComparer.Ordinal)
                                    .Select(field => field.Key + "=" + field.Value)));
                        }
                    }
                    if (row.GcInterval is { } gc)
                    {
                        console.WriteLine($"  CLR instance={gc.ClrInstanceId}; status={gc.Status}; fully suspended={Timing(gc.FullySuspendedMs)} ms; clipped overlap={Timing(row.ClippedOverlapMs)} ms");
                    }
                    if (row.GcOverlap is { } overlap)
                    {
                        console.WriteLine($"  observed GC suspension overlap={overlap.ObservedOverlapMs:F3} ms; intervals={string.Join(", ", overlap.IntervalIds)}; omitted={overlap.OmittedIntervals}");
                    }
                    foreach (var operation in row.DominantOperations ?? [])
                    {
                        console.WriteLine($"{indent}  {operation.Id} {operation.Name} ({operation.Family}): {operation.DurationMs:F3} ms elapsed, {Timing(operation.ExclusiveMs)} ms exclusive");
                        if (ReactorDetail(operation.Name, operation.Attributes) is { } operationDetail)
                        {
                            console.WriteLine($"{indent}    {operationDetail}");
                        }
                        if (operation.Evidence.Length > 0)
                        {
                            console.WriteLine(indent + "    evidence: " + string.Join(", ", operation.Evidence));
                        }
                    }
                    if (result.View != "summary" && row.Evidence.Length > 0)
                    {
                        console.WriteLine(indent + "  evidence: " + string.Join(", ", row.Evidence));
                    }
                    if (row.DepthLimited)
                    {
                        console.WriteLine($"  More children: query --view call --id {row.Id} --depth 2.");
                    }
                }
                if (result.View is not ("summary" or "resources" or "managed-cpu"))
                {
                    console.WriteLine($"GC coverage: {result.GcCoverage?.Availability}; selected-range complete={result.GcCoverage?.Complete}. {result.GcCoverage?.Error}");
                }
                console.WriteLine();
                console.MarkupLineInterpolated($"[dim]Returned {result.Returned}/{result.Total}[/]");
                if (result.NextOffset is { } nextOffset)
                {
                    var nextArguments = new List<string> { "perf", "analyze", parse.GetRequiredValue(directory) };
                    foreach (var option in analyze.Options.Where(option => option != offset))
                    {
                        if (parse.GetResult(option) is { Implicit: false } supplied)
                        {
                            nextArguments.Add(option.Name);
                            nextArguments.AddRange(supplied.Tokens.Select(token => token.Value));
                        }
                    }
                    nextArguments.Add("--offset");
                    nextArguments.Add(nextOffset.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    console.WriteLine("Next page: winapp " + string.Join(' ', nextArguments.Select(WindowsCommandLine.EscapeArgument)));
                }
            }
            if (!result.Coverage.Complete)
            {
                var message = json
                    ? "Partial evidence returned. See coverage.reasons and the capture/cache manifests."
                    : "Results may be incomplete:" + Environment.NewLine +
                        string.Join(Environment.NewLine, result.Coverage.Reasons.Select(reason => "- " + reason));
                EmitError(json, "partial_data", message, true);
                return Task.FromResult(1);
            }
            return Task.FromResult(0);
        }));
        Subcommands.Add(analyze);
    }

    private static void Configure(Command command)
    {
        command.Options.Add(WinAppRootCommand.JsonOption);
        command.Options.Add(WinAppRootCommand.VerboseOption);
        command.Options.Add(WinAppRootCommand.QuietOption);
    }

    internal static void PrintResources(IAnsiConsole console, PerfResourceSummary resources)
    {
        WriteSection(console, "Process resources");
        console.MarkupLineInterpolated($"[dim]{resources.SampleCount} samples; {resources.Availability}; sampling failures: {resources.FailedSamples}[/]");
        if (resources.LastError is { } error)
        {
            console.WriteLine("Process counter error: " + error);
        }
        if (resources.First is not { } first || resources.Last is not { } last ||
            resources.MaximumObserved is not { } maximum)
        {
            return;
        }
        console.WriteLine($"Observed span: {resources.FirstSampleMs:F2}-{resources.LastSampleMs:F2} ms; CPU: {Timing(resources.TotalCpuMs)} ms (user {Timing(resources.UserCpuMs)}, kernel {Timing(resources.KernelCpuMs)}).");
        console.WriteLine($"{"Metric",-20} {"First",12} {"Last",12} {"Observed max",14}");
        console.WriteLine($"{"Private MiB",-20} {first.PrivateBytes / 1048576.0,12:F2} {last.PrivateBytes / 1048576.0,12:F2} {maximum.PrivateBytes / 1048576.0,14:F2}");
        console.WriteLine($"{"Working set MiB",-20} {first.WorkingSetBytes / 1048576.0,12:F2} {last.WorkingSetBytes / 1048576.0,12:F2} {maximum.WorkingSetBytes / 1048576.0,14:F2}");
        console.WriteLine($"{"Threads",-20} {first.ThreadCount,12} {last.ThreadCount,12} {maximum.ThreadCount,14}");
        console.WriteLine($"{"Handles",-20} {first.HandleCount,12} {last.HandleCount,12} {maximum.HandleCount,14}");
        console.WriteLine("Counters cover the bound process only. One-second sampling can miss spikes; CPU spans observed samples, not the entire startup. Timeline CPU values are cumulative since process creation.");
    }

    private static string ResourceLabel(string value, int width)
    {
        if (value.Length <= width)
        {
            return value;
        }
        var available = width - 3;
        var fileNameLength = value.Length - Math.Max(value.LastIndexOf('/'), value.LastIndexOf('\\')) - 1;
        var suffixLength = Math.Min(available, Math.Max(available / 2, fileNameLength));
        return value[..(available - suffixLength)] + "..." + value[^suffixLength..];
    }

    private static void WriteSection(IAnsiConsole console, string title)
    {
        console.WriteLine();
        console.Write(new Rule($"[bold]{Markup.Escape(title)}[/]").LeftJustified().RuleStyle("grey35"));
    }

    private static async Task<int> ExecuteAsync(ParseResult parse, Func<Task<int>> action)
    {
        try
        {
            return await action();
        }
        catch (Exception ex)
        {
            EmitError(parse.GetValue(WinAppRootCommand.JsonOption),
                ex is ArgumentException ? "invalid_arguments" : ex is OperationCanceledException ? "cancelled" : "performance_error",
                ex.Message);
            return 1;
        }
    }

    internal static void EmitError(bool json, string code, string message, bool partial = false)
    {
        if (json)
        {
            Console.Error.WriteLine(JsonSerializer.Serialize(new PerfCommandError(code, message, partial),
                PerfJsonContext.Default.PerfCommandError));
        }
        else
        {
            Console.Error.WriteLine(message);
        }
    }

    internal static void PrintCapture(PerfCaptureDocument capture, bool json, IAnsiConsole console,
        string operation, string? markerName = null)
    {
        if (json)
        {
            Console.Out.WriteLine(JsonSerializer.Serialize(capture, PerfJsonContext.Default.PerfCaptureDocument));
        }
        else
        {
            if (operation == "status")
            {
                console.WriteLine($"Capture state: {capture.State}.");
                if (capture.StopReason is { } reason)
                {
                    console.WriteLine($"Stop reason: {reason}.");
                }
            }
            else if (capture.State != "failed")
            {
                switch (operation)
                {
                    case "start":
                        console.WriteLine($"Capture ID: {capture.Id}");
                        console.WriteLine($"Stop: winapp perf stop {capture.Id}");
                        break;
                    case "mark":
                        console.WriteLine($"Added mark {markerName}");
                        break;
                    case "stop":
                        console.WriteLine("Recording stopped.");
                        break;
                }
            }
            if (operation == "mark")
            {
                // Capture warnings were reported by start and are repeated by status and stop.
                return;
            }
            foreach (var warning in capture.Warnings)
            {
                console.WriteLine(warning);
            }
            foreach (var state in capture.ProviderStates.Where(p => p.State == "unavailable"))
            {
                console.WriteLine($"Optional provider {state.Id} unavailable: {state.Error}");
            }
            if (capture.ProcessResources is { FailedSamples: > 0 } resources)
            {
                console.WriteLine($"Process resource sampling failed {resources.FailedSamples} times: {resources.LastError}");
            }
        }
    }

    private static string Timing(double? value) => value?.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) ?? "unknown";

    private static string Percent(double fraction) => (fraction * 100).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + "%";

    private static string SamplePercent(int? count, long total) =>
        count is { } value && total > 0 ? Percent((double)value / total) : "n/a";

    internal static string StackLabel(string name) =>
        string.Join(" -> ", name.Split(" -> ", StringSplitOptions.None).Select(frame =>
        {
            var parameters = frame.IndexOf('(');
            var signature = parameters >= 0 ? frame[..parameters] : frame;
            var typeStart = 0;
            var memberStart = 0;
            var nesting = 0;
            for (var index = 0; index < signature.Length; index++)
            {
                var character = signature[index];
                if (character is '[' or '<')
                {
                    nesting++;
                }
                else if (character is ']' or '>')
                {
                    nesting--;
                }
                else if (character == '.' && nesting == 0 && (index == 0 || signature[index - 1] != '.'))
                {
                    typeStart = memberStart;
                    memberStart = index + 1;
                }
            }
            return signature[typeStart..] + (parameters >= 0 ? "(...)" : "");
        }));

    private static string Passes(int count) => $"{count} {(count == 1 ? "pass" : "passes")}";

    /// <summary>An average with at most one decimal, so a rare but real cost never reads as 0.</summary>
    private static string PerPass(int total, int passes) => total > 0 && total * 20L < passes
        ? "<0.1"
        : ((double)total / passes).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);

    internal static string RendersPerPass(int renders, int passes) =>
        PerPass(renders, passes) is var average && average == "1" ? "1 render per pass" : $"{average} renders per pass";

    private static string? ReactorPassRequest(string? requesterId, string? requesterName, int? requestCount) =>
        requesterId is null ? null :
        (requesterId == "0" ? "not requested by a component" : $"requested by {requesterName} (component {requesterId})") +
        (requestCount is { } count ? $", {count} {(count == 1 ? "request" : "requests")}" : "");

    /// <summary>One line describing what a Reactor span recorded, or null when it recorded nothing extra.</summary>
    private static string? ReactorDetail(string name, Dictionary<string, string>? attributes)
    {
        if (attributes is null)
        {
            return null;
        }
        if (name == ReactorEventDecoder.RenderPass)
        {
            return ReactorPassRequest(attributes.GetValueOrDefault("requesterId"), attributes.GetValueOrDefault("requesterName"),
                int.TryParse(attributes.GetValueOrDefault("requestCount"), out var count) ? count : null);
        }
        if (name == ReactorEventDecoder.Reconcile && attributes.ContainsKey("inserted"))
        {
            return "edits: " + string.Join(", ", PerfQuery.ReconcileEditNames
                .Select(edit => $"{edit} {attributes.GetValueOrDefault(edit, "?")}"));
        }
        var details = new List<string>();
        if (ReactorEventDecoder.ComponentName(name) is not null)
        {
            if (ReactorEventDecoder.CallSite(attributes) is { } site)
            {
                details.Add("created at " + site);
            }
            // Schema revision 3: what the render changed and whether a memo gate let it through.
            if (ReactorEventDecoder.Count(attributes, "changes") is { } changes)
            {
                details.Add(changes == 0 && attributes.GetValueOrDefault("reason") != "mount"
                    ? "changed nothing"
                    : $"{changes} {(changes == 1 ? "control" : "controls")} changed in its subtree");
            }
            if (ReactorEventDecoder.Flag(attributes, "memoMiss") == true)
            {
                details.Add("rendered past its memo");
            }
        }
        if ((ReactorEventDecoder.ComponentName(name) is not null || name == ReactorEventDecoder.Effects) &&
            ReactorEventDecoder.Count(attributes, "ownStateSets") is { } stateSets && stateSets > 0)
        {
            details.Add($"{stateSets} setState {(stateSets == 1 ? "call" : "calls")}");
        }
        return details.Count > 0 ? string.Join("; ", details) : null;
    }

    internal static bool IsDescendant(ParseResult parse)
    {
        for (Command? command = parse.CommandResult.Command; command is not null;
            command = command.Parents.OfType<Command>().FirstOrDefault())
        {
            if (command.Name == "perf")
            {
                return true;
            }
        }
        return false;
    }
}

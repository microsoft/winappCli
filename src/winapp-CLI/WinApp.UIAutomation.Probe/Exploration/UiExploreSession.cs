// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;

namespace WinApp.UIAutomation.Probe.Exploration;

internal sealed partial class UiExploreSession
{
    private readonly IUiExploreWorker worker;
    private readonly UiExploreOptions options;
    private readonly UiExplorationSnapshot? baseline;
    private readonly string? scope;
    private string? page;
    private DateTime phaseDeadline = DateTime.UtcNow.AddSeconds(30);
    private bool restoring;

    internal UiExploreReport Report { get; }
    internal string ReportPath => Path.Combine(options.Output, "exploration.json");

    internal UiExploreSession(IUiExploreWorker worker, UiExploreOptions options, UiExploreReport? report = null)
    {
        this.worker = worker;
        this.options = options;
        Report = report ?? new UiExploreReport
        {
            Target = worker.Target, Options = options, DeadlineUtc = DateTime.UtcNow.AddSeconds(options.TimeoutSeconds),
            Status = "ready",
        };
        if (Report.Target != worker.Target) { throw new UiExploreStoppedException("target_changed"); }
        baseline = Report.RestorationBaseline;
        scope = Report.NavigationScope;
        page = Report.ActivePage;
        snapshot = Report.Checkpoint;
        nodes = (snapshot?.Nodes ?? []).ToDictionary(node => node.RuntimeId, StringComparer.Ordinal);
    }

    internal static UiExploreReport ReadReport(string path) =>
        JsonSerializer.Deserialize(File.ReadAllText(path), UiExploreJsonContext.Default.UiExploreReport)
            is { Version: 1, Options: not null, RestorationBaseline: not null, Checkpoint: not null } report
                ? report : throw new UiExploreStoppedException("invalid_session_report");

    internal static async Task<UiExploreSession> StartAsync(IUiExploreWorker worker, UiExploreOptions options,
        CancellationToken cancellationToken)
    {
        if (Directory.Exists(options.Output) || File.Exists(options.Output))
        {
            throw new IOException("Choose a new output directory; existing evidence is never overwritten.");
        }
        worker.VerifyTarget();
        var initial = await worker.ObserveAsync(cancellationToken);
        var report = new UiExploreReport
        {
            Target = worker.Target, Options = options, DeadlineUtc = DateTime.UtcNow.AddSeconds(options.TimeoutSeconds),
            NavigationScope = DiscoverNavigationScope(initial), InitialObservation = initial,
            RestorationBaseline = initial, Checkpoint = initial, Status = "ready",
        };
        if (options.Resume is not null)
        {
            var previous = ReadReport(options.Resume);
            if (previous.Target != report.Target || previous.Restoration.Status != "restored"
                || previous.NavigationScope != report.NavigationScope || previous.Checkpoint is null
                || previous.Actions.Any(action => action.Status == "unknown")
                || !SameBoundary(previous.Checkpoint, initial, report.NavigationScope))
            {
                throw new UiExploreStoppedException("resume_boundary_unverified");
            }
            report.PreviousReport = Path.GetFullPath(options.Resume);
            report.RestorationBaseline = previous.RestorationBaseline;
            report.Routes = previous.Routes;
            report.CompletedScrolls = previous.CompletedScrolls;
            foreach (var route in report.Routes.Where(route => route.Status is "pending" or "in_progress"
                || route.Status == "unvisited" && route.Reason is "action_limit" or "state_limit" or "session_deadline" or "page_limit"))
            {
                route.Status = "pending";
                route.Reason = null;
            }
        }
        Directory.CreateDirectory(options.Output);
        var session = new UiExploreSession(worker, options, report);
        session.UpdateRoutes(initial);
        if (report.NavigationScope is null)
        {
            session.AddRoute("window", "window", session.nodes[initial.RootRuntimeId]);
            report.Limitations = [.. report.Limitations, "No supported main navigation menu was found; only the current window is explored."];
        }
        session.Save();
        return session;
    }

    internal UiExploreStepResult Result() => new(ReportPath, Report.Status,
        Report.States.LastOrDefault()?.Id, page, Report.StopReason, Report.States.Count, Report.ActionsUsed, Report.Restoration,
        worker.Target.ProcessId, worker.Target.WindowHandle, Report.States.LastOrDefault()?.Evidence);

    internal string ResultJson() => JsonSerializer.Serialize(Result(), UiExploreJsonContext.Default.UiExploreStepResult);

    internal async Task AdvanceAsync(CancellationToken cancellationToken)
    {
        if (Report.Status is "stopped" or "finished") { return; }
        if (Report.DeadlineUtc <= DateTime.UtcNow) { Stop("session_deadline"); return; }
        if (Report.Status == "awaiting_completion")
        {
            try { cancellationToken.ThrowIfCancellationRequested(); worker.VerifyTarget(); }
            catch (Exception ex) when (ex is not (OutOfMemoryException or UiExploreInfrastructureException))
            {
                Stop(ex is OperationCanceledException ? "cancelled" : ex is UiExploreStoppedException ? ex.Message : "target_unavailable");
            }
            return;
        }
        if (Report.Actions.Any(action => action.Status == "unknown")) { Stop("uncertain_action"); return; }
        phaseDeadline = DateTime.UtcNow.AddSeconds(30);
        try
        {
            var current = await SettledAsync(cancellationToken);
            ConfirmCheckpoint(current);
            while (true)
            {
                CheckActionBudget();
                if (page is null)
                {
                    if (options.MaxPages > 0 && CompletedPages() >= options.MaxPages) { Stop("page_limit"); return; }
                    var route = scope is null ? Report.Routes.FirstOrDefault(route => route.Kind == "window" && route.Status == "pending")
                        : NextNavigationRoute(Report.Routes);
                    if (route is null) { Stop("discovered_permitted_routes_accounted"); return; }
                    if (!await EnterPageAsync(route, cancellationToken)) { continue; }
                    current = await SettledAsync(cancellationToken);
                    Yield(current);
                    return;
                }
                current = await SettledAsync(cancellationToken);
                CheckPage(current);
                if (await AdvanceScrollAsync(current, cancellationToken)) { return; }
                current = await SettledAsync(cancellationToken);
                foreach (var tab in current.Tabs.Where(tab => tab.Selected))
                {
                    var selected = Report.Routes.Single(route => route.Key == $"{page}:tab:{tab.GroupId}:{tab.RuntimeId}");
                    selected.Status = "visited";
                    selected.Reason = null;
                }
                var pending = Report.Routes.FirstOrDefault(route => route.Kind == "tab" && route.Page == page
                    && route.Status == "pending" && route.Available);
                if (pending is not null)
                {
                    var selected = current.Tabs.Where(tab => tab.GroupId == pending.Group && tab.Selected).ToArray();
                    if (selected.Length != 1) { pending.Status = "unvisited"; pending.Reason = "tab_selection_ambiguous"; continue; }
                    if (!Report.OriginalTabs.Any(tab => tab.GroupId == selected[0].GroupId))
                    {
                        Report.OriginalTabs = [.. Report.OriginalTabs, selected[0]];
                    }
                    await SelectTabAsync(selected[0], pending.RuntimeId, cancellationToken);
                    Yield(await SettledAsync(cancellationToken));
                    return;
                }
                await RestoreTabsAsync(cancellationToken);
                Report.OriginalTabs = [];
                foreach (var unvisited in Report.Routes.Where(route => route.Page == page
                    && route.Kind is "tab" or "scroll" && route.Status == "pending"))
                {
                    unvisited.Status = "unvisited";
                    unvisited.Reason = !nodes.TryGetValue(unvisited.RuntimeId, out var candidate) ? "candidate_disappeared"
                        : !candidate.Enabled ? "disabled" : candidate.Available ? "candidate_disappeared"
                        : unvisited.Kind == "tab" ? "offscreen_tab" : "offscreen_scroll_container";
                }
                var completed = Report.Routes.Single(route => route.Key == page);
                completed.Status = "visited";
                completed.Reason = null;
                page = Report.ActivePage = null;
                Save();
            }
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or UiExploreInfrastructureException))
        {
            Stop(ex is OperationCanceledException ? "cancelled" : ex is UiExploreStoppedException ? ex.Message : "exploration_failed");
            Report.Error = ex.Data["workerFailure"] as string
                ?? (ex is not (OperationCanceledException or UiExploreStoppedException) ? ex.Message : null);
            Save();
        }
    }

    internal async Task CompleteAsync(string state, CancellationToken cancellationToken)
    {
        var pending = Report.States.LastOrDefault();
        if (pending?.Id != state) { throw new UiExploreStoppedException("state_token_mismatch"); }
        if (pending.Status == "consumed") { return; }
        if (Report.Status != "awaiting_completion") { throw new UiExploreStoppedException("session_not_awaiting_completion"); }
        phaseDeadline = DateTime.UtcNow.AddSeconds(30);
        try
        {
            var current = await ObserveAsync(cancellationToken);
            if (!SameBoundary(pending.Observation, current, scope)) { throw new UiExploreStoppedException("state_boundary_changed"); }
            pending.Status = "consumed";
            Report.Status = "ready";
            Report.Checkpoint = current;
            Save();
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or UiExploreInfrastructureException))
        {
            Stop(ex is OperationCanceledException ? "cancelled" : ex is UiExploreStoppedException ? ex.Message : "exploration_failed");
        }
    }

    internal async Task FinishAsync(CancellationToken cancellationToken)
    {
        if (Report.Status == "finished") { return; }
        if (Report.Actions.Any(action => action.Status == "unknown")
            || Report.StopReason is not (null or "page_limit" or "state_limit" or "action_limit"
                or "session_deadline" or "discovered_permitted_routes_accounted"))
        {
            Report.Restoration.Reason = "boundary_or_uncertain_action";
            Save();
            return;
        }
        restoring = true;
        phaseDeadline = DateTime.UtcNow.AddSeconds(15);
        try
        {
            var current = await ObserveAsync(cancellationToken);
            ConfirmCheckpoint(current);
            await RestoreAsync(cancellationToken);
            Report.Checkpoint = await ObserveAsync(cancellationToken);
            Report.Restoration.Status = "restored";
            Report.Status = "finished";
            Report.StopReason ??= "session_finished";
            foreach (var route in Report.Routes.Where(route => route.Status is "pending" or "in_progress"))
            {
                route.Status = "unvisited";
                route.Reason = Report.StopReason;
            }
            foreach (var state in Report.States.Where(state => state.Status == "pending")) { state.Status = "unconsumed"; }
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or UiExploreInfrastructureException))
        {
            Report.Restoration.Status = "incomplete";
            Report.Restoration.Reason = ex.Message;
        }
        finally { restoring = false; Save(); }
    }

    private async Task<bool> EnterPageAsync(UiExploreRoute route, CancellationToken cancellationToken)
    {
        if (scope is not null)
        {
            var ancestors = new Stack<UiExploreRoute>();
            for (var parent = route.Parent; !string.IsNullOrEmpty(parent);)
            {
                var ancestor = Report.Routes.Single(item => item.Key == parent);
                ancestors.Push(ancestor);
                parent = ancestor.Parent;
            }
            while (ancestors.TryPop(out var ancestor))
            {
                if (nodes.TryGetValue(ancestor.RuntimeId, out var category)
                    && category.Expansion == "ExpandCollapseState_Collapsed")
                {
                    if (!category.Available) { await NavigateAsync(ancestor, "reveal", cancellationToken); }
                    await NavigateAsync(ancestor, "expand", cancellationToken);
                }
            }
            _ = await SettledAsync(cancellationToken);
        }
        if (!nodes.TryGetValue(route.RuntimeId, out var node))
        {
            route.Status = "unvisited"; route.Reason = "candidate_disappeared"; return false;
        }
        if (!node.Enabled) { route.Status = "unvisited"; route.Reason = "disabled"; return false; }
        if (!node.Available)
        {
            if (!node.ScrollItem) { route.Status = "unvisited"; route.Reason = "offscreen_without_scroll_item"; return false; }
            await NavigateAsync(route, "reveal", cancellationToken);
            node = nodes[route.RuntimeId];
        }
        if (node.Expansion == "ExpandCollapseState_Collapsed") { await NavigateAsync(route, "expand", cancellationToken); node = nodes[route.RuntimeId]; }
        if (node.Expansion == "ExpandCollapseState_Expanded")
        {
            route.Status = "visited"; route.Reason = "expanded_navigation_category_only"; return false;
        }
        if (scope is not null && !node.SelectionItem)
        {
            route.Status = "unvisited"; route.Reason = "unsupported_navigation_selection"; return false;
        }
        if (scope is not null && !node.Selected && !await NavigateAsync(route, "select", cancellationToken))
        {
            route.Status = "unvisited"; route.Reason = "selection_verified_no_effect"; return false;
        }
        route.Status = "in_progress";
        page = Report.ActivePage = route.Key;
        var current = await SettledAsync(cancellationToken);
        Report.OriginalTabs = current.Tabs.Where(tab => tab.Selected).ToArray();
        return true;
    }

    private void Yield(UiExplorationSnapshot current)
    {
        CheckPage(current);
        var directory = Path.Combine(options.Output, "states");
        Directory.CreateDirectory(directory);
        var evidence = Path.Combine(directory, $"state-{Report.States.Count:D4}.json");
        File.WriteAllText(evidence, JsonSerializer.Serialize(current, ProbeJsonContext.Default.UiExplorationSnapshot));
        Report.States.Add(new UiExploreState
        {
            Id = $"{Report.SessionId}:{Report.States.Count:D4}", Page = page!, Observation = current, Evidence = evidence,
        });
        Report.Checkpoint = current;
        Report.Status = "awaiting_completion";
        Save();
    }

    private void ConfirmCheckpoint(UiExplorationSnapshot current)
    {
        if (Report.Checkpoint is not null && !SameBoundary(Report.Checkpoint, current, scope))
        {
            throw new UiExploreStoppedException("state_boundary_changed");
        }
    }

    internal static bool SameBoundary(UiExplorationSnapshot expected, UiExplorationSnapshot actual, string? scope)
    {
        if (expected.RootRuntimeId != actual.RootRuntimeId || expected.Width != actual.Width
            || expected.Height != actual.Height || expected.Dpi != actual.Dpi) { return false; }
        foreach (var tab in expected.Tabs.Where(tab => tab.Selected))
        {
            if (!actual.Tabs.Any(now => now.GroupId == tab.GroupId && now.RuntimeId == tab.RuntimeId && now.Selected)) { return false; }
        }
        foreach (var scroll in expected.ScrollContainers)
        {
            if (!actual.ScrollContainers.Any(now => now.RuntimeId == scroll.RuntimeId && now.Axis == scroll.Axis
                && Math.Abs(now.Percent - scroll.Percent) < 0.01 && Math.Abs(now.ViewSizePercent - scroll.ViewSizePercent) < 0.0001))
            {
                return false;
            }
        }
        var expectedNodes = (expected.Nodes ?? []).ToDictionary(node => node.RuntimeId, StringComparer.Ordinal);
        var actualNodes = (actual.Nodes ?? []).ToDictionary(node => node.RuntimeId, StringComparer.Ordinal);
        foreach (var node in expectedNodes.Values.Where(node => node.ClassName == NavigationClass && scope is not null
            && IsDescendant(expectedNodes, node.RuntimeId, scope)))
        {
            if (!actualNodes.TryGetValue(node.RuntimeId, out var now) || now.Selected != node.Selected || now.Expansion != node.Expansion)
            {
                return false;
            }
        }
        return true;
    }

    private void PreparePhase()
    {
        var seconds = (phaseDeadline - DateTime.UtcNow).TotalSeconds;
        if (seconds <= 0) { throw new UiExploreStoppedException(restoring ? "restoration_deadline" : "step_deadline"); }
        if (!restoring) { seconds = Math.Min(seconds, (Report.DeadlineUtc - DateTime.UtcNow).TotalSeconds); }
        if (seconds <= 0) { throw new UiExploreStoppedException("session_deadline"); }
        worker.Timeout = TimeSpan.FromSeconds(Math.Min(10, seconds));
        worker.VerifyTarget();
    }

    private void CheckActionBudget()
    {
        PreparePhase();
        if (restoring) { return; }
        if (Report.ActionsUsed >= options.MaxActions) { throw new UiExploreStoppedException("action_limit"); }
        if (Report.States.Count >= options.MaxStates) { throw new UiExploreStoppedException("state_limit"); }
    }

    private UiExploreAction NewAction(string kind, string identity, string? name = null, string? axis = null)
    {
        var action = new UiExploreAction { Kind = kind, RuntimeId = identity, Page = page, Name = name, Axis = axis,
            Restoration = restoring || kind == "scroll-restore" };
        Report.Actions.Add(action);
        if (!restoring) { Report.ActionsUsed++; }
        Save();
        return action;
    }

    private int CompletedPages() => Report.Routes.Count(route => route.Kind is "navigation" or "window"
        && route.Status == "visited" && route.Reason is null);

    private void Stop(string reason)
    {
        Report.Status = "stopped";
        Report.StopReason = reason;
        foreach (var route in Report.Routes.Where(route => route.Status is "pending" or "in_progress"))
        {
            route.Status = "unvisited";
            route.Reason = reason;
        }
        Save();
    }

    private void Save()
    {
        Report.ActivePage = page;
        Report.ElapsedMilliseconds = (long)(DateTime.UtcNow - Report.StartedUtc).TotalMilliseconds;
        var temporary = $"{ReportPath}.tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(Report, UiExploreJsonContext.Default.UiExploreReport));
        File.Move(temporary, ReportPath, overwrite: true);
    }
}

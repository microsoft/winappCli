// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;
using System.Globalization;

namespace WinApp.UIAutomation.Probe.Exploration;

internal sealed partial class UiExploreSession
{
    private static string ScrollKey(string pageKey, string identity, string axis) => $"{pageKey}:scroll:{identity}:{axis}";
    private static string TabState(UiExplorationSnapshot current) => string.Join('|',
        current.Tabs.Where(tab => tab.Selected).OrderBy(tab => tab.GroupId).ThenBy(tab => tab.RuntimeId)
            .Select(tab => $"{tab.GroupId}:{tab.RuntimeId}"));

    private static string ScrollProfile(UiExplorationSnapshot current, UiExplorationScroll scroll)
    {
        var parents = new HashSet<string>(StringComparer.Ordinal);
        for (var parent = scroll.ParentScrollId; parent is not null && parents.Add(parent);)
        {
            parent = current.ScrollContainers.FirstOrDefault(container => container.RuntimeId == parent)?.ParentScrollId;
        }
        return $"{TabState(current)}|{string.Join('|', current.ScrollContainers.Where(container => parents.Contains(container.RuntimeId)
            || container.RuntimeId == scroll.RuntimeId && container.Axis != scroll.Axis)
            .OrderBy(container => container.RuntimeId).ThenBy(container => container.Axis)
            .Select(container => $"{container.RuntimeId}:{container.Axis}:{container.Percent.ToString("F2", CultureInfo.InvariantCulture)}"))}";
    }

    private void CheckPage(UiExplorationSnapshot current)
    {
        if (scope is not null && page is not null && current.Nodes!.Count(node => node.Selected
            && node.RuntimeId == Report.Routes.Single(route => route.Key == page).RuntimeId) != 1)
        {
            throw new UiExploreStoppedException("navigation_selection_changed");
        }
        foreach (var frame in Report.ScrollStack)
        {
            var position = current.ScrollContainers.SingleOrDefault(scroll => scroll.RuntimeId == frame.RuntimeId && scroll.Axis == frame.Axis);
            if (position is null || Math.Abs(position.Percent - frame.Position.Percent) >= 0.01
                || Math.Abs(position.ViewSizePercent - frame.Position.ViewSizePercent) >= 0.0001)
            {
                throw new UiExploreStoppedException("scroll_frame_changed");
            }
        }
    }

    private async Task<bool> AdvanceScrollAsync(UiExplorationSnapshot current, CancellationToken cancellationToken)
    {
        while (true)
        {
            CheckPage(current);
            Report.Checkpoint = current;
            var frame = Report.ScrollStack.LastOrDefault();
            var profile = TabState(current);
            var candidate = current.ScrollContainers.FirstOrDefault(scroll => IsPageScroll(current, scroll.RuntimeId)
                && (frame is null || scroll.ParentScrollId == frame.RuntimeId
                    || scroll.RuntimeId == frame.RuntimeId && scroll.Axis != frame.Axis)
                && !Report.ScrollStack.Any(active => active.RuntimeId == scroll.RuntimeId && active.Axis == scroll.Axis)
                && !Report.CompletedScrolls.Any(completed => completed.Page == page && completed.RuntimeId == scroll.RuntimeId
                    && completed.Axis == scroll.Axis && completed.Profile == ScrollProfile(current, scroll)
                    && Math.Abs(completed.ViewSizePercent - scroll.ViewSizePercent) < 0.0001));
            if (candidate is not null)
            {
                CheckActionBudget();
                PreparePhase();
                var position = (await worker.ScrollAsync(candidate.RuntimeId, candidate.Axis, "read", null, null, cancellationToken)).After!;
                frame = new UiExploreScrollFrame
                {
                    RuntimeId = candidate.RuntimeId, Axis = candidate.Axis, TabState = profile, Original = position, Position = position,
                };
                Report.ScrollStack.Add(frame);
                Save();
                if (position.Percent > 0.01)
                {
                    await MoveScrollAsync(frame, "top", null, cancellationToken);
                    Yield(await SettledAsync(cancellationToken));
                    return true;
                }
                current = await SettledAsync(cancellationToken);
                continue;
            }
            if (frame is null) { return false; }
            if (frame.TabState != profile) { throw new UiExploreStoppedException("tab_state_changed"); }
            if (frame.Position.Percent < 99.99)
            {
                await MoveScrollAsync(frame, "down", null, cancellationToken);
                Yield(await SettledAsync(cancellationToken));
                return true;
            }
            var completedContainer = current.ScrollContainers.Single(scroll => scroll.RuntimeId == frame.RuntimeId && scroll.Axis == frame.Axis);
            Report.CompletedScrolls.Add(new(page!, frame.RuntimeId, frame.Axis, ScrollProfile(current, completedContainer), frame.Position.ViewSizePercent));
            var route = Report.Routes.Single(route => route.Key == ScrollKey(page!, frame.RuntimeId, frame.Axis));
            route.Status = "visited";
            route.Reason = null;
            if (Math.Abs(frame.Position.Percent - frame.Original.Percent) >= 0.01)
            {
                await MoveScrollAsync(frame, "restore", frame.Original.Percent, cancellationToken);
            }
            Report.ScrollStack.RemoveAt(Report.ScrollStack.Count - 1);
            current = await SettledAsync(cancellationToken);
            Report.Checkpoint = current;
            Save();
        }
    }

    private async Task MoveScrollAsync(UiExploreScrollFrame frame, string operation, double? destination,
        CancellationToken cancellationToken)
    {
        CheckActionBudget();
        var action = NewAction($"scroll-{operation}", frame.RuntimeId, axis: frame.Axis);
        action.Before = frame.Position;
        Save();
        PreparePhase();
        var result = await worker.ScrollAsync(frame.RuntimeId, frame.Axis, operation, frame.Position, destination, cancellationToken);
        action.After = result.After ?? throw new UiExploreStoppedException("scroll_action_unverified");
        if (operation == "down" && action.After.Percent <= frame.Position.Percent + 0.01
            || operation == "top" && action.After.Percent > 0.01
            || operation == "restore" && Math.Abs(action.After.Percent - destination!.Value) >= 0.01)
        {
            throw new UiExploreStoppedException("scroll_action_unverified");
        }
        frame.Position = action.After;
        action.Status = "applied";
        Save();
    }

    private async Task SelectTabAsync(UiExplorationTab selected, string destination, CancellationToken cancellationToken)
    {
        CheckActionBudget();
        var action = NewAction("select-tab", destination);
        PreparePhase();
        var current = await worker.SelectTabAsync(selected.GroupId, selected.RuntimeId, destination, cancellationToken);
        UpdateRoutes(current);
        if (current.Tabs.Count(tab => tab.GroupId == selected.GroupId && tab.RuntimeId == destination && tab.Selected) != 1)
        {
            throw new UiExploreStoppedException("tab_action_unverified");
        }
        action.Status = "applied";
        Report.Checkpoint = current;
        Save();
    }

    private async Task RestoreTabsAsync(CancellationToken cancellationToken)
    {
        foreach (var original in Report.OriginalTabs)
        {
            var current = await SettledAsync(cancellationToken);
            var selected = current.Tabs.Where(tab => tab.GroupId == original.GroupId && tab.Selected).ToArray();
            if (selected.Length != 1) { throw new UiExploreStoppedException("tab_restoration_unverified"); }
            if (selected[0].RuntimeId != original.RuntimeId) { await SelectTabAsync(selected[0], original.RuntimeId, cancellationToken); }
        }
    }

    private async Task RestoreAsync(CancellationToken cancellationToken)
    {
        while (Report.ScrollStack.LastOrDefault() is { } frame)
        {
            if (Math.Abs(frame.Position.Percent - frame.Original.Percent) >= 0.01)
            {
                await MoveScrollAsync(frame, "restore", frame.Original.Percent, cancellationToken);
            }
            Report.ScrollStack.RemoveAt(Report.ScrollStack.Count - 1);
        }
        await RestoreTabsAsync(cancellationToken);
        Report.OriginalTabs = [];
        page = Report.ActivePage = null;
        if (scope is null)
        {
            await RestoreBaselineContentAsync(cancellationToken);
            return;
        }
        var originalSelected = baseline!.Nodes!.Where(node => node.Selected
            && IsDescendant(baseline.Nodes!, node.RuntimeId, scope)).ToArray();
        if (originalSelected.Length != 1) { throw new UiExploreStoppedException("original_navigation_selection_ambiguous"); }
        _ = await ObserveAsync(cancellationToken);
        var originalRoute = Report.Routes.SingleOrDefault(route => route.Kind == "navigation"
            && route.RuntimeId == originalSelected[0].RuntimeId) ?? throw new UiExploreStoppedException("original_navigation_missing");
        if (!nodes.TryGetValue(originalRoute.RuntimeId, out var selected)) { throw new UiExploreStoppedException("original_navigation_missing"); }
        if (!selected.Available) { await NavigateAsync(originalRoute, "reveal", cancellationToken); }
        if (!selected.Selected) { await NavigateAsync(originalRoute, "select", cancellationToken); }
        foreach (var route in Report.Routes.Where(route => route.Kind == "navigation" && route.ExpandedByExplorer)
            .OrderByDescending(route => route.Key.Count(character => character == '/')))
        {
            _ = await ObserveAsync(cancellationToken);
            if (nodes.TryGetValue(route.RuntimeId, out var category) && category.Expansion == "ExpandCollapseState_Expanded")
            {
                if (!category.Available) { await NavigateAsync(route, "reveal", cancellationToken); }
                await NavigateAsync(route, "collapse", cancellationToken);
            }
        }
        var current = await ObserveAsync(cancellationToken);
        foreach (var original in baseline.ScrollContainers.Where(scroll => !IsPageScroll(baseline, scroll.RuntimeId)))
        {
            var now = current.ScrollContainers.SingleOrDefault(scroll => scroll.RuntimeId == original.RuntimeId && scroll.Axis == original.Axis)
                ?? throw new UiExploreStoppedException("navigation_scroll_missing");
            if (Math.Abs(now.ViewSizePercent - original.ViewSizePercent) >= 0.0001)
            {
                throw new UiExploreStoppedException("navigation_scroll_extent_changed");
            }
            if (Math.Abs(now.Percent - original.Percent) >= 0.01)
            {
                var position = new UiDiagnosticScrollState(now.Percent, now.ViewSizePercent, current.Width, current.Height, current.Dpi);
                await MoveScrollAsync(new UiExploreScrollFrame
                {
                    RuntimeId = now.RuntimeId, Axis = now.Axis, TabState = "", Original = position, Position = position,
                }, "restore", original.Percent, cancellationToken);
                current = await ObserveAsync(cancellationToken);
            }
        }
        await RestoreBaselineContentAsync(cancellationToken);
    }

    private static string? NodePath(UiExplorationSnapshot observation, string identity)
    {
        var map = (observation.Nodes ?? []).ToDictionary(node => node.RuntimeId, StringComparer.Ordinal);
        var parts = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var node = map.GetValueOrDefault(identity); node is not null && seen.Add(node.RuntimeId);
            node = node.ParentId is { } parent ? map.GetValueOrDefault(parent) : null)
        {
            if (node.RuntimeId == observation.RootRuntimeId) { return string.Join('/', parts); }
            parts.Add(Uri.EscapeDataString($"{node.ClassName}\n{node.AutomationId}\n{node.Name}"));
        }
        return null;
    }

    private async Task RestoreBaselineContentAsync(CancellationToken cancellationToken)
    {
        var current = await ObserveAsync(cancellationToken);
        foreach (var original in baseline!.Tabs.Where(tab => tab.Selected))
        {
            var identity = current.Tabs.FirstOrDefault(tab => tab.RuntimeId == original.RuntimeId);
            if (identity is null)
            {
                var path = NodePath(baseline, original.RuntimeId);
                var matches = current.Tabs.Where(tab => path is not null && NodePath(current, tab.RuntimeId) == path).ToArray();
                if (matches.Length != 1) { throw new UiExploreStoppedException("original_tab_identity_unverified"); }
                identity = matches[0];
            }
            if (!identity.Selected)
            {
                var selected = current.Tabs.Where(tab => tab.GroupId == identity.GroupId && tab.Selected).ToArray();
                if (!identity.Available || selected.Length != 1) { throw new UiExploreStoppedException("original_tab_unavailable"); }
                await SelectTabAsync(selected[0], identity.RuntimeId, cancellationToken);
                current = await ObserveAsync(cancellationToken);
            }
        }
        foreach (var original in baseline.ScrollContainers.Where(scroll => IsPageScroll(baseline, scroll.RuntimeId)))
        {
            var container = current.ScrollContainers.FirstOrDefault(scroll => scroll.RuntimeId == original.RuntimeId && scroll.Axis == original.Axis);
            if (container is null)
            {
                var path = NodePath(baseline, original.RuntimeId);
                var matches = current.ScrollContainers.Where(scroll => scroll.Axis == original.Axis && path is not null
                    && NodePath(current, scroll.RuntimeId) == path).ToArray();
                if (matches.Length > 0 && original.Percent <= 0.01 && matches.All(scroll => scroll.Percent <= 0.01)) { continue; }
                if (matches.Length != 1) { throw new UiExploreStoppedException("original_scroll_identity_unverified"); }
                container = matches[0];
            }
            if (Math.Abs(container.Percent - original.Percent) < 0.01) { continue; }
            if (Math.Abs(container.ViewSizePercent - original.ViewSizePercent) >= 0.0001)
            {
                throw new UiExploreStoppedException("original_scroll_extent_changed");
            }
            var position = new UiDiagnosticScrollState(container.Percent, container.ViewSizePercent, current.Width, current.Height, current.Dpi);
            await MoveScrollAsync(new UiExploreScrollFrame
            {
                RuntimeId = container.RuntimeId, Axis = container.Axis, TabState = "", Original = position, Position = position,
            }, "restore", original.Percent, cancellationToken);
            current = await ObserveAsync(cancellationToken);
        }
    }
}

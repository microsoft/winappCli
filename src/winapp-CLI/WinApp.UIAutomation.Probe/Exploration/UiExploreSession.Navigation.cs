// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;
using Windows.Win32.UI.Accessibility;

namespace WinApp.UIAutomation.Probe.Exploration;

internal sealed partial class UiExploreSession
{
    private const string NavigationClass = "Microsoft.UI.Xaml.Controls.NavigationViewItem";
    private Dictionary<string, UiExplorationNode> nodes = new(StringComparer.Ordinal);
    private UiExplorationSnapshot? snapshot;

    internal static bool IsDescendant(UiExplorationNode[] tree, string identity, string ancestor)
    {
        var map = tree.ToDictionary(node => node.RuntimeId, StringComparer.Ordinal);
        return IsDescendant(map, identity, ancestor);
    }

    private static bool IsDescendant(Dictionary<string, UiExplorationNode> map, string identity, string ancestor)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var current = map.GetValueOrDefault(identity); current?.ParentId is { } parent && seen.Add(parent);
            current = map.GetValueOrDefault(parent))
        {
            if (parent == ancestor) { return map.ContainsKey(ancestor); }
        }
        return false;
    }

    internal static string? DiscoverNavigationScope(UiExplorationSnapshot observation)
    {
        var tree = observation.Nodes ?? [];
        var map = tree.ToDictionary(node => node.RuntimeId, StringComparer.Ordinal);
        var candidates = new List<(string Host, string Root)>();
        foreach (var host in tree.Where(node => node.AutomationId == "MenuItemsHost"
            && node.ControlType == (int)UIA_CONTROLTYPE_ID.UIA_GroupControlTypeId))
        {
            var scroll = host.ParentId is { } scrollId ? map.GetValueOrDefault(scrollId) : null;
            var pane = scroll?.ParentId is { } paneId ? map.GetValueOrDefault(paneId) : null;
            var navigation = pane?.ParentId is { } navigationId ? map.GetValueOrDefault(navigationId) : null;
            // The root's class can be empty; require the complete control-template chain.
            if (scroll?.AutomationId != "MenuItemsScrollViewer" || pane?.AutomationId != "PaneRoot"
                || scroll.ClassName != "ScrollViewer" || scroll.ControlType != (int)UIA_CONTROLTYPE_ID.UIA_PaneControlTypeId
                || pane.ClassName != "SplitViewPane" || pane.ControlType != (int)UIA_CONTROLTYPE_ID.UIA_WindowControlTypeId || navigation is null
                || navigation.ClassName is not ("Microsoft.UI.Xaml.Controls.NavigationView" or "NavigationView")
                    && !(navigation.ClassName.Length == 0 && navigation.ControlType == (int)UIA_CONTROLTYPE_ID.UIA_CustomControlTypeId))
            {
                continue;
            }
            if (!tree.Any(node => node.ClassName == NavigationClass
                && node.ControlType == (int)UIA_CONTROLTYPE_ID.UIA_ListItemControlTypeId
                && IsDescendant(map, node.RuntimeId, host.RuntimeId))) { continue; }
            candidates.Add((host.RuntimeId, navigation.RuntimeId));
        }
        var outer = candidates.Where(candidate => !candidates.Any(other => other.Root != candidate.Root
            && IsDescendant(map, candidate.Root, other.Root))).ToArray();
        return outer.Length switch
        {
            0 => null,
            1 => outer[0].Host,
            _ => throw new UiExploreStoppedException("navigation_scope_ambiguous"),
        };
    }

    private string NavigationKey(UiExplorationNode node)
    {
        var path = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var current = node; seen.Add(current.RuntimeId);)
        {
            if (current.ClassName == NavigationClass)
            {
                path.Insert(0, Uri.EscapeDataString($"{current.AutomationId}\n{current.Name}"));
            }
            if (current.ParentId is null || current.ParentId == scope || !nodes.TryGetValue(current.ParentId, out current!))
            {
                break;
            }
        }
        return $"navigation:{string.Join('/', path)}";
    }

    private void UpdateRoutes(UiExplorationSnapshot observation)
    {
        snapshot = observation;
        nodes = (observation.Nodes ?? []).ToDictionary(node => node.RuntimeId, StringComparer.Ordinal);
        var currentKeys = new HashSet<string>(StringComparer.Ordinal);
        var siblingOrder = new Dictionary<string, int>(StringComparer.Ordinal);
        if (scope is not null)
        {
            if (!nodes.ContainsKey(scope)) { throw new UiExploreStoppedException("navigation_scope_changed"); }
            foreach (var node in observation.Nodes!.Where(node => node.ClassName == NavigationClass
                && IsDescendant(nodes, node.RuntimeId, scope)))
            {
                var key = NavigationKey(node);
                if (!currentKeys.Add(key)) { throw new UiExploreStoppedException("navigation_semantic_path_ambiguous"); }
                var separator = key.LastIndexOf('/');
                var parent = separator >= 0 ? key[..separator] : "";
                var route = AddRoute(key, "navigation", node);
                route.Parent = parent;
                route.Order = siblingOrder.GetValueOrDefault(parent);
                siblingOrder[parent] = route.Order + 1;
            }
        }
        if (page is null) { return; }
        foreach (var known in Report.Routes.Where(route => route.Page == page && route.Kind is "tab" or "scroll"))
        {
            known.Available = known.Kind == "tab"
                ? observation.Tabs.Any(tab => tab.RuntimeId == known.RuntimeId && tab.GroupId == known.Group && tab.Available)
                : observation.ScrollContainers.Any(scroll => scroll.RuntimeId == known.RuntimeId && scroll.Axis == known.Axis);
        }
        foreach (var omitted in observation.OmittedBranches ?? [])
        {
            var key = $"{page}:omitted:{omitted.ParentId}:{omitted.RuntimeId}";
            if (Report.Routes.Any(route => route.Key == key)) { continue; }
            Report.Routes.Add(new UiExploreRoute
            {
                Key = key, Kind = "omitted-branch", RuntimeId = omitted.RuntimeId,
                Page = page, Name = omitted.ClassName, Status = "unvisited", Reason = omitted.Reason,
            });
        }
        foreach (var tab in observation.Tabs)
        {
            if (!nodes.TryGetValue(tab.RuntimeId, out var node)) { throw new UiExploreStoppedException("tab_identity_missing"); }
            var route = AddRoute($"{page}:tab:{tab.GroupId}:{tab.RuntimeId}", "tab", node);
            route.Page = page;
            route.Group = tab.GroupId;
        }
        foreach (var scroll in observation.ScrollContainers.Where(scroll => IsPageScroll(observation, scroll.RuntimeId)))
        {
            if (!nodes.TryGetValue(scroll.RuntimeId, out var node)) { throw new UiExploreStoppedException("scroll_identity_missing"); }
            var route = AddRoute(ScrollKey(page, scroll.RuntimeId, scroll.Axis), "scroll", node);
            route.Page = page;
            route.Axis = scroll.Axis;
        }
    }

    private UiExploreRoute AddRoute(string key, string kind, UiExplorationNode node)
    {
        var route = Report.Routes.SingleOrDefault(route => route.Key == key);
        if (route is null)
        {
            route = new UiExploreRoute { Key = key, Kind = kind, RuntimeId = node.RuntimeId };
            Report.Routes.Add(route);
        }
        route.RuntimeId = node.RuntimeId;
        route.Available = node.Available;
        route.Name = node.Name;
        route.AutomationId = node.AutomationId;
        return route;
    }

    internal static UiExploreRoute? NextNavigationRoute(IReadOnlyList<UiExploreRoute> routes)
    {
        UiExploreRoute? Find(string parent)
        {
            foreach (var route in routes.Where(route => route.Kind == "navigation" && route.Parent == parent).OrderBy(route => route.Order))
            {
                if (route.Status == "pending") { return route; }
                var child = Find(route.Key);
                if (child is not null) { return child; }
            }
            return null;
        }
        return Find("");
    }

    private bool IsPageScroll(UiExplorationSnapshot observation, string identity) =>
        scope is null || (identity != scope && !IsDescendant(observation.Nodes!, identity, scope)
            && !IsDescendant(observation.Nodes!, scope, identity));

    private async Task<UiExplorationSnapshot> ObserveAsync(CancellationToken cancellationToken)
    {
        PreparePhase();
        var current = await worker.ObserveAsync(cancellationToken);
        if (baseline is not null && (current.RootRuntimeId != baseline.RootRuntimeId
            || current.Width != baseline.Width || current.Height != baseline.Height || current.Dpi != baseline.Dpi))
        {
            throw new UiExploreStoppedException("window_identity_or_geometry_changed");
        }
        UpdateRoutes(current);
        return current;
    }

    private async Task<UiExplorationSnapshot> SettledAsync(CancellationToken cancellationToken)
    {
        UiExplorationSnapshot? previous = null;
        for (var poll = 0; poll < 12; poll++)
        {
            var current = await ObserveAsync(cancellationToken);
            if (current.Structure == previous?.Structure) { return current; }
            previous = current;
            await Task.Delay(150, cancellationToken);
        }
        throw new UiExploreStoppedException("structure_not_settled");
    }

    private async Task<bool> NavigateAsync(UiExploreRoute route, string operation, CancellationToken cancellationToken)
    {
        if (!restoring) { CheckActionBudget(); }
        var before = await SettledAsync(cancellationToken);
        if (!nodes.TryGetValue(route.RuntimeId, out var node)) { throw new UiExploreStoppedException("navigation_candidate_disappeared"); }
        var action = NewAction(operation, route.RuntimeId, route.Name);
        PreparePhase();
        var after = await worker.NavigateAsync(scope!, node.RuntimeId, operation, node.Expansion ?? "none", cancellationToken);
        UpdateRoutes(after);
        var destination = after.Nodes!.SingleOrDefault(item => item.RuntimeId == node.RuntimeId);
        if (operation == "select" && destination is { Selected: false } && before.Structure == after.Structure)
        {
            action.Status = "verified_no_effect";
            Save();
            return false;
        }
        if (destination is null || (operation == "select" && !destination.Selected)
            || (operation == "expand" && destination.Expansion != "ExpandCollapseState_Expanded")
            || (operation == "collapse" && destination.Expansion != "ExpandCollapseState_Collapsed")
            || (operation == "reveal" && !destination.Available))
        {
            throw new UiExploreStoppedException("navigation_action_unverified");
        }
        action.Status = "applied";
        Report.Checkpoint = after;
        if (!restoring && operation == "expand") { route.ExpandedByExplorer = true; }
        Save();
        return true;
    }
}

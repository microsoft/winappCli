// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Runtime.InteropServices;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;

namespace Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;

internal sealed record UiExplorationTab(string RuntimeId, string GroupId, bool Selected, bool Available);
internal sealed record UiExplorationScroll(string RuntimeId, string? ParentScrollId, string Axis = "vertical",
    double Percent = 0, double ViewSizePercent = 0);
internal sealed record UiExplorationNode(string RuntimeId, string? ParentId, string AutomationId, string Name,
    string ClassName, int ControlType, bool Available, bool Enabled, bool SelectionItem, bool Selected,
    string? SelectionGroupId, string? Expansion, bool ScrollItem);
internal sealed record UiExplorationOmittedBranch(string RuntimeId, string? ParentId, string ClassName, string Reason);
internal sealed record UiExplorationSnapshot(string RootRuntimeId, string Structure,
    UiExplorationTab[] Tabs, UiExplorationScroll[] ScrollContainers, double Width, double Height, uint Dpi,
    UiExplorationNode[]? Nodes = null, UiExplorationOmittedBranch[]? OmittedBranches = null);

internal sealed partial class UiAutomationService
{
    internal UiExplorationSnapshot ObserveExploration(UiTarget target, Dictionary<string, IUIAutomationElement>? resolved = null)
    {
        if (!target.IsExplicitWindow || target.WindowHandle <= 0 || target.ProcessId <= 0)
        {
            throw new InvalidOperationException("explicit_exploration_target_required");
        }
        var root = s_elementFromHandle(this, (nint)target.WindowHandle)
            ?? throw new InvalidOperationException("exploration_root_unavailable");
        var rootId = DiagnosticRuntimeId(root);
        if (rootId is null || root.get_CurrentProcessId() != target.ProcessId
            || (nint)root.get_CurrentNativeWindowHandle() != (nint)target.WindowHandle)
        {
            throw new InvalidOperationException("exploration_root_unverified");
        }
        if (!(bool)root.get_CurrentIsEnabled() || (bool)root.get_CurrentIsOffscreen())
        {
            throw new InvalidOperationException("exploration_root_unavailable");
        }
        var walker = s_getRawViewWalker(this);
        var cache = _automation.CreateCacheRequest();
        cache.put_TreeScope(TreeScope.TreeScope_Element);
        foreach (var property in new[]
        {
            UIA_PROPERTY_ID.UIA_ProcessIdPropertyId, UIA_PROPERTY_ID.UIA_NativeWindowHandlePropertyId,
            UIA_PROPERTY_ID.UIA_ControlTypePropertyId, UIA_PROPERTY_ID.UIA_IsEnabledPropertyId,
            UIA_PROPERTY_ID.UIA_IsOffscreenPropertyId, UIA_PROPERTY_ID.UIA_BoundingRectanglePropertyId,
            UIA_PROPERTY_ID.UIA_AutomationIdPropertyId, UIA_PROPERTY_ID.UIA_NamePropertyId,
            UIA_PROPERTY_ID.UIA_ClassNamePropertyId, UIA_PROPERTY_ID.UIA_IsSelectionItemPatternAvailablePropertyId,
            UIA_PROPERTY_ID.UIA_IsExpandCollapsePatternAvailablePropertyId, UIA_PROPERTY_ID.UIA_IsScrollItemPatternAvailablePropertyId,
            UIA_PROPERTY_ID.UIA_IsScrollPatternAvailablePropertyId,
        })
        {
            cache.AddProperty(property);
        }
        root = root.BuildUpdatedCache(cache);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var structure = new List<string>();
        var tabs = new List<UiExplorationTab>();
        var scrolls = new List<UiExplorationScroll>();
        var nodes = new List<UiExplorationNode>();
        var omitted = new List<UiExplorationOmittedBranch>();
        var count = 0;
        Visit(root, 0, false, null, null);
        if (tabs.Any(tab => !visited.Contains(tab.GroupId)))
        {
            throw new InvalidOperationException("exploration_tab_group_outside_target");
        }
        var current = s_elementFromHandle(this, (nint)target.WindowHandle);
        if (current is null || DiagnosticRuntimeId(current) != rootId
            || current.get_CurrentProcessId() != target.ProcessId
            || (nint)current.get_CurrentNativeWindowHandle() != (nint)target.WindowHandle
            || !global::Windows.Win32.PInvoke.GetWindowRect(new HWND((nint)target.WindowHandle), out var bounds))
        {
            throw new InvalidOperationException("exploration_root_changed");
        }
        return new(rootId, string.Join('|', structure), tabs.ToArray(), scrolls.ToArray(),
            (double)bounds.right - bounds.left, (double)bounds.bottom - bounds.top,
            DiagnosticWindowDpi((nint)target.WindowHandle), nodes.ToArray(), omitted.ToArray());

        void Visit(IUIAutomationElement element, int depth, bool insideTab, string? parentScroll, string? parentId)
        {
            var nodeStart = nodes.Count;
            var tabStart = tabs.Count;
            var scrollStart = scrolls.Count;
            var structureStart = structure.Count;
            var omittedStart = omitted.Count;
            string? branchId = null;
            var branchClass = "";
            try
            {
                branchClass = element.get_CachedClassName().ToString();
                branchId = DiagnosticRuntimeId(element);
                VisitCore(element, depth, insideTab, parentScroll, parentId, branchId);
            }
            catch (COMException ex) when (depth > 0 && ExplorationProviderFailure(ex.HResult) is not null)
            {
                foreach (var node in nodes.Skip(nodeStart))
                {
                    visited.Remove(node.RuntimeId);
                    resolved?.Remove(node.RuntimeId);
                }
                if (branchId is not null && !nodes.Take(nodeStart).Any(node => node.RuntimeId == branchId)) { visited.Remove(branchId); }
                nodes.RemoveRange(nodeStart, nodes.Count - nodeStart);
                tabs.RemoveRange(tabStart, tabs.Count - tabStart);
                scrolls.RemoveRange(scrollStart, scrolls.Count - scrollStart);
                structure.RemoveRange(structureStart, structure.Count - structureStart);
                omitted.RemoveRange(omittedStart, omitted.Count - omittedStart);
                var reason = ExplorationProviderFailure(ex.HResult)!;
                omitted.Add(new(branchId ?? "unavailable", parentId, branchClass, reason));
                structure.Add($"{reason}:{parentId}:{branchId}:{branchClass}");
            }
        }

        void VisitCore(IUIAutomationElement element, int depth, bool insideTab, string? parentScroll, string? parentId, string? id)
        {
            if (++count > 2000 || depth > 30) { throw new InvalidOperationException("exploration_collection_limit"); }
            if (element.get_CachedProcessId() != target.ProcessId) { return; }
            var handle = element.get_CachedNativeWindowHandle();
            if (!handle.IsNull && (nint)global::Windows.Win32.PInvoke.GetAncestor(handle,
                global::Windows.Win32.UI.WindowsAndMessaging.GET_ANCESTOR_FLAGS.GA_ROOT) != (nint)target.WindowHandle) { return; }
            if (id is not null && visited.Contains(id))
            {
                var duplicateClass = element.get_CachedClassName().ToString();
                using var scrolling = element.GetCachedPropertyValueEx(UIA_PROPERTY_ID.UIA_IsScrollPatternAvailablePropertyId, false);
                var first = nodes.Single(node => node.RuntimeId == id);
                if (scrolling.VarType == VarEnum.VT_BOOL
                    && CanOmitExplorationDuplicate(duplicateClass, (int)element.get_CachedControlType(), scrolling.As<bool>())
                    && CanOmitExplorationDuplicate(first.ClassName, first.ControlType, scrolls.Any(scroll => scroll.RuntimeId == id)))
                {
                    omitted.Add(new(id, parentId, duplicateClass, "ambiguous_runtime_identity"));
                    structure.Add($"omitted:{parentId}:{id}:{duplicateClass}");
                    return;
                }
            }
            if (id is null || !visited.Add(id))
            {
                var error = new InvalidOperationException("exploration_identity_ambiguous");
                error.Data["identity"] = id;
                error.Data["parent"] = parentId;
                error.Data["class"] = element.get_CachedClassName().ToString();
                throw error;
            }
            var type = element.get_CachedControlType();
            var enabled = (bool)element.get_CachedIsEnabled();
            var visible = !(bool)element.get_CachedIsOffscreen();
            var rectangle = element.get_CachedBoundingRectangle();
            var available = enabled && visible && rectangle.right > rectangle.left && rectangle.bottom > rectangle.top;
            structure.Add($"{depth}:{id}:{(int)type}:{available}");
            bool HasPattern(UIA_PROPERTY_ID property)
            {
                using var value = element.GetCachedPropertyValueEx(property, false);
                return value.VarType == VarEnum.VT_BOOL && value.As<bool>();
            }
            var selectionItem = HasPattern(UIA_PROPERTY_ID.UIA_IsSelectionItemPatternAvailablePropertyId);
            var className = element.get_CachedClassName().ToString();
            var routeSelection = className == "Microsoft.UI.Xaml.Controls.NavigationViewItem"
                || type == UIA_CONTROLTYPE_ID.UIA_TabItemControlTypeId;
            var itemSelected = false;
            string? selectionGroupId = null;
            if (selectionItem && routeSelection)
            {
                var itemPattern = (IUIAutomationSelectionItemPattern)element.GetCurrentPattern(UIA_PATTERN_ID.UIA_SelectionItemPatternId);
                itemSelected = (bool)itemPattern.get_CurrentIsSelected();
                var container = itemPattern.get_CurrentSelectionContainer();
                selectionGroupId = container is null ? null : DiagnosticRuntimeId(container);
            }
            string? expansion = null;
            if (className == "Microsoft.UI.Xaml.Controls.NavigationViewItem"
                && HasPattern(UIA_PROPERTY_ID.UIA_IsExpandCollapsePatternAvailablePropertyId))
            {
                var pattern = (IUIAutomationExpandCollapsePattern)element.GetCurrentPattern(UIA_PATTERN_ID.UIA_ExpandCollapsePatternId);
                expansion = pattern.get_CurrentExpandCollapseState().ToString();
            }
            nodes.Add(new(id, parentId, element.get_CachedAutomationId().ToString(), element.get_CachedName().ToString(),
                className, (int)type, available, enabled, selectionItem, itemSelected,
                selectionGroupId, expansion, HasPattern(UIA_PROPERTY_ID.UIA_IsScrollItemPatternAvailablePropertyId)));
            resolved?.Add(id, element);
            if (selectionItem) { structure.Add($"selection:{id}:{itemSelected}"); }
            if (expansion is not null) { structure.Add($"expansion:{id}:{expansion}"); }
            insideTab |= type == UIA_CONTROLTYPE_ID.UIA_TabControlTypeId;
            if (insideTab && type == UIA_CONTROLTYPE_ID.UIA_TabItemControlTypeId)
            {
                var selection = (IUIAutomationSelectionItemPattern)element.GetCurrentPattern(UIA_PATTERN_ID.UIA_SelectionItemPatternId);
                var container = selection.get_CurrentSelectionContainer();
                var groupId = DiagnosticRuntimeId(container);
                var group = (IUIAutomationSelectionPattern)container.GetCurrentPattern(UIA_PATTERN_ID.UIA_SelectionPatternId);
                if (groupId is null || (bool)group.get_CurrentCanSelectMultiple())
                {
                    throw new InvalidOperationException("unsupported_tab_selection");
                }
                var selected = (bool)selection.get_CurrentIsSelected();
                tabs.Add(new(id, groupId, selected, available));
                structure.Add($"selected:{id}:{selected}");
            }
            // An unsupported availability property has UIA's false default, not a missing observation.
            using var scrollAvailable = element.GetCachedPropertyValueEx(UIA_PROPERTY_ID.UIA_IsScrollPatternAvailablePropertyId, false);
            if (scrollAvailable.VarType != VarEnum.VT_BOOL) { throw new InvalidOperationException("exploration_pattern_unavailable"); }
            if (available && scrollAvailable.As<bool>())
            {
                var pattern = (IUIAutomationScrollPattern)element.GetCurrentPattern(UIA_PATTERN_ID.UIA_ScrollPatternId);
                var ancestorScroll = parentScroll;
                if ((bool)pattern.get_CurrentVerticallyScrollable())
                {
                    var state = ReadDiagnosticScroll(target, new UiElement { Context = new(element), RequiresCurrentIdentity = true });
                    scrolls.Add(new(id, parentScroll, "vertical", state.Percent, state.ViewSizePercent));
                    parentScroll = id;
                    structure.Add(FormattableString.Invariant($"scroll:{id}:{state.Percent:R}:{state.ViewSizePercent:R}"));
                }
                if ((bool)pattern.get_CurrentHorizontallyScrollable())
                {
                    var state = ReadDiagnosticScroll(target, new UiElement { Context = new(element), RequiresCurrentIdentity = true }, horizontal: true);
                    scrolls.Add(new(id, ancestorScroll, "horizontal", state.Percent, state.ViewSizePercent));
                    parentScroll = id;
                    structure.Add(FormattableString.Invariant($"horizontal:{id}:{state.Percent:R}:{state.ViewSizePercent:R}"));
                }
            }
            for (var child = walker.GetFirstChildElementBuildCache(element, cache); child is not null; child = walker.GetNextSiblingElementBuildCache(child, cache))
            {
                Visit(child, depth + 1, insideTab, parentScroll, id);
            }
        }
    }

    internal static string? ExplorationProviderFailure(int hresult) => hresult switch
    {
        UiaElementNotAvailable => "provider_element_unavailable",
        unchecked((int)0x80131505) => "provider_timeout",
        _ => null,
    };

    internal static bool CanOmitExplorationDuplicate(string className, int controlType, bool scrollAvailable) =>
        className != "Microsoft.UI.Xaml.Controls.NavigationViewItem"
        && controlType is not ((int)UIA_CONTROLTYPE_ID.UIA_TabControlTypeId or (int)UIA_CONTROLTYPE_ID.UIA_TabItemControlTypeId)
        && !scrollAvailable;

    internal static bool IsNavigationDescendant(UiExplorationNode[] nodes, string scopeId, string destinationId)
    {
        var byId = nodes.ToDictionary(node => node.RuntimeId, StringComparer.Ordinal);
        if (!byId.TryGetValue(destinationId, out var destination)
            || destination.ClassName != "Microsoft.UI.Xaml.Controls.NavigationViewItem"
            || destination.ControlType != (int)UIA_CONTROLTYPE_ID.UIA_ListItemControlTypeId)
        {
            return false;
        }
        var visited = new HashSet<string>(StringComparer.Ordinal);
        for (var parent = destination.ParentId; parent is not null && visited.Add(parent);)
        {
            if (parent == scopeId) { return byId.ContainsKey(scopeId); }
            parent = byId.TryGetValue(parent, out var node) ? node.ParentId : null;
        }
        return false;
    }

    internal void ApplyExplorationNavigation(UiTarget target, string scopeId, string destinationId,
        string operation, string expectedExpansion, long foregroundRoot)
    {
        var resolved = new Dictionary<string, IUIAutomationElement>(StringComparer.Ordinal);
        var snapshot = ObserveExploration(target, resolved);
        var nodes = snapshot.Nodes!;
        var destination = nodes.SingleOrDefault(node => node.RuntimeId == destinationId);
        if (destination is null || !destination.Enabled || !IsNavigationDescendant(nodes, scopeId, destinationId)
            || (operation != "reveal" && !destination.Available)
            || (operation == "select" && (!destination.SelectionItem || destination.Selected))
            || (operation is "expand" or "collapse" && destination.Expansion != expectedExpansion)
            || (operation == "reveal" && !destination.ScrollItem)
            || operation is not ("select" or "expand" or "collapse" or "reveal"))
        {
            throw new InvalidOperationException("exploration_navigation_unverified");
        }
        var element = resolved[destinationId];
        if ((long)(nint)global::Windows.Win32.PInvoke.GetAncestor(global::Windows.Win32.PInvoke.GetForegroundWindow(),
            global::Windows.Win32.UI.WindowsAndMessaging.GET_ANCESTOR_FLAGS.GA_ROOT) != foregroundRoot)
        {
            throw new InvalidOperationException("exploration_foreground_changed");
        }
        switch (operation)
        {
            case "select":
                ((IUIAutomationSelectionItemPattern)element.GetCurrentPattern(UIA_PATTERN_ID.UIA_SelectionItemPatternId)).Select();
                break;
            case "expand":
                ((IUIAutomationExpandCollapsePattern)element.GetCurrentPattern(UIA_PATTERN_ID.UIA_ExpandCollapsePatternId)).Expand();
                break;
            case "collapse":
                ((IUIAutomationExpandCollapsePattern)element.GetCurrentPattern(UIA_PATTERN_ID.UIA_ExpandCollapsePatternId)).Collapse();
                break;
            case "reveal":
                ((IUIAutomationScrollItemPattern)element.GetCurrentPattern(UIA_PATTERN_ID.UIA_ScrollItemPatternId)).ScrollIntoView();
                break;
        }
    }
    internal void SelectExplorationTab(UiTarget target, string groupId, string currentId, string destinationId, long foregroundRoot)
    {
        var resolved = new Dictionary<string, IUIAutomationElement>(StringComparer.Ordinal);
        var snapshot = ObserveExploration(target, resolved);
        var selected = snapshot.Tabs.Where(tab => tab.GroupId == groupId && tab.Selected).ToArray();
        var destination = snapshot.Tabs.SingleOrDefault(tab => tab.RuntimeId == destinationId && tab.GroupId == groupId);
        if (selected.Length != 1 || selected[0].RuntimeId != currentId || destination is not { Available: true }
            || currentId == destinationId)
        {
            throw new InvalidOperationException("tab_transition_unverified");
        }
        var model = new UiElement { Context = new(resolved[destinationId]), RequiresCurrentIdentity = true };
        var element = model.Context!.AutomationElement;
        if (element.get_CurrentControlType() != UIA_CONTROLTYPE_ID.UIA_TabItemControlTypeId)
        {
            throw new InvalidOperationException("tab_transition_unverified");
        }
        var pattern = (IUIAutomationSelectionItemPattern)element.GetCurrentPattern(UIA_PATTERN_ID.UIA_SelectionItemPatternId);
        if (DiagnosticRuntimeId(pattern.get_CurrentSelectionContainer()) != groupId)
        {
            throw new InvalidOperationException("tab_transition_unverified");
        }
        if ((long)(nint)global::Windows.Win32.PInvoke.GetAncestor(global::Windows.Win32.PInvoke.GetForegroundWindow(),
            global::Windows.Win32.UI.WindowsAndMessaging.GET_ANCESTOR_FLAGS.GA_ROOT) != foregroundRoot)
        {
            throw new InvalidOperationException("exploration_foreground_changed");
        }
        _ = ExplicitUiInvoker.Apply(new ComExplicitUiInvokePatterns(element, model), model, UiInvokeAction.Select, CancellationToken.None);
    }
}

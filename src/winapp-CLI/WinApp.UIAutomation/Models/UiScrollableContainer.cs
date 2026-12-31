// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

namespace Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;

/// <summary>
/// Describes a scrollable container in a search scope that currently has off-screen content.
/// Virtualized lists (such as WinUI 3 <c>ListView</c>) only create UI Automation elements for
/// visible rows, so callers must scroll the container to observe remaining items.
/// </summary>
public sealed class UiScrollableContainer
{
    /// <summary>Stable selector (unique AutomationId or semantic slug) that can be passed to <c>winapp ui scroll</c>.</summary>
    public string Selector { get; set; } = "";

    /// <summary>The container's UIA control type, such as "List", "DataGrid", or "Pane".</summary>
    public string Type { get; set; } = "";

    /// <summary>The container's accessible name, when set.</summary>
    public string? Name { get; set; }

    /// <summary>Scrollable axes: "v" (vertical), "h" (horizontal), or "vh" (both).</summary>
    public string ScrollDir { get; set; } = "";

    /// <summary>Current vertical scroll position (0–100), or <see langword="null"/> when not vertically scrollable.</summary>
    public double? VerticalScrollPercent { get; set; }

    /// <summary>Percentage of vertical content currently visible (0–100), or <see langword="null"/> when not vertically scrollable.</summary>
    public double? VerticalViewSize { get; set; }

    /// <summary>Current horizontal scroll position (0–100), or <see langword="null"/> when not horizontally scrollable.</summary>
    public double? HorizontalScrollPercent { get; set; }

    /// <summary>Percentage of horizontal content currently visible (0–100), or <see langword="null"/> when not horizontally scrollable.</summary>
    public double? HorizontalViewSize { get; set; }
}

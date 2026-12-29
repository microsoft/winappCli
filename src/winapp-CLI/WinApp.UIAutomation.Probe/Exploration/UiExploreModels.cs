// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using WinApp.UIAutomation.Probe;
using Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;

namespace WinApp.UIAutomation.Probe.Exploration;

internal sealed record UiExploreOptions(string Output, int MaxPages = 0, int MaxActions = 96,
    int MaxStates = 128, int TimeoutSeconds = 600, string? Resume = null);

internal sealed class UiExploreReport
{
    public int Version { get; set; } = 1;
    public string SessionId { get; set; } = Guid.NewGuid().ToString("N");
    public UiExploreOptions? Options { get; set; }
    public DateTime DeadlineUtc { get; set; }
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    public int ActionsUsed { get; set; }
    public string? ActivePage { get; set; }
    public UiExplorationTab[] OriginalTabs { get; set; } = [];
    public List<UiExploreScrollFrame> ScrollStack { get; set; } = [];
    public string Coverage { get; set; } = "observed_permitted_routes_only";
    public string Status { get; set; } = "running";
    public string? StopReason { get; set; }
    public string? Error { get; set; }
    public required ProbeWindowTarget Target { get; set; }
    public string? NavigationScope { get; set; }
    public UiExplorationSnapshot? InitialObservation { get; set; }
    public UiExplorationSnapshot? RestorationBaseline { get; set; }
    public UiExplorationSnapshot? Checkpoint { get; set; }
    public string? PreviousReport { get; set; }
    public List<UiExploreRoute> Routes { get; set; } = [];
    public List<UiExploreAction> Actions { get; set; } = [];
    public List<UiExploreState> States { get; set; } = [];
    public List<UiExploreCompletedScroll> CompletedScrolls { get; set; } = [];
    public UiExploreRestoration Restoration { get; set; } = new();
    public long ElapsedMilliseconds { get; set; }
    public string[] Limitations { get; set; } =
    [
        "Only recognized main NavigationView menus and single-select standard tabs are selected; no business Invoke, input editing or settings.",
        "UIA identities are process-local. Two equal structures do not establish business readiness.",
        "Only observed routes and viewports are accounted for, not complete application or business-state coverage.",
        "No screenshots, focus reclaim, app launch or app termination.",
    ];
}

internal sealed class UiExploreRoute
{
    public required string Key { get; set; }
    public required string Kind { get; set; }
    public required string RuntimeId { get; set; }
    public string Name { get; set; } = "";
    public string AutomationId { get; set; } = "";
    public string? Parent { get; set; }
    public string? Page { get; set; }
    public string? Group { get; set; }
    public string? Axis { get; set; }
    public int Order { get; set; }
    public bool Available { get; set; }
    public string Status { get; set; } = "pending";
    public string? Reason { get; set; }
    public bool ExpandedByExplorer { get; set; }
}

internal sealed class UiExploreAction
{
    public required string Kind { get; set; }
    public required string RuntimeId { get; set; }
    public string? Page { get; set; }
    public string? Name { get; set; }
    public string? Axis { get; set; }
    public string Status { get; set; } = "unknown";
    public bool Restoration { get; set; }
    public UiDiagnosticScrollState? Before { get; set; }
    public UiDiagnosticScrollState? After { get; set; }
}

internal sealed class UiExploreState
{
    public required string Id { get; set; }
    public required string Page { get; set; }
    public required UiExplorationSnapshot Observation { get; set; }
    public string Status { get; set; } = "pending";
    public string? Evidence { get; set; }
}

internal sealed record UiExploreCompletedScroll(string Page, string RuntimeId, string Axis,
    string Profile, double ViewSizePercent);

internal sealed class UiExploreScrollFrame
{
    public required string RuntimeId { get; set; }
    public required string Axis { get; set; }
    public required string TabState { get; set; }
    public required UiDiagnosticScrollState Original { get; set; }
    public required UiDiagnosticScrollState Position { get; set; }
}

internal sealed class UiExploreRestoration
{
    public string Status { get; set; } = "not_attempted";
    public string? Reason { get; set; }
}

internal sealed record UiExploreStepResult(string Session, string Status, string? State,
    string? Page, string? StopReason, int States, int Actions, UiExploreRestoration Restoration,
    int ProcessId, long Hwnd, string? Evidence);

internal sealed class UiExploreStoppedException(string reason) : Exception(reason);
internal sealed class UiExploreInfrastructureException(Exception inner) : Exception("desktop_coordination_failed", inner);

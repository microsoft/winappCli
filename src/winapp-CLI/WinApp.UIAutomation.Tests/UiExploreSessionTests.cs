// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using WinApp.UIAutomation.Probe;
using WinApp.UIAutomation.Probe.Exploration;

namespace Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation.Tests;

[TestClass]
public sealed class UiExploreSessionTests
{
    private static readonly double[] ExpectedVerticalPositions = [0, 25, 50, 75, 100];
    private static readonly string[] ExpectedPageSelections = ["[22]", "[23]"];
    private static readonly string[] ExpectedSelectionsWithRestoration = ["[22]", "[23]", "[20]"];
    private string directory = null!;

    [TestInitialize]
    public void Initialize() => directory = Path.Combine(Path.GetTempPath(), $"winapp-explore-{Guid.NewGuid():N}");

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(directory)) { Directory.Delete(directory, recursive: true); }
    }

    private async Task<UiExploreSession> Start(FakeWorker worker, int actions = 96, int states = 128, int pages = 0) =>
        await UiExploreSession.StartAsync(worker, new(directory, pages, actions, states), CancellationToken.None);

    private static UiExploreSession Reload(UiExploreSession session, FakeWorker worker)
    {
        var report = UiExploreSession.ReadReport(session.ReportPath);
        return new(worker, report.Options!, report);
    }

    [TestMethod]
    public async Task PendingState_DoesNotMoveOrReadAgainUntilExplicitCompletion()
    {
        var worker = new FakeWorker();
        var session = await Start(worker);
        await session.AdvanceAsync(CancellationToken.None);
        var state = session.Result().State!;
        var reads = worker.Reads;
        var reloaded = Reload(session, worker);
        await reloaded.AdvanceAsync(CancellationToken.None);
        Assert.AreEqual(state, reloaded.Result().State);
        Assert.AreEqual(reads, worker.Reads);
        Assert.AreEqual(0, worker.Mutations);
        await reloaded.CompleteAsync(state, CancellationToken.None);
        reads = worker.Reads;
        await reloaded.CompleteAsync(state, CancellationToken.None);
        Assert.AreEqual(reads, worker.Reads);
        Assert.AreEqual("ready", reloaded.Report.Status);
        await reloaded.AdvanceAsync(CancellationToken.None);
        Assert.AreEqual(25d, worker.Vertical);
        Assert.AreEqual("awaiting_completion", reloaded.Report.Status);
    }

    [TestMethod]
    public async Task SeparateChecks_ObserveTheSameViewportBeforeCallerConfirms()
    {
        var worker = new FakeWorker();
        var session = await Start(worker);
        await session.AdvanceAsync(CancellationToken.None);
        await session.CompleteAsync(session.Result().State!, CancellationToken.None);
        await session.AdvanceAsync(CancellationToken.None);
        var firstCheck = await worker.ObserveAsync(CancellationToken.None);
        await Reload(session, worker).AdvanceAsync(CancellationToken.None);
        var secondCheck = await worker.ObserveAsync(CancellationToken.None);
        Assert.AreEqual(firstCheck.ScrollContainers[0].Percent, secondCheck.ScrollContainers[0].Percent);
        Assert.AreEqual(25d, worker.Vertical);
        Assert.AreEqual(1, worker.Mutations);
    }

    [TestMethod]
    public async Task ReloadEveryStep_VisitsBothAxesToBottomAndRestoresWithoutExtraStates()
    {
        var worker = new FakeWorker();
        var session = await Start(worker);
        for (var step = 0; step < 30; step++)
        {
            session = Reload(session, worker);
            await session.AdvanceAsync(CancellationToken.None);
            if (session.Report.Status == "stopped") { break; }
            session = Reload(session, worker);
            await session.CompleteAsync(session.Result().State!, CancellationToken.None);
        }
        Assert.AreEqual("discovered_permitted_routes_accounted", session.Report.StopReason);
        Assert.AreSequenceEqual(ExpectedVerticalPositions,
            session.Report.States.Select(state => state.Observation.ScrollContainers[0].Percent).Distinct().ToArray());
        Assert.IsTrue(session.Report.States.Any(state => state.Observation.ScrollContainers[1].Percent == 100));
        Assert.AreEqual(2, session.Report.CompletedScrolls.Count);
        Assert.AreEqual(0d, worker.Vertical);
        Assert.AreEqual(0d, worker.Horizontal);
        await Reload(session, worker).FinishAsync(CancellationToken.None);
    }

    [TestMethod]
    public async Task UnknownMutation_IsPersistedAndCannotBeRetriedOrRestored()
    {
        var worker = new FakeWorker { FailAfterScroll = true };
        var session = await Start(worker);
        await session.AdvanceAsync(CancellationToken.None);
        await session.CompleteAsync(session.Result().State!, CancellationToken.None);
        await session.AdvanceAsync(CancellationToken.None);
        session = Reload(session, worker);
        Assert.AreEqual("phase_timeout", session.Report.StopReason);
        Assert.AreEqual("unknown", session.Report.Actions.Single().Status);
        var mutations = worker.Mutations;
        await session.AdvanceAsync(CancellationToken.None);
        await session.FinishAsync(CancellationToken.None);
        Assert.AreEqual(mutations, worker.Mutations);
        Assert.AreEqual(25d, worker.Vertical);
        Assert.AreEqual("not_attempted", session.Report.Restoration.Status);
    }

    [TestMethod]
    public async Task ChangedViewport_RejectsCompletionAndDoesNotRestore()
    {
        var worker = new FakeWorker();
        var session = await Start(worker);
        await session.AdvanceAsync(CancellationToken.None);
        worker.Vertical = 50;
        await session.CompleteAsync(session.Result().State!, CancellationToken.None);
        Assert.AreEqual("state_boundary_changed", session.Report.StopReason);
        await session.FinishAsync(CancellationToken.None);
        Assert.AreEqual(0, worker.Mutations);
    }

    [TestMethod]
    public async Task WrongStateToken_DoesNotConsumeOrContactTarget()
    {
        var worker = new FakeWorker();
        var session = await Start(worker);
        await session.AdvanceAsync(CancellationToken.None);
        var reads = worker.Reads;
        await Assert.ThrowsExactlyAsync<UiExploreStoppedException>(() => session.CompleteAsync("other-session:0000", CancellationToken.None));
        Assert.AreEqual("awaiting_completion", session.Report.Status);
        Assert.AreEqual(reads, worker.Reads);
    }

    [TestMethod]
    public async Task ForegroundLoss_StopsWithoutSelectionOrRestoration()
    {
        var worker = new FakeWorker();
        var session = await Start(worker);
        worker.ForegroundLost = true;
        await session.AdvanceAsync(CancellationToken.None);
        Assert.AreEqual("foreground_changed", session.Report.StopReason);
        await session.FinishAsync(CancellationToken.None);
        Assert.AreEqual(0, worker.Mutations);
    }

    [TestMethod]
    public async Task PendingState_StillRejectsLostForegroundWithoutMoving()
    {
        var worker = new FakeWorker();
        var session = await Start(worker);
        await session.AdvanceAsync(CancellationToken.None);
        var reads = worker.Reads;
        worker.ForegroundLost = true;
        await session.AdvanceAsync(CancellationToken.None);
        Assert.AreEqual("foreground_changed", session.Report.StopReason);
        Assert.AreEqual(reads, worker.Reads);
        Assert.AreEqual(0, worker.Mutations);
    }

    [TestMethod]
    public async Task ActionBudget_StopsAtKnownViewportAndFinishRestoresIt()
    {
        var worker = new FakeWorker();
        var session = await Start(worker, actions: 1);
        await session.AdvanceAsync(CancellationToken.None);
        await session.CompleteAsync(session.Result().State!, CancellationToken.None);
        await session.AdvanceAsync(CancellationToken.None);
        await session.CompleteAsync(session.Result().State!, CancellationToken.None);
        await session.AdvanceAsync(CancellationToken.None);
        Assert.AreEqual("action_limit", session.Report.StopReason);
        Assert.AreEqual(25d, worker.Vertical);
        Assert.AreEqual(1, session.Report.ActionsUsed);
        await session.FinishAsync(CancellationToken.None);
        Assert.AreEqual("restored", session.Report.Restoration.Status);
        Assert.AreEqual(0d, worker.Vertical);
    }

    [TestMethod]
    public async Task Finish_RestoresInitialNonzeroScrollAfterInterruptedTraversal()
    {
        var worker = new FakeWorker { Vertical = 50 };
        var session = await Start(worker);
        await session.AdvanceAsync(CancellationToken.None);
        Assert.AreEqual(50d, worker.Vertical);
        await session.CompleteAsync(session.Result().State!, CancellationToken.None);
        await session.AdvanceAsync(CancellationToken.None);
        Assert.AreEqual(0d, worker.Vertical);
        await session.FinishAsync(CancellationToken.None);
        Assert.AreEqual("restored", session.Report.Restoration.Status);
        Assert.AreEqual(50d, worker.Vertical);
        Assert.AreEqual("unconsumed", session.Report.States[^1].Status);
    }

    [TestMethod]
    public async Task Finish_RestoresOriginalNonfirstTab()
    {
        var worker = new FakeWorker { Scrolling = false, Tabs = true, SelectedTab = "[32]" };
        var session = await Start(worker);
        await session.AdvanceAsync(CancellationToken.None);
        await session.CompleteAsync(session.Result().State!, CancellationToken.None);
        await session.AdvanceAsync(CancellationToken.None);
        Assert.AreEqual("[31]", worker.SelectedTab);
        await session.FinishAsync(CancellationToken.None);
        Assert.AreEqual("restored", session.Report.Restoration.Status);
        Assert.AreEqual("[32]", worker.SelectedTab);
    }

    [TestMethod]
    public async Task Tabs_AreCheckedBeforeMovingAndOriginalSelectionReturnsOnlyAtEnd()
    {
        var worker = new FakeWorker { Scrolling = false, Tabs = true };
        var session = await Start(worker);
        await session.AdvanceAsync(CancellationToken.None);
        await session.CompleteAsync(session.Result().State!, CancellationToken.None);
        await session.AdvanceAsync(CancellationToken.None);
        Assert.AreEqual("[32]", worker.SelectedTab);
        await Reload(session, worker).AdvanceAsync(CancellationToken.None);
        Assert.AreEqual("[32]", worker.SelectedTab);
        await session.CompleteAsync(session.Result().State!, CancellationToken.None);
        await session.AdvanceAsync(CancellationToken.None);
        Assert.AreEqual("[31]", worker.SelectedTab);
        Assert.AreEqual(2, session.Report.States.Count);
        Assert.AreEqual("discovered_permitted_routes_accounted", session.Report.StopReason);
    }

    [TestMethod]
    public async Task Navigation_UsesObservedHierarchyAndDoesNotGoHomeBetweenPages()
    {
        var worker = new FakeWorker { Scrolling = false, Navigation = true };
        var session = await Start(worker, pages: 3);
        for (var step = 0; step < 10; step++)
        {
            session = Reload(session, worker);
            await session.AdvanceAsync(CancellationToken.None);
            if (session.Report.Status == "stopped") { break; }
            await session.CompleteAsync(session.Result().State!, CancellationToken.None);
        }
        Assert.AreEqual("page_limit", session.Report.StopReason);
        Assert.AreSequenceEqual(ExpectedPageSelections, worker.Selections);
        Assert.IsTrue(session.Report.Routes.Any(route => route.Name == "Group A" && route.Reason == "expanded_navigation_category_only"));
        session = Reload(session, worker);
        await session.FinishAsync(CancellationToken.None);
        Assert.AreEqual("restored", session.Report.Restoration.Status);
        Assert.AreSequenceEqual(ExpectedSelectionsWithRestoration, worker.Selections);
        Assert.IsFalse(worker.Expanded);
    }

    [TestMethod]
    public async Task Navigation_BlankRootClass_UsesFrameworkStructureNotAppSpecificId()
    {
        var worker = new FakeWorker { Scrolling = false, Navigation = true, NavigationRootClassMissing = true };
        var session = await Start(worker);
        Assert.AreEqual("[13]", session.Report.NavigationScope);
        await session.AdvanceAsync(CancellationToken.None);
        await session.CompleteAsync(session.Result().State!, CancellationToken.None);
        await session.AdvanceAsync(CancellationToken.None);
        Assert.AreEqual("[22]", worker.Selections.Single());
    }

    [TestMethod]
    public async Task Navigation_NestedBlankClassMenu_DoesNotReplaceMainMenu()
    {
        var observation = await new FakeWorker { Navigation = true, NavigationRootClassMissing = true }.ObserveAsync(CancellationToken.None);
        var nested = new UiExplorationNode[]
        {
            new("[110]", "[10]", "UnrelatedAppId", "", "", 50025, true, true, false, false, null, null, false),
            new("[111]", "[110]", "PaneRoot", "", "SplitViewPane", 50032, true, true, false, false, null, null, false),
            new("[112]", "[111]", "MenuItemsScrollViewer", "", "ScrollViewer", 50033, true, true, false, false, null, null, false),
            new("[113]", "[112]", "MenuItemsHost", "", "", 50026, true, true, false, false, null, null, false),
            new("[114]", "[113]", "", "Sample", "Microsoft.UI.Xaml.Controls.NavigationViewItem", 50007, true, true, true, false, "[113]", null, false),
        };
        Assert.AreEqual("[13]", UiExploreSession.DiscoverNavigationScope(observation with { Nodes = [.. observation.Nodes!, .. nested] }));
        nested[0] = nested[0] with { ParentId = "[1]" };
        Assert.ThrowsExactly<UiExploreStoppedException>(() =>
            UiExploreSession.DiscoverNavigationScope(observation with { Nodes = [.. observation.Nodes!, .. nested] }));
    }

    [TestMethod]
    public async Task LateSiblingScroll_IsDiscoveredWithoutAContainerRecipe()
    {
        var worker = new FakeWorker();
        var session = await Start(worker);
        await session.AdvanceAsync(CancellationToken.None);
        worker.LateScroll = true;
        await session.CompleteAsync(session.Result().State!, CancellationToken.None);
        for (var step = 0; step < 30; step++)
        {
            await session.AdvanceAsync(CancellationToken.None);
            if (session.Report.Status == "stopped") { break; }
            await session.CompleteAsync(session.Result().State!, CancellationToken.None);
        }
        Assert.IsTrue(session.Report.CompletedScrolls.Any(scroll => scroll.RuntimeId == "[8]"));
        Assert.IsTrue(session.Report.States.Any(state => state.Observation.ScrollContainers.Any(scroll => scroll.RuntimeId == "[8]" && scroll.Percent == 100)));
    }

    [TestMethod]
    public async Task NestedScroll_IsCheckedBeforeItsParentMoves()
    {
        var worker = new FakeWorker { Nested = true };
        var session = await Start(worker);
        await session.AdvanceAsync(CancellationToken.None);
        await session.CompleteAsync(session.Result().State!, CancellationToken.None);
        await session.AdvanceAsync(CancellationToken.None);
        Assert.AreEqual("[3]", session.Report.Actions.Single().RuntimeId);
        Assert.AreEqual(0d, worker.Vertical);
        Assert.AreEqual(50d, worker.Horizontal);
        Assert.AreEqual(2, session.Report.ScrollStack.Count);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task NestedOrTwoAxisScroll_RechecksHorizontalAtEveryVerticalViewport(bool twoAxes)
    {
        var worker = new FakeWorker { Nested = !twoAxes, TwoAxes = twoAxes };
        var session = await Start(worker);
        for (var step = 0; step < 40; step++)
        {
            session = Reload(session, worker);
            await session.AdvanceAsync(CancellationToken.None);
            if (session.Report.Status == "stopped") { break; }
            await session.CompleteAsync(session.Result().State!, CancellationToken.None);
        }
        Assert.AreEqual("discovered_permitted_routes_accounted", session.Report.StopReason);
        var horizontalEnds = session.Report.States.Where(state => state.Observation.ScrollContainers.Any(scroll => scroll.Axis == "horizontal" && scroll.Percent == 100))
            .Select(state => state.Observation.ScrollContainers.Single(scroll => scroll.Axis == "vertical").Percent).Distinct().ToArray();
        Assert.AreSequenceEqual(ExpectedVerticalPositions, horizontalEnds);
        Assert.AreEqual(6, session.Report.CompletedScrolls.Count);
    }

    [TestMethod]
    public async Task StateBudget_LeavesExplicitUnvisitedReasonWithoutMoving()
    {
        var worker = new FakeWorker();
        var session = await Start(worker, states: 1);
        await session.AdvanceAsync(CancellationToken.None);
        await session.CompleteAsync(session.Result().State!, CancellationToken.None);
        await session.AdvanceAsync(CancellationToken.None);
        Assert.AreEqual("state_limit", session.Report.StopReason);
        Assert.AreEqual("unvisited", session.Report.Routes.Single(route => route.Kind == "window").Status);
        Assert.AreEqual(0, worker.Mutations);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UnavailableTab_IsNotSelectedAndHasSpecificUnvisitedReason(bool disappears)
    {
        var worker = new FakeWorker { Scrolling = false, Tabs = true, HiddenSecondTab = !disappears };
        var session = await Start(worker);
        await session.AdvanceAsync(CancellationToken.None);
        await session.CompleteAsync(session.Result().State!, CancellationToken.None);
        worker.MissingSecondTab = disappears;
        await session.AdvanceAsync(CancellationToken.None);
        Assert.AreEqual(disappears ? "candidate_disappeared" : "offscreen_tab",
            session.Report.Routes.Single(route => route.Kind == "tab" && route.RuntimeId == "[32]").Reason);
        Assert.AreEqual(0, worker.Mutations);
        Assert.AreEqual("discovered_permitted_routes_accounted", session.Report.StopReason);
    }

    [TestMethod]
    public async Task ExpiredPendingSession_StopsWithoutReadingOrMoving()
    {
        var worker = new FakeWorker();
        var session = await Start(worker);
        await session.AdvanceAsync(CancellationToken.None);
        session.Report.DeadlineUtc = DateTime.UtcNow.AddSeconds(-1);
        var reads = worker.Reads;
        await session.AdvanceAsync(CancellationToken.None);
        Assert.AreEqual("session_deadline", session.Report.StopReason);
        Assert.AreEqual(reads, worker.Reads);
        Assert.AreEqual(0, worker.Mutations);
    }

    [TestMethod]
    public async Task SafelyFinishedBudgetSession_CanContinueInANewDirectory()
    {
        var worker = new FakeWorker();
        var previous = await Start(worker, states: 1);
        await previous.AdvanceAsync(CancellationToken.None);
        await previous.CompleteAsync(previous.Result().State!, CancellationToken.None);
        await previous.AdvanceAsync(CancellationToken.None);
        await previous.FinishAsync(CancellationToken.None);
        var next = await UiExploreSession.StartAsync(worker,
            new(Path.Combine(directory, "resumed"), Resume: previous.ReportPath), CancellationToken.None);
        await next.AdvanceAsync(CancellationToken.None);
        Assert.AreEqual("awaiting_completion", next.Report.Status);
        Assert.AreEqual(previous.ReportPath, next.Report.PreviousReport);
    }

    [TestMethod]
    public async Task BoundaryValidation_DoesNotRequireUnchangedTextOrWholeTree()
    {
        var worker = new FakeWorker();
        var expected = await worker.ObserveAsync(CancellationToken.None);
        Assert.IsTrue(UiExploreSession.SameBoundary(expected, expected with { Structure = "new clock text" }, null));
        Assert.IsFalse(UiExploreSession.SameBoundary(expected, expected with { Width = 720 }, null));
    }

    private sealed class FakeWorker : IUiExploreWorker
    {
        public ProbeWindowTarget Target { get; } = new(123, 456, DateTime.UnixEpoch);
        public TimeSpan Timeout { get; set; }
        public bool Navigation { get; init; }
        public bool NavigationRootClassMissing { get; init; }
        public bool Scrolling { get; init; } = true;
        public bool Tabs { get; init; }
        public bool HiddenSecondTab { get; init; }
        public bool MissingSecondTab { get; set; }
        public bool Nested { get; init; }
        public bool TwoAxes { get; init; }
        public bool FailAfterScroll { get; init; }
        public bool ForegroundLost { get; set; }
        public bool LateScroll { get; set; }
        public bool Expanded { get; private set; }
        public double Vertical { get; set; }
        public double Horizontal { get; private set; }
        private double late;
        private string selected = "[20]";
        public string SelectedTab { get; set; } = "[31]";
        public int Mutations { get; private set; }
        public int Reads { get; private set; }
        public List<string> Selections { get; } = [];

        public void VerifyTarget()
        {
            if (ForegroundLost) { throw new UiExploreStoppedException("foreground_changed"); }
        }

        private static UiExplorationNode Node(string id, string? parent, string name = "", string className = "",
            string automationId = "", bool selected = false, string? expansion = null, bool available = true, int controlType = 50007) =>
            new(id, parent, automationId, name, className, controlType, available, true, true, selected, "[13]", expansion, true);

        public Task<UiExplorationSnapshot> ObserveAsync(CancellationToken cancellationToken)
        {
            VerifyTarget();
            Reads++;
            var nodes = new List<UiExplorationNode> { Node("[1]", null), Node("[2]", "[1]"), Node("[3]", "[1]") };
            if (Navigation)
            {
                const string item = "Microsoft.UI.Xaml.Controls.NavigationViewItem";
                nodes.AddRange([Node("[10]", "[1]", className: NavigationRootClassMissing ? "" : "Microsoft.UI.Xaml.Controls.NavigationView", automationId: "ApplicationSpecificId", controlType: 50025),
                    Node("[11]", "[10]", className: "SplitViewPane", automationId: "PaneRoot", controlType: 50032),
                    Node("[12]", "[11]", className: "ScrollViewer", automationId: "MenuItemsScrollViewer", controlType: 50033),
                    Node("[13]", "[12]", automationId: "MenuItemsHost", controlType: 50026),
                    Node("[20]", "[13]", "Start", item, selected: selected == "[20]"),
                    Node("[21]", "[13]", "Group A", item, expansion: Expanded ? "ExpandCollapseState_Expanded" : "ExpandCollapseState_Collapsed")]);
                if (Expanded)
                {
                    nodes.AddRange([Node("[22]", "[21]", "First", item, selected: selected == "[22]"),
                        Node("[23]", "[21]", "Second", item, selected: selected == "[23]")]);
                }
                nodes.Add(Node("[24]", "[13]", "Later", item, selected: selected == "[24]"));
            }
            UiExplorationTab[] tabs = [];
            if (Tabs)
            {
                tabs = MissingSecondTab ? [new("[31]", "[30]", SelectedTab == "[31]", true)]
                    : [new("[31]", "[30]", SelectedTab == "[31]", true), new("[32]", "[30]", SelectedTab == "[32]", !HiddenSecondTab)];
                nodes.Add(Node("[31]", "[1]"));
                if (!MissingSecondTab) { nodes.Add(Node("[32]", "[1]", available: !HiddenSecondTab)); }
            }
            var scrolls = new List<UiExplorationScroll>();
            if (Scrolling) { scrolls.AddRange([new("[2]", null, "vertical", Vertical, 25), new(TwoAxes ? "[2]" : "[3]", Nested ? "[2]" : null, "horizontal", Horizontal, 40)]); }
            if (LateScroll) { nodes.Add(Node("[8]", "[1]")); scrolls.Add(new("[8]", null, "vertical", late, 50)); }
            return Task.FromResult(new UiExplorationSnapshot("[1]", $"{selected}:{Expanded}:{SelectedTab}:{Vertical}:{Horizontal}:{late}",
                tabs, scrolls.ToArray(), 640, 480, 96, nodes.ToArray()));
        }

        public async Task<UiExplorationSnapshot> NavigateAsync(string scope, string destination, string operation,
            string expansion, CancellationToken cancellationToken)
        {
            Mutations++;
            if (operation == "expand") { Expanded = true; }
            if (operation == "collapse") { Expanded = false; }
            if (operation == "select") { selected = destination; Selections.Add(destination); }
            return await ObserveAsync(cancellationToken);
        }

        public async Task<UiExplorationSnapshot> SelectTabAsync(string group, string current, string destination, CancellationToken cancellationToken)
        {
            Mutations++;
            SelectedTab = destination;
            return await ObserveAsync(cancellationToken);
        }

        public Task<WindowScrollObservation> ScrollAsync(string identity, string axis, string operation,
            UiDiagnosticScrollState? expected, double? destination, CancellationToken cancellationToken)
        {
            var horizontal = axis == "horizontal";
            var before = horizontal ? Horizontal : identity == "[2]" ? Vertical : late;
            var view = horizontal ? 40d : identity == "[2]" ? 25d : 50d;
            if (expected is not null && Math.Abs(expected.Percent - before) >= 0.01) { throw new UiExploreStoppedException("scroll_position_changed"); }
            var after = operation switch { "top" => 0, "down" => Math.Min(100, before + (horizontal ? 50 : identity == "[2]" ? 25 : 50)), "restore" => destination!.Value, _ => before };
            if (operation != "read")
            {
                Mutations++;
                if (horizontal) { Horizontal = after; }
                else if (identity == "[2]") { Vertical = after; }
                else { late = after; }
                if (FailAfterScroll) { throw new UiExploreStoppedException("phase_timeout"); }
            }
            return Task.FromResult(new WindowScrollObservation("available", null, Target, identity,
                Before: new(before, view, 640, 480, 96), After: new(after, view, 640, 480, 96)));
        }
    }
}

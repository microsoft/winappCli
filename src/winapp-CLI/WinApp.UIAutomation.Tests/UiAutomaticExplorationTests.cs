// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using WinApp.UIAutomation.Probe;

namespace Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation.Tests;

[TestClass]
public class UiAutomaticExplorationTests
{
    [TestMethod]
    [DataRow("--discover-window", "0", "123", "621355968000000000")]
    [DataRow("--discover-window", "456", "0", "621355968000000000")]
    [DataRow("--discover-window", "456", "123", "0")]
    [DataRow("--discover-window", "456", "123", "9999999999999999999")]
    [DataRow("--click-window", "456", "123", "621355968000000000")]
    public void Arguments_RejectUnidentifiedTargetsAndBusinessOperations(string operation, string window, string pid, string ticks) =>
        Assert.ThrowsExactly<UiProbeException>(() => WindowExplorationProbe.ParseArguments([operation, window, pid, ticks]));

    [TestMethod]
    [DataRow("FixtureTabB")]
    [DataRow("[FFFFFFFFF]")]
    [DataRow("[1,,2]")]
    [DataRow("[]")]
    public void Selection_RequiresFullRuntimeIdsNotApplicationSelectors(string identity) =>
        Assert.ThrowsExactly<UiProbeException>(() => WindowExplorationProbe.ParseArguments(
            ["--select-tab-window", "456", "123", "621355968000000000", "[2]", "[3]", identity]));

    [TestMethod]
    public void Discovery_AcceptsOnlyTheWindowIdentityWithNoPageRecipe()
    {
        var (target, select) = WindowExplorationProbe.ParseArguments(["--discover-window", "456", "123", "621355968000000000"]);
        Assert.AreEqual(new ProbeWindowTarget(123, 456, DateTime.UnixEpoch), target);
        Assert.IsFalse(select);
        Assert.ThrowsExactly<UiProbeException>(() => WindowExplorationProbe.ParseArguments([]));
        Assert.ThrowsExactly<UiProbeException>(() => WindowExplorationProbe.ParseArguments(
            ["--discover-window", "456", "123", "621355968000000000", "FixturePageBReady"]));
    }

    [TestMethod]
    public void Selection_PinsGroupCurrentItemAndDestinationWithoutAnInvokeFallback()
    {
        var (target, select) = WindowExplorationProbe.ParseArguments(
            ["--select-tab-window", "456", "123", "621355968000000000", "[2]", "[3]", "[4]"]);
        Assert.AreEqual(456L, target.WindowHandle);
        Assert.IsTrue(select);
        Assert.ThrowsExactly<UiProbeException>(() => WindowExplorationProbe.ParseArguments(
            ["--select-tab-window", "456", "123", "621355968000000000", "[4]"]));
    }

    [TestMethod]
    public void NativeJsonContract_SerializesDiscoveryAndSelectionFactsWithoutReflection()
    {
        var snapshot = new UiExplorationSnapshot("[1]", "structure",
            [new("[3]", "[2]", true, true), new("[4]", "[2]", false, false)], [new("[5]", null)], 640, 480, 96);
        var observation = new WindowExplorationObservation("available", null,
            new(123, 456, DateTime.UnixEpoch), snapshot, true);
        var json = JsonSerializer.Serialize(observation, ProbeJsonContext.Default.WindowExplorationObservation);
        var roundTrip = JsonSerializer.Deserialize(json, ProbeJsonContext.Default.WindowExplorationObservation)!;
        Assert.IsTrue(roundTrip.ActionApplied);
        Assert.IsTrue(roundTrip.Snapshot!.Tabs[0].Selected);
        Assert.IsFalse(roundTrip.Snapshot.Tabs[1].Available);
        Assert.AreEqual("[5]", roundTrip.Snapshot.ScrollContainers[0].RuntimeId);
        Assert.AreEqual(observation.Target, roundTrip.Target);
    }

    [TestMethod]
    [DataRow("[3]", true)]
    [DataRow("[4]", true)]
    [DataRow("[5]", false)]
    [DataRow("[6]", false)]
    [DataRow("[7]", false)]
    [DataRow("[9]", false)]
    public void Navigation_RequiresTheAuthorizedAncestryAndNavigationItemClass(string destination, bool expected)
    {
        UiExplorationNode Node(string id, string? parent, string className = "", int type = 50007) =>
            new(id, parent, "", "", className, type, true, true, true, false, "[1]", null, true);
        const string navigationClass = "Microsoft.UI.Xaml.Controls.NavigationViewItem";
        UiExplorationNode[] nodes =
        [
            Node("[1]", null), Node("[2]", "[1]", type: 50026),
            Node("[3]", "[2]", navigationClass), Node("[4]", "[3]", navigationClass),
            Node("[5]", "[1]", navigationClass), Node("[6]", "[2]", "Button", 50000),
            Node("[7]", "[8]", navigationClass), Node("[8]", "[7]", navigationClass),
        ];
        Assert.AreEqual(expected, UiAutomationService.IsNavigationDescendant(nodes, "[2]", destination));
    }

    [TestMethod]
    [DataRow("invoke")]
    [DataRow("click")]
    [DataRow("set-value")]
    public void Navigation_RejectsBusinessOperationsBeforeAccessingTheDesktop(string operation) =>
        Assert.ThrowsExactly<UiProbeException>(() => WindowExplorationProbe.ParseArguments(
            ["--navigate-window", "456", "123", "621355968000000000", "[2]", "[3]", operation, "none"]));

    [TestMethod]
    public void HorizontalScroll_UsesTheSamePinnedIdentityAndBudgetProtocol()
    {
        var (target, operation, container, state, destination) = WindowScrollProbe.ParseArguments(
            ["--scroll-horizontal-window", "456", "123", "621355968000000000", "restore", "[2]", "75", "25", "640", "480", "96", "0"]);
        Assert.AreEqual(456L, target.WindowHandle);
        Assert.AreEqual("restore", operation);
        Assert.AreEqual("[2]", container);
        Assert.AreEqual(75d, state!.Percent);
        Assert.AreEqual(0d, destination);
    }

    [TestMethod]
    [DataRow("Microsoft.UI.Xaml.Controls.WebView2", 50033, false, true)]
    [DataRow("Microsoft.UI.Xaml.Controls.NavigationViewItem", 50007, false, false)]
    [DataRow("", 50018, false, false)]
    [DataRow("", 50019, false, false)]
    [DataRow("ScrollViewer", 50033, true, false)]
    public void RepeatedProjection_NeverMakesAnAmbiguousRouteActionable(string className, int type, bool scrolling, bool expected) =>
        Assert.AreEqual(expected, UiAutomationService.CanOmitExplorationDuplicate(className, type, scrolling));

    [TestMethod]
    [DataRow(unchecked((int)0x80040201), "provider_element_unavailable")]
    [DataRow(unchecked((int)0x80131505), "provider_timeout")]
    [DataRow(unchecked((int)0x80070005), null)]
    public void Discovery_OmitsOnlyKnownUnavailableProviderBranches(int hresult, string? expected) =>
        Assert.AreEqual(expected, UiAutomationService.ExplorationProviderFailure(hresult));
}

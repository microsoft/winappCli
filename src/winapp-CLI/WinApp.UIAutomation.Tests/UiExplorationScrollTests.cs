// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using WinApp.UIAutomation.Probe;

namespace Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation.Tests;

[TestClass]
public class UiExplorationScrollTests
{
    [TestMethod]
    [DataRow("0", "read", null)]
    [DataRow("123", "click", null)]
    [DataRow("123", "down", null)]
    [DataRow("123", "down", "arbitrary-app-text")]
    public void Arguments_RejectUnsafeOrUnidentifiedOperations(string window, string operation, string? identity)
    {
        var args = new List<string> { "--scroll-window", window, "123", "621355968000000000", operation };
        if (identity is not null) { args.Add(identity); }
        Assert.ThrowsExactly<UiProbeException>(() => WindowScrollProbe.ParseArguments([.. args]));
    }

    [TestMethod]
    public void Arguments_PinsProcessStartWindowAndContainerForDown()
    {
        var (target, operation, container, state, destination) = WindowScrollProbe.ParseArguments(
            ["--scroll-window", "456", "123", "621355968000000000", "down", "[2A,1]", "0", "10", "360", "240", "96"]);
        Assert.AreEqual(new ProbeWindowTarget(123, 456, DateTime.UnixEpoch), target);
        Assert.AreEqual("down", operation);
        Assert.AreEqual("[2A,1]", container);
        Assert.AreEqual(new UiDiagnosticScrollState(0, 10, 360, 240, 96), state);
        Assert.IsNull(destination);
    }

    [TestMethod]
    public void Arguments_ExplicitWindowNeverDiscoversAnUnspecifiedContainer()
    {
        Assert.ThrowsExactly<UiProbeException>(() => WindowScrollProbe.ParseArguments(
            ["--scroll-window", "456", "123", "621355968000000000", "read"]));
        var (target, operation, container, _, _) = WindowScrollProbe.ParseArguments(
            ["--scroll-window", "456", "123", "621355968000000000", "read", "[2A,1]"]);
        Assert.AreEqual(new ProbeWindowTarget(123, 456, DateTime.UnixEpoch), target);
        Assert.AreEqual("read", operation);
        Assert.AreEqual("[2A,1]", container);
    }

    [TestMethod]
    public void Arguments_ExplicitActionsRequireCurrentGeometryAndNeverAcceptBusinessActions()
    {
        var args = new[] { "--scroll-window", "456", "123", "621355968000000000", "down", "[2A,1]", "25", "10", "360", "240", "96" };
        Assert.AreEqual(25, WindowScrollProbe.ParseArguments(args).Expected!.Percent);
        args[4] = "click";
        Assert.ThrowsExactly<UiProbeException>(() => WindowScrollProbe.ParseArguments(args));
        args[4] = "down";
        args[7] = "NaN";
        Assert.ThrowsExactly<UiProbeException>(() => WindowScrollProbe.ParseArguments(args));
    }

    [TestMethod]
    [DataRow(0.0, 10.0, 8.333333333333334)]
    [DataRow(0.0, 100.0 / 3, 37.5)]
    [DataRow(90.0, 10.0, 98.33333333333333)]
    [DataRow(98.0, 10.0, 100.0)]
    public void NextPercent_UsesThreeQuartersOfAViewportAndClampsAtBottom(double position, double view, double expected)
    {
        var state = new UiDiagnosticScrollState(position, view, 360, 240, 96);
        Assert.AreEqual(expected, WindowScrollProbe.NextPercent(state), 0.000001);
    }

    [TestMethod]
    [DataRow(0.0)]
    [DataRow(100.0)]
    [DataRow(double.NaN)]
    [DataRow(-1.0)]
    public void Extent_RejectsMissingOrUnusableViewSize(double view) =>
        Assert.ThrowsExactly<UiProbeException>(() => WindowScrollProbe.NextPercent(new(0, view, 360, 240, 96)));

    [TestMethod]
    public void State_RejectsDriftResizingDpiChangesAndUnobservableProgress()
    {
        var state = new UiDiagnosticScrollState(20, 10, 360, 240, 96);
        WindowScrollProbe.ValidateUnchanged(state, state);
        Assert.ThrowsExactly<UiProbeException>(() => WindowScrollProbe.ValidateUnchanged(state, state with { Percent = 21 }));
        foreach (var changed in new[] { state with { ViewSizePercent = 9 }, state with { WindowWidth = 361 }, state with { WindowHeight = 241 }, state with { Dpi = 144 } })
        {
            Assert.ThrowsExactly<UiProbeException>(() => WindowScrollProbe.ValidateExtent(state, changed));
        }
        Assert.ThrowsExactly<UiProbeException>(() => WindowScrollProbe.NextPercent(state with { ViewSizePercent = 0.000001 }));
    }

    [TestMethod]
    public void Restoration_RequiresAnIdentifiedContainerAndVerifiedCurrentState()
    {
        var args = new[] { "--scroll-window", "456", "123", "621355968000000000", "restore", "[2A,1]", "75", "10", "360", "240", "96", "25" };
        var request = WindowScrollProbe.ParseArguments(args);
        Assert.AreEqual(25, request.Destination);
        Assert.AreEqual(75, request.Expected!.Percent);
        args[11] = "NaN";
        Assert.ThrowsExactly<UiProbeException>(() => WindowScrollProbe.ParseArguments(args));
    }

    [TestMethod]
    [DataRow(double.NaN)]
    [DataRow(double.PositiveInfinity)]
    [DataRow(-1.0)]
    [DataRow(100.1)]
    public void Position_UnknownOrInvalidMustNotBecomeAnEndOfContentConclusion(double position) =>
        Assert.ThrowsExactly<UiProbeException>(() => WindowScrollProbe.ValidatePosition(position));

    [TestMethod]
    [DataRow("read", 1L, 1L, true)]
    [DataRow("down", 1L, 1L, true)]
    [DataRow("down", 1L, 2L, true)]
    [DataRow("top", 1L, 2L, true)]
    [DataRow("restore", 1L, 2L, true)]
    [DataRow("read", 1L, 2L, false)]
    [DataRow("down", 2L, 1L, false)]
    [DataRow("down", 1L, 3L, false)]
    public void Foreground_OnlyDownMayActivateTheAuthorizedFixture(string operation, long before, long after, bool allowed)
    {
        if (allowed)
        {
            WindowScrollProbe.ValidateForeground(operation, before, after, fixtureWindow: 2);
        }
        else
        {
            Assert.ThrowsExactly<UiProbeException>(() => WindowScrollProbe.ValidateForeground(operation, before, after, fixtureWindow: 2));
        }
    }

    [TestMethod]
    public void Resolution_IsExplicitAndReadOnly()
    {
        var args = new[] { "--resolve-scroll-window", "456", "123", "621355968000000000", "read", "AuthorizedContainer" };
        Assert.AreEqual("AuthorizedContainer", WindowScrollProbe.ParseArguments(args).Container);
        args[4] = "down";
        Assert.ThrowsExactly<UiProbeException>(() => WindowScrollProbe.ParseArguments(args));
        args[0] = "--scroll-window";
        args[4] = "read";
        Assert.ThrowsExactly<UiProbeException>(() => WindowScrollProbe.ParseArguments(args));
    }
}

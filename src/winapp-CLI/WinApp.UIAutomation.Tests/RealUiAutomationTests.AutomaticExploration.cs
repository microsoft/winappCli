// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

namespace Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation.Tests;

public partial class RealUiAutomationTests
{
    [TestMethod]
    [DataRow(false, 123L, 123)]
    [DataRow(true, 0L, 123)]
    [DataRow(true, 123L, 0)]
    public void AutomaticExploration_RejectsUnspecifiedTargetsBeforeReadingAnyElements(bool explicitWindow, long hwnd, int pid)
    {
        var service = NewService();
        UiAutomationService.s_elementFromHandle = (_, _) =>
            throw new AssertFailedException("Unidentified targets must not reach UIA discovery.");
        var error = Assert.ThrowsExactly<InvalidOperationException>(() => service.ObserveExploration(
            new() { IsExplicitWindow = explicitWindow, WindowHandle = hwnd, ProcessId = pid }));
        Assert.AreEqual("explicit_exploration_target_required", error.Message);
    }

    [TestMethod]
    public void AutomaticExploration_RejectsHiddenRootsBeforeTraversingOrSelecting()
    {
        var window = new System.Windows.Forms.NativeWindow();
        try
        {
            window.CreateHandle(new System.Windows.Forms.CreateParams { ClassName = "STATIC" });
            var service = NewService();
            UiAutomationService.s_getRawViewWalker = _ =>
                throw new AssertFailedException("Do not traverse or select from a hidden window.");
            var target = new UiTarget
            {
                IsExplicitWindow = true, WindowHandle = window.Handle.ToInt64(), ProcessId = Environment.ProcessId,
            };
            var discovery = Assert.ThrowsExactly<InvalidOperationException>(() => service.ObserveExploration(target));
            Assert.AreEqual("exploration_root_unavailable", discovery.Message);
            var selection = Assert.ThrowsExactly<InvalidOperationException>(() =>
                service.SelectExplorationTab(target, "[2]", "[3]", "[4]", 0));
            Assert.AreEqual("exploration_root_unavailable", selection.Message);
        }
        finally { window.DestroyHandle(); }
    }
}

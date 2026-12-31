// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

namespace Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation.Tests;

/// <summary>
/// Which window an element is treated as part of when its UIA ancestors cross processes (issue #1677).
/// </summary>
[TestClass]
public class AppWindowSelectionTests
{
    private const int AppPid = 7;
    private const int OtherPid = 8;
    private const nint AppWindow = 100;
    private const nint OtherWindow = 200;

    private static (nint App, nint Nearest) Select(IEnumerable<nint> windows, Dictionary<nint, nint>? owners = null)
        => UiAutomationService.SelectAppWindow(
            windows,
            AppPid,
            hwnd => hwnd == AppWindow ? AppPid : OtherPid,
            hwnd => owners?.GetValueOrDefault(hwnd) ?? 0);

    [TestMethod]
    public void UnownedWindowOfAnotherProcessInsideTheApp_ReturnsTheAppWindowAndTheNearest()
        => Assert.AreEqual((AppWindow, OtherWindow), Select([OtherWindow, AppWindow]));

    [TestMethod]
    public void DialogOfAnotherProcessOwnedByTheApp_ReturnsTheDialog()
        => Assert.AreEqual((OtherWindow, OtherWindow), Select([OtherWindow, AppWindow], new() { [OtherWindow] = 201, [201] = AppWindow }));

    [TestMethod]
    public void NoWindowBelongsToTheApp_ReturnsTheNearestSoTheTargetCheckRefusesIt()
        => Assert.AreEqual((OtherWindow, OtherWindow), Select([OtherWindow, 300], new() { [OtherWindow] = 201, [201] = OtherWindow }));
}
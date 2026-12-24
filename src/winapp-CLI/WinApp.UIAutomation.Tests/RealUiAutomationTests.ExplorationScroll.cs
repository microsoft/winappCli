// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Runtime.InteropServices;
using Windows.Win32.UI.Accessibility;

namespace Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation.Tests;

public partial class RealUiAutomationTests
{
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public void DiagnosticScroll_PrunesOutsideBranchesWithoutLosingTheAuthorizedContainer(bool foreignProcess, bool requestPopup)
    {
        var rootWindow = new System.Windows.Forms.NativeWindow();
        var popupWindow = new System.Windows.Forms.NativeWindow();
        var childWindow = new System.Windows.Forms.NativeWindow();
        try
        {
            // Hidden native windows provide real HWND ancestry without showing or activating UI.
            rootWindow.CreateHandle(new System.Windows.Forms.CreateParams { ClassName = "STATIC" });
            popupWindow.CreateHandle(new System.Windows.Forms.CreateParams { ClassName = "STATIC" });
            childWindow.CreateHandle(new System.Windows.Forms.CreateParams
            {
                ClassName = "STATIC", Parent = rootWindow.Handle, Style = 0x40000000,
            });
            var service = NewService();
            var root = UiAutomationService.s_elementFromHandle(service, rootWindow.Handle)!;
            var popup = UiAutomationService.s_elementFromHandle(service, popupWindow.Handle)!;
            var child = UiAutomationService.s_elementFromHandle(service, childWindow.Handle)!;
            var requested = UiAutomationService.DiagnosticRuntimeId(requestPopup ? popup : child);
            Assert.IsNotNull(requested);
            var outside = foreignProcess ? ComProxy<IUIAutomationElement>((method, _) =>
                method.Name == "get_CurrentProcessId" ? Environment.ProcessId + 1
                    : throw new AssertFailedException("Do not read properties from a foreign process.")) : popup;
            UiAutomationService.s_getRawViewWalker = _ => ComProxy<IUIAutomationTreeWalker>((method, args) =>
            {
                var element = (IUIAutomationElement)args![0]!;
                if (method.Name == "GetFirstChildElement")
                {
                    if (ReferenceEquals(element, outside)) { throw new AssertFailedException("Do not enter an outside branch."); }
                    return ReferenceEquals(element, root) ? outside : null;
                }
                if (method.Name == "GetNextSiblingElement") { return ReferenceEquals(element, outside) ? child : null; }
                throw new COMException("Unexpected tree operation.");
            });
            UiAutomationService.s_elementFromHandle = (_, hwnd) => hwnd == rootWindow.Handle ? root : null;
            var target = new UiTarget
            {
                WindowHandle = rootWindow.Handle.ToInt64(), ProcessId = Environment.ProcessId, IsExplicitWindow = true,
            };
            if (requestPopup)
            {
                var error = Assert.ThrowsExactly<InvalidOperationException>(() => service.FindDiagnosticScrollContainer(target, requested));
                Assert.AreEqual("scroll_container_missing", error.Message);
            }
            else
            {
                var result = service.FindDiagnosticScrollContainer(target, requested);
                Assert.AreSame(child, result.Context!.AutomationElement);
            }
        }
        finally
        {
            childWindow.DestroyHandle();
            popupWindow.DestroyHandle();
            rootWindow.DestroyHandle();
        }
    }
}

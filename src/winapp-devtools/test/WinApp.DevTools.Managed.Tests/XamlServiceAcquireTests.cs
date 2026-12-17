// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinApp.DevTools.Managed.HotReload;

namespace WinApp.DevTools.Managed.Tests;

[TestClass]
public sealed class XamlServiceAcquireTests
{
    [TestMethod]
    public void ASlowStartDoesNotKeepTheAppFromHotReload()
    {
        var (find, started) = (XamlService.FindNotifyTypesChanged, XamlService.Started);
        var starts = 0;
        try
        {
            var loaded = false;
            XamlService.FindNotifyTypesChanged = () => loaded ? (IntPtr)1 : IntPtr.Zero;
            XamlService.Started = _ => { starts++; return Task.CompletedTask; };

            // WinUI isn't loaded yet (hello, and a save, before the app's slow start finished).
            Assert.IsNull(XamlService.Acquire());
            Assert.IsNull(XamlService.Acquire());

            loaded = true;
            var service = XamlService.Acquire();
            Assert.IsNotNull(service, "the next save finds WinUI once it has loaded");
            Assert.AreSame(service, XamlService.Acquire());
            Assert.AreEqual(1, starts, "following the app starts once");
        }
        finally
        {
            (XamlService.FindNotifyTypesChanged, XamlService.Started) = (find, started);
        }
    }
}

// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinApp.DevTools.Managed.HotReload;
using WinApp.HotReload.Protocol;

namespace WinApp.DevTools.Managed.Tests;

/// <summary>Each component keeps one update file during the session (Views\Page.u20.xbf), not one per save.</summary>
[TestClass]
public sealed class XamlServiceUpdateFilesTests
{
    private static readonly MarkupPayload Page = new() { Uri = "ms-appx:///Views/Page.xaml", Kind = "component" };
    private string _root = "";

    [TestInitialize]
    public void SetUp() => _root = Directory.CreateTempSubdirectory("winapp-updates-").FullName;

    [TestCleanup]
    public void TearDown()
    {
        AppContext.SetData("Microsoft.UI.Xaml.Markup.ComponentUri:" + Page.Uri, null);
        Directory.Delete(_root, recursive: true);
    }

    private string[] Files() => [.. Directory.GetFiles(Path.Combine(_root, "Views")).Select(Path.GetFileName).Order()!];

    [TestMethod]
    public void TwentySavesLeaveOneFile()
    {
        var service = new XamlService(IntPtr.Zero) { Root = _root };
        for (var i = 0; i < 20; i++)
        {
            service.Write(Page);
            service.RemoveUnused();
        }

        Assert.AreSequenceEqual(new[] { "Page.u20.xbf" }, Files());
        Assert.AreEqual("ms-appx:///Views/Page.u20.xaml", XamlService.Resolve(Page.Uri));
    }

    [TestMethod]
    public void AFileTheAppStillHoldsIsDeletedAfterALaterSave()
    {
        var service = new XamlService(IntPtr.Zero) { Root = _root };
        service.Write(Page);
        service.RemoveUnused();
        using (File.Open(Path.Combine(_root, "Views", "Page.u1.xbf"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            service.Write(Page);
            service.RemoveUnused();
            Assert.AreSequenceEqual(new[] { "Page.u1.xbf", "Page.u2.xbf" }, Files());
        }

        service.Write(Page);
        service.RemoveUnused();

        Assert.AreSequenceEqual(new[] { "Page.u3.xbf" }, Files());
    }

    [TestMethod]
    public void ASaveThatDoesNotLoadKeepsTheFileTheAppLoadsFrom()
    {
        var service = new XamlService(IntPtr.Zero) { Root = _root };
        service.Write(Page);
        service.RemoveUnused();

        var back = service.Write(Page);
        back();
        service.RemoveUnused();

        Assert.AreSequenceEqual(new[] { "Page.u1.xbf" }, Files());
        Assert.AreEqual("ms-appx:///Views/Page.u1.xaml", XamlService.Resolve(Page.Uri));
    }
}

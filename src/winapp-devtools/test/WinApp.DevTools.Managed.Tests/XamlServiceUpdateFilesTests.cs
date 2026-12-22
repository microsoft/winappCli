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

    [TestMethod]
    public void ANewDictionaryIsAlsoWrittenWhereAppXamlMergesIt()
    {
        // T1-001 (campaign 2): Styles\Theme.xaml created during the session has no built .xbf, so App.xaml's
        // <ResourceDictionary Source="ms-appx:///Styles/Theme.xaml" /> found nothing ("Cannot locate resource").
        var service = new XamlService(IntPtr.Zero) { Root = _root };
        var theme = new MarkupPayload { Uri = "ms-appx:///Styles/Theme.xaml", Kind = "dictionary", Xbf = [1] };
        service.Write(theme);
        service.RemoveUnused();
        var own = Path.Combine(_root, "Styles", "Theme.xbf");
        Assert.AreSequenceEqual(new byte[] { 1 }, File.ReadAllBytes(own));

        // Later saves don't write it again (the app may hold it open): they load from their update files.
        service.Write(new MarkupPayload { Uri = theme.Uri, Kind = "dictionary", Xbf = [2] });
        service.RemoveUnused();
        Assert.AreSequenceEqual(new byte[] { 1 }, File.ReadAllBytes(own));
        Assert.AreEqual("ms-appx:///Styles/Theme.u2.xaml", XamlService.Resolve(theme.Uri));
        AppContext.SetData("Microsoft.UI.Xaml.Markup.ComponentUri:" + theme.Uri, null);
    }

    [TestMethod]
    public void ANewDictionaryTheAppRejectedIsRemoved()
    {
        var service = new XamlService(IntPtr.Zero) { Root = _root };
        var theme = new MarkupPayload { Uri = "ms-appx:///Styles/Theme.xaml", Kind = "dictionary", Xbf = [1] };

        service.Write(theme)();
        service.RemoveUnused();

        Assert.IsFalse(File.Exists(Path.Combine(_root, "Styles", "Theme.xbf")));
        AppContext.SetData("Microsoft.UI.Xaml.Markup.ComponentUri:" + theme.Uri, null);
    }

    [TestMethod]
    public void ADictionaryTheBuildHadKeepsItsBuiltFile()
    {
        var built = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "Styles")).FullName, "Cards.xbf");
        File.WriteAllBytes(built, [9]);
        var service = new XamlService(IntPtr.Zero) { Root = _root };
        var cards = new MarkupPayload { Uri = "ms-appx:///Styles/Cards.xaml", Kind = "dictionary", Xbf = [1] };

        service.Write(cards);

        Assert.AreSequenceEqual(new byte[] { 9 }, File.ReadAllBytes(built));
        AppContext.SetData("Microsoft.UI.Xaml.Markup.ComponentUri:" + cards.Uri, null);
    }
}
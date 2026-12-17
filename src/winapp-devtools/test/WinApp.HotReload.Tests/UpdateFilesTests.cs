// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using WinApp.HotReload.Protocol;

namespace WinApp.HotReload.Tests;

/// <summary>The files a save's markup goes to (Page.u7.xbf next to Page.xbf), and their cleanup.</summary>
[TestClass]
public sealed class UpdateFilesTests
{
    [TestMethod]
    public void OriginalDropsOnlyTheSaveNumber()
    {
        Assert.AreEqual("ms-appx:///Views/Page.xaml", UpdateFiles.Original("ms-appx:///Views/Page.u12.xaml"));
        Assert.AreEqual("Styles/Menu.xaml", UpdateFiles.Original("Styles/Menu.xaml"));
        Assert.AreEqual("Page.u.xaml", UpdateFiles.Original("Page.u.xaml"));
    }

    [TestMethod]
    public void RemoveDeletesSaveFilesAndTheFoldersMadeForThem()
    {
        var root = Directory.CreateTempSubdirectory("winapp-updates-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "Page.xbf"), "");
            File.WriteAllText(Path.Combine(root, "Page.u3.xbf"), "");
            Directory.CreateDirectory(Path.Combine(root, "Styles"));
            File.WriteAllText(Path.Combine(root, "Styles", "Cards.u4.xbf"), "");

            UpdateFiles.Remove(root);

            CollectionAssert.AreEqual(new[] { "Page.xbf" }, Directory.GetFileSystemEntries(root).Select(Path.GetFileName).ToArray());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

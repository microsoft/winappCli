// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using WinApp.Cli.Services.HotReload;

namespace WinApp.Cli.Tests;

[TestClass]
public class HotReloadCaptureTests
{
    [TestMethod]
    [DataRow(false, false, "could not find its hot reload helper", DisplayName = "No helper next to winapp")]
    [DataRow(true, true, "has its own .NET framework files", DisplayName = "Loose framework files next to the helper (row 60)")]
    [DataRow(true, false, null, DisplayName = "The published layout")]
    public void HelperProblem_SaysWhyTheHelperCantStart(bool helper, bool looseFramework, string? expected)
    {
        var folder = Directory.CreateTempSubdirectory("winapp-cli-");
        try
        {
            if (helper) { File.WriteAllText(HotReloadCapture.HelperPath(folder.FullName), ""); }
            if (looseFramework) { File.WriteAllText(Path.Combine(folder.FullName, "System.Runtime.dll"), ""); }

            var problem = HotReloadCapture.HelperProblem(folder.FullName);

            if (expected is null) { Assert.IsNull(problem); }
            else { Assert.Contains(expected, problem!); }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [TestMethod]
    public void RemoveStale_DeletesOnlyFoldersWhoseWinappIsGone()
    {
        // RW-020: a watch that was killed left its folder (a full check build) behind for good.
        var root = Directory.CreateTempSubdirectory("winapp-hotreload-");
        try
        {
            using var exited = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true })!;
            exited.WaitForExit();
            var live = root.CreateSubdirectory($"{Environment.ProcessId}-live");
            var stale = root.CreateSubdirectory($"{exited.Id}-stale");
            var unknown = root.CreateSubdirectory("0123456789abcdef");

            HotReloadCapture.RemoveStale(root.FullName);

            Assert.IsTrue(live.Exists, "a running watch keeps its folder");
            Assert.IsFalse(Directory.Exists(stale.FullName), "a gone watch's folder is deleted");
            Assert.IsTrue(unknown.Exists, "a folder with no owner recorded is left alone");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [TestMethod]
    [DataRow(ConsoleKey.R, false, false, "R", DisplayName = "r: rebuild and restart")]
    [DataRow(ConsoleKey.R, true, false, "R", DisplayName = "Shift+R: rebuild and restart")]
    [DataRow(ConsoleKey.R, false, true, "Ctrl+R", DisplayName = "Ctrl+R: rebuild and restart")]
    [DataRow(ConsoleKey.S, false, false, null, DisplayName = "Another key does nothing")]
    public void RestartKey_RAndCtrlRRestartTheApp(ConsoleKey key, bool shift, bool control, string? expected)
    {
        var name = Commands.RunCommand.Handler.RestartKeyName(new ConsoleKeyInfo(key == ConsoleKey.R ? 'r' : 's', key, shift, alt: false, control));

        Assert.AreEqual(expected, name);
    }
}
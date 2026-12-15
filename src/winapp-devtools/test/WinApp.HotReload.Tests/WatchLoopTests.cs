// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

namespace WinApp.HotReload.Tests;

[TestClass]
public sealed class WatchLoopTests
{
    [TestMethod]
    public async Task AFailedSaveIsNotHandledAgainWhenFilesAreOnlyTouched()
    {
        var root = Directory.CreateTempSubdirectory("winapp-watch-");
        try
        {
            var app = Path.Combine(root.FullName, "App.csproj");
            var page = Path.Combine(root.FullName, "Page.cs");
            File.WriteAllText(page, "class Page {}");
            var capture = Directory.CreateDirectory(Path.Combine(root.FullName, "capture")).FullName;
            // Each attempt touches the file without changing it, as a check build can.
            var engine = new TouchingEngine(page);
            var save = new Save(engine, new ProjectGraph(app, capture));
            using var loop = new WatchLoop([root.FullName], _ => null);
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            var run = loop.RunAsync(save, stop.Token);

            await Task.Delay(300);
            File.WriteAllText(page, "class Page { int X; }");
            Assert.AreEqual(0, await run);

            Assert.AreEqual(1, engine.Calls);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [TestMethod]
    [DataRow("Page.cs(34,32): CS0103: The name 'Humanizer' does not exist in the current context", WatchLoop.RestartExitCode, DisplayName = "A C# error from stale state restarts")]
    [DataRow("Page.xaml(26,22): WMC1110: Invalid binding path 'Vm.Name' : Property 'Name' not found on type 'OldVm'.", WatchLoop.RestartExitCode, DisplayName = "A XAML compiler error from stale state restarts")]
    [DataRow("Page.xaml(5,3): Cannot find a Resource with the Name/Key Missing", 0, DisplayName = "A markup error the app found stays an error")]
    public async Task TheSameErrorTwiceInARowRestartsWhenTheAppBuilds(string error, int exitCode)
    {
        var root = Directory.CreateTempSubdirectory("winapp-watch-");
        try
        {
            var page = Path.Combine(root.FullName, "Page.cs");
            var other = Path.Combine(root.FullName, "Other.cs");
            File.WriteAllText(page, "class Page {}");
            File.WriteAllText(other, "class Other {}");
            var capture = Directory.CreateDirectory(Path.Combine(root.FullName, "capture")).FullName;
            // An error the files don't have (hot reload's own state); with no recorded build, the build check passes.
            var engine = new StuckEngine(error);
            var save = new Save(engine, new ProjectGraph(Path.Combine(root.FullName, "App.csproj"), capture));
            using var loop = new WatchLoop([root.FullName], _ => null);
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var run = loop.RunAsync(save, stop.Token);

            await Task.Delay(300);
            File.WriteAllText(page, "class Page { int X; }");
            await Task.Delay(1000);
            File.WriteAllText(other, "class Other { int Y; }");

            Assert.AreEqual(exitCode, await run);
            Assert.AreEqual(2, engine.Calls);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private sealed class StuckEngine(string error) : ICSharpEngine
    {
        public int Calls { get; private set; }

        public Task<CSharpResult> ApplyAsync(CSharpChange change, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(CSharpResult.Error(error));
        }

        public Task<byte[]?> AppImageAsync(IReadOnlyList<string> files, CancellationToken cancellationToken, string? library = null) => Task.FromResult<byte[]?>(null);

        public bool Has(string path, string text) => false;
    }

    private sealed class TouchingEngine(string file) : ICSharpEngine
    {
        public int Calls { get; private set; }

        public Task<CSharpResult> ApplyAsync(CSharpChange change, CancellationToken cancellationToken)
        {
            Calls++;
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
            return Task.FromResult(CSharpResult.Error("Page.cs(1,1): CS1002: ; expected"));
        }

        public Task<byte[]?> AppImageAsync(IReadOnlyList<string> files, CancellationToken cancellationToken, string? library = null) => Task.FromResult<byte[]?>(null);

        public bool Has(string path, string text) => false;
    }
}

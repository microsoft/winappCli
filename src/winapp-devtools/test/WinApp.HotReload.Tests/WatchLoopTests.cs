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

    private sealed class TouchingEngine(string file) : ICSharpEngine
    {
        public int Calls { get; private set; }

        public Task<CSharpResult> ApplyAsync(CSharpChange change, CancellationToken cancellationToken)
        {
            Calls++;
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
            return Task.FromResult(CSharpResult.Error("Page.cs(1,1): CS1002: ; expected"));
        }

        public Task<byte[]?> AppImageAsync(IReadOnlyList<string> files, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);

        public bool Has(string path, string text) => false;
    }
}

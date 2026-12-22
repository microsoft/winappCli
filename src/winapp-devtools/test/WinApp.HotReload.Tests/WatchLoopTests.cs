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
    [DataRow("Page.cs(34,32): CS0103: The name 'Humanizer' does not exist in the current context", true, DisplayName = "A C# error twice: a hint to rebuild")]
    [DataRow("Page.xaml(26,22): WMC1110: Invalid binding path 'Vm.Name' : Property 'Name' not found on type 'OldVm'.", true, DisplayName = "A XAML compiler error twice: a hint to rebuild")]
    [DataRow("Page.xaml(5,3): Cannot find a Resource with the Name/Key Missing", false, DisplayName = "A markup error the app found: no hint")]
    public async Task TheSameErrorTwiceInARowSuggestsARebuildButNeverRestarts(string error, bool hint)
    {
        using var run = new Run();
        var engine = new StuckEngine(error);
        run.Start(engine);

        await run.WriteAsync("Page.cs", "class Page { int X; }", 1000);
        await run.WriteAsync("Other.cs", "class Other { int Y; }");

        Assert.AreEqual(0, await run.StopAsync(), "the loop keeps watching until it's stopped");
        Assert.AreEqual(2, engine.Calls);
        Assert.AreEqual(2, run.Lines("[watch] error").Count);
        Assert.AreEqual(hint, run.Output.Contains("note: the same error came back; if your code builds, the error may come from hot reload's state: press R or Ctrl+R", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task ASaveThatNeedsARestartSaysSoAtOnceAndLaterSavesStillApply()
    {
        // Case A: a file the running app can't take (string resources), then a C# edit elsewhere.
        using var run = new Run();
        var engine = new ScriptedEngine(_ => new CSharpResult(CSharpOutcome.Applied));
        run.Start(engine);

        await run.WriteAsync("Strings.resw", "<root>changed</root>", 1000);
        await run.WriteAsync("Page.cs", "class Page { int X; }", 1000);

        Assert.AreEqual(0, await run.StopAsync(), "the app is never restarted: the loop keeps watching");
        var restart = run.Lines("[watch] restart needed").Single();
        StringAssert.StartsWith(restart, "[watch] restart needed Strings.resw: string resources take effect when the app restarts; the app keeps running (press R or Ctrl+R to rebuild and restart) (");
        Assert.IsTrue(double.Parse(restart[(restart.LastIndexOf('(') + 1)..restart.LastIndexOf(" s)", StringComparison.Ordinal)], System.Globalization.CultureInfo.InvariantCulture) < 1,
            $"said right away, without building first: {restart}");
        Assert.IsFalse(run.Output.Contains("checking", StringComparison.Ordinal));
        Assert.AreEqual(1, engine.Calls, "the resources weren't handed to C# hot reload");
        StringAssert.StartsWith(run.Lines("[watch] applied").Single(), "[watch] applied Page.cs");
        StringAssert.Contains(run.Output, "note: still waiting for a restart: Strings.resw (press R or Ctrl+R to rebuild and restart)");
    }

    [TestMethod]
    public async Task UndoingAnEditThatNeedsARestartLetsLaterSavesApply()
    {
        // Case B: a rude C# edit stays on disk, so another file's edit can't apply either; once undone, edits apply again.
        using var run = new Run();
        var rude = Path.Combine(run.Root, "Rude.cs");
        var engine = new ScriptedEngine(_ => File.ReadAllText(rude).Contains("Renamed", StringComparison.Ordinal)
            ? CSharpResult.Restart("Rude.cs(1,7): ENC0020: Renaming class 'Rude' requires restarting the application.")
            : new CSharpResult(CSharpOutcome.Applied));
        await run.WriteAsync("Rude.cs", "class Rude {}");
        run.Start(engine);

        await run.WriteAsync("Rude.cs", "class Renamed {}", 1000);
        await run.WriteAsync("Page.cs", "class Page { int X; }", 1000);
        await run.WriteAsync("Rude.cs", "class Rude {}", 1000);
        await run.WriteAsync("Page.cs", "class Page { int Y; }", 1000);

        Assert.AreEqual(0, await run.StopAsync());
        var lines = run.Lines("[watch] ");
        Assert.AreEqual(4, lines.Count, string.Join("\n", lines));
        StringAssert.StartsWith(lines[0], "[watch] restart needed Rude.cs(1,7): ENC0020");
        // T1-007: the other file's save says it waits behind the rude edit, not that it caused it.
        StringAssert.StartsWith(lines[1], "[watch] restart needed (pending) Rude.cs(1,7): ENC0020");
        StringAssert.Contains(lines[1], "; Page.cs waits behind it (press R or Ctrl+R to rebuild and restart, or undo that change)");
        // The rude file is handled again with each save, so a save that fixes it (or the C# that follows it) applies both.
        CollectionAssert.AreEquivalent(new[] { "Page.cs", "Rude.cs" }, engine.Saves[1].Select(Path.GetFileName).ToArray());
        StringAssert.StartsWith(lines[2], "[watch] applied Rude.cs");
        StringAssert.StartsWith(lines[3], "[watch] applied Page.cs");
        Assert.IsFalse(run.Output[run.Output.IndexOf(lines[2], StringComparison.Ordinal)..].Contains("still waiting for a restart", StringComparison.Ordinal),
            "nothing waits for a restart once the edit is undone");
    }

    [TestMethod]
    public async Task ASaveThatDoesNotNeedAPendingRudeEditStillApplies()
    {
        // T2-001: the rude edit's file is left at what the app runs, so an unrelated save applies without it.
        using var run = new Run();
        var engine = new ScriptedEngine(change => change.Files.Any(f => Path.GetFileName(f) == "Rude.cs" && File.ReadAllText(f).Contains("Renamed", StringComparison.Ordinal))
            ? CSharpResult.Restart("Rude.cs(1,7): ENC0020: Renaming class 'Rude' requires restarting the application.")
            : new CSharpResult(CSharpOutcome.Applied));
        await run.WriteAsync("Rude.cs", "class Rude {}");
        run.Start(engine);

        await run.WriteAsync("Rude.cs", "class Renamed {}", 1000);
        await run.WriteAsync("Page.cs", "class Page { int X; }", 1000);
        await run.WriteAsync("Rude.cs", "class Rude {}", 1000);

        Assert.AreEqual(0, await run.StopAsync());
        var lines = run.Lines("[watch] ");
        Assert.AreEqual(3, lines.Count, run.Output);
        StringAssert.StartsWith(lines[1], "[watch] applied Page.cs");
        Assert.AreEqual("Page.cs", Path.GetFileName(engine.Saves[^2].Single()), "applied without the rude edit");
        StringAssert.Contains(run.Output, "note: still waiting for a restart: Rude.cs (press R or Ctrl+R to rebuild and restart)");
        StringAssert.StartsWith(lines[2], "[watch] applied Rude.cs");
        Assert.IsFalse(run.Output[run.Output.IndexOf(lines[2], StringComparison.Ordinal)..].Contains("still waiting", StringComparison.Ordinal));
    }

    /// <summary>A watch loop on a temporary folder, with what it prints.</summary>
    private sealed class Run : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("winapp-watch-");
        private readonly StringWriter _output = new();
        private readonly TextWriter _console = Console.Out;
        private readonly CancellationTokenSource _stop = new();
        private WatchLoop? _loop;
        private Task<int>? _watching;

        public string Root => _root.FullName;

        public string Output { get { lock (_output) { return _output.ToString(); } } }

        public List<string> Lines(string prefix) => [.. Output.Split(Environment.NewLine).Where(l => l.StartsWith(prefix, StringComparison.Ordinal))];

        public void Start(ICSharpEngine engine)
        {
            Console.SetOut(TextWriter.Synchronized(_output));
            var capture = Directory.CreateDirectory(Path.Combine(Root, "capture")).FullName;
            _loop = new WatchLoop([Root], _ => null);
            _watching = _loop.RunAsync(new Save(engine, new ProjectGraph(Path.Combine(Root, "App.csproj"), capture)), _stop.Token);
        }

        /// <summary>Saves a file, then waits <paramref name="settle"/> ms for the loop to handle it.</summary>
        public async Task WriteAsync(string name, string text, int settle = 300)
        {
            await File.WriteAllTextAsync(Path.Combine(Root, name), text);
            await Task.Delay(settle);
        }

        /// <summary>Stops the loop once it's quiet: what it returned (0 unless it exited by itself).</summary>
        public async Task<int> StopAsync()
        {
            await Task.Delay(1500);
            _stop.Cancel();
            return await _watching!;
        }

        public void Dispose()
        {
            _stop.Cancel();
            Console.SetOut(_console);
            _loop?.Dispose();
            _stop.Dispose();
            try
            {
                _root.Delete(recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
    private sealed class ScriptedEngine(Func<CSharpChange, CSharpResult> answer) : ICSharpEngine
    {
        public int Calls => Saves.Count;

        /// <summary>The files of each save handed to C# hot reload.</summary>
        public List<IReadOnlyList<string>> Saves { get; } = [];

        public Task<CSharpResult> ApplyAsync(CSharpChange change, CancellationToken cancellationToken)
        {
            Saves.Add(change.Files);
            return Task.FromResult(answer(change));
        }

        public Task<byte[]?> AppImageAsync(IReadOnlyList<string> files, CancellationToken cancellationToken, string? library = null) => Task.FromResult<byte[]?>(null);

        public bool Has(string path, string text) => false;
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

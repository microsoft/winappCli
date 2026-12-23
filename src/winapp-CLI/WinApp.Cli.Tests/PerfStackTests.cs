// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

extern alias perfcollector;

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using WinApp.Cli.Services.Performance;
using ManagedCollector = perfcollector::WinApp.PerfCollector.ManagedCollector;
using SampleWriter = perfcollector::WinApp.PerfCollector.SampleWriter;
using CollectorSample = perfcollector::WinApp.Cli.Services.Performance.PerfStackSample;
using CollectorProgram = perfcollector::WinApp.PerfCollector.Program;
using CollectorCapture = perfcollector::WinApp.Cli.Services.Performance.PerfStackCapture;
using CaptureStore = perfcollector::WinApp.PerfCollector.CaptureStore;

namespace WinApp.Cli.Tests;

[TestClass]
public sealed class PerfStackTests
{
    [TestMethod]
    public void StackStatusPublicationWaitsForAnActiveReaderAndLeavesNoTemporaryFiles()
    {
        using var fixture = new Fixture([]);
        var metadata = CollectorCapture.Load(fixture.Capture.Directory);
        metadata.Finalized = false;
        var directory = Path.GetDirectoryName(fixture.SamplePath)!;
        var store = new CaptureStore(directory, metadata, PerfStackModes.MaximumFileBytes);
        using var reader = new FileStream(Path.Join(directory, "capture.json"), FileMode.Open,
            FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var refusals = 0;

        store.Save(onRenameRefused: () =>
        {
            refusals++;
            reader.Dispose();
        });

        Assert.IsGreaterThanOrEqualTo(1, refusals);
        Assert.IsFalse(PerfStackCapture.Load(fixture.Capture.Directory).Finalized);
        Assert.IsEmpty(Directory.GetFiles(directory, "*.tmp"));
    }

    [TestMethod]
    public async Task BlockingRedirectedInputDoesNotPreventCollectorStartupAndEofStopsCollection()
    {
        using var input = new BlockingInput();
        using var lifetime = new CancellationTokenSource();
        var invocation = Task.Factory.StartNew(() => CollectorProgram.StopOnInputAsync(input, lifetime),
            CancellationToken.None, TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
        try
        {
            await input.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await invocation.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(lifetime.IsCancellationRequested);
        }
        finally
        {
            input.Release.Set();
            await invocation.Unwrap().WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.IsTrue(lifetime.IsCancellationRequested);
    }

    private sealed class BlockingInput : TextReader
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal ManualResetEventSlim Release { get; } = new();

        public override Task<string?> ReadLineAsync()
        {
            Started.TrySetResult();
            Release.Wait();
            return Task.FromResult<string?>(null);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Release.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    [TestMethod]
    public async Task ManagedDiskCapStillDrainsTheEntireInput()
    {
        using var input = new MemoryStream(new byte[150000]);
        using var output = new MemoryStream();
        var full = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await ManagedCollector.CopyBoundedAsync(input, output, 1000, full, CancellationToken.None);

        Assert.AreEqual(1000L, output.Length);
        Assert.AreEqual(input.Length, input.Position);
        Assert.IsTrue(full.Task.IsCompletedSuccessfully);
    }

    [TestMethod]
    public async Task ManagedDiskCapSignalsStopWhileThereIsStillRoomForFinalMethodMetadata()
    {
        using var input = new MemoryStream(new byte[800]);
        using var output = new MemoryStream();
        var full = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await ManagedCollector.CopyBoundedAsync(input, output, 1000, full, CancellationToken.None);

        Assert.IsTrue(full.Task.IsCompletedSuccessfully);
        Assert.AreEqual(input.Length, output.Length);
        Assert.IsLessThan(1000L, output.Length);
    }

    [TestMethod]
    public async Task ManagedSamplesRemainReadableWhenTargetExitsNormally()
    {
        using var fixture = new Fixture([]);
        File.Delete(fixture.SamplePath);
        var start = new ProcessStartInfo("pwsh.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-Command",
            "[Console]::WriteLine('ready'); [Console]::ReadLine() | Out-Null" })
        {
            start.ArgumentList.Add(argument);
        }
        using var target = Process.Start(start)!;
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Task? collection = null;
        try
        {
            Assert.AreEqual("ready", await target.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)));
            var metadata = new CollectorCapture
            {
                CaptureId = fixture.Capture.Id, Pid = target.Id,
                CreationUtc = target.StartTime.ToUniversalTime(), Frequency = Stopwatch.Frequency,
                Mode = PerfStackModes.Managed,
            };
            var store = new CaptureStore(Path.GetDirectoryName(fixture.SamplePath)!, metadata, PerfStackModes.MaximumFileBytes);
            collection = ManagedCollector.RunAsync(target, store, lifetime.Token);
            while (metadata.Managed.State != "recording")
            {
                lifetime.Token.ThrowIfCancellationRequested();
                Assert.IsFalse(collection.IsCompleted, metadata.Managed.Error);
                await Task.Delay(20, lifetime.Token);
            }
            await Task.Delay(250, lifetime.Token);
            await target.StandardInput.WriteLineAsync();
            await target.WaitForExitAsync(lifetime.Token);
            await collection.WaitAsync(TimeSpan.FromSeconds(20));

            Assert.IsTrue(metadata.Managed.State is "completed" or "partial", metadata.Managed.Error);
            Assert.IsTrue(File.Exists(fixture.SamplePath), metadata.Managed.Error);
            Assert.IsGreaterThan(0L, metadata.Managed.Samples);
            Assert.IsNotNull(metadata.Managed.Sha256);
            metadata.Finalized = true;
            store.Save();
            fixture.Capture.Target = new(target.Id, metadata.CreationUtc);
            fixture.Capture.Frequency = metadata.Frequency;
            fixture.Capture.ReadyQpc = metadata.Managed.StartQpc;
            fixture.Capture.StopQpc = metadata.Managed.EndQpc;
            var result = PerfStackQuery.Execute(fixture.Capture, new("managed-cpu"));
            Assert.IsGreaterThan(0L, result.StackSamples!.SelectedObservations);
        }
        finally
        {
            await lifetime.CancelAsync();
            if (!target.HasExited)
            {
                target.Kill();
                await target.WaitForExitAsync();
            }
            if (collection is not null)
            {
                await collection.WaitAsync(TimeSpan.FromSeconds(30));
            }
        }
    }

    [TestMethod]
    public void ManagedQueryExcludesExternalAndUsesHalfOpenThreadScopedRanges()
    {
        using var fixture = new Fixture(
        [
            new(10010, 7, "managed", ["Leaf", "Root"]),
            new(10020, 7, "external", []),
            new(10030, 8, "managed", ["OtherThread"]),
            new(10040, 7, "managed", ["EndBoundary"]),
        ]);
        fixture.Capture.Markers.AddRange([new("begin", 10010), new("end", 10040)]);

        var result = PerfStackQuery.Execute(fixture.Capture,
            new("managed-cpu", FromMarker: "begin", ToMarker: "end", Thread: 7));

        Assert.AreEqual(2L, result.StackSamples!.SelectedObservations);
        Assert.AreEqual(1L, result.StackSamples.RankedSamples);
        Assert.AreEqual(1L, result.StackSamples.ExternalSamplesExcluded);
        Assert.AreEqual("Leaf", result.Rows.Single().Name);
        Assert.AreEqual(1, result.Rows.Single().Count);
        Assert.IsNull(result.Rows.Single().InclusiveMs);
    }

    [TestMethod]
    public void RecursiveInclusiveCountsAndSelectedResolutionGapsAreExplicit()
    {
        using var fixture = new Fixture(
        [
            new(10010, 7, "managed", ["Recursive", "Recursive", "Root"]),
            new(10020, 7, "managed", ["[unresolved:0x42]", "Root"], 1, true),
            new(10030, 7, "managed", []),
        ]);

        var result = PerfStackQuery.Execute(fixture.Capture, new("managed-cpu", Sort: "inclusive"));

        Assert.AreEqual(1, result.Rows.Single(row => row.Name == "Recursive").Count);
        Assert.AreEqual(2, result.Rows.Single(row => row.Name == "Root").Count);
        Assert.AreEqual(0, result.Rows.Single(row => row.Name == "Root").StackSelfSamples);
        Assert.AreEqual(2, result.Rows.Single(row => row.Name == "Root").StackInclusiveSamples);
        Assert.AreEqual(1L, result.StackSamples!.MissingStackSamples);
        Assert.AreEqual(2L, result.StackSamples.RankedSamples);
        Assert.AreEqual(1L, result.StackSamples.SamplesWithUnresolvedFrames);
        Assert.AreEqual(1L, result.StackSamples.TruncatedStacks);
        Assert.IsFalse(result.Coverage.Complete);
    }

    [TestMethod]
    [DataRow("self")]
    [DataRow("inclusive")]
    public void FunctionRowsRetainBothSampleCountsWithinTheSelectedRangeAndThread(string sort)
    {
        using var fixture = new Fixture(
        [
            new(10009, 7, "managed", ["Before"]),
            new(10010, 7, "managed", ["Leaf", "Root"]),
            new(10020, 7, "managed", ["Root", "Root"]),
            new(10030, 7, "managed", ["[unresolved:0x42]", "Root"], 1),
            new(10035, 7, "external", []),
            new(10036, 8, "managed", ["OtherThread"]),
            new(10040, 7, "managed", ["After"]),
        ]);

        var result = PerfStackQuery.Execute(fixture.Capture,
            new("managed-cpu", FromMs: 10, ToMs: 40, Thread: 7, Sort: sort));

        Assert.AreEqual(4L, result.StackSamples!.SelectedObservations);
        Assert.AreEqual(3L, result.StackSamples.RankedSamples);
        var root = result.Rows.Single(row => row.Name == "Root");
        Assert.AreEqual(1, root.StackSelfSamples);
        Assert.AreEqual(3, root.StackInclusiveSamples);
        Assert.AreEqual(sort == "self" ? 1 : 3, root.Count);
        var leaf = result.Rows.Single(row => row.Name == "Leaf");
        Assert.AreEqual(1, leaf.StackSelfSamples);
        Assert.AreEqual(1, leaf.StackInclusiveSamples);
        Assert.AreEqual(2, result.Total);
    }

    [TestMethod]
    public void SelfRankingBreaksTiesByInclusiveSamplesThenName()
    {
        using var fixture = new Fixture(
        [
            new(10010, 7, "managed", ["Zulu", "Alpha"]),
            new(10020, 7, "managed", ["Alpha", "Beta"]),
            new(10030, 7, "managed", ["Beta"]),
        ]);

        var result = PerfStackQuery.Execute(fixture.Capture, new("managed-cpu"));

        Assert.AreSequenceEqual<string>(["Alpha", "Beta", "Zulu"], result.Rows.Select(row => row.Name!).ToArray());
        Assert.IsTrue(result.Rows.All(row => row.Count == 1));
    }

    [TestMethod]
    public void StackQueryRejectsAnotherCaptureIdentityAndChangedEvidence()
    {
        using var fixture = new Fixture([new(10010, 7, "managed", ["Work"])]);
        var id = fixture.Capture.Id;
        fixture.Capture.Id = Guid.NewGuid().ToString("N");
        Assert.ThrowsExactly<InvalidDataException>(() => PerfStackQuery.Execute(fixture.Capture, new("managed-cpu")));
        fixture.Capture.Id = id;
        File.AppendAllText(fixture.SamplePath, "{}\n");
        Assert.ThrowsExactly<InvalidDataException>(() => PerfStackQuery.Execute(fixture.Capture, new("managed-cpu")));
    }

    [TestMethod]
    public void UnrecordedSourceRequiresOptingInAndOutsideCoverageIsPartial()
    {
        using var fixture = new Fixture([new(10010, 7, "managed", ["Work"])]);
        fixture.Capture.StackMode = PerfStackModes.None;
        var error = Assert.ThrowsExactly<InvalidDataException>(() =>
            PerfStackQuery.Execute(fixture.Capture, new("managed-cpu")));
        Assert.Contains("--stacks managed", error.Message);

        fixture.Capture.StackMode = PerfStackModes.Managed;
        var result = PerfStackQuery.Execute(fixture.Capture, new("managed-cpu", FromMs: -10, ToMs: 300));
        Assert.IsFalse(result.Coverage.Complete);
        Assert.IsTrue(result.Coverage.Reasons.Any(reason => reason.Contains("beyond", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void StackPagingRespectsTheByteBudgetWithoutChangingRawEvidence()
    {
        var samples = Enumerable.Range(1, 50).Select(index =>
            new PerfStackSample(10000 + index, 7, "managed", [$"{index:D2}_" + new string('a', 240)])).ToArray();
        using var fixture = new Fixture(samples);
        var before = PerfStackModes.HashFile(fixture.SamplePath);

        var result = PerfStackQuery.Execute(fixture.Capture, new("managed-cpu", Limit: 50, MaxBytes: 4096));

        Assert.IsTrue(result.ByteBudgetLimited);
        Assert.IsNotNull(result.NextOffset);
        Assert.IsTrue(JsonSerializer.SerializeToUtf8Bytes(result, PerfJsonContext.Default.PerfQueryResult).Length <= 4096);
        Assert.AreEqual(before, PerfStackModes.HashFile(fixture.SamplePath));
    }

    [TestMethod]
    public void WorstCaseEscapedMethodNamesRemainReadableAndDistinctLongPathsDoNotMerge()
    {
        var frames = Enumerable.Repeat(new string('<', 256), 128).ToArray();
        using var fixture = new Fixture(
        [
            new(10010, 7, "managed", frames.Append("FirstRoot").ToArray()[1..]),
            new(10020, 7, "managed", frames.Append("OtherRoot").ToArray()[1..]),
        ]);
        var result = PerfStackQuery.Execute(fixture.Capture, new("managed-cpu", Sort: "count", MaxBytes: 131072));
        Assert.AreEqual(2, result.Rows.Count);
        Assert.AreNotEqual(result.Rows[0].Name, result.Rows[1].Name);

        File.Delete(fixture.SamplePath);
        using (var writer = new SampleWriter(fixture.SamplePath, 1024 * 1024))
        {
            Assert.IsTrue(writer.Write(new CollectorSample(10010, 7, "managed", frames)));
        }
        var sample = PerfStackQuery.ReadSamples(fixture.SamplePath).Single();
        Assert.AreEqual(128, sample.Frames.Length);
        Assert.AreEqual(frames[0], sample.Frames[0]);
    }

    [TestMethod]
    public void IncompleteAndOversizedNdjsonRowsAreRejected()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "{\"qpc\":10}");
            Assert.ThrowsExactly<InvalidDataException>(() => PerfStackQuery.ReadSamples(path).ToArray());
            File.WriteAllText(path, new string('a', PerfStackModes.MaximumRowCharacters + 1));
            Assert.ThrowsExactly<InvalidDataException>(() => PerfStackQuery.ReadSamples(path).ToArray());
        }
        finally
        {
            File.Delete(path);
        }
    }

    internal sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("winapp-stack-unit-");
        public PerfCaptureDocument Capture { get; }
        public string SamplePath { get; }

        public Fixture(PerfStackSample[] samples)
        {
            var stacks = directory.CreateSubdirectory("stacks");
            SamplePath = Path.Join(stacks.FullName, PerfStackModes.SampleFile);
            File.WriteAllLines(SamplePath, samples.Select(sample =>
                JsonSerializer.Serialize(sample, PerfStackJsonContext.Default.PerfStackSample)), new UTF8Encoding(false));
            var creation = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
            Capture = new()
            {
                Id = Guid.NewGuid().ToString("N"), Directory = directory.FullName, SessionName = "unit",
                State = "completed", Target = new(12345678, creation), StackMode = PerfStackModes.Managed,
                Frequency = 1000, ReadyQpc = 10000, StopQpc = 10200,
            };
            var status = new PerfStackSource("completed", 10000, 10200, samples.Length,
                EventsLost: 0, Sha256: PerfStackModes.HashFile(SamplePath));
            var metadata = new PerfStackCapture
            {
                CaptureId = Capture.Id, Pid = Capture.Target.Pid, CreationUtc = creation,
                Frequency = 1000, Mode = PerfStackModes.Managed, Finalized = true, Managed = status,
            };
            File.WriteAllText(Path.Join(stacks.FullName, "capture.json"),
                JsonSerializer.Serialize(metadata, PerfStackJsonContext.Default.PerfStackCapture));
        }

        public void Dispose() => directory.Delete(true);
    }
}

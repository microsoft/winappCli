// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.Tracing;
using System.Reflection;
using System.Text;
using System.Text.Json;
using WinApp.DevTools.Managed;

namespace WinApp.DevTools.Managed.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ReactorEventsTests
{
    [TestInitialize]
    public void Reset() => ReactorEvents.ResetForTests();

    [TestMethod]
    public void Translate_ReportsErrorsWithoutMessages()
    {
        var record = ReactorEvents.Translate("RenderError", EventLevel.Error,
            ["componentName", "exceptionType", "message"], ["Counter", "System.InvalidOperationException", ""])!;
        Assert.AreEqual("renderError", record.Kind);
        Assert.AreEqual("error", record.Level);
        Assert.IsTrue(record.Log);
        var json = JsonDocument.Parse(ReactorEvents.ToJson(record, 7, DateTime.UtcNow)).RootElement;
        Assert.AreEqual("Counter", json.GetProperty("component").GetString());
        Assert.AreEqual("System.InvalidOperationException", json.GetProperty("exception").GetString());
        Assert.IsFalse(json.TryGetProperty("message", out _), "an exception message is never reported");
        Assert.AreEqual(7, json.GetProperty("seq").GetInt64());
    }

    [TestMethod]
    public void Translate_ReportsCommitErrorsWithoutMessages()
    {
        var record = ReactorEvents.Translate("CommitError", EventLevel.Error,
            ["phase", "rootComponent", "exceptionType", "message"], ["layout", "App", "System.ArgumentException", "secret detail"])!;
        Assert.AreEqual("commitError", record.Kind);
        Assert.AreEqual("error", record.Level);
        Assert.IsTrue(record.Log);
        var json = JsonDocument.Parse(ReactorEvents.ToJson(record, 3, DateTime.UtcNow)).RootElement;
        Assert.AreEqual("layout", json.GetProperty("phase").GetString());
        Assert.AreEqual("App", json.GetProperty("component").GetString());
        Assert.AreEqual("System.ArgumentException", json.GetProperty("exception").GetString());
        Assert.IsFalse(json.GetRawText().Contains("secret detail", StringComparison.Ordinal), "only the payload fields DevTools names are reported");
    }

    [TestMethod]
    [DataRow("StateChange", "state", false)]
    [DataRow("ComponentUnmount", "unmount", false)]
    [DataRow("SwallowedError", "swallowedError", true)]
    [DataRow("HResultFailed", "hresult", true)]
    [DataRow("Warning", "warning", true)]
    [DataRow("HotReloadStateMigrated", "hotReload", true)]
    [DataRow("WindowOpened", "windowOpened", true)]
    [DataRow("WindowClosed", "windowClosed", true)]
    [DataRow("ComponentRendered", "rendered", false)]
    public void Translate_KnownEvents(string name, string kind, bool log)
    {
        var record = ReactorEvents.Translate(name, EventLevel.Informational, ["hr"], [unchecked((int)0x80004005)])!;
        Assert.AreEqual(kind, record.Kind);
        Assert.AreEqual(log, record.Log);
        if (name == "HResultFailed")
        {
            Assert.AreEqual("0x80004005", record.Fields.Single(field => field.Name == "hresult").Value);
        }
    }

    [TestMethod]
    public void Translate_IgnoresQuietEvents_AndKeepsUnknownWarnings()
    {
        Assert.IsNull(ReactorEvents.Translate("ReconcileStart", EventLevel.Informational, null, null));
        var other = ReactorEvents.Translate("ThemeApplyFailed", EventLevel.Warning, ["targetType"], ["Button"])!;
        Assert.AreEqual("other", other.Kind);
        Assert.IsTrue(other.Log);
    }

    [TestMethod]
    public void ToJson_PassesEventTextOnAsReactorWroteIt()
    {
        var warning = new ReactorEventRecord("warning", "warning", "Warning", true,
            [("message", "could not connect: authToken=abc123"), ("category", "Network")]);
        var json = JsonDocument.Parse(ReactorEvents.ToJson(warning, 1, DateTime.UtcNow)).RootElement;
        Assert.AreEqual("could not connect: authToken=abc123", json.GetProperty("message").GetString());
        Assert.AreEqual("Network", json.GetProperty("category").GetString());

        var other = ReactorEvents.Translate("LoginFailed", EventLevel.Warning, ["user", "authToken"], ["ada", "abc123"])!;
        var detail = JsonDocument.Parse(ReactorEvents.ToJson(other, 2, DateTime.UtcNow)).RootElement.GetProperty("detail").GetString();
        Assert.AreEqual("user=ada; authToken=abc123", detail);
    }

    [TestMethod]
    public void ToJson_BoundsLongText()
    {
        var record = new ReactorEventRecord("warning", "warning", "Warning", true, [("message", new string('x', 5000))]);
        var json = JsonDocument.Parse(ReactorEvents.ToJson(record, 1, DateTime.UtcNow)).RootElement;
        Assert.AreEqual(ReactorEvents.MaximumFieldLength, json.GetProperty("message").GetString()!.Length);
    }

    [TestMethod]
    public void Publish_KeepsOnlyLogEntries_UpToCapacity()
    {
        ReactorEvents.Publish(new ReactorEventRecord("state", "verbose", "StateChange", false, []));
        for (var i = 0; i < ReactorEvents.Capacity + 3; i++)
        {
            ReactorEvents.Publish(new ReactorEventRecord("warning", "warning", "Warning", true, [("message", "w" + i)]));
        }
        var (entries, dropped) = ReactorEvents.Snapshot();
        Assert.AreEqual(ReactorEvents.Capacity, entries.Count);
        Assert.AreEqual(3, dropped);
        Assert.Contains("w" + (ReactorEvents.Capacity + 2), entries[^1]);
    }

    [TestMethod]
    public void Listener_ObservesTheReactorEventSource()
    {
        ReactorEvents.Start();
        Assert.IsNull(TestReactorEventSource.Log.ConstructionException);
        Assert.IsTrue(TestReactorEventSource.Log.IsEnabled(EventLevel.Warning, (EventKeywords)0x20), "the listener enables Reactor's error keyword");
        TestReactorEventSource.Log.Warning("Theme", "Resolve", "Brush key missing");
        var (entries, _) = ReactorEvents.Snapshot();
        Assert.IsTrue(entries.Any(entry => entry.Contains("Brush key missing", StringComparison.Ordinal)), string.Join("\n", entries));
    }

    [TestMethod]
    public void HotReload_IsReportedAsALogEntry()
    {
        var before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        ReactorEvents.UpdateApplication([typeof(string)]);
        var (entries, _) = ReactorEvents.Snapshot();
        Assert.Contains("\"metadataUpdate\"", entries.Single());
        Assert.IsTrue(ReactorEvents.HotReloadedAt >= before, "the time is kept, so files written before it match the running code");
    }

    [TestMethod]
    public async Task Serve_ReplaysTheLog_ThenStreams()
    {
        ReactorEvents.Publish(new ReactorEventRecord("renderError", "error", "RenderError", true, [("component", "Counter")]));
        var stream = new MemoryStream();
        var step = 0;
        await ReactorEvents.ServeAsync(stream, 0, _ =>
        {
            if (step++ == 0)
            {
                ReactorEvents.Publish(new ReactorEventRecord("windowOpened", "info", "WindowOpened", true, [("windowType", "ReactorWindow")]));
                Thread.Sleep(100);
                return "MASK 1";
            }
            return null;
        });
        var lines = Encoding.UTF8.GetString(stream.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.AreEqual(3, lines.Length, string.Join("\n", lines));
        Assert.StartsWith("EVENT {", lines[0]);
        Assert.Contains("\"replay\":true", lines[0]);
        Assert.Contains("\"kind\":\"ready\"", lines[1]);
        Assert.Contains("ReactorWindow", lines[2]);
    }

    // Reactor checks this before it does any per-render work.
    private static bool RendersAskedFor => TestReactorEventSource.Log.IsEnabled(EventLevel.Verbose, (EventKeywords)0x4000);

    private static JsonElement Written(ReactorRenderRecording recording, bool settled = true) =>
        JsonDocument.Parse(ReactorComponentOps.Json(w => recording.Write(w, settled))).RootElement;

    private static string[] Entries(JsonElement answer) => [.. answer.GetProperty("renders").EnumerateArray()
        .Select(r => $"{r.GetProperty("component").GetString()} {r.GetProperty("reason").GetString()} {r.GetProperty("count").GetInt32()}")];

    [TestMethod]
    public void RenderRecording_ListsThisThreadsRendersByComponentAndReason_ThenStopsAskingReactor()
    {
        ReactorEvents.Start();
        Assert.IsNotNull(TestReactorEventSource.Log);
        string? answer = null;
        ReactorRenderRecording.During(true, json => answer = json, (recording, finish) =>
        {
            Assert.IsTrue(RendersAskedFor);
            TestReactorEventSource.Log.ComponentRendered("Counter", 7, "state", 80);
            TestReactorEventSource.Log.ComponentRendered("Row", 8, "props", 10);
            TestReactorEventSource.Log.ComponentRendered("Row", 9, "props", 10);
            TestReactorEventSource.Log.ComponentRendered("Row", 9, "escalated", 10);
            var other = new Thread(() => TestReactorEventSource.Log.ComponentRendered("OtherWindow", 10, "state", 10));
            other.Start();
            other.Join();
            finish(ReactorComponentOps.Json(w => recording!.Write(w, settled: true)));
        });

        var written = JsonDocument.Parse(answer!).RootElement;
        Assert.AreSequenceEqual(new[] { "Counter state 1", "Row props 2", "Row escalated 1" }, Entries(written));
        Assert.IsFalse(written.TryGetProperty("rendersIncomplete", out _));
        Assert.IsFalse(RendersAskedFor, "Reactor's per-render work is off again");
        TestReactorEventSource.Log.Warning("Theme", "Resolve", "after the recording");
        Assert.Contains("after the recording", string.Join("\n", ReactorEvents.Snapshot().Entries), "the log still listens");
    }

    [TestMethod]
    public async Task RenderRecording_LeavesTheInspectorsHighlightsOn()
    {
        ReactorEvents.Start();
        var step = 0;
        await ReactorEvents.ServeAsync(new MemoryStream(), ReactorEvents.RendersMask, _ =>
        {
            if (step++ > 0)
            {
                return null;
            }
            ReactorRenderRecording.During(true, _ => { }, (_, finish) => finish("{}"));
            Assert.IsTrue(RendersAskedFor, "an inspector showing highlights still gets renders");
            return "MASK 0";
        });
    }

    [TestMethod]
    public void RenderRecording_StopsWhenTheActionFaults()
    {
        ReactorEvents.Start();
        ReactorEvents.ReleaseRenderDetail();
        Assert.ThrowsExactly<InvalidOperationException>(() => ReactorRenderRecording.During(true, _ => Assert.Fail("no answer"),
            (_, _) => throw new InvalidOperationException("Reactor refused")));
        Assert.IsFalse(RendersAskedFor, "a fault while the action starts");

        Action? later = null;
        string? answer = null;
        ReactorRenderRecording.During(true, json => answer = json, (_, finish) =>
            ReactorComponentOps.WhenIdle(work => { later = work; return true; }, () => later is null ? false : throw new InvalidOperationException("host closed"),
                10000, finish, _ => Assert.Fail("not reached")));
        Assert.IsTrue(RendersAskedFor, "still waiting for the render");
        later!();
        Assert.Contains("host closed", answer!);
        Assert.IsFalse(RendersAskedFor, "a fault in a later dispatcher turn");
    }

    [TestMethod]
    public void RenderRecording_SaysWhenRendersMayBeMissing_AndFitsTheReplyLimit()
    {
        using var unsettled = new ReactorRenderRecording();
        var answer = Written(unsettled, settled: false);
        Assert.IsEmpty(Entries(answer));
        Assert.IsTrue(answer.GetProperty("rendersIncomplete").GetBoolean());

        using var many = new ReactorRenderRecording();
        for (var i = 0; i < 2 * ReactorRenderRecording.MaximumEntries; i++)
        {
            many.Note("C" + i, "mount");
        }
        many.Note("C0", "mount");
        answer = Written(many);
        Assert.HasCount(ReactorRenderRecording.MaximumEntries, Entries(answer));
        Assert.AreEqual("C0 mount 2", Entries(answer)[0], "a listed component still counts after the list is full");
        Assert.IsTrue(answer.GetProperty("rendersIncomplete").GetBoolean());

        using var wide = new ReactorRenderRecording();
        for (var i = 0; i < ReactorRenderRecording.MaximumEntries; i++)
        {
            wide.Note(i + new string('<', 5000), "mount");
        }
        foreach (var valueLength in new[] { 0, 30_000, 58_000, 63_000 })
        {
            var json = ReactorComponentOps.Json(w =>
            {
                w.WriteString("requested", new string('x', valueLength));
                wide.Write(w, true);
            });
            Assert.IsLessThan(64 * 1024 - 256, Encoding.UTF8.GetByteCount(json), $"with a {valueLength}-character value, the answer still fits in 64 KiB");
            Assert.AreEqual(valueLength < 60_000, json.Contains("\"rendersIncomplete\":true", StringComparison.Ordinal), "a cut list says so");
        }
        ReactorEvents.ReleaseRenderDetail();
    }

    [TestMethod]
    public void HostsIdle_WaitsForAnyHostOnThisThread()
    {
        Assert.IsTrue(ReactorApi.HostsIdle([]));
        Assert.IsTrue(ReactorApi.HostsIdle([new { Host = new { IsIdle = true } }]));
        Assert.IsFalse(ReactorApi.HostsIdle([new { Host = new { IsIdle = true } }, new { HostControl = new { IsIdle = false } }]));
    }

    private sealed record FakeKeyedListDiagnostic(DateTime TimestampUtc, string? ControlContext, FakeKind Kind,
        IReadOnlyList<string> SampleKeys, int Count);
    private enum FakeKind { NullKey, DuplicateKey }

    private sealed record FakeSourceLocation(string FilePath, int LineNumber, int ColumnNumber);

    // A newer Reactor's shape: the warning also names its component and the list's C# call site.
    private sealed record FakeKeyedListDiagnosticWithSite(DateTime TimestampUtc, string? ControlContext, FakeKind Kind,
        IReadOnlyList<string> SampleKeys, int Count, string? ComponentName, FakeSourceLocation? CallSite);

    [TestMethod]
    [DoNotParallelize]
    public void KeyedLists_PollReportsWhatChangedInReactorsList_FirstTimesMarkedForTheBadge()
    {
        var at = new DateTime(2026, 10, 2, 10, 0, 0, DateTimeKind.Utc);
        var source = new List<object>
        {
            new FakeKeyedListDiagnosticWithSite(at, "ItemsRepeater", FakeKind.NullKey, ["k"], 1, "TaskList",
                new(@"C:\src\App\TaskList.cs", 42, 13)),
        };
        var published = new List<string>();
        var (originalSource, originalSink) = (ReactorEvents.KeyedLists.Source, ReactorEvents.KeyedLists.Sink);
        ReactorEvents.KeyedLists.Source = () => source;
        ReactorEvents.KeyedLists.Sink = record => published.Add(ReactorEvents.ToJson(record, published.Count + 1, at));
        try
        {
            ReactorEvents.KeyedLists.Poll();
            Assert.HasCount(1, published);
            foreach (var expected in new[] { "\"kind\":\"keyedList\"", "\"problem\":\"nullKey\"", "\"component\":\"TaskList\"",
                "\"file\":\"C:\\\\src\\\\App\\\\TaskList.cs\"", "\"line\":42", "\"column\":13", "\"first\":true" })
            {
                Assert.Contains(expected, published[0]);
            }

            ReactorEvents.KeyedLists.Poll();
            Assert.HasCount(1, published, "an unchanged list reports nothing new");

            // The same bailout fires twice more with the same keys, and another list goes wrong (an older Reactor shape).
            source[0] = ((FakeKeyedListDiagnosticWithSite)source[0]) with { Count = 3 };
            source.Add(new FakeKeyedListDiagnostic(at.AddSeconds(1), "GridView", FakeKind.DuplicateKey, ["a", "a"], 1));
            ReactorEvents.KeyedLists.Poll();
            Assert.HasCount(2, published, "firing again with the same keys is not a new report");
            Assert.Contains("\"first\":true", published[1]);
            Assert.IsFalse(published[1].Contains("\"component\"", StringComparison.Ordinal) || published[1].Contains("\"file\"", StringComparison.Ordinal),
                "nothing is made up when Reactor doesn't say");

            // The list's problem changes: more keys collide. Reported again, but not first.
            source[1] = ((FakeKeyedListDiagnostic)source[1]) with { TimestampUtc = at.AddSeconds(30), SampleKeys = ["a", "a", "b", "b"], Count = 2 };
            ReactorEvents.KeyedLists.Poll();
            Assert.HasCount(3, published);
            Assert.Contains("\"keys\":4", published[2]);
            Assert.IsFalse(published[2].Contains("\"first\"", StringComparison.Ordinal), "a list is first only once");
        }
        finally
        {
            (ReactorEvents.KeyedLists.Source, ReactorEvents.KeyedLists.Sink) = (originalSource, originalSink);
        }
    }

    [TestMethod]
    [DoNotParallelize]
    public void KeyedLists_AReactorWithoutTheListOrWithAChangingOneReportsNothingAndDoesNotThrow()
    {
        var published = new List<ReactorEventRecord>();
        var (originalSource, originalSink) = (ReactorEvents.KeyedLists.Source, ReactorEvents.KeyedLists.Sink);
        ReactorEvents.KeyedLists.Sink = published.Add;
        try
        {
            ReactorEvents.KeyedLists.Source = () => null;
            ReactorEvents.KeyedLists.Poll();
            ReactorEvents.KeyedLists.Source = () => throw new TargetInvocationException(new InvalidOperationException());
            ReactorEvents.KeyedLists.Poll();
            Assert.IsEmpty(published);
        }
        finally
        {
            (ReactorEvents.KeyedLists.Source, ReactorEvents.KeyedLists.Sink) = (originalSource, originalSink);
        }
    }

    [TestMethod]
    public void KeyedLists_AListThatKeepsFiring_IsReportedAtMostOnceMore()
    {
        // One list wrong on every render: Reactor's count grows every poll (a 2-second timer, 449 entries in 15 minutes).
        var at = new DateTime(2026, 10, 2, 8, 0, 0, DateTimeKind.Utc);
        var reports = 0;
        for (var count = 1; count <= 450; count++)
        {
            if (ReactorEvents.KeyedLists.Translate(new FakeKeyedListDiagnostic(at.AddSeconds(2 * count), "FloodList", FakeKind.DuplicateKey,
                    ["a", "c"], count)) is not null)
            {
                reports++;
            }
        }
        Assert.AreEqual(1, reports, "reported when it first goes wrong, never again while nothing changes");

        Assert.IsNotNull(ReactorEvents.KeyedLists.Translate(new FakeKeyedListDiagnostic(at, "FloodList", FakeKind.DuplicateKey, ["a", "d"], 1)),
            "different keys are a change");
        Assert.IsNull(ReactorEvents.KeyedLists.Translate(new FakeKeyedListDiagnostic(at, "FloodList", FakeKind.DuplicateKey, ["c", "a"], 500)),
            "keys seen before, in any order, are not");
        Assert.IsNull(ReactorEvents.KeyedLists.Translate(new FakeKeyedListDiagnostic(at, "FloodList", FakeKind.DuplicateKey, ["a"], 501)),
            "and neither are fewer keys");
    }

    [TestMethod]
    public void KeyedLists_ReportEachBailoutOnceAndAgainWhenItsKeysChange_WithoutTheKeys()
    {
        var at = new DateTime(2026, 10, 2, 9, 0, 0, DateTimeKind.Utc);
        var first = ReactorEvents.KeyedLists.Translate(new FakeKeyedListDiagnostic(at, "ListView", FakeKind.DuplicateKey, ["alice@example.com", "alice@example.com"], 1))!;
        Assert.AreEqual("keyedList", first.Kind);
        Assert.IsTrue(first.Log);
        var json = ReactorEvents.ToJson(first, 1, at);
        Assert.Contains("\"problem\":\"duplicateKey\"", json);
        Assert.Contains("\"keys\":2", json);
        Assert.IsFalse(json.Contains("alice", StringComparison.Ordinal), "keys are app data and are not reported");
        Assert.IsNull(ReactorEvents.KeyedLists.Translate(new FakeKeyedListDiagnostic(at, "ListView", FakeKind.DuplicateKey, ["alice@example.com", "alice@example.com"], 5)),
            "the same bailout is reported once, however often it fires");
        Assert.IsNotNull(ReactorEvents.KeyedLists.Translate(new FakeKeyedListDiagnostic(at, "ListView", FakeKind.DuplicateKey, ["x", "y", "x"], 1)),
            "and again when more keys are affected");
    }

    [TestMethod]
    public void KeyedLists_CountTheKeysReactorLeftOutOfItsSample()
    {
        var at = new DateTime(2026, 10, 2, 10, 0, 0, DateTimeKind.Utc);
        var record = ReactorEvents.KeyedLists.Translate(new FakeKeyedListDiagnostic(at, "BigList", FakeKind.DuplicateKey,
            ["k1", "k2", "k3", "k4", "k5", "k6", "k7", "k8", "…and 12 more"], 1))!;
        Assert.Contains("\"keys\":20", ReactorEvents.ToJson(record, 1, at));
        Assert.AreEqual(3, ReactorEvents.KeyedLists.KeyCount(["a", "b", "c"]), "CONTROL: a whole sample is counted as is");
    }

    [TestMethod]
    public async Task RenderCounts_CountOnlyWhileTheInspectorAsks_AndStartOverEachTime()
    {
        ReactorEvents.Start();
        var stream = new MemoryStream();
        var step = 0;
        await ReactorEvents.ServeAsync(stream, 0, _ =>
        {
            switch (step++)
            {
                case 0:
                    TestReactorEventSource.Log.ComponentRendered("Counter", 7, "mount", 120);
                    return "MASK 2";
                case 1:
                    Assert.IsTrue(TestReactorEventSource.Log.IsEnabled(EventLevel.Verbose, (EventKeywords)0x4000), "counting asks Reactor for renders");
                    TestReactorEventSource.Log.ComponentRendered("Counter", 7, "state", 80);
                    TestReactorEventSource.Log.ComponentRendered("Counter", 7, "props", 40);
                    var (count, recent) = ReactorRenderCounts.Read(7);
                    Assert.AreEqual(2, count, "the render before counting started is not counted");
                    Assert.AreSequenceEqual(new[] { "props", "state" }, recent.Select(r => r.Reason).ToArray(), "newest first");
                    Assert.AreEqual(40, recent[0].ElapsedMicroseconds);
                    return "MASK 0";
                default:
                    Assert.IsFalse(ReactorRenderCounts.Counting);
                    return null;
            }
        });
        Assert.AreEqual(0, ReactorRenderCounts.Tracked, "the counts are dropped when counting stops");
        Assert.DoesNotContain("ComponentRendered", Encoding.UTF8.GetString(stream.ToArray()), "counting alone sends no highlights");
    }

    [TestMethod]
    public void RenderCounts_KeepTheLastRenders_AndEveryMountedComponent()
    {
        ReactorRenderCounts.SetCounting(true);
        try
        {
            for (var i = 0; i < 10; i++)
            {
                ReactorRenderCounts.Note(1, "r" + i, i);
            }
            var (count, recent) = ReactorRenderCounts.Read(1);
            Assert.AreEqual(10, count);
            Assert.AreSequenceEqual(Enumerable.Range(2, ReactorRenderCounts.HistoryLength).Reverse().Select(i => "r" + i).ToArray(),
                recent.Select(r => r.Reason).ToArray(), "the last renders, newest first");

            const int components = 2100;
            for (var id = 2; id <= components; id++)
            {
                ReactorRenderCounts.Note(id, "parent", 1);
            }
            Assert.AreEqual(components, ReactorRenderCounts.Tracked);
            Assert.AreEqual(1, ReactorRenderCounts.Read(2).Count, "a mounted component that rendered long ago keeps its count");
            Assert.AreEqual(10, ReactorRenderCounts.Read(1).Count);

            ReactorRenderCounts.Prune(id => id == 1);
            Assert.AreEqual(1, ReactorRenderCounts.Tracked, "unmounted components are forgotten");
        }
        finally
        {
            ReactorRenderCounts.SetCounting(false);
        }
    }

    [TestMethod]
    public void RenderCounts_AnswerForTheComponentDescribedAtTheControl_AWrapperByItsIdARootByItsContent()
    {
        // A host control holds the root's content, which is also the first child's wrapper; a second child elsewhere.
        object host = new(), content = new(), other = new();
        var controls = new Dictionary<long, object> { [1] = content, [2] = content, [3] = other };
        var wrappers = new Dictionary<object, long> { [content] = 2, [other] = 3 };
        var parents = new Dictionary<object, object> { [content] = host, [other] = content };
        var reactor = new ReactorRenderCounts.Lookup(controls.GetValueOrDefault, c => wrappers.GetValueOrDefault(c), parents.GetValueOrDefault,
            c => c, _ => false);
        string Answer(object control, bool isRoot, ReactorRenderCounts.Lookup? lookup) =>
            ReactorComponentOps.Json(w => ReactorRenderCounts.Write(w, control, isRoot, lookup));

        Assert.Contains("\"state\":\"unsupported\"", Answer(content, false, null), "a Reactor without ComponentRendered");
        Assert.Contains("\"state\":\"off\"", Answer(content, false, reactor), "nothing counts while the inspector is closed");
        ReactorRenderCounts.SetCounting(true);
        try
        {
            ReactorRenderCounts.Note(1, "state", 300);
            Assert.AreEqual(0, ReactorRenderCounts.Read(ReactorRenderCounts.IdOf(content, false, reactor)).Count,
                "a memoized child that skipped does not take its root's renders");
            Assert.AreEqual(1, ReactorRenderCounts.IdOf(host, true, reactor), "the root, selected at its host control");
            Assert.AreEqual(1, ReactorRenderCounts.IdOf(content, true, reactor), "and at its content");
            ReactorRenderCounts.Note(2, "parent", 100);
            ReactorRenderCounts.Note(2, "parent", 50);
            Assert.AreEqual(2, ReactorRenderCounts.IdOf(content, false, reactor), "the child that shares the root's control");
            Assert.AreEqual(1, ReactorRenderCounts.IdOf(host, true, reactor), "the root still");
            Assert.AreEqual(0, ReactorRenderCounts.Read(ReactorRenderCounts.IdOf(other, false, reactor)).Count,
                "a component that did not render since counting started");

            var json = JsonDocument.Parse(Answer(content, false, reactor)).RootElement;
            Assert.AreEqual("ok", json.GetProperty("state").GetString());
            Assert.AreEqual(2, json.GetProperty("count").GetInt32());
            Assert.AreEqual("parent", json.GetProperty("recent")[0].GetProperty("reason").GetString());
            Assert.AreEqual(50, json.GetProperty("recent")[0].GetProperty("elapsedUs").GetInt32());
        }
        finally
        {
            ReactorRenderCounts.SetCounting(false);
        }
    }
    [TestMethod]
    public void RenderCounts_ARootDoesNotTakeANestedHostsRootsRenders_AndMatchesAnotherWrapperOfItsControl()
    {
        // outer content -> inner host -> inner content; only the inner root renders after the inspector opens.
        object outerContent = new(), innerHost = new(), innerContent = new(), innerHostAgain = new();
        var controls = new Dictionary<long, object> { [5] = innerContent };
        var parents = new Dictionary<object, object> { [innerContent] = innerHost, [innerHost] = outerContent };
        // innerHostAgain is a second managed wrapper of the inner host control.
        var reactor = new ReactorRenderCounts.Lookup(controls.GetValueOrDefault, _ => 0, parents.GetValueOrDefault,
            c => ReferenceEquals(c, innerHostAgain) ? innerHost : c, c => ReferenceEquals(c, innerHost));
        ReactorRenderCounts.SetCounting(true);
        try
        {
            ReactorRenderCounts.Note(5, "state", 10);
            Assert.AreEqual(0, ReactorRenderCounts.IdOf(outerContent, true, reactor), "the outer root has not rendered");
            Assert.AreEqual(5, ReactorRenderCounts.IdOf(innerHost, true, reactor), "the inner root, at its own host");
            Assert.AreEqual(5, ReactorRenderCounts.IdOf(innerHostAgain, true, reactor), "through another wrapper of that host");
        }
        finally
        {
            ReactorRenderCounts.SetCounting(false);
        }
    }

    [EventSource(Name = "Microsoft-UI-Reactor")]
    private sealed class TestReactorEventSource : EventSource
    {
        public static readonly TestReactorEventSource Log = new();

        public static class Keywords
        {
            public const EventKeywords Errors = (EventKeywords)0x20;
            public const EventKeywords Render = (EventKeywords)0x2;
            public const EventKeywords RenderDetail = (EventKeywords)0x4000;
        }

        [Event(39, Level = EventLevel.Warning, Keywords = Keywords.Errors)]
        public void Warning(string category, string operation, string message) => WriteEvent(39, category, operation, message);

        [Event(40, Level = EventLevel.Verbose, Keywords = Keywords.Render | Keywords.RenderDetail)]
        public void ComponentRendered(string componentName, long componentId, string reason, long elapsedMicroseconds) =>
            WriteEvent(40, componentName, componentId, reason, elapsedMicroseconds);
    }
}

// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using WinApp.Cli.Commands;
using WinApp.Cli.ExecutionTargets.GuestAgent;
using WinApp.Cli.ExecutionTargets.Orchestration;
using WinApp.Cli.Services.DevTools.Comments;

namespace WinApp.Cli.Tests;

[TestClass]
[DoNotParallelize]
public class CommentSourceMarkerTests
{
    private const string Markup = "<Button x:Name=\"SaveButton\" Content=\"Save\"/>";
    private DirectoryInfo root = null!;

    [TestInitialize]
    public void Initialize()
    {
        root = Directory.CreateTempSubdirectory("winapp-source-markers-");
        WriteSource(Markup);
    }

    [TestCleanup]
    public void Cleanup() => root.Delete(recursive: true);

    [TestMethod]
    public void Push_OfflineDeclarationGetsCurrentAnchorOnEveryRefresh_WithoutSavingIt()
    {
        var store = new CommentStore();
        var comment = OfflineComment();
        var path = store.GetStorePath(root);
        store.Add(path, comment);
        var before = File.ReadAllBytes(path);
        var revision = ((ICommentStore)store).GetRevision(comment);
        var warnings = new RecordingLogger();
        var pusher = new CommentPusher(store, warnings);
        for (var refresh = 0; refresh < 2; refresh++)
        {
            var liveAnchor = $"source-qualified-live-anchor-{refresh}";
            using var agent = Agent(markerAnchor: liveAnchor);
            Assert.AreEqual((1, 1), pusher.Push((uint)agent.Pid, root.FullName));
            using var request = JsonDocument.Parse(agent.ReceivedRequests.Last());
            var pushed = request.RootElement.GetProperty("params").GetProperty("comments")[0];
            Assert.AreEqual(liveAnchor, pushed.GetProperty("anchor").GetString());
            Assert.AreEqual(revision ?? "", pushed.GetProperty("revision").GetString());
            Assert.AreEqual("offline", pushed.GetProperty("id").GetString());
        }
        Assert.IsEmpty(warnings.Messages);
        Assert.AreSequenceEqual(before, File.ReadAllBytes(path));
        Assert.IsNull(store.Load(path).Comments.Single().Anchor.ElementPath);
    }

    [TestMethod]
    [DataRow("changed declaration", "captured source declaration")]
    [DataRow("changed scope", "captured source declaration")]
    [DataRow("missing source", "captured source declaration")]
    [DataRow("invalid source", "remains unplaced")]
    [DataRow("duplicate declaration", "captured source declaration")]
    [DataRow("template", "template declaration")]
    [DataRow("weak", null)]
    [DataRow("no evidence", null)]
    [DataRow("wrong project", null)]
    [DataRow("absolute authored path", "captured source declaration")]
    [DataRow("escaping authored path", "captured source declaration")]
    [DataRow("wrong file", "unique, current source match")]
    [DataRow("duplicate live name", "does not identify one live element")]
    [DataRow("no live name", "does not identify one live element")]
    [DataRow("capped search", "live search is incomplete")]
    [DataRow("incomplete classification", "live search is incomplete")]
    [DataRow("stale build", "unique, current source match")]
    [DataRow("no live source", "unique, current source match")]
    [DataRow("likely source", "unique, current source match")]
    [DataRow("nonunique anchor", "unique, current source match")]
    [DataRow("no anchor", "unique, current source match")]
    [DataRow("wrong live project", "unique, current source match")]
    [DataRow("still loading", "live search is incomplete")]
    public void Push_UnsafeSourceMappingLeavesMarkerAbsentAndExplainsWhy(string failure, string? reason)
    {
        var comment = OfflineComment();
        switch (failure)
        {
            case "changed declaration": WriteSource(Markup.Replace("Save\"", "Changed\"", StringComparison.Ordinal)); break;
            case "changed scope": WriteSource("<Grid>" + Markup + "</Grid>"); break;
            case "missing source": File.Delete(Path.Combine(root.FullName, "MainWindow.xaml")); break;
            case "invalid source": WriteSource("<Invalid"); break;
            case "duplicate declaration": WriteSource(Markup + Markup); break;
            case "template": comment.Anchor.Authored!.Templated = true; break;
            case "weak": comment.Anchor.Weak = true; break;
            case "no evidence": comment.Anchor.Authored = null; break;
            case "wrong project": comment.Anchor.Authored!.ProjectRoot = root.CreateSubdirectory("other").FullName; break;
            case "absolute authored path": comment.Anchor.Authored!.SourceFile = Path.Combine(root.FullName, "MainWindow.xaml"); break;
            case "escaping authored path": comment.Anchor.Authored!.SourceFile = @"..\MainWindow.xaml"; break;
            case "wrong file": File.Copy(Path.Combine(root.FullName, "MainWindow.xaml"), Path.Combine(root.FullName, "Other.xaml")); break;
            case "wrong live project":
                var other = root.CreateSubdirectory("other");
                File.Copy(Path.Combine(root.FullName, "MainWindow.xaml"), Path.Combine(other.FullName, "MainWindow.xaml"));
                break;
        }
        var store = new CommentStore();
        var path = store.GetStorePath(root);
        store.Add(path, comment);
        var before = File.ReadAllBytes(path);
        var warnings = new RecordingLogger();
        using var agent = Agent(failure);
        Assert.AreEqual((1, 0), new CommentPusher(store, warnings).Push((uint)agent.Pid, root.FullName, root.FullName));
        Assert.HasCount(reason is null ? 0 : 1, warnings.Messages);
        if (reason is not null)
        {
            Assert.Contains(reason, warnings.Messages[0]);
        }
        using var request = JsonDocument.Parse(agent.ReceivedRequests.Last());
        Assert.AreEqual("", request.RootElement.GetProperty("params").GetProperty("comments")[0].GetProperty("anchor").GetString());
        Assert.AreSequenceEqual(before, File.ReadAllBytes(path));
    }

    [TestMethod]
    public void Push_PlainNotesStayUnplacedWithoutWarningsOrLiveSearch()
    {
        var store = new CommentStore();
        var path = store.GetStorePath(root);
        store.Add(path, new Comment { Id = "general", Text = "General note", ProjectRoot = root.FullName });
        store.Add(path, new Comment
        {
            Id = "line", Text = "Line note", ProjectRoot = root.FullName,
            Anchor = new() { SourceFile = "MainWindow.xaml", Line = 2 },
        });
        var before = File.ReadAllBytes(path);
        var warnings = new RecordingLogger();
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("Internal.setComments", """{"total":2,"placed":0}""");
        for (var refresh = 0; refresh < 2; refresh++)
        {
            Assert.AreEqual((2, 0), new CommentPusher(store, warnings).Push((uint)agent.Pid, root.FullName, root.FullName));
        }
        Assert.IsEmpty(warnings.Messages);
        Assert.AreSequenceEqual(new List<string> { "Internal.setComments", "Internal.setComments" }, agent.Received);
        Assert.AreSequenceEqual(before, File.ReadAllBytes(path));
    }

    [TestMethod]
    [DataRow("incomplete-source-census")]
    [DataRow("unclassified-ancestor")]
    [DataRow("unclassified-peer")]
    public void Push_WaitsForSourceCensusBeforePlacingWithoutSaving(string loadingReason)
    {
        var store = new CommentStore();
        var path = store.GetStorePath(root);
        store.Add(path, OfflineComment());
        var before = File.ReadAllBytes(path);
        var warnings = new RecordingLogger();
        using var agent = Agent(loadingCaptures: 2, loadingReason: loadingReason);
        Assert.AreEqual((1, 1), new CommentPusher(store, warnings).Push((uint)agent.Pid, root.FullName, root.FullName));
        Assert.AreEqual(3, agent.Received.Count(method => method == "Internal.elementAnchor"));
        Assert.IsEmpty(warnings.Messages);
        Assert.AreSequenceEqual(before, File.ReadAllBytes(path));
    }

    [TestMethod]
    public void Push_KeepsWaitingPastFiveSecondsWhileTheAppReadsMoreElements()
    {
        var store = new CommentStore();
        store.Add(store.GetStorePath(root), OfflineComment());
        var warnings = new RecordingLogger();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        bool Loading() => clock.Elapsed < TimeSpan.FromSeconds(6);
        using var agent = new FakeDevToolsProtocolAgent();
        for (var second = 1; second <= 6; second++)
        {
            var until = TimeSpan.FromSeconds(second);
            // The app adds a page after the first second, so more elements are unread than before.
            var total = second == 1 ? 200 : 900;
            agent.Answer("VisualTree.getAppAuthored",
                $$"""{"appAuthored":[],"truncated":true,"classifiedNodes":{{second * 100}},"censusNodes":{{total}}}""", _ => clock.Elapsed < until);
        }
        Agent(loadingWhile: Loading, agent: agent);
        Assert.AreEqual((1, 1), new CommentPusher(store, warnings).Push((uint)agent.Pid, root.FullName, root.FullName));
        Assert.IsEmpty(warnings.Messages);
    }

    [TestMethod]
    public void Push_StopsWaitingWhenTheAppExitsWhileLoading()
    {
        var store = new CommentStore();
        store.Add(store.GetStorePath(root), OfflineComment());
        var warnings = new RecordingLogger();
        using var agent = new FakeDevToolsProtocolAgent()
            .Error("VisualTree.getAppAuthored", -32603, "no-response", "The app closed.");
        Agent("still loading", agent: agent);
        Assert.AreEqual((1, 0), new CommentPusher(store, warnings).Push((uint)agent.Pid, root.FullName, root.FullName));
        Assert.AreEqual(1, agent.Received.Count(method => method == "VisualTree.getAppAuthored"));
        Assert.Contains("The app closed.", warnings.Messages.Single());
    }

    [TestMethod]
    public void ResolveSourceAnchors_SharesLoadingDeadlineAcrossComments()
    {
        var first = OfflineComment();
        var second = OfflineComment();
        second.Id = "second";
        var document = new CommentStoreDocument { Comments = [first, second] };
        var comments = CommentPusher.ToTapComments(document);
        var warnings = new List<string>();
        using var agent = Agent("still loading");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        CommentPusher.ResolveSourceAnchors(document, comments, (uint)agent.Pid, root.FullName, warnings.Add);
        Assert.IsLessThan(TimeSpan.FromSeconds(8), clock.Elapsed, "The five-second wait must not restart per comment.");
        Assert.HasCount(2, warnings);
        Assert.IsTrue(warnings.All(message => message.Contains("live search is incomplete", StringComparison.Ordinal)));
        Assert.IsTrue(comments.All(comment => string.IsNullOrEmpty(comment.Anchor)));
    }

    [TestMethod]
    public async Task Push_CancelsDuringLoadingWithoutSaving()
    {
        var store = new CommentStore();
        var path = store.GetStorePath(root);
        store.Add(path, OfflineComment());
        var before = File.ReadAllBytes(path);
        using var agent = Agent("still loading");
        using var stop = new CancellationTokenSource();
        var pushing = Task.Run(() => new CommentPusher(store).Push((uint)agent.Pid, root.FullName, root.FullName, stop.Token));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!agent.Received.Contains("Internal.elementAnchor"))
        {
            await Task.Delay(10, timeout.Token);
        }
        await stop.CancelAsync();
        Assert.IsNull(await pushing.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.IsFalse(agent.Received.Contains("Internal.setComments"));
        Assert.AreSequenceEqual(before, File.ReadAllBytes(path));
    }

    [TestMethod]
    public void Push_ExistingLiveAnchorIsNeverReplacedBySourceResolution()
    {
        var comment = OfflineComment();
        comment.Anchor.ElementPath = "original-live-anchor";
        WriteSource("<Grid/>");
        var store = new CommentStore();
        store.Add(store.GetStorePath(root), comment);
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("Internal.setComments", """{"total":1,"placed":0}""");
        Assert.AreEqual((1, 0), new CommentPusher(store).Push((uint)agent.Pid, root.FullName, root.FullName));
        Assert.AreSequenceEqual(new List<string> { "Internal.setComments" }, agent.Received);
        using var request = JsonDocument.Parse(agent.ReceivedRequests.Single());
        Assert.AreEqual("original-live-anchor", request.RootElement.GetProperty("params").GetProperty("comments")[0].GetProperty("anchor").GetString());
    }

    [TestMethod]
    [DataRow(null, false)]
    [DataRow(null, true)]
    [DataRow("stale build", false)]
    [DataRow("stale build", true)]
    [DataRow("duplicate live name", false)]
    [DataRow("duplicate live name", true)]
    public async Task GuestHostSnapshot_ResolvesAgainstGuestSources_WithoutChangingHostIdentity(string? failure, bool absoluteHostPath)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var pair = DuplexStreamPair.Create();
        using var host = pair.Client;
        using var guest = pair.Server;
        var comment = OfflineComment();
        comment.ProjectRoot = @"C:\host\project";
        comment.Anchor.Authored!.ProjectRoot = comment.ProjectRoot;
        if (absoluteHostPath)
        {
            comment.Anchor.SourceFile = Path.Combine(comment.ProjectRoot, "MainWindow.xaml");
        }
        var before = JsonSerializer.Serialize(comment, CommentsJsonContext.Default.Comment);
        var pushed = Channel.CreateUnbounded<string>();
        using var agent = Agent(failure, onPush: pushed.Writer.TryWrite);
        var session = new GuestCommentSession("binding", "sandbox", "epoch",
            new(agent.Pid, DateTime.UtcNow.Ticks));
        var endpoint = new GuestCommentEndpoint(session);
        var warnings = new List<string>();
        var serving = endpoint.RunAsync(guest, guest, warnings.Add, timeout.Token, isAppAlive: () => true);
        _ = await GuestCommentFrames.ReadAsync(host, timeout.Token);
        for (var generation = 7; generation < 10; generation++)
        {
            await GuestCommentFrames.WriteAsync(host,
                new GuestCommentReply(GuestCommentReply.RefreshOperationId, Comments: [comment],
                    GuestSourceRoot: root.FullName, Generation: generation),
                GuestCommentsJsonContext.Default.GuestCommentReply, timeout.Token);
            var wire = await pushed.Reader.ReadAsync(timeout.Token);
            using var request = JsonDocument.Parse(wire);
            var parameters = request.RootElement.GetProperty("params");
            Assert.AreEqual(failure is null ? "source-qualified-live-anchor" : "",
                parameters.GetProperty("comments")[0].GetProperty("anchor").GetString());
            Assert.AreEqual(CommentStore.Revision(comment), parameters.GetProperty("comments")[0].GetProperty("revision").GetString());
            Assert.AreEqual(generation, parameters.GetProperty("generation").GetInt64());
        }
        Assert.AreEqual(before, JsonSerializer.Serialize(comment, CommentsJsonContext.Default.Comment));
        await timeout.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => serving);
        Assert.HasCount(failure is null ? 0 : 1, warnings);
    }

    private Comment OfflineComment()
    {
        var comment = new Comment
        {
            Id = "offline", Text = "Review this", ProjectRoot = root.FullName,
            Anchor = new() { SourceFile = "MainWindow.xaml", Identity = new() { Name = "SaveButton" } },
        };
        DevToolsCommentsAddCommand.CaptureNamedDeclaration(comment, root.FullName);
        Assert.IsNotNull(comment.Anchor.Authored);
        return comment;
    }

    private void WriteSource(string markup) => File.WriteAllText(Path.Combine(root.FullName, "MainWindow.xaml"),
        "<Page xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
        "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">\n" + markup + "\n</Page>");

    private FakeDevToolsProtocolAgent Agent(string? failure = null, Func<string, bool>? onPush = null,
        string markerAnchor = "source-qualified-live-anchor", int loadingCaptures = 0,
        string loadingReason = "incomplete-source-census", Func<bool>? loadingWhile = null, FakeDevToolsProtocolAgent? agent = null)
    {
        var loading = failure == "still loading" ? int.MaxValue : loadingCaptures;
        loadingWhile ??= () => loading-- > 0;
        var matches = failure == "no live name" ? "[]" : failure == "duplicate live name"
            ? """[{"handle":"2","name":"SaveButton","type":"Button"},{"handle":"3","name":"SaveButton","type":"Button"}]"""
            : """[{"handle":"2","name":"SaveButton","type":"Button"}]""";
        return (agent ?? new FakeDevToolsProtocolAgent())
            .Answer("Internal.sourceRoot", JsonSerializer.Serialize(new
            {
                sourceRoot = failure == "wrong live project" ? Path.Combine(root.FullName, "other") : root.FullName,
            }))
            .Answer("VisualTree.find", $$"""{"matches":{{matches}},"truncated":{{(failure == "capped search" ? "true" : "false")}},"classificationTruncated":{{(failure == "incomplete classification" ? "true" : "false")}}}""")
            .Answer("VisualTree.enumerate", """[{"handle":"2","name":"SaveButton","type":"Button","children":[]}]""")
            .Answer("Property.get", """{"props":[]}""")
            .Answer("Source.get", JsonSerializer.Serialize(new
            {
                fileName = failure == "wrong file" ? "ms-appx:///Other.xaml" : "ms-appx:///MainWindow.xaml",
                lineNumber = 2, columnNumber = 1,
                authoredFileName = failure == "wrong file" ? "Other.xaml" : "MainWindow.xaml",
                authoredLineNumber = 2, authoredColumnNumber = 1,
                authoredState = failure == "stale build" ? "stale" : failure == "no live source" ? "unavailable" :
                    failure == "likely source" ? "likely" : "available",
                coordinateProvenance = failure == "likely source" ? "likely-source-line" : "disk-matched-unique-declaration",
                sourceEvidence = "Compiler proof", xaml = Markup,
            }))
            .Answer("Internal.elementAnchor", JsonSerializer.Serialize(new
            {
                anchor = markerAnchor, unique = false, uniquenessReason = loadingReason,
            }), _ => loadingWhile())
            .Answer("VisualTree.getAppAuthored", $$"""{"appAuthored":[],"truncated":{{(failure == "still loading" ? "true" : "false")}},"classifiedNodes":100,"censusNodes":{{(failure == "still loading" ? 448 : 100)}}}""")
            .Answer("Internal.elementAnchor", JsonSerializer.Serialize(new
            {
                anchor = failure == "no anchor" ? "" : markerAnchor,
                unique = failure != "nonunique anchor",
            }))
            .Answer("Internal.setComments", """{"total":1,"placed":1}""", request =>
            {
                using var json = JsonDocument.Parse(request);
                var marker = json.RootElement.GetProperty("params").GetProperty("comments")[0].GetProperty("anchor");
                var placed = marker.ValueKind == JsonValueKind.String && marker.GetString() == markerAnchor;
                if (placed) { onPush?.Invoke(request); }
                return placed;
            })
            .Answer("Internal.setComments", """{"total":1,"placed":0}""", request =>
            {
                onPush?.Invoke(request);
                return true;
            });
    }

    private sealed class RecordingLogger : ILogger<CommentPusher>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }
}

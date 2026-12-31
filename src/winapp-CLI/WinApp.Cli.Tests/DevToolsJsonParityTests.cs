// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using Spectre.Console.Testing;
using WinApp.Cli.Commands;
using WinApp.Cli.Services.DevTools;

namespace WinApp.Cli.Tests;

/// <summary>
/// Drives actual commands against <see cref="FakeDevToolsProtocolAgent"/>. Human and JSON output must agree on
/// success, availability and filtering, including malformed replies and unconfirmed writes.
/// <para>
/// These run the REAL <see cref="VisualTreeTap"/> over a real named pipe, because a shape disagreement only
/// exists once a command has run against a reply.
/// </para>
/// </summary>
[TestClass]
[DoNotParallelize]
public class DevToolsJsonParityTests
{
    private static readonly string[] FooterCandidates = [@"C:\repo\App\Panels\Footer.cs", @"C:\repo\Lib\Panels\Footer.cs"];

    [TestMethod]
    public async Task Correction_Search_PreservesRemoteError()
    {
        using var agent = new FakeDevToolsProtocolAgent().Error("VisualTree.find", -32011, "no-tree", "controlled");
        var (exit, output) = await RunAsync(new DevToolsSearchCommand(), agent, ["Button", "--all", "--json"]);
        Assert.AreEqual(1, exit);
        using var doc = JsonDocument.Parse(output);
        Assert.AreEqual(-32011, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        Assert.AreEqual("no-tree", doc.RootElement.GetProperty("error").GetProperty("token").GetString());
    }

    [TestMethod]
    public async Task Correction_SlugFallback_PreservesRemoteErrorWithoutPropertyRead()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find", Find("[]"))
            .Error("VisualTree.enumerate", -32011, "no-tree", "controlled fallback");
        var (exit, output) = await RunAsync(new DevToolsGetPropertyCommand(), agent, ["button-cafebabe01", "--json"]);
        Assert.AreEqual(1, exit);
        using var doc = JsonDocument.Parse(output);
        Assert.AreEqual(-32011, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        Assert.AreEqual("no-tree", doc.RootElement.GetProperty("error").GetProperty("token").GetString());
        Assert.AreSequenceEqual(new List<string> { "VisualTree.find", "VisualTree.enumerate" }, agent.Received);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Correction_CancelledSelector_PreventsFollowingRequests(bool preCancelled)
    {
        using var cancel = new CancellationTokenSource();
        using var agent = new FakeDevToolsProtocolAgent().Answer("VisualTree.find", Find("[]"),
            _ => { cancel.Cancel(); return true; });
        if (preCancelled) { cancel.Cancel(); }
        var handler = new DevToolsSetPropertyCommand.Handler(agent.Resolver(), new TestConsole());
        try
        {
            await handler.InvokeAsync(new DevToolsSetPropertyCommand().Parse(["button-cafebabe01", "after", "-p", "Text"]), cancel.Token);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        Assert.AreSequenceEqual(preCancelled ? new List<string>() : new List<string> { "VisualTree.find" }, agent.Received);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SecretProperty_IsRefusedWithoutSuggestingAWorkaround(bool withType)
    {
        using var agent = new FakeDevToolsProtocolAgent().Answer("Property.get",
            """{"handle":"42","authoredState":"available","props":[{"name":"Password","value":"","valueType":"String","redacted":true}]}""");
        var args = withType ? new[] { "42", "Password", "x", "--type", "String", "--json" } : ["42", "Password", "x", "--json"];
        var (exit, output) = await RunAsync(new DevToolsSetPropertyCommand(), agent, args);
        Assert.AreEqual(1, exit);
        Assert.Contains("holds a secret", output);
        Assert.IsFalse(output.Contains("--type", StringComparison.Ordinal), output);
        Assert.IsFalse(agent.Received.Contains("HotReload.setProperty"), "A secret is never sent to the app.");
    }

    [TestMethod]
    [DataRow("null")]
    [DataRow("""{"name":"Text","value":123,"valueType":"String"}""")]
    [DataRow("""{"name":"Text","value":"hello"}""")]
    [DataRow("""{"name":"Text","value":"hello","valueType":"String","writeType":42}""")]
    [DataRow("""{"name":"","value":"hello","valueType":"String"}""")]
    public async Task Correction_InvalidPropertyRow_IsNotEmptySuccess(string row)
    {
        using var agent = new FakeDevToolsProtocolAgent().Answer("Property.get",
            $$"""{"handle":"42","authoredState":"available","props":[{{row}}]}""");
        var (exit, _) = await RunAsync(new DevToolsGetPropertyCommand(), agent, ["42", "--all", "--json"]);
        Assert.AreEqual(1, exit);
    }

    [TestMethod]
    public async Task Correction_CancellationAfterRead_PreventsWrite()
    {
        using var cancel = new CancellationTokenSource();
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("Property.get", """{"props":[{"name":"Text","value":"before","valueType":"String","writeType":"String"}]}""",
                _ => { cancel.Cancel(); return true; })
            .Answer("HotReload.setProperty", "null")
            .Answer("VisualTree.enumerate", Tree);
        var handler = new DevToolsSetPropertyCommand.Handler(agent.Resolver(), new TestConsole());
        try
        {
            await handler.InvokeAsync(new DevToolsSetPropertyCommand().Parse(["42", "after", "-p", "Text", "--json"]), cancel.Token);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        Assert.DoesNotContain("HotReload.setProperty", agent.Received);
        Assert.AreSequenceEqual(new List<string> { "Property.get" }, agent.Received);
    }

    [TestMethod]
    [DataRow("SolidColorBrush", "#0067C0", "#FF0067C0", true)]
    [DataRow("SolidColorBrush", "#abc", "#FFAABBCC", true)]
    [DataRow("SolidColorBrush", "#1abc", "#11AABBCC", true)]
    [DataRow("SolidColorBrush", "red", "#FFFF0000", true)]
    [DataRow("SolidColorBrush", "  Blue\t", "#FF0000FF", true)]
    [DataRow("SolidColorBrush", "AliceBlue", "#FFF0F8FF", true)]
    [DataRow("SolidColorBrush", "Transparent", "#00000000", false)]
    [DataRow("SolidColorBrush", "Blue", "#FFFF0000", false)]
    [DataRow("SolidColorBrush", "NotAColor", "#00000000", false)]
    [DataRow("SolidColorBrush", "Empty", "#00000000", false)]
    [DataRow("String", "Red", "#FFFF0000", false)]
    [DataRow("String", "foo", "Foo", false)]
    [DataRow("String", "01", "1", false)]
    [DataRow("Int64", "9007199254740993", "9007199254740992", false)]
    [DataRow("Double", "0.00001", "0.00002", false)]
    [DataRow("Boolean", "true", "True", true)]
    [DataRow("Thickness", "10", "10,10,10,10", false)]
    public async Task Correction_ReadbackMatch_IsTypeAware(string type, string requested, string observed, bool matches)
    {
        var row = JsonSerializer.Serialize(new { name = "Value", value = observed, valueType = type, writeType = type });
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("Property.get", $$"""{"props":[{{row}}]}""")
            .Answer("HotReload.setProperty", "null")
            .Answer("VisualTree.enumerate", Tree);
        var (exit, output) = await RunAsync(new DevToolsSetPropertyCommand(), agent, ["42", requested, "-p", "Value", "--json"]);
        using var doc = JsonDocument.Parse(output);
        Assert.AreEqual(matches, doc.RootElement.GetProperty("matchesRequested").GetBoolean());
        Assert.AreEqual(matches ? 0 : 1, exit);
    }

    [TestMethod]
    [DataRow("{ThemeResource AccentBrush}", false)]
    [DataRow("{ThemeResource AccentBrush}", true)]
    [DataRow("{StaticResource AccentBrush}", false)]
    [DataRow("{StaticResource AccentBrush}", true)]
    public async Task SetProperty_ResourceConversionFailure_WithType_ExplainsResourceWrite(string requested, bool json)
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("Property.get", """{"props":[{"name":"Background","value":"#FF808080","valueType":"SolidColorBrush","writeType":"SolidColorBrush"}]}""")
            .Error("HotReload.setProperty", -32000, "invalid-value",
                $"Cannot set property 'Background' to '{requested}' (type SolidColorBrush): conversion to the requested XAML type failed (0x8000FFFF)");
        var args = new List<string> { "42", "Background", requested, "--type", "SolidColorBrush" };
        if (json) { args.Add("--json"); }

        var (exit, output) = await RunAsync(new DevToolsSetPropertyCommand(), agent, args.ToArray());

        Assert.AreEqual(1, exit);
        var message = output;
        if (json)
        {
            using var document = JsonDocument.Parse(output);
            Assert.IsFalse(document.RootElement.GetProperty("ok").GetBoolean());
            var error = document.RootElement.GetProperty("error");
            Assert.AreEqual(-32000, error.GetProperty("code").GetInt32());
            Assert.AreEqual("invalid-value", error.GetProperty("token").GetString());
            message = error.GetProperty("message").GetString()!;
        }
        Assert.Contains("written as a resource only without --type", message);
        Assert.IsFalse(message.Contains("0x8000FFFF", StringComparison.Ordinal), message);
        Assert.AreSequenceEqual(new List<string> { "Property.get", "HotReload.setProperty" }, agent.Received);
    }

    [TestMethod]
    [DataRow(new[] { "42", "Background", "{ThemeResource AccentBrush}" }, "theme", "AccentBrush")]
    [DataRow(new[] { "42", "Background", " {StaticResource ResourceKey=AccentBrush} " }, "static", "AccentBrush")]
    [DataRow(new[] { "42", "Background", "AccentBrush", "--resource", "theme" }, "theme", "AccentBrush")]
    [DataRow(new[] { "42", "Background", "{ThemeResource AccentBrush}", "--resource", "theme" }, "theme", "AccentBrush")]
    [DataRow(new[] { "42", "Background", "AccentBrush", "--resource", "theme", "--force" }, "theme", "AccentBrush")]
    public async Task SetProperty_ResourceReference_SendsKeyAndReportsIt(string[] args, string kind, string key)
    {
        foreach (var json in new[] { false, true })
        {
            var reads = 0;
            using var agent = new FakeDevToolsProtocolAgent()
                .Answer("Property.get", """{"props":[{"name":"Background","value":"#FF808080","valueType":"SolidColorBrush","writeType":"SolidColorBrush"}]}""",
                    _ => Interlocked.Increment(ref reads) == 1)
                .Answer("Property.get", $$"""{"props":[{"name":"Background","value":"#FF0067C0","valueType":"SolidColorBrush","writeType":"SolidColorBrush","liveResourceKind":"{{kind}}Resource","liveResourceKey":"{{key}}"}]}""")
                .Answer("HotReload.setProperty", "null")
                .Answer("VisualTree.enumerate", Tree);

            var (exit, output) = await RunAsync(new DevToolsSetPropertyCommand(), agent, json ? [.. args, "--json"] : args);

            Assert.AreEqual(0, exit, output);
            using var request = JsonDocument.Parse(agent.ReceivedRequests.Single(line => line.Contains("HotReload.setProperty", StringComparison.Ordinal)));
            var sent = request.RootElement.GetProperty("params");
            Assert.AreEqual(key, sent.GetProperty("value").GetString());
            Assert.AreEqual(kind, sent.GetProperty("resource").GetString());
            Assert.AreEqual(string.Empty, sent.GetProperty("type").GetString());
            Assert.AreEqual(args.Contains("--force"), sent.TryGetProperty("force", out var force) && force.GetBoolean());
            if (json)
            {
                using var result = JsonDocument.Parse(output);
                Assert.IsTrue(result.RootElement.GetProperty("ok").GetBoolean());
                Assert.AreEqual(kind + "Resource", result.RootElement.GetProperty("resourceKind").GetString());
                Assert.AreEqual(key, result.RootElement.GetProperty("resourceKey").GetString());
                Assert.AreEqual("#FF0067C0", result.RootElement.GetProperty("after").GetString());
                Assert.IsTrue(result.RootElement.GetProperty("matchesRequested").GetBoolean());
            }
            else
            {
                Assert.Contains($"(from {{{(kind == "theme" ? "ThemeResource" : "StaticResource")} {key}}})", output);
            }
        }
    }

    [TestMethod]
    public async Task SetProperty_ForceWithoutResource_FailsBeforeWriting()
    {
        using var agent = new FakeDevToolsProtocolAgent().Answer("VisualTree.enumerate", Tree);

        var (exit, output) = await RunAsync(new DevToolsSetPropertyCommand(), agent,
            ["42", "Opacity", "0.5", "--force", "--json"]);

        Assert.AreEqual(1, exit, output);
        Assert.Contains("--force only applies to resource assignments", output);
        Assert.IsFalse(agent.Received.Contains("HotReload.setProperty"));
    }

    [TestMethod]
    public async Task SetProperty_Resource_WritesPropertyWithoutLiteralSyntax()
    {
        var reads = 0;
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("Property.get", """{"props":[{"name":"Style","value":"{Style}","valueType":"Style"}]}""",
                _ => Interlocked.Increment(ref reads) == 1)
            .Answer("Property.get", """{"props":[{"name":"Style","value":"{Style}","valueType":"Style","liveResourceKind":"staticResource","liveResourceKey":"AccentButtonStyle"}]}""")
            .Answer("HotReload.setProperty", "null")
            .Answer("VisualTree.enumerate", Tree);

        var (exit, output) = await RunAsync(new DevToolsSetPropertyCommand(), agent,
            ["42", "Style", "AccentButtonStyle", "--resource", "static", "--json"]);

        Assert.AreEqual(0, exit, output);
        using var result = JsonDocument.Parse(output);
        Assert.IsTrue(result.RootElement.GetProperty("ok").GetBoolean());
        Assert.AreEqual("AccentButtonStyle", result.RootElement.GetProperty("resourceKey").GetString());
        Assert.IsTrue(result.RootElement.GetProperty("matchesRequested").GetBoolean());
    }

    [TestMethod]
    [DataRow("1", null, null)]
    [DataRow("0.75", null, null)]
    [DataRow("0.5", "staticResource", "OtherOpacity")]
    [DataRow("0.5", "themeResource", "HalfOpacity")]
    public async Task SetProperty_ResourceReplacedBeforeReadback_ReportsUnconfirmed(
        string after, string? resourceKind, string? resourceKey)
    {
        foreach (var json in new[] { false, true })
        {
            var reads = 0;
            using var agent = new FakeDevToolsProtocolAgent()
                .Answer("Property.get", """{"props":[{"name":"Opacity","value":"1","valueType":"Double","writeType":"Double"}]}""",
                    _ => Interlocked.Increment(ref reads) == 1)
                .Answer("Property.get", JsonSerializer.Serialize(new
                {
                    props = new[] { new { name = "Opacity", value = after, valueType = "Double", valueSource = "Local",
                        liveResourceKind = resourceKind, liveResourceKey = resourceKey } },
                }))
                .Answer("HotReload.setProperty", "null")
                .Answer("VisualTree.enumerate", Tree);

            var args = new[] { "42", "Opacity", "HalfOpacity", "--resource", "static" };
            var (exit, output) = await RunAsync(new DevToolsSetPropertyCommand(), agent, json ? [.. args, "--json"] : args);

            Assert.AreEqual(1, exit, output);
            if (json)
            {
                using var result = JsonDocument.Parse(output);
                Assert.IsFalse(result.RootElement.GetProperty("ok").GetBoolean());
                Assert.IsFalse(result.RootElement.GetProperty("matchesRequested").GetBoolean());
                Assert.AreEqual("write-unconfirmed", result.RootElement.GetProperty("error").GetProperty("token").GetString());
            }
            else
            {
                Assert.Contains("could not be confirmed", output);
            }
        }
    }

    [TestMethod]
    public async Task SetProperty_ResourceNotFound_ReportsTokenAndMessage()
    {
        const string message = "Resource 'Missing' was not found in this element's resources, its parents' resources, or the app's resources. Background was not changed.";
        foreach (var json in new[] { false, true })
        {
            using var agent = new FakeDevToolsProtocolAgent()
                .Answer("Property.get", """{"props":[{"name":"Background","value":"#FF808080","valueType":"SolidColorBrush","writeType":"SolidColorBrush"}]}""")
                .Error("HotReload.setProperty", -32602, "resource-not-found", message);

            var (exit, output) = await RunAsync(new DevToolsSetPropertyCommand(), agent,
                json ? ["42", "Background", "{ThemeResource Missing}", "--json"] : ["42", "Background", "{ThemeResource Missing}"]);

            Assert.AreEqual(1, exit);
            Assert.Contains("was not found", output);
            if (json)
            {
                using var result = JsonDocument.Parse(output);
                Assert.AreEqual("resource-not-found", result.RootElement.GetProperty("error").GetProperty("token").GetString());
            }
        }
    }

    [TestMethod]
    [DataRow("theme", "String", "K", "can't be used together")]
    [DataRow("static", null, "{ThemeResource K}", "doesn't match")]
    [DataRow("theme", null, "two words", "needs a resource key")]
    [DataRow("theme", null, "", "needs a resource key")]
    [DataRow(null, null, "{ThemeResource Accent Brush}", "needs one resource key")]
    [DataRow(null, null, "{StaticResource Key, Foo}", "needs one resource key")]
    public async Task SetProperty_InvalidResourceArguments_FailBeforeWriting(string? resource, string? type, string value, string expected)
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("Property.get", """{"props":[{"name":"Background","value":"#FF808080","valueType":"SolidColorBrush","writeType":"SolidColorBrush"}]}""")
            .Answer("HotReload.setProperty", "null");
        var args = new List<string> { "42", "Background", value, "--json" };
        if (resource is not null) { args.AddRange(["--resource", resource]); }
        if (type is not null) { args.AddRange(["--type", type]); }

        var (exit, output) = await RunAsync(new DevToolsSetPropertyCommand(), agent, args.ToArray());

        Assert.AreEqual(1, exit);
        Assert.Contains(expected, output);
        using var result = JsonDocument.Parse(output);
        Assert.AreEqual("bad-args", result.RootElement.GetProperty("error").GetProperty("token").GetString());
        Assert.DoesNotContain("HotReload.setProperty", agent.Received);
    }

    [TestMethod]
    [DataRow("{ThemeResource AccentBrush}", "String")]
    [DataRow("{StaticResource AccentBrush}", "System.String")]
    public async Task SetProperty_ResourceLookingString_WithType_IsWrittenLiterally(string requested, string type)
    {
        foreach (var json in new[] { false, true })
        {
            var before = JsonSerializer.Serialize(new { name = "Text", value = "Before", valueType = type, writeType = type });
            var after = JsonSerializer.Serialize(new { name = "Text", value = requested, valueType = type, writeType = type });
            var reads = 0;
            using var agent = new FakeDevToolsProtocolAgent()
                .Answer("Property.get", $$"""{"props":[{{before}}]}""", _ => Interlocked.Increment(ref reads) == 1)
                .Answer("Property.get", $$"""{"props":[{{after}}]}""")
                .Answer("HotReload.setProperty", "null")
                .Answer("VisualTree.enumerate", Tree);
            var args = new List<string> { "42", "Text", requested, "--type", type };
            if (json) { args.Add("--json"); }

            var (exit, output) = await RunAsync(new DevToolsSetPropertyCommand(), agent, args.ToArray());

            Assert.AreEqual(0, exit, output);
            using var request = JsonDocument.Parse(agent.ReceivedRequests.Single(line => line.Contains("HotReload.setProperty", StringComparison.Ordinal)));
            Assert.AreEqual(requested, request.RootElement.GetProperty("params").GetProperty("value").GetString());
            if (json)
            {
                using var result = JsonDocument.Parse(output);
                Assert.IsTrue(result.RootElement.GetProperty("ok").GetBoolean());
                Assert.AreEqual(requested, result.RootElement.GetProperty("after").GetString());
            }
            else
            {
                Assert.Contains(requested, output);
            }
        }
    }

    [TestMethod]
    [DataRow("{ThemeResource K}", true)]
    [DataRow(" \t{StaticResource\tK}\r\n", true)]
    [DataRow("{ThemeResource}", false)]
    [DataRow("{ThemeResource }", false)]
    [DataRow("{ThemeResource K", false)]
    [DataRow("Text {ThemeResource K}", false)]
    [DataRow("{Binding K}", false)]
    [DataRow("#FF0067C0", false)]
    public void ResourceConversionExplanation_RequiresAWholeResourceReference(string requested, bool explained)
    {
        const string message = "conversion to the requested XAML type failed (0x8000FFFF)";
        var actual = DevToolsErrors.DescribePropertyWriteFailure(requested, message);
        Assert.AreEqual(explained, actual != message);
        Assert.AreEqual("the property setter rejected the value",
            DevToolsErrors.DescribePropertyWriteFailure(requested, "the property setter rejected the value"));
    }

    [TestMethod]
    [DataRow("Red", "#FFFF0000", false)]
    [DataRow("Blue", "#FF0000FF", false)]
    [DataRow("Transparent", "#00FFFFFF", false)]
    [DataRow("Red", "#FFFF0000", true)]
    [DataRow("Blue", "#FF0000FF", true)]
    [DataRow("Transparent", "#00FFFFFF", true)]
    public async Task SetProperty_NamedColor_MatchesHexReadback(string requested, string observed, bool changed)
    {
        foreach (var json in new[] { false, true })
        {
            string Row(string value) => JsonSerializer.Serialize(new
            {
                name = "Background",
                value,
                valueType = "Microsoft.UI.Xaml.Media.SolidColorBrush",
                writeType = "Microsoft.UI.Xaml.Media.SolidColorBrush",
                valueSource = "Style",
            });
            var before = changed ? "#FF000000" : observed;
            var reads = 0;
            using var agent = new FakeDevToolsProtocolAgent()
                .Answer("Property.get", $$"""{"props":[{{Row(before)}}]}""", _ => Interlocked.Increment(ref reads) == 1)
                .Answer("Property.get", $$"""{"props":[{{Row(observed)}}]}""")
                .Answer("HotReload.setProperty", "null")
                .Answer("VisualTree.enumerate", Tree);
            var args = new List<string> { "42", "Background", requested };
            if (json) { args.Add("--json"); }

            var (exit, output) = await RunAsync(new DevToolsSetPropertyCommand(), agent, args.ToArray());

            Assert.AreEqual(0, exit, output);
            if (json)
            {
                using var doc = JsonDocument.Parse(output);
                var result = doc.RootElement;
                Assert.IsTrue(result.GetProperty("ok").GetBoolean());
                Assert.IsTrue(result.GetProperty("matchesRequested").GetBoolean());
                Assert.AreEqual(changed, result.GetProperty("changed").GetBoolean());
                Assert.AreEqual(requested, result.GetProperty("requested").GetString());
                Assert.AreEqual(before, result.GetProperty("before").GetString());
                Assert.AreEqual(observed, result.GetProperty("after").GetString());
                Assert.IsFalse(result.TryGetProperty("error", out _));
            }
            else
            {
                Assert.Contains(changed ? "->" : $"already {observed}, unchanged.", output);
                Assert.IsFalse(output.Contains("normalized", StringComparison.Ordinal), output);
            }
        }
    }

    /// <summary>The tree the fake serves: a Grid with one named Button child.</summary>
    private const string Tree =
        """
        [{"handle":"10","name":"Root","type":"Microsoft.UI.Xaml.Controls.Grid","file":"ms-appx:///MainWindow.xaml",
          "childCount":1,"children":[
            {"handle":"42","name":"SaveButton","type":"Microsoft.UI.Xaml.Controls.Button",
             "file":"ms-appx:///MainWindow.xaml","childCount":0,"children":[]}]}]
        """;

    /// <summary>
    /// The authored reply for the same tree: <c>inspect</c> defaults to the authored view, and that view is
    /// an object envelope carrying the classifier state alongside its nodes. These tests are about verdict
    /// parity rather than classification, so the state says "instrumented and finished".
    /// </summary>
    private static string AuthoredTree(string nodes = Tree) =>
        $$"""
        {"nodes":{{nodes}},"authored":true,"sourceInstrumented":true,"classificationTruncated":false,
         "classifiedNodes":2,"censusNodes":2,"authoredNodes":2,"classifier":"allowlist"}
        """;

    private static bool IsAuthored(string request) => request.Contains("\"authored\":true", StringComparison.Ordinal);

    private static string Find(string matches, bool truncated = false) => $$"""
        {"matches":{{matches}},"query":"q","appAuthoredOnly":false,"searchedNodes":2,"censusNodes":2,"truncated":{{(truncated ? "true" : "false")}}}
        """;

    private const string SaveButtonMatch =
        """[{"handle":"42","name":"SaveButton","type":"Microsoft.UI.Xaml.Controls.Button","depth":2}]""";

    [TestMethod]
    public async Task Search_NoMatches_IsAFailureInBothShapes()
    {
        using var agent = new FakeDevToolsProtocolAgent().Answer("VisualTree.find", Find("[]"));

        var (humanExit, _) = await RunAsync(new DevToolsSearchCommand(), agent, ["__missing__"]);
        var (jsonExit, jsonOut) = await RunAsync(new DevToolsSearchCommand(), agent, ["__missing__", "--json"]);

        Assert.AreEqual(1, humanExit);
        Assert.AreEqual(humanExit, jsonExit, "--json must not disagree with the human path about the exit code.");
        using var doc = JsonDocument.Parse(jsonOut);
        Assert.IsFalse(doc.RootElement.GetProperty("ok").GetBoolean(), "ok:true with matchCount:0 is the bug.");
        Assert.AreEqual(0, doc.RootElement.GetProperty("matchCount").GetInt32());
        Assert.Contains("__missing__", doc.RootElement.GetProperty("error").GetProperty("message").GetString()!,
            "The JSON payload must say WHY, not leave the caller to infer it from an empty array.");
    }

    [TestMethod]
    public async Task Search_WithMatches_IsASuccessInBothShapes()
    {
        using var agent = new FakeDevToolsProtocolAgent().Answer("VisualTree.find", Find(SaveButtonMatch));

        var (humanExit, _) = await RunAsync(new DevToolsSearchCommand(), agent, ["Save"]);
        var (jsonExit, jsonOut) = await RunAsync(new DevToolsSearchCommand(), agent, ["Save", "--json"]);

        Assert.AreEqual(0, humanExit);
        Assert.AreEqual(0, jsonExit);
        using var doc = JsonDocument.Parse(jsonOut);
        Assert.IsTrue(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.IsFalse(doc.RootElement.TryGetProperty("error", out _), "A success carries no error.");
    }

    [TestMethod]
    public async Task Inspect_FilterWithNoMatchAboveTheDepthCutoff_SaysDeeperElementsWereNotSearched()
    {
        const string cut = """
            [{"handle":"10","name":"Root","type":"Microsoft.UI.Xaml.Controls.Grid","file":"ms-appx:///MainWindow.xaml",
              "childCount":1,"children":[
                {"handle":"42","name":"SaveButton","type":"Microsoft.UI.Xaml.Controls.Button",
                 "file":"ms-appx:///MainWindow.xaml","childCount":2,"children":[]}]}]
            """;
        using var agent = new FakeDevToolsProtocolAgent().Answer("VisualTree.enumerate", AuthoredTree(cut), IsAuthored).Answer("VisualTree.enumerate", cut);

        var (exit, output) = await RunAsync(new DevToolsInspectCommand(), agent, ["--filter", "DeepLabel", "--depth", "1"]);

        Assert.AreEqual(1, exit);
        Assert.Contains("within --depth 1; deeper elements were not searched", output);
        Assert.IsFalse(output.Contains("No elements matched.", StringComparison.Ordinal), output);
    }

    [TestMethod]
    public async Task Inspect_FilterMatchingNothing_IsAFailureInBothShapes()
    {
        using var agent = new FakeDevToolsProtocolAgent().Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree);

        var (humanExit, _) = await RunAsync(new DevToolsInspectCommand(), agent, ["--filter", "__missing__"]);
        var (jsonExit, jsonOut) = await RunAsync(new DevToolsInspectCommand(), agent, ["--filter", "__missing__", "--json"]);

        Assert.AreEqual(1, humanExit);
        Assert.AreEqual(humanExit, jsonExit, "--json returned 0 while the human path returned 1.");
        using var doc = JsonDocument.Parse(jsonOut);
        Assert.IsTrue(doc.RootElement.TryGetProperty("ok", out var okElement), $"No 'ok' in: {jsonOut}");
        Assert.IsFalse(okElement.GetBoolean());
        Assert.AreEqual(0, doc.RootElement.GetProperty("count").GetInt32());
        Assert.IsTrue(doc.RootElement.TryGetProperty("error", out _));
    }

    [TestMethod]
    public async Task GetSource_WithNoSourceRecorded_IsAFailureInBothShapes()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find", Find(SaveButtonMatch))
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Source.get", """{"handle":"42","fileName":"","lineNumber":0,"columnNumber":0,"authoredState":"noSourceInfo"}""");

        var (humanExit, humanOut) = await RunAsync(new DevToolsGetSourceCommand(), agent, ["42"]);
        var (jsonExit, jsonOut) = await RunAsync(new DevToolsGetSourceCommand(), agent, ["42", "--json"]);

        Assert.AreEqual(1, humanExit);
        Assert.AreEqual(humanExit, jsonExit, "ok:true with fileName:\"\" and exit 0 is the bug.");
        using var doc = JsonDocument.Parse(jsonOut);
        Assert.IsFalse(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.IsFalse(doc.RootElement.TryGetProperty("file", out _),
            "An empty file must not be emitted as though it were a location.");
        var error = doc.RootElement.GetProperty("error");
        Assert.AreEqual("source-unavailable", error.GetProperty("token").GetString());
        const string message = "No XAML source is recorded for this element. Framework, template or generated elements may have no app-authored declaration.";
        Assert.AreEqual(message, error.GetProperty("message").GetString());
        Assert.Contains(message, humanOut.Replace("\r", "").Replace("\n", " "));
    }

    // After a late attach no element has a source, so blaming framework XAML sends the developer the wrong way.
    [TestMethod]
    public async Task GetSource_InAnAppWithNoSourceInformation_SaysToRelaunch()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find", Find(SaveButtonMatch))
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Source.get", """{"handle":"42","fileName":"","lineNumber":0,"columnNumber":0,"authoredState":"noSourceInfo"}""")
            .Answer("VisualTree.getAppAuthored", """{"appAuthored":[],"sourceInstrumented":false}""");

        var (jsonExit, jsonOut) = await RunAsync(new DevToolsGetSourceCommand(), agent, ["42", "--json"]);

        Assert.AreEqual(1, jsonExit);
        using var doc = JsonDocument.Parse(jsonOut);
        var message = doc.RootElement.GetProperty("error").GetProperty("message").GetString()!;
        Assert.Contains("this app reports no XAML source information", message);
        Assert.Contains("winapp run --devtools on", message);
        Assert.IsFalse(message.Contains("Framework", StringComparison.Ordinal));
    }

    // A late attach to an app that hosts Reactor: Reactor recorded no C# locations either, but this element is XAML.
    [TestMethod]
    [DataRow(false, "this app reports no XAML source information")]
    [DataRow(true, "Reactor source mapping is off")]
    public async Task GetSource_AfterALateAttach_GivesTheReasonForTheElementsKind(bool reactorElement, string expected)
    {
        var nodes = reactorElement
            ? """[{"handle":"20","element":"Stack"},{"handle":"42","parent":"20","element":"Button"}]"""
            : """[{"handle":"20","element":"Stack"}]""";
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Source.get", """{"handle":"42","fileName":"","lineNumber":0,"columnNumber":0,"authoredState":"noSourceInfo"}""")
            .Answer("VisualTree.getAppAuthored", """{"appAuthored":[],"sourceInstrumented":false}""")
            .Answer("Reactor.describe", $$"""{"state":"ok","sourceMap":false,"files":[],"nodes":{{nodes}}}""");

        var (jsonExit, jsonOut) = await RunAsync(new DevToolsGetSourceCommand(), agent, ["42", "--json"]);

        Assert.AreEqual(1, jsonExit);
        using var doc = JsonDocument.Parse(jsonOut);
        Assert.Contains(expected, doc.RootElement.GetProperty("error").GetProperty("message").GetString()!);
    }

    // The app compares the call site with the file on disk; an edit since the build is said, not shown as current.
    [TestMethod]
    public async Task GetSource_ACallSiteEditedSinceTheBuild_SaysTheFileChanged()
    {
        var file = Path.Combine(Path.GetTempPath(), $"winapp-csharp-{Guid.NewGuid():N}.cs");
        File.WriteAllText(file, "// a new line\nvar b = Button(\"+1\");");
        try
        {
            using var agent = new FakeDevToolsProtocolAgent()
                .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
                .Answer("Source.get", JsonSerializer.Serialize(new
                {
                    handle = "42", kind = "csharp", fileName = file, lineNumber = 1, columnNumber = 9, onDisk = true,
                    authoredState = "stale", lineCount = 2, csharp = "// a new line",
                    reactor = new { element = "Button", handle = "42", exact = true },
                }));

            var (jsonExit, jsonOut) = await RunAsync(new DevToolsGetSourceCommand(), agent, ["42", "--json"]);
            var (exit, output) = await RunAsync(new DevToolsGetSourceCommand(), agent, ["42"]);

            Assert.AreEqual(0, jsonExit, jsonOut);
            using var doc = JsonDocument.Parse(jsonOut);
            Assert.AreEqual("stale", doc.RootElement.GetProperty("authoredState").GetString());
            Assert.Contains("changed since the app was built", doc.RootElement.GetProperty("csharpChanged").GetString()!);
            Assert.Contains("no longer holds the Button call", doc.RootElement.GetProperty("csharpChanged").GetString()!);
            Assert.AreEqual(0, exit, output);
            Assert.Contains("changed since the app was built", output);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [TestMethod]
    public async Task GetSource_ALineMappedPastTheEnd_SaysWhy()
    {
        var file = Path.Combine(Path.GetTempPath(), $"winapp-csharp-{Guid.NewGuid():N}.cs");
        File.WriteAllText(file, "var b = Button(\"+1\");");
        try
        {
            using var agent = new FakeDevToolsProtocolAgent()
                .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
                .Answer("Source.get", JsonSerializer.Serialize(new
                {
                    handle = "42", kind = "csharp", fileName = file, lineNumber = 500, columnNumber = 9, onDisk = true,
                    authoredState = "pastEnd", lineCount = 1,
                    reactor = new { element = "Button", handle = "42", exact = true },
                }));

            var (exit, output) = await RunAsync(new DevToolsGetSourceCommand(), agent, ["42", "--json"]);

            Assert.AreEqual(0, exit, output);
            using var doc = JsonDocument.Parse(output);
            var reason = doc.RootElement.GetProperty("csharpUnavailable").GetString()!;
            Assert.Contains("has 1 lines, so it has no line 500", reason);
            Assert.Contains("#line", reason);
        }
        finally
        {
            File.Delete(file);
        }
    }

    // Source generator output is compiled from obj and kept in the PDB, not written to disk.
    [TestMethod]
    public async Task GetSource_GeneratedSource_SaysHowToEmitIt()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Internal.sourceRoot", """{"sourceRoot":"C:\\repo\\App"}""")
            .Answer("Source.get", JsonSerializer.Serialize(new
            {
                handle = "42", kind = "csharp", lineNumber = 14, columnNumber = 13, onDisk = false, authoredState = "noFile",
                fileName = "obj/x64/Debug/net10.0/win-x64/Gen/Gen.GreetingGenerator/Greeting.g.cs",
                reactor = new { element = "Button", handle = "42", exact = true },
            }));

        var (exit, output) = await RunAsync(new DevToolsGetSourceCommand(), agent, ["42", "--json"]);

        Assert.AreEqual(0, exit, output);
        using var doc = JsonDocument.Parse(output);
        var reason = doc.RootElement.GetProperty("csharpUnavailable").GetString()!;
        Assert.Contains("source generator", reason);
        Assert.Contains("EmitCompilerGeneratedFiles", reason);
        Assert.IsFalse(reason.Contains("moved", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task GetSource_WithASourceRecord_IsASuccessInBothShapes()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Source.get", """{"handle":"42","fileName":"ms-appx:///MainWindow.xaml","lineNumber":90,"columnNumber":21,"authoredState":"available"}""");

        var (humanExit, _) = await RunAsync(new DevToolsGetSourceCommand(), agent, ["42"]);
        var (jsonExit, jsonOut) = await RunAsync(new DevToolsGetSourceCommand(), agent, ["42", "--json"]);

        Assert.AreEqual(0, humanExit);
        Assert.AreEqual(0, jsonExit);
        using var doc = JsonDocument.Parse(jsonOut);
        Assert.IsTrue(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.AreEqual("MainWindow.xaml", doc.RootElement.GetProperty("file").GetString());
        Assert.IsFalse(doc.RootElement.TryGetProperty("line", out _), "An unconfirmed declaration has no line.");
        Assert.AreEqual(90, doc.RootElement.GetProperty("runtime").GetProperty("line").GetInt32());
    }

    [TestMethod]
    public async Task GetSource_AReactorElementWithoutACallSite_SaysHotReloadDropsIt()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Source.get", """{"handle":"42","fileName":"","lineNumber":0,"columnNumber":0,"authoredState":"noSourceInfo"}""")
            .Answer("Reactor.describe", """
                {"state":"ok","sourceMap":true,"files":["C:\\src\\App.cs"],"nodes":[
                  {"handle":"20","element":"Stack","file":0,"line":7},
                  {"handle":"42","parent":"20","element":"TextBlock"}]}
                """);

        var (jsonExit, jsonOut) = await RunAsync(new DevToolsGetSourceCommand(), agent, ["42", "--json"]);

        Assert.AreEqual(1, jsonExit);
        using var doc = JsonDocument.Parse(jsonOut);
        Assert.Contains("Hot Reload", doc.RootElement.GetProperty("error").GetProperty("message").GetString()!);
    }

    // The CLI redacts the app's C# again, so a quote character before the password cannot hide it.
    [TestMethod]
    public async Task GetSource_RedactsAPasswordAfterAQuoteCharacter()
    {
        const string statement = "PasswordBox(c == '\"' ? \"hunter2\" : \"y\"),";
        foreach (var json in new[] { false, true })
        {
            using var agent = new FakeDevToolsProtocolAgent()
                .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
                .Answer("Source.get", JsonSerializer.Serialize(new
                {
                    handle = "42", kind = "csharp", fileName = "C:\\missing\\Panels.cs", lineNumber = 4, columnNumber = 9,
                    onDisk = false, authoredState = "available", csharp = statement,
                }));

            var (exit, output) = await RunAsync(new DevToolsGetSourceCommand(), agent, json ? ["42", "--json"] : ["42"]);

            Assert.AreEqual(0, exit, output);
            Assert.IsFalse(output.Contains("hunter2", StringComparison.Ordinal), output);
        }
    }

    [TestMethod]
    public async Task GetSource_ACSharpCallSite_UsesTheSameLocationNames()
    {
        var file = Path.Combine(Path.GetTempPath(), $"winapp-csharp-{Guid.NewGuid():N}.cs");
        File.WriteAllText(file, "var b = Button(\"+1\");");
        try
        {
            using var agent = new FakeDevToolsProtocolAgent()
                .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
                .Answer("Source.get", JsonSerializer.Serialize(new
                {
                    handle = "42", kind = "csharp", fileName = file, lineNumber = 1, columnNumber = 9, onDisk = true,
                    authoredState = "available", csharp = "var b = Button(\"+1\");",
                }));

            var (jsonExit, jsonOut) = await RunAsync(new DevToolsGetSourceCommand(), agent, ["42", "--json"]);

            Assert.AreEqual(0, jsonExit, jsonOut);
            using var doc = JsonDocument.Parse(jsonOut);
            var root = doc.RootElement;
            Assert.AreEqual("csharp", root.GetProperty("kind").GetString());
            Assert.AreEqual(file, root.GetProperty("file").GetString());
            Assert.AreEqual(file, root.GetProperty("path").GetString());
            Assert.AreEqual(1, root.GetProperty("line").GetInt32());
            Assert.AreEqual(9, root.GetProperty("column").GetInt32());
            Assert.IsFalse(root.TryGetProperty("fileName", out _), "the agent's transport names are not the CLI's");
        }
        finally
        {
            File.Delete(file);
        }
    }

    // A project-relative call site that names a file in two of the app's projects is not shown as either.
    [TestMethod]
    public async Task GetSource_AnAmbiguousCallSite_ShowsNoFileAndSaysWhy()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Internal.sourceRoot", """{"sourceRoot":"C:\\repo\\App"}""")
            .Answer("Source.get", JsonSerializer.Serialize(new
            {
                handle = "42", kind = "csharp", fileName = "Panels/Footer.cs", lineNumber = 6, columnNumber = 9, onDisk = false,
                authoredState = "ambiguous", candidates = FooterCandidates,
                reactor = new { element = "Button", handle = "42", exact = true, component = "LibPanel" },
            }));

        var (jsonExit, jsonOut) = await RunAsync(new DevToolsGetSourceCommand(), agent, ["42", "--json"]);
        var (exit, output) = await RunAsync(new DevToolsGetSourceCommand(), agent, ["42"]);

        Assert.AreEqual(0, jsonExit, jsonOut);
        using var doc = JsonDocument.Parse(jsonOut);
        var root = doc.RootElement;
        Assert.IsFalse(root.TryGetProperty("path", out _), "neither candidate is presented as the call site");
        Assert.IsFalse(root.TryGetProperty("csharp", out _));
        Assert.AreEqual("ambiguous", root.GetProperty("authoredState").GetString());
        Assert.AreEqual(2, root.GetProperty("candidates").GetArrayLength());
        Assert.Contains("cannot tell which one", root.GetProperty("csharpUnavailable").GetString()!);
        Assert.AreEqual(0, exit, output);
        Assert.Contains("<LibPanel>", output);
        Assert.Contains("cannot tell which one", output);
    }

    // After a late attach the app knows only the project-relative path; it is resolved from the project this command
    // runs in, and the line read from here is redacted too.
    [TestMethod]
    [DoNotParallelize]
    public async Task GetSource_ALateAttachReadsTheLineHere_AndRedactsAPasswordLiteral()
    {
        var folder = $"winapp-late-{Guid.NewGuid():N}";
        var project = Path.Combine(Directory.GetCurrentDirectory(), $"{folder}.csproj");
        Directory.CreateDirectory(folder);
        File.WriteAllText(project, "<Project />");
        File.WriteAllText(Path.Combine(folder, "Login.cs"), "var box = TextBox(password: \"hunter2\");");
        try
        {
            using var agent = new FakeDevToolsProtocolAgent()
                .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
                .Answer("Source.get", JsonSerializer.Serialize(new
                {
                    handle = "42", kind = "csharp", fileName = folder + "/Login.cs", lineNumber = 1, columnNumber = 11, onDisk = false,
                    authoredState = "available",
                }));

            var (exit, output) = await RunAsync(new DevToolsGetSourceCommand(), agent, ["42"]);

            Assert.AreEqual(0, exit, output);
            Assert.Contains("TextBox(password: \"<redacted>\")", output);
            Assert.IsFalse(output.Contains("hunter2", StringComparison.Ordinal), "the password literal never reaches the terminal");
        }
        finally
        {
            File.Delete(project);
            Directory.Delete(folder, recursive: true);
        }
    }

    [TestMethod]
    [DataRow(246, "MainPage.xaml:246")]
    [DataRow(248, "MainPage.xaml:246-248")]
    public async Task GetSource_MappedDeclaration_ShowsOneLocationAndKeepsRuntimeCoordinatesApart(int endLine, string location)
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Source.get", $$"""
                {"handle":"42","fileName":"ms-appx:///Views/Header.xaml","lineNumber":{{endLine}},"columnNumber":128,
                 "authoredState":"available","authoredFileName":"MainPage.xaml","authoredLineNumber":246,"authoredEndLineNumber":{{endLine}},
                 "authoredColumnNumber":25,"coordinateProvenance":"disk-matched-unique-declaration","xaml":"<TextBlock />"}
                """);
        var (humanExit, humanOut) = await RunAsync(new DevToolsGetSourceCommand(), agent, ["42"]);
        var (jsonExit, jsonOut) = await RunAsync(new DevToolsGetSourceCommand(), agent, ["42", "--json"]);
        Assert.AreEqual(0, humanExit);
        Assert.AreEqual(0, jsonExit);
        Assert.Contains(location + Environment.NewLine, humanOut);
        Assert.IsFalse(humanOut.Contains(":128", StringComparison.Ordinal), "The runtime end-of-tag position is not shown.");
        Assert.IsFalse(humanOut.Contains("hot reload", StringComparison.Ordinal), "An unchanged file needs no rebuild caveat.");
        using var document = JsonDocument.Parse(jsonOut);
        Assert.AreEqual("MainPage.xaml", document.RootElement.GetProperty("file").GetString());
        Assert.AreEqual(246, document.RootElement.GetProperty("line").GetInt32());
        Assert.AreEqual(endLine, document.RootElement.GetProperty("endLine").GetInt32());
        Assert.AreEqual(25, document.RootElement.GetProperty("column").GetInt32());
        Assert.AreEqual("disk-matched", document.RootElement.GetProperty("provenance").GetString());
        Assert.AreEqual(128, document.RootElement.GetProperty("runtime").GetProperty("column").GetInt32());
    }

    [TestMethod]
    public async Task GetSource_ChangedSourceFile_SaysSoInOneLine()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Source.get", """{"handle":"42","fileName":"ms-appx:///MainPage.xaml","lineNumber":20,"columnNumber":40,"authoredState":"stale"}""");
        var (exit, output) = await RunAsync(new DevToolsGetSourceCommand(), agent, ["42"]);
        Assert.AreEqual(0, exit);
        Assert.Contains("MainPage.xaml: Not confirmed: this declaration in MainPage.xaml may have changed since the app was built", output);
    }

    [TestMethod]
    public async Task GetSource_LikelyDeclaration_LabelsMissingEvidenceAndPreservesRawTuple()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Source.get", """
                {"handle":"42","fileName":"ms-appx:///MainPage.xaml","lineNumber":48,"columnNumber":128,
                 "authoredState":"likely","authoredFileName":"MainPage.xaml","authoredLineNumber":48,
                 "authoredColumnNumber":25,"coordinateProvenance":"likely-source-line",
                 "sourceEvidence":"Compiler line preservation is unverified.","xaml":"<TextBlock />"}
                """);
        var (humanExit, humanOut) = await RunAsync(new DevToolsGetSourceCommand(), agent, ["42"]);
        var (jsonExit, jsonOut) = await RunAsync(new DevToolsGetSourceCommand(), agent, ["42", "--json"]);
        Assert.AreEqual(0, humanExit);
        Assert.AreEqual(0, jsonExit);
        Assert.Contains("likely", humanOut);
        Assert.Contains("Compiler line preservation is unverified.", humanOut);
        Assert.Contains("MainPage.xaml:48", humanOut);
        using var document = JsonDocument.Parse(jsonOut);
        Assert.AreEqual("likely", document.RootElement.GetProperty("authoredState").GetString());
        Assert.AreEqual("likely", document.RootElement.GetProperty("provenance").GetString());
        Assert.AreEqual(128, document.RootElement.GetProperty("runtime").GetProperty("column").GetInt32());
        Assert.AreEqual(25, document.RootElement.GetProperty("column").GetInt32());
    }

    [TestMethod]
    public async Task GetSource_UnverifiedBuild_IsNotAnAvailableAuthoredDeclaration()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Source.get", """
                {"handle":"42","fileName":"ms-appx:///MainPage.xaml","lineNumber":246,"columnNumber":128,"authoredState":"unverifiedBuild"}
                """);
        var (exit, output) = await RunAsync(new DevToolsGetSourceCommand(), agent, ["42", "--json"]);
        Assert.AreEqual(0, exit, "Raw source location remains readable; no new source-command exit semantics.");
        using var document = JsonDocument.Parse(output);
        Assert.AreEqual("unverifiedBuild", document.RootElement.GetProperty("authoredState").GetString());
        Assert.IsFalse(document.RootElement.TryGetProperty("xaml", out _));
        Assert.Contains("could not confirm that MainPage.xaml matches the running build", document.RootElement.GetProperty("xamlUnavailable").GetString()!);
        Assert.Contains("Rebuild and run again (without --no-build)", document.RootElement.GetProperty("xamlUnavailable").GetString()!);
    }

    [TestMethod]
    public async Task DiagnoseBinding_Unavailable_IsAFailureInBothShapes()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Binding.diagnose", """{"state":"unavailable","reason":"this app has no managed DevTools agent"}""");

        var (humanExit, _) = await RunAsync(new DevToolsDiagnoseBindingCommand(), agent, ["42", "IsEnabled"]);
        var (jsonExit, jsonOut) = await RunAsync(new DevToolsDiagnoseBindingCommand(), agent, ["42", "IsEnabled", "--json"]);

        Assert.AreEqual(1, humanExit);
        Assert.AreEqual(humanExit, jsonExit,
            "ok:true for state:unavailable is the reading most likely to make an agent call a broken binding fine.");
        using var doc = JsonDocument.Parse(jsonOut);
        Assert.IsFalse(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Contains("managed DevTools agent", doc.RootElement.GetProperty("error").GetProperty("message").GetString()!,
            "The agent's own reason must reach the caller.");
    }

    [TestMethod]
    public async Task DiagnoseBinding_LiteralSaysItHasNoBinding()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Binding.diagnose", """{"state":"none"}""");
        var (exit, output) = await RunAsync(new DevToolsDiagnoseBindingCommand(), agent, ["42", "IsEnabled"]);
        Assert.AreEqual(0, exit, output);
        Assert.Contains("No binding: the XAML sets this property to a literal value.", output);
    }

    [TestMethod]
    public async Task DiagnoseBinding_Broken_IsADiagnosisAndSucceeds()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Binding.diagnose", """{"state":"broken","path":"ViewModel.CanSave","segment":"CanSave","reason":"property not found"}""");

        var (humanExit, _) = await RunAsync(new DevToolsDiagnoseBindingCommand(), agent, ["42", "IsEnabled"]);
        var (jsonExit, jsonOut) = await RunAsync(new DevToolsDiagnoseBindingCommand(), agent, ["42", "IsEnabled", "--json"]);

        Assert.AreEqual(0, humanExit, "A broken binding is a successful DIAGNOSIS, not a failed command.");
        Assert.AreEqual(0, jsonExit);
        using var doc = JsonDocument.Parse(jsonOut);
        Assert.IsTrue(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.AreEqual("broken", doc.RootElement.GetProperty("result").GetProperty("state").GetString());
    }

    [TestMethod]
    public async Task DiagnoseBinding_HealthyReasonStaysInJsonOnly_AndBrokenReasonIsShown()
    {
        using (var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Binding.diagnose", """{"state":"evaluated","path":"Title","reason":"Forward path and CLR type evaluated only"}"""))
        {
            var (_, human) = await RunAsync(new DevToolsDiagnoseBindingCommand(), agent, ["42", "IsEnabled"]);
            var (_, json) = await RunAsync(new DevToolsDiagnoseBindingCommand(), agent, ["42", "IsEnabled", "--json"]);
            Assert.IsFalse(human.Contains("Forward path", StringComparison.Ordinal), human);
            Assert.Contains("Forward path and CLR type evaluated only", json);
        }

        using var broken = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Binding.diagnose", """{"state":"bad-segment","path":"Missing","reason":"no property or field 'Missing'"}""");
        Assert.Contains("reason: no property or field 'Missing'",
            (await RunAsync(new DevToolsDiagnoseBindingCommand(), broken, ["42", "IsEnabled"])).Output);
    }

    [TestMethod]
    public async Task DiagnoseBinding_TextShowsSourceValueAndConverter()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Binding.diagnose", """{"state":"evaluated","path":"Age","sourceValue":"36","converterEvaluation":"executed","resolvedValue":"36 years","targetValue":"36 years"}""");
        var (exit, output) = await RunAsync(new DevToolsDiagnoseBindingCommand(), agent, ["42", "Text"]);
        Assert.AreEqual(0, exit, output);
        Assert.Contains("source value: 36", output);
        Assert.Contains("converter: executed", output);
        Assert.Contains("target value: 36 years", output);
    }

    [TestMethod]
    public async Task GetProperty_UnknownPropertySaysProperties()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Property.get", """{"props":[{"name":"Text","value":"a","valueType":"String"},{"name":"Width","value":"1","valueType":"Double"}]}""");
        var (exit, output) = await RunAsync(new DevToolsGetPropertyCommand(), agent, ["42", "Missing"]);
        Assert.AreEqual(1, exit);
        Assert.Contains("among the 2 properties", output);
        Assert.IsFalse(output.Contains("(ies)", StringComparison.Ordinal));
    }

    /// <summary>
    /// <c>-p Foreground --json</c> used to return all 249 rows: the raw payload was emitted before the
    /// command had applied the selection the caller asked for.
    /// </summary>
    [TestMethod]
    public async Task GetProperty_SingleProperty_ReturnsOnlyThatPropertyInJson()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Property.get",
                """
                {"handle":"42","authoredState":"available","props":[
                  {"name":"Width","value":"120","valueType":"Double","valueSource":"Local","editKind":"text"},
                  {"name":"Foreground","value":"#C5FFFFFF","valueType":"SolidColorBrush","valueSource":"Local",
                   "authored":"{ThemeResource K}","authoredKind":"themeResource","authoredKey":"K","editKind":"none",
                   "origin":"ThemeResource K"},
                  {"name":"Opacity","value":"1","valueType":"Double","valueSource":"Default","editKind":"text"}]}
                """);

        var (exit, output) = await RunAsync(new DevToolsGetPropertyCommand(), agent, ["42", "-p", "Foreground", "--json"]);

        Assert.AreEqual(0, exit, $"Output was: {output}");
        using var doc = JsonDocument.Parse(output);
        var properties = doc.RootElement.GetProperty("properties");
        Assert.AreEqual(1, properties.GetArrayLength(), "--property must select in JSON exactly as it does for humans.");
        Assert.AreEqual("Foreground", properties[0].GetProperty("name").GetString());
        Assert.AreEqual(3, doc.RootElement.GetProperty("totalProperties").GetInt32(),
            "The full count is still reported, so the caller knows what was filtered.");
        // A resolved ThemeResource must not read as a plain Local value in JSON either.
        Assert.AreEqual("ThemeResource K", properties[0].GetProperty("source").GetString());
    }

    [TestMethod]
    public async Task GetProperty_CompactDefault_OmitsDefaultsInJsonToo()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Property.get",
                """
                {"handle":"42","authoredState":"available","props":[
                  {"name":"Width","value":"120","valueType":"Double","valueSource":"Local","editKind":"text"},
                  {"name":"Opacity","value":"1","valueType":"Double","valueSource":"Default","editKind":"text"}]}
                """);

        var (_, compact) = await RunAsync(new DevToolsGetPropertyCommand(), agent, ["42", "--json"]);
        var (_, all) = await RunAsync(new DevToolsGetPropertyCommand(), agent, ["42", "--all", "--json"]);

        using var compactDoc = JsonDocument.Parse(compact);
        using var allDoc = JsonDocument.Parse(all);
        Assert.AreEqual(1, compactDoc.RootElement.GetProperty("properties").GetArrayLength());
        Assert.AreEqual(2, allDoc.RootElement.GetProperty("properties").GetArrayLength());
    }

    /// <summary>
    /// a node-capped search that found one <c>x:Name</c> may simply not have looked at a duplicate, so a
    /// WRITE through that name is refused outright. Warning-and-proceeding was not enough: <c>--json</c>
    /// suppressed even the warning, and the write still landed.
    /// </summary>
    [TestMethod]
    public async Task SetProperty_ByName_IsRefusedWhenTheSearchWasTruncated()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find", Find(SaveButtonMatch, truncated: true))
            .Answer("VisualTree.getPreviews", """{"previews":[{"handle":"42","preview":""}],"truncated":false}""")
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Property.get", """{"handle":"42","authoredState":"available","props":[{"name":"Width","value":"120","valueType":"Double","valueSource":"Local","editKind":"text","writeType":"Double"}]}""")
            .Answer("HotReload.setProperty", "null");

        var (exit, output) = await RunAsync(
            new DevToolsSetPropertyCommand(), agent, ["SaveButton", "200", "--property", "Width", "--json"]);

        Assert.AreEqual(1, exit);
        using var doc = JsonDocument.Parse(output);
        Assert.IsFalse(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Contains("Refusing to write", doc.RootElement.GetProperty("error").GetProperty("message").GetString()!);
        Assert.DoesNotContain("HotReload.setProperty", agent.Received,
            "The write must not reach the app at all when the name could not be shown to be unique.");
    }

    /// <summary>A handle is unambiguous by construction, so a truncated census does not block a write through one.</summary>
    [TestMethod]
    public async Task SetProperty_ByHandle_IsUnaffectedByATruncatedCensus()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find", Find(SaveButtonMatch, truncated: true))
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Property.get", """{"handle":"42","authoredState":"available","props":[{"name":"Width","value":"200","valueType":"Double","valueSource":"Local","editKind":"text","writeType":"Double"}]}""")
            .Answer("HotReload.setProperty", "null");

        var (exit, output) = await RunAsync(
            new DevToolsSetPropertyCommand(), agent, ["42", "200", "--property", "Width", "--json"]);

        Assert.AreEqual(0, exit);
        using var doc = JsonDocument.Parse(output);
        Assert.IsTrue(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Contains("HotReload.setProperty", agent.Received);
        Assert.DoesNotContain("VisualTree.find", agent.Received,
            "A handle needs no name lookup at all.");
    }

    /// <summary>A READ may proceed on a truncated lookup, but the caveat must reach a <c>--json</c> consumer.</summary>
    [TestMethod]
    public async Task GetProperty_ByName_CarriesTheTruncationWarningIntoJson()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find", Find(SaveButtonMatch, truncated: true))
            .Answer("VisualTree.getPreviews", """{"previews":[{"handle":"42","preview":""}],"truncated":false}""")
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Property.get", """{"handle":"42","authoredState":"available","props":[{"name":"Width","value":"120","valueType":"Double","valueSource":"Local","editKind":"text"}]}""");

        var (exit, output) = await RunAsync(new DevToolsGetPropertyCommand(), agent, ["SaveButton", "--json"]);

        Assert.AreEqual(0, exit, "A read is still useful; it just cannot promise the name was unique.");
        using var doc = JsonDocument.Parse(output);
        Assert.Contains("node limit", doc.RootElement.GetProperty("warning").GetString()!);
    }

    /// <summary>
    /// a truncated <c>x:Name</c> lookup resolved this root. Without the caveat, JSON hands back an
    /// apparently unambiguous handle that a caller would then pass to <c>set-property</c>, routing straight
    /// around the name-based mutation refusal, which only fires when the NAME is what gets written through.
    /// </summary>
    [TestMethod]
    public async Task Inspect_ByName_CarriesTheTruncationWarningIntoJson()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find", Find(SaveButtonMatch, truncated: true))
            .Answer("VisualTree.getPreviews", """{"previews":[{"handle":"42","preview":""}],"truncated":false}""")
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree);

        var (exit, output) = await RunAsync(new DevToolsInspectCommand(), agent, ["SaveButton", "--json"]);

        Assert.AreEqual(0, exit);
        using var doc = JsonDocument.Parse(output);
        Assert.IsTrue(doc.RootElement.TryGetProperty("warning", out var warning), $"No warning in: {output}");
        Assert.Contains("node limit", warning.GetString()!);
    }

    [TestMethod]
    public async Task InspectAncestors_ByName_CarriesTheTruncationWarningIntoJson()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find", Find(SaveButtonMatch, truncated: true))
            .Answer("VisualTree.getPreviews", """{"previews":[{"handle":"42","preview":""}],"truncated":false}""")
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree);

        var (exit, output) = await RunAsync(new DevToolsInspectCommand(), agent, ["SaveButton", "--ancestors", "--json"]);

        Assert.AreEqual(0, exit);
        using var doc = JsonDocument.Parse(output);
        Assert.IsTrue(doc.RootElement.TryGetProperty("warning", out var warning), $"No warning in: {output}");
        Assert.Contains("node limit", warning.GetString()!);
    }

    [TestMethod]
    public async Task Inspect_ByHandle_HasNoWarning()
    {
        using var agent = new FakeDevToolsProtocolAgent().Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree);

        var (_, output) = await RunAsync(new DevToolsInspectCommand(), agent, ["42", "--json"]);

        using var doc = JsonDocument.Parse(output);
        Assert.IsFalse(doc.RootElement.TryGetProperty("warning", out _),
            "A handle is unambiguous by construction; a warning there would be noise.");
    }

    /// <summary>
    /// filtering must not narrow the protocol payload. Rebuilding each row from the CLI's own record
    /// dropped every wire field it does not model (<c>editKind</c>, <c>chain</c>, <c>children</c>,
    /// <c>enumValues</c>, <c>valueState</c>), and <c>chain</c> is the strongest "why did this value win?"
    /// evidence the protocol carries.
    /// </summary>
    [TestMethod]
    public async Task GetProperty_Json_CopiesEveryWireFieldOfARetainedRow()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Property.get",
                """
                {"handle":"42","authoredState":"available","props":[
                  {"name":"Foreground","value":"#C5FFFFFF","valueType":"SolidColorBrush","valueSource":"Local",
                   "editKind":"brush","valueState":"set","enumValues":["a","b"],"fields":["A","R","G","B"],
                   "writeType":"SolidColorBrush","authored":"{ThemeResource K}","authoredKind":"themeResource","authoredKey":"K",
                   "liveResourceKind":"themeResource","liveResourceKey":"K2",
                   "origin":"ThemeResource K",
                   "chain":[{"source":"Local","value":"#C5FFFFFF","winner":true},{"source":"Default","value":"#FF000000","winner":false}],
                   "children":[{"name":"Color","value":"#C5FFFFFF","valueType":"Color","editKind":"text"}]}]}
                """);

        var (exit, output) = await RunAsync(new DevToolsGetPropertyCommand(), agent, ["42", "-p", "Foreground", "--json"]);

        Assert.AreEqual(0, exit);
        using var doc = JsonDocument.Parse(output);
        var row = doc.RootElement.GetProperty("properties")[0];
        foreach (var field in new[]
                 {
                     "name", "value", "valueType", "valueSource", "editKind", "valueState", "enumValues",
                     "fields", "writeType", "authored", "authoredKind", "authoredKey", "liveResourceKind", "liveResourceKey",
                     "chain", "children",
                 })
        {
            Assert.IsTrue(row.TryGetProperty(field, out _), $"'{field}' was dropped from the retained row.");
        }

        Assert.AreEqual(2, row.GetProperty("chain").GetArrayLength(), "The full precedence chain must survive.");
        Assert.IsTrue(row.GetProperty("chain")[0].GetProperty("winner").GetBoolean());
        Assert.AreEqual("Color", row.GetProperty("children")[0].GetProperty("name").GetString());

        // Derived fields are APPENDED, never a replacement for the wire view.
        Assert.AreEqual("ThemeResource K", row.GetProperty("source").GetString());
        Assert.IsFalse(row.TryGetProperty("origin", out _), "The engine's origin is reported once, as source.");
        Assert.IsTrue(row.GetProperty("isSet").GetBoolean());
    }

    [TestMethod]
    [DataRow("Default", "Default or inherited", false)]
    [DataRow("Local", "Local", true)]
    public async Task GetProperty_QualifiedFontSizeOrigin_PreservesRawSourceAndFiltering(
        string valueSource, string origin, bool isSet)
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Property.get", JsonSerializer.Serialize(new
            {
                handle = "42",
                props = new[] { new { name = "FontSize", value = "26", valueType = "Double", valueSource, origin, writeType = "Double" } },
            }));

        var (exit, output) = await RunAsync(new DevToolsGetPropertyCommand(), agent, ["42", "-p", "FontSize", "--json"]);

        Assert.AreEqual(0, exit, output);
        using var doc = JsonDocument.Parse(output);
        var row = doc.RootElement.GetProperty("properties")[0];
        Assert.AreEqual(origin, row.GetProperty("source").GetString());
        Assert.AreEqual(valueSource, row.GetProperty("valueSource").GetString());
        Assert.AreEqual(isSet, row.GetProperty("isSet").GetBoolean());
        Assert.AreEqual("26", row.GetProperty("value").GetString());
        Assert.AreEqual("Double", row.GetProperty("writeType").GetString());

        var (compactExit, compactOutput) = await RunAsync(new DevToolsGetPropertyCommand(), agent, ["42", "--json"]);
        Assert.AreEqual(0, compactExit, compactOutput);
        using var compact = JsonDocument.Parse(compactOutput);
        Assert.AreEqual(isSet ? 1 : 0, compact.RootElement.GetProperty("count").GetInt32());
    }

    [TestMethod]
    public async Task GetProperty_Json_ChainUsesTheSameLocationFieldsAsGetSource()
    {
        var root = Directory.CreateTempSubdirectory("winapp-chain-");
        try
        {
            File.WriteAllText(Path.Combine(root.FullName, "App.xaml"), "<Application />");
            using var agent = new FakeDevToolsProtocolAgent()
                .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
                .Answer("Internal.sourceRoot", JsonSerializer.Serialize(new { sourceRoot = root.FullName }))
                .Answer("Property.get",
                    """
                    {"handle":"42","authoredState":"available","props":[
                      {"name":"Background","value":"#FF0067C0","valueType":"SolidColorBrush","valueSource":"Style","editKind":"brush",
                       "chain":[{"source":"Style","value":"#FF0067C0","winner":true,"targetType":"Microsoft.UI.Xaml.Controls.Button",
                                 "file":"ms-appx:///App.xaml","line":14,"authoredFileName":"App.xaml","authoredLineNumber":12},
                                {"source":"Local","value":"#FF000000","winner":false,"file":"ms-appx:///Pages/Home.xaml","line":30},
                                {"source":"Default","value":"","winner":false}]}]}
                    """);

            var (exit, output) = await RunAsync(new DevToolsGetPropertyCommand(), agent, ["42", "-p", "Background", "--json"]);

            Assert.AreEqual(0, exit, output);
            using var doc = JsonDocument.Parse(output);
            var chain = doc.RootElement.GetProperty("properties")[0].GetProperty("chain");
            var style = chain[0];
            Assert.AreEqual("App.xaml", style.GetProperty("file").GetString());
            Assert.AreEqual(Path.Combine(root.FullName, "App.xaml"), style.GetProperty("path").GetString());
            Assert.AreEqual(12, style.GetProperty("line").GetInt32(), "line is the declaration's start, not the runtime position");
            Assert.AreEqual("ms-appx:///App.xaml", style.GetProperty("runtime").GetProperty("file").GetString());
            Assert.AreEqual(14, style.GetProperty("runtime").GetProperty("line").GetInt32());
            Assert.IsFalse(style.TryGetProperty("authoredFileName", out _));
            Assert.AreEqual("Microsoft.UI.Xaml.Controls.Button", style.GetProperty("targetType").GetString());

            var unconfirmed = chain[1];
            Assert.AreEqual("Pages/Home.xaml", unconfirmed.GetProperty("file").GetString());
            Assert.IsFalse(unconfirmed.TryGetProperty("line", out _), "an unconfirmed source has no line");
            Assert.IsFalse(unconfirmed.TryGetProperty("path", out _), "a file that is not in the project has no path");
            Assert.AreEqual(30, unconfirmed.GetProperty("runtime").GetProperty("line").GetInt32());

            Assert.IsFalse(chain[2].TryGetProperty("file", out _));
            Assert.IsFalse(chain[2].TryGetProperty("runtime", out _));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>
    /// <c>authoredState</c> is a per-element fact the result contract requires. Dropping it turns "we
    /// could not look" into "there is nothing authored here", the confidently-wrong answer it exists to stop.
    /// </summary>
    [TestMethod]
    public async Task GetProperty_Json_CarriesAuthoredState()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Property.get",
                """
                {"handle":"42","authoredState":"noSourceInfo","props":[
                  {"name":"Width","value":"120","valueType":"Double","valueSource":"Local","editKind":"text"}]}
                """);

        var (_, output) = await RunAsync(new DevToolsGetPropertyCommand(), agent, ["42", "--json"]);

        using var doc = JsonDocument.Parse(output);
        Assert.AreEqual("noSourceInfo", doc.RootElement.GetProperty("authoredState").GetString());
    }

    /// <summary>
    /// <c>error</c> is an object everywhere. A semantic no-result emitting a bare string while a protocol
    /// refusal emits an object makes an agent that branches on <c>error.token</c> throw on the ordinary case.
    /// </summary>
    [TestMethod]
    public async Task Error_IsAlwaysAnObjectWithCodeTokenAndMessage()
    {
        var cases = new List<(string Label, string Output, string ExpectedToken)>();

        using (var agent = new FakeDevToolsProtocolAgent().Answer("VisualTree.find", Find("[]")))
        {
            var (_, o) = await RunAsync(new DevToolsSearchCommand(), agent, ["__missing__", "--json"]);
            cases.Add(("search no-match", o, "no-match"));
        }

        using (var agent = new FakeDevToolsProtocolAgent().Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree))
        {
            var (_, o) = await RunAsync(new DevToolsInspectCommand(), agent, ["--filter", "__missing__", "--json"]);
            cases.Add(("inspect no-match", o, "no-match"));
        }

        using (var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Source.get", """{"handle":"42","fileName":"","lineNumber":0,"columnNumber":0,"authoredState":"noSourceInfo"}"""))
        {
            var (_, o) = await RunAsync(new DevToolsGetSourceCommand(), agent, ["42", "--json"]);
            cases.Add(("get-source unavailable", o, "source-unavailable"));
        }

        using (var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            .Answer("Binding.diagnose", """{"state":"unavailable","reason":"no managed agent"}"""))
        {
            var (_, o) = await RunAsync(new DevToolsDiagnoseBindingCommand(), agent, ["42", "IsEnabled", "--json"]);
            cases.Add(("diagnose-binding unavailable", o, "binding-unavailable"));
        }

        // The protocol-failure shape, for comparison: it was already an object and must stay one.
        using (var agent = new FakeDevToolsProtocolAgent().Error("Property.get", -32601, "unknown", "Protocol refusal"))
        {
            var (_, o) = await RunAsync(new DevToolsGetPropertyCommand(), agent, ["42", "--json"]);
            cases.Add(("protocol refusal", o, "unknown"));
        }

        foreach (var (label, output, expectedToken) in cases)
        {
            using var doc = JsonDocument.Parse(output);
            Assert.IsFalse(doc.RootElement.GetProperty("ok").GetBoolean(), $"{label}: expected ok:false.");
            Assert.IsTrue(doc.RootElement.TryGetProperty("error", out var error), $"{label}: no error member.");
            Assert.AreEqual(JsonValueKind.Object, error.ValueKind,
                $"{label}: error must be an object, not a bare string; an agent branches on error.token.");
            Assert.AreEqual(JsonValueKind.Number, error.GetProperty("code").ValueKind, $"{label}: no code.");
            Assert.AreEqual(expectedToken, error.GetProperty("token").GetString(), $"{label}: wrong token.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(error.GetProperty("message").GetString()), $"{label}: empty message.");
        }
    }

    [TestMethod]
    [DataRow("binding", "{Binding Title, Mode=OneWay}", "Local", null)]
    [DataRow("xBind", "{x:Bind ViewModel.Title}", "Local", null)]
    [DataRow("themeResource", "{ThemeResource TitleBrush}", "Local", null)]
    [DataRow("binding", "{Binding Title}", "Local", "{Binding Title}")]
    [DataRow("binding", "{Binding Title}", "Style", null)]
    [DataRow("binding", "{Binding Title}", null, null)]
    public async Task SetProperty_SeparatesRuntimeProvenanceFromAuthoredExpression(
        string authoredKind, string authored, string? valueSource, string? binding)
    {
        var afterRow = JsonSerializer.Serialize(new
        {
            name = "Text", value = "override", valueType = "String", writeType = "String",
            valueSource, binding, authored, authoredKind,
        });
        var reads = 0;
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("Property.get",
                """{"props":[{"name":"Text","value":"seed","valueType":"String","writeType":"String","binding":"{Binding Title}"}]}""",
                _ => Interlocked.Increment(ref reads) == 1)
            .Answer("Property.get", $$"""{"authoredState":"available","props":[{{afterRow}}]}""")
            .Answer("HotReload.setProperty", "null")
            .Answer("VisualTree.enumerate", Tree);

        var (exit, output) = await RunAsync(
            new DevToolsSetPropertyCommand(), agent, ["42", "override", "-p", "Text", "--json"]);

        Assert.AreEqual(0, exit);
        using var doc = JsonDocument.Parse(output);
        var result = doc.RootElement;
        Assert.AreEqual("seed", result.GetProperty("before").GetString());
        Assert.AreEqual("override", result.GetProperty("after").GetString());
        Assert.AreEqual(valueSource is not null, result.TryGetProperty("valueSource", out var reportedSource));
        if (valueSource is not null)
        {
            Assert.AreEqual(valueSource, reportedSource.GetString());
        }
        Assert.AreEqual(authored, result.GetProperty("authored").GetString());
        Assert.AreEqual(binding is not null, result.TryGetProperty("binding", out var reportedBinding));
        if (binding is not null)
        {
            Assert.AreEqual(binding, reportedBinding.GetString());
        }

        var (readExit, readOutput) = await RunAsync(
            new DevToolsGetPropertyCommand(), agent, ["42", "-p", "Text", "--json"]);
        Assert.AreEqual(0, readExit);
        using var read = JsonDocument.Parse(readOutput);
        var property = read.RootElement.GetProperty("properties")[0];
        Assert.AreEqual(valueSource, property.GetProperty("valueSource").GetString());
        Assert.AreEqual(authored, property.GetProperty("authored").GetString());
    }

    [TestMethod]
    [DataRow("""{"binding":"{Binding Title}"}""", """{}""", "{Binding Title}", "This replaced the binding {Binding Title}")]
    [DataRow("""{"binding":"{Binding Title}"}""", """{"binding":"{Binding Title}"}""", null, null)]
    [DataRow("""{"authored":"{x:Bind Label}","authoredKind":"xBind"}""", """{"authored":"{x:Bind Label}","authoredKind":"xBind"}""", "{x:Bind Label}", "This overrode {x:Bind Label}")]
    [DataRow("""{}""", """{}""", null, null)]
    public async Task SetProperty_ReportsAReplacedBinding(string beforeExtra, string afterExtra, string? replaced, string? warning)
    {
        static string Row(string value, string extra)
        {
            var row = System.Text.Json.Nodes.JsonNode.Parse(extra)!.AsObject();
            row["name"] = "Text"; row["value"] = value; row["valueType"] = "String"; row["writeType"] = "String";
            return $$"""{"props":[{{row.ToJsonString()}}]}""";
        }
        FakeDevToolsProtocolAgent Agent()
        {
            var reads = 0;
            return new FakeDevToolsProtocolAgent()
                .Answer("Property.get", Row("seed", beforeExtra), _ => Interlocked.Increment(ref reads) == 1)
                .Answer("Property.get", Row("override", afterExtra))
                .Answer("HotReload.setProperty", "null")
                .Answer("VisualTree.enumerate", Tree);
        }

        using (var agent = Agent())
        {
            var (exit, output) = await RunAsync(new DevToolsSetPropertyCommand(), agent, ["42", "override", "-p", "Text", "--json"]);
            Assert.AreEqual(0, exit, output);
            using var doc = JsonDocument.Parse(output);
            Assert.AreEqual(replaced, doc.RootElement.TryGetProperty("replacedBinding", out var value) ? value.GetString() : null);
        }
        using (var agent = Agent())
        {
            var (exit, output) = await RunAsync(new DevToolsSetPropertyCommand(), agent, ["42", "override", "-p", "Text"]);
            Assert.AreEqual(0, exit, output);
            if (warning is null)
            {
                Assert.IsFalse(output.Contains("binding", StringComparison.OrdinalIgnoreCase) || output.Contains("overrode", StringComparison.Ordinal), output);
            }
            else
            {
                Assert.Contains(warning, output);
                Assert.Contains("Restart the app to restore the binding.", output);
            }
        }
    }

    [TestMethod]
    public async Task SetProperty_UnconfirmedHumanWrite_DoesNotCallAuthoredBindingEffective()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("Property.get",
                """
                {"props":[{"name":"Text","value":"unchanged","valueType":"String","writeType":"String",
                  "valueSource":"Local","authored":"{Binding OldTitle}","authoredKind":"binding"}]}
                """)
            .Answer("HotReload.setProperty", "null")
            .Answer("VisualTree.enumerate", Tree);

        var (exit, output) = await RunAsync(
            new DevToolsSetPropertyCommand(), agent, ["42", "requested", "-p", "Text"]);

        Assert.AreEqual(1, exit);
        Assert.Contains("Its effective value comes from Local.", output);
        Assert.IsFalse(output.Contains("OldTitle", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task SetProperty_UnconfirmedWrite_ReportsAnErrorObject()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredTree(), IsAuthored).Answer("VisualTree.enumerate", Tree)
            // The value reads back unchanged and does not match the request: a style or binding won.
            .Answer("Property.get", """{"handle":"42","authoredState":"available","props":[{"name":"Width","value":"120","valueType":"Double","valueSource":"Style","editKind":"text","writeType":"Double"}]}""")
            .Answer("HotReload.setProperty", "null");

        var (exit, output) = await RunAsync(
            new DevToolsSetPropertyCommand(), agent, ["42", "200", "--property", "Width", "--json"]);

        Assert.AreEqual(1, exit);
        using var doc = JsonDocument.Parse(output);
        var error = doc.RootElement.GetProperty("error");
        Assert.AreEqual(JsonValueKind.Object, error.ValueKind);
        Assert.AreEqual("write-unconfirmed", error.GetProperty("token").GetString());
    }

    // Builds the command's handler by hand rather than through DI: these tests supply their own resolver, and
    // the console has to be the one whose output is asserted.
    private static async Task<(int ExitCode, string Output)> RunAsync(
        DevToolsLiveCommand command, FakeDevToolsProtocolAgent agent, string[] args)
    {
        var console = new TestConsole();
        console.Profile.Width = 200; // Don't let console wrapping split a phrase an assertion matches on.
        System.CommandLine.Invocation.AsynchronousCommandLineAction handler = command switch
        {
            DevToolsInspectCommand => new DevToolsInspectCommand.Handler(agent.Resolver(), console),
            DevToolsSearchCommand => new DevToolsSearchCommand.Handler(agent.Resolver(), console),
            DevToolsGetPropertyCommand => new DevToolsGetPropertyCommand.Handler(agent.Resolver(), console),
            DevToolsGetSourceCommand => new DevToolsGetSourceCommand.Handler(agent.Resolver(), console),
            DevToolsDiagnoseBindingCommand => new DevToolsDiagnoseBindingCommand.Handler(agent.Resolver(), console),
            DevToolsSetPropertyCommand => new DevToolsSetPropertyCommand.Handler(agent.Resolver(), console),
            _ => throw new NotSupportedException(command.Name),
        };

        command.Action = handler;
        var exitCode = await command.Parse(args).InvokeAsync();
        return (exitCode, console.Output);
    }
}

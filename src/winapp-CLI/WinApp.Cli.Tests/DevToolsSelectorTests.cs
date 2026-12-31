// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using Spectre.Console.Testing;
using WinApp.Cli.Commands;
using WinApp.Cli.Services.DevTools;

namespace WinApp.Cli.Tests;

/// <summary>
/// Gates for the two things a real <c>winapp devtools</c> session got wrong before this:
/// <list type="number">
/// <item>
/// <b>The default view showed the framework, not the app.</b> A WinUI control template inserts
/// Border/ContentPresenter/Grid/ScrollViewer levels, so an app's own Button sits at raw depth 12-14 and a
/// default <c>--depth 4</c> listing showed nothing a developer wrote. Filtering could not fix it: the filter
/// ran AFTER a depth-limited enumerate, so the authored descendants were never fetched to be kept. The fix is
/// the ORDER (the tap projects, then bounds), and that is what these assert, by checking which request the
/// command actually sends.
/// </item>
/// <item>
/// <b>Selectors were opaque decimals.</b> Now they are the same vocabulary <c>winapp ui</c> uses: a
/// <c>type-name-hash</c> slug validated against the live identity, or a handle when there is no identity. The
/// validation is the point: a slug that no longer names the element it named must be REFUSED, not resolved
/// to the similar-looking element still there.
/// </item>
/// </list>
/// </summary>
[TestClass]
[DoNotParallelize]
public class DevToolsSelectorTests
{
    /// <summary>
    /// The authored projection the tap returns for <c>authored:true</c>: the app's Grid with its Button as a
    /// DIRECT child, even though the raw tree has four template levels between them. The raw reply below has
    /// the same two elements at their real depths, so a test can tell the two views apart by shape.
    /// </summary>
    private const string AuthoredTree =
        """
        [{"handle":"10","name":"Root","type":"Microsoft.UI.Xaml.Controls.Grid","file":"ms-appx:///MainWindow.xaml",
          "id":"aaaaaaaaaa","uniqueName":true,"childCount":1,"children":[
            {"handle":"42","name":"SubmitButton","type":"Microsoft.UI.Xaml.Controls.Button",
             "file":"ms-appx:///MainWindow.xaml","id":"bbbbbbbbbb","uniqueName":true,"childCount":0,"children":[]}]}]
        """;

    /// <summary>The raw tree: the same Button, buried under template parts, and past a default depth of 4.</summary>
    private const string RawTree =
        """
        [{"handle":"10","name":"Root","type":"Microsoft.UI.Xaml.Controls.Grid","id":"aaaaaaaaaa","uniqueName":true,
          "childCount":1,"children":[
            {"handle":"11","type":"Microsoft.UI.Xaml.Controls.Border","id":"cccccccccc","childCount":1,"children":[
              {"handle":"12","type":"Microsoft.UI.Xaml.Controls.ContentPresenter","id":"dddddddddd","childCount":1,"children":[
                {"handle":"13","type":"Microsoft.UI.Xaml.Controls.ScrollViewer","id":"eeeeeeeeee","childCount":1,"children":[]}]}]}]}]
        """;

    private const string SubmitButtonMatch =
        """
        {"matches":[{"handle":"42","name":"SubmitButton","type":"Microsoft.UI.Xaml.Controls.Button",
          "file":"ms-appx:///MainWindow.xaml","id":"bbbbbbbbbb","uniqueName":true,"depth":2}],
         "query":"q","appAuthoredOnly":false,"searchedNodes":2,"censusNodes":2,"truncated":false}
        """;

    /// <summary>Two rows of one DataTemplate: the SAME x:Name, so neither can be promoted to a bare name.</summary>
    private const string DuplicateNameMatches =
        """
        {"matches":[
          {"handle":"51","name":"DeleteButton","type":"Microsoft.UI.Xaml.Controls.Button","id":"1111111111","depth":6},
          {"handle":"52","name":"DeleteButton","type":"Microsoft.UI.Xaml.Controls.Button","id":"2222222222","depth":6}],
         "query":"button","appAuthoredOnly":false,"searchedNodes":2,"censusNodes":2,"truncated":false}
        """;

    private static bool IsAuthoredRequest(string request) => request.Contains("\"authored\":true", StringComparison.Ordinal);

    /// <summary>
    /// The authored reply shape: nodes plus the state of the classifier pass that produced them. Built here
    /// so a test states the classification facts and the tree it is talking about in ONE place, which is the
    /// property the envelope exists to guarantee.
    /// </summary>
    private static string AuthoredEnvelope(
        string nodes,
        bool sourceInstrumented = true,
        bool classificationTruncated = false,
        int classifiedNodes = 800,
        int censusNodes = 800) =>
        $$"""
        {"nodes":{{nodes}},"authored":true,"sourceInstrumented":{{(sourceInstrumented ? "true" : "false")}},
         "classificationTruncated":{{(classificationTruncated ? "true" : "false")}},
         "classifiedNodes":{{classifiedNodes}},"censusNodes":{{censusNodes}},"authoredNodes":2,
         "classifier":"allowlist"}
        """;

    private static string Find(string matches) =>
        $$"""
        {"matches":{{matches}},"query":"q","appAuthoredOnly":false,"searchedNodes":2,"censusNodes":2,"truncated":false}
        """;

    // ---- Reactor: one tree, every window ------------------------------------------------------------------

    /// <summary>A XAML window and a Reactor window: the Reactor root renders a Border wrapper for &lt;Counter&gt;.</summary>
    private const string TwoWindowEnvelope =
        """
        {"nodes":[
          {"handle":"10","name":"Root","type":"Microsoft.UI.Xaml.Controls.Grid","file":"ms-appx:///MainWindow.xaml","id":"aaaaaaaaaa","uniqueName":true,"childCount":0,"children":[]},
          {"handle":"20","type":"Microsoft.UI.Xaml.Controls.StackPanel","id":"ffffffffff","childCount":1,"children":[
            {"handle":"21","type":"Microsoft.UI.Xaml.Controls.Border","id":"1212121212","childCount":0,"children":[]}]}],
         "authored":true,"sourceInstrumented":true,"classificationTruncated":false,"classifiedNodes":5,"censusNodes":5,"authoredNodes":3,"classifier":"allowlist",
         "windows":[{"window":"100","title":"Main","surface":"Main","roots":["10"]},{"window":"200","title":"Settings","surface":"Settings","roots":["20"]}],
         "reactor":{"present":true,"agent":"ok","version":"1.0","sourceMap":true,
           "nodes":[{"handle":"20","element":"Stack","file":0,"line":7,"host":{"kind":"window","window":"200","windowId":"win-2","windowKey":"Settings","root":{"kind":"class","name":"SettingsPage"}}},
                    {"handle":"21","parent":"20","element":"Component","file":0,"line":9,"component":{"kind":"class","name":"Counter"}}],
           "files":["C:\\src\\App.cs"],"unmapped":0,"truncated":false}}
        """;

    [TestMethod]
    public async Task Inspect_AsksForAnnotations_AndShowsXamlAndReactorInOneTreePerWindow()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", TwoWindowEnvelope, IsAuthoredRequest);

        var (exit, output) = await RunAsync(new DevToolsInspectCommand(), agent, []);

        Assert.AreEqual(0, exit, output);
        Assert.IsTrue(agent.ReceivedRequests.All(request => !request.Contains("VisualTree.enumerate") || request.Contains("\"annotate\":true")),
            "inspect asks for the window and Reactor annotations in the same request");
        Assert.IsFalse(agent.ReceivedRequests.Any(request => request.Contains("Reactor.describe")), "no extra round trip");
        Assert.Contains("Window \"Main\" -w 100", output);
        Assert.Contains("Window \"Settings\" -w 200 Reactor win-2 key=Settings", output);
        Assert.Contains("<SettingsPage> root", output);
        Assert.Contains("<Counter> App.cs:9", output);
        Assert.Contains("MainWindow.xaml", output);
        Assert.Contains("your XAML and Reactor code", output, "the footer names both kinds of elements shown");
        Assert.IsTrue(output.IndexOf("Main", StringComparison.Ordinal) < output.IndexOf("Settings", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow(true, false, "your XAML")]
    [DataRow(false, false, "your XAML")]
    [DataRow(false, true, "your Reactor code")]
    [DataRow(true, true, "your XAML and Reactor code")]
    public void ReactorDescription_YourCode_NamesWhatTheAppIsMadeOf(bool xaml, bool reactor, string expected)
    {
        Assert.AreEqual(expected, ReactorDescription.YourCode(xaml, reactor));
    }

    /// <summary>A plain Reactor Button has no label (it would repeat its type), but it is still Reactor code.</summary>
    [TestMethod]
    public async Task Search_ReactorMatchWithoutLabel_SaysYourReactorCode()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find", Find(
                """[{"handle":"22","name":"","type":"Microsoft.UI.Xaml.Controls.Button","depth":9,"reactor":{"element":"Button","file":"C:\\src\\Program.cs","line":33,"name":"incrementButton","owner":"Counter"}}]"""));

        var (exit, output) = await RunAsync(new DevToolsSearchCommand(), agent, ["Clicks"]);

        Assert.AreEqual(0, exit, output);
        Assert.Contains("#incrementButton Program.cs:33 in <Counter>", output);
        Assert.Contains("Found 1 match(es) in your Reactor code", output);
    }

    /// <summary>A Reactor-only app has no XAML, so the search fallback must not say "your XAML".</summary>
    [TestMethod]
    public async Task Search_NoAuthoredMatch_InAReactorApp_SaysYourReactorCode()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find",
                """{"matches":[],"query":"phi","appAuthoredOnly":true,"searchedNodes":2,"censusNodes":20,"truncated":false,"sourceInstrumented":true,"classificationTruncated":false}""",
                request => request.Contains("\"appAuthoredOnly\":true", StringComparison.Ordinal))
            .Answer("VisualTree.find",
                """{"matches":[{"handle":"42","name":"","type":"Microsoft.UI.Xaml.Controls.NavigationViewItem","depth":9}],"query":"phi","appAuthoredOnly":false,"searchedNodes":20,"censusNodes":20,"truncated":false}""")
            .Answer("Reactor.describe", CounterInTwoWindows())
            .Answer("VisualTree.getAppAuthored", """{"appAuthored":["20","21","30","31"],"sourceInstrumented":true}""");

        var (exit, output) = await RunAsync(new DevToolsSearchCommand(), agent, ["Phi 3 Medium"]);

        Assert.AreEqual(0, exit, output);
        Assert.Contains("Nothing in your Reactor code matches", output);
    }

    [TestMethod]
    public async Task Inspect_Json_CarriesWindowsAndReactorPerElement()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", TwoWindowEnvelope, IsAuthoredRequest);

        var (_, output) = await RunAsync(new DevToolsInspectCommand(), agent, ["--json"]);
        using var doc = JsonDocument.Parse(output);
        var root = doc.RootElement;

        Assert.AreEqual(2, root.GetProperty("windows").GetArrayLength());
        Assert.IsTrue(root.GetProperty("reactor").GetProperty("present").GetBoolean());
        var reactorRoot = root.GetProperty("elements")[1];
        Assert.AreEqual("200", reactorRoot.GetProperty("window").GetString());
        Assert.AreEqual("SettingsPage", reactorRoot.GetProperty("reactor").GetProperty("host").GetProperty("root").GetProperty("name").GetString());
        Assert.AreEqual("Counter", reactorRoot.GetProperty("children")[0].GetProperty("reactor").GetProperty("component").GetProperty("name").GetString());
    }

    [TestMethod]
    public async Task Inspect_ReactorWithoutAgent_FallsBackOnceWithTheReactorReason()
    {
        const string noAgent = """
            {"nodes":[],"authored":true,"sourceInstrumented":false,"classificationTruncated":false,"classifiedNodes":3,"censusNodes":3,"authoredNodes":0,"classifier":"allowlist",
             "windows":[],"reactor":{"present":true,"agent":"absent","reason":"no managed DevTools agent is loaded in this app"}}
            """;
        const string raw = """
            {"nodes":[{"handle":"10","type":"Microsoft.UI.Xaml.Controls.Grid","childCount":0,"children":[]}],"authored":false,
             "windows":[],"reactor":{"present":true,"agent":"absent","reason":"no managed DevTools agent is loaded in this app"}}
            """;
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", noAgent, IsAuthoredRequest)
            .Answer("VisualTree.enumerate", raw);

        var (exit, output) = await RunAsync(new DevToolsInspectCommand(), agent, []);

        Assert.AreEqual(0, exit, output);
        Assert.Contains("This app uses Microsoft.UI.Reactor, but its components cannot be read", output);
        Assert.AreEqual(1, output.Split("cannot be read").Length - 1, "the Reactor note is said once");
        Assert.IsFalse(output.Contains("XAML source information"), "the reason is Reactor, not missing XAML source info");
    }

    // ---- 1. authored-first inspect ------------------------------------------------------------------------

    private const string CounterNodes = """
        ,{"handle":"21","parent":"20","element":"Component","file":0,"line":36,"component":{"kind":"class","name":"Counter","type":"TaskBoard.Counter"}},
         {"handle":"30","element":"Stack","file":0,"line":77,"host":{"kind":"window","window":"200","title":"Settings","root":{"kind":"class","name":"SettingsPage"}}},
         {"handle":"31","parent":"30","element":"Component","file":0,"line":79,"component":{"kind":"class","name":"Counter","type":"TaskBoard.Counter"}}
        """;

    /// <summary>Reactor.describe: a &lt;Counter&gt; in the main window and another in Settings.</summary>
    private static string CounterInTwoWindows(bool complete = true, bool withCounters = true) =>
        """{"state":"ok","version":"1.0","sourceMap":true,"nodes":[{"handle":"20","element":"Stack","file":0,"line":7,"host":{"kind":"window","window":"100","title":"TaskBoard","root":{"kind":"class","name":"App"}}}"""
        + (withCounters ? CounterNodes : "")
        + """],"files":["C:\\src\\App.cs"],"unmapped":0,"truncated":false,"complete":""" + (complete ? "true}" : "false}");

    [TestMethod]
    [DataRow("Counter")]
    [DataRow("<Counter>")]
    [DataRow("TaskBoard.Counter")]
    public async Task Search_Component_ListsEveryInstanceInEveryWindow(string name)
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("Reactor.describe", CounterInTwoWindows())
            .Answer("VisualTree.enumerate", """{"nodes":[]}""");

        var (exit, output) = await RunAsync(new DevToolsSearchCommand(), agent, ["--component", name]);

        Assert.AreEqual(0, exit, output);
        Assert.Contains("<Counter> App.cs:36 window \"TaskBoard\" (-w 100)", output);
        Assert.Contains("<Counter> App.cs:79 window \"Settings\" (-w 200)", output);
        Assert.Contains("Found 2 match(es)", output);
    }

    [TestMethod]
    public async Task Search_TextInsideAComponent_ListsTheTreeOnce_ForAllItsInstances()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("Reactor.describe", CounterInTwoWindows())
            .Answer("VisualTree.enumerate", """
                [{"handle":"20","type":"Panel","childCount":2,"children":[
                    {"handle":"21","type":"Border","childCount":1,"children":[{"handle":"41","type":"Button","childCount":0,"children":[]}]},
                    {"handle":"42","type":"Button","childCount":0,"children":[]}]},
                 {"handle":"31","type":"Border","childCount":1,"children":[{"handle":"43","type":"Button","childCount":0,"children":[]}]}]
                """)
            .Answer("VisualTree.find", """
                {"matches":[{"handle":"41","name":"inFirst","type":"Button"},{"handle":"42","name":"outside","type":"Button"},{"handle":"43","name":"inSecond","type":"Button"}],
                 "query":"button","appAuthoredOnly":true,"searchedNodes":6,"censusNodes":6,"truncated":false}
                """);

        var (exit, output) = await RunAsync(new DevToolsSearchCommand(), agent, ["button", "--component", "Counter"]);

        Assert.AreEqual(0, exit, output);
        Assert.Contains("inFirst", output);
        Assert.Contains("inSecond", output);
        Assert.IsFalse(output.Contains("outside", StringComparison.Ordinal), output);
        Assert.AreEqual(1, agent.Received.Count(method => method == "VisualTree.enumerate"));
    }

    [TestMethod]
    public async Task Search_Component_IncompleteDescription_SaysToRetryInsteadOfNotRendered()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("Reactor.describe", CounterInTwoWindows(complete: false, withCounters: false));

        var (exit, output) = await RunAsync(new DevToolsSearchCommand(), agent, ["--component", "Counter", "--json"]);

        Assert.AreNotEqual(0, exit);
        Assert.Contains("reactor-incomplete", output);
        Assert.Contains("Run the command again", output);
        Assert.IsFalse(output.Contains("No rendered Reactor component", StringComparison.Ordinal), output);
    }

    [TestMethod]
    public async Task Search_Component_CompleteDescriptionWithoutIt_IsANoMatch()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("Reactor.describe", CounterInTwoWindows(withCounters: false));

        var (exit, output) = await RunAsync(new DevToolsSearchCommand(), agent, ["--component", "Counter", "--json"]);

        Assert.AreNotEqual(0, exit);
        Assert.Contains("no-match", output);
        Assert.Contains("No rendered Reactor component is named <Counter>", output);
    }

    [TestMethod]
    public async Task Search_ComponentWithOfType_SuggestsARootEachInstanceAccepts()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("Reactor.describe", CounterInTwoWindows());

        var (exit, output) = await RunAsync(new DevToolsSearchCommand(), agent, ["--component", "Counter", "--of-type", "Button"]);

        Assert.AreNotEqual(0, exit);
        Assert.Contains("--root 21 or --root 31", output);
        Assert.IsFalse(output.Contains("selector to --root", StringComparison.Ordinal), "--root takes a handle, not a selector");
        Assert.IsFalse(agent.ReceivedRequests.Any(request => request.Contains("VisualTree.query", StringComparison.Ordinal)));
    }

    [TestMethod]
    [DataRow(true, null, true)]
    [DataRow(true, 100L, false)]
    [DataRow(false, null, false)]
    public void ReactorAmbiguity_SuggestsDashW_OnlyWhenItWouldPickOne(bool twoWindows, long? window, bool suggested)
    {
        // Two <Counter>s: one per window, or both in the TaskBoard window.
        var described = twoWindows
            ? CounterInTwoWindows()
            : CounterInTwoWindows().Replace("""{"handle":"30","element":"Stack","file":0,"line":77,"host":{"kind":"window","window":"200","title":"Settings","root":{"kind":"class","name":"SettingsPage"}}},""",
                """{"handle":"30","parent":"20","element":"Stack","file":0,"line":77},""", StringComparison.Ordinal);
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("Reactor.describe", described)
            .Answer("VisualTree.enumerate", """{"nodes":[]}""");

        var resolved = DevToolsSelector.Resolve(new VisualTreeTap(unchecked((uint)agent.Pid), window: window), "<Counter>");

        Assert.IsFalse(resolved.Ok);
        Assert.HasCount(2, resolved.Candidates);
        Assert.AreEqual(suggested, resolved.Error!.Contains("-w", StringComparison.Ordinal), resolved.Error);
        Assert.Contains("one of their selectors:", resolved.Error);
    }

    [TestMethod]
    public async Task Search_ReactorPath_ListsWhatItSelectsInEveryWindow()
    {
        const string described = """
            {"state":"ok","nodes":[
              {"handle":"20","element":"Stack","file":0,"line":7,"host":{"kind":"window","window":"100","title":"TaskBoard","root":{"kind":"class","name":"App"}}},
              {"handle":"21","parent":"20","element":"Component","file":0,"line":36,"component":{"kind":"class","name":"Counter"}},
              {"handle":"22","parent":"21","element":"Button","file":0,"line":67},
              {"handle":"30","element":"Stack","file":0,"line":77,"host":{"kind":"window","window":"200","title":"Settings","root":{"kind":"class","name":"SettingsPage"}}},
              {"handle":"31","parent":"30","element":"Component","file":0,"line":79,"component":{"kind":"class","name":"Counter"}},
              {"handle":"32","parent":"31","element":"Button","file":0,"line":67}],
             "files":["C:\\src\\App.cs"],"unmapped":0,"truncated":false,"complete":true}
            """;
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find", Find("[]"))
            .Answer("Reactor.describe", described)
            .Answer("VisualTree.enumerate", """{"nodes":[]}""");

        var (exit, output) = await RunAsync(new DevToolsSearchCommand(), agent, ["<Counter>/Button"]);

        Assert.AreEqual(0, exit, output);
        Assert.Contains("App.cs:67 window \"TaskBoard\" (-w 100)", output);
        Assert.Contains("App.cs:67 window \"Settings\" (-w 200)", output);
        Assert.Contains("Found 2 match(es)", output);
    }

    /// <summary>A key is exact, as in get-state: key=v1 must not also list v10, which text search would.</summary>
    [TestMethod]
    public async Task Search_ReactorKey_IsExact_NotASubstringOfLongerKeys()
    {
        const string described = """
            {"state":"ok","nodes":[
              {"handle":"20","element":"Stack","file":0,"line":7,"host":{"kind":"window","window":"100","title":"Perf","root":{"kind":"class","name":"App"}}},
              {"handle":"21","parent":"20","element":"Border","key":"v1","file":0,"line":29},
              {"handle":"22","parent":"20","element":"Border","key":"v10","file":0,"line":29}],
             "files":["C:\\src\\Program.cs"],"unmapped":0,"truncated":false,"complete":true}
            """;
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find", Find("""
                [{"handle":"21","name":"","type":"Microsoft.UI.Xaml.Controls.Border","depth":3,"reactor":{"element":"Border","key":"v1"}},
                 {"handle":"22","name":"","type":"Microsoft.UI.Xaml.Controls.Border","depth":3,"reactor":{"element":"Border","key":"v10"}}]
                """))
            .Answer("Reactor.describe", described)
            .Answer("VisualTree.enumerate", """{"nodes":[]}""");

        var (exit, output) = await RunAsync(new DevToolsSearchCommand(), agent, ["key=v1"]);

        Assert.AreEqual(0, exit, output);
        Assert.Contains("key=v1 ", output);
        Assert.IsFalse(output.Contains("key=v10", StringComparison.Ordinal), output);
        Assert.Contains("Found 1 match(es)", output);
    }

    [TestMethod]
    public async Task Search_ReactorKey_NotRendered_SaysSoInsteadOfListingSimilarKeys()
    {
        const string described = """
            {"state":"ok","nodes":[
              {"handle":"22","element":"Border","key":"v10","file":0,"line":29}],
             "files":["C:\\src\\Program.cs"],"unmapped":0,"truncated":false,"complete":true}
            """;
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find", Find("""[{"handle":"22","name":"","type":"Microsoft.UI.Xaml.Controls.Border","depth":3,"reactor":{"element":"Border","key":"v10"}}]"""))
            .Answer("Reactor.describe", described);

        var (exit, output) = await RunAsync(new DevToolsSearchCommand(), agent, ["key=v1"]);

        Assert.AreNotEqual(0, exit, output);
        Assert.Contains("No rendered Reactor element matches key=v1", output);
        Assert.IsFalse(output.Contains("key=v10", StringComparison.Ordinal), output);
    }

    [TestMethod]
    public void ReactorDescription_CompleteDefaultsToTrue_AndReadsFalse()
    {
        Assert.IsTrue(ReactorDescription.Parse("""{"state":"ok","nodes":[],"files":[]}""")!.Complete);
        Assert.IsFalse(ReactorDescription.Parse(CounterInTwoWindows(complete: false))!.Complete);
    }

    /// <summary>
    /// The default asks the TAP to project, rather than fetching a raw tree and filtering it here. That
    /// ordering is the entire fix: a client-side filter over a depth-4 raw reply can only remove elements the
    /// depth already fetched, and it never fetched the app's Button.
    /// </summary>
    [TestMethod]
    public async Task Inspect_DefaultsToTheAuthoredProjection_AndAsksTheTapToProject()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredEnvelope(AuthoredTree), IsAuthoredRequest)
            .Answer("VisualTree.enumerate", RawTree);

        var (exit, output) = await RunAsync(new DevToolsInspectCommand(), agent, []);

        Assert.AreEqual(0, exit);
        Assert.IsTrue(agent.ReceivedRequests.Any(IsAuthoredRequest),
            "The default view must ask the tap for the authored projection, not filter a raw tree afterwards.");
        Assert.Contains("SubmitButton", output,
            "An app-authored Button must be visible at the DEFAULT depth, which is the bug this fixes.");
        Assert.Contains("your XAML", output, "The footer must say which view this is.");
    }

    /// <summary>
    /// <c>--depth</c> counts AUTHORED levels. The proof is that the authored reply's Button is a direct child
    /// of the Grid while the raw tree puts four template levels between them: rendering the authored reply at
    /// one indent level is only possible because the projection reparented it.
    /// </summary>
    [TestMethod]
    public async Task Inspect_AuthoredDepthCountsAuthoredLevels_NotTemplateLevels()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredEnvelope(AuthoredTree), IsAuthoredRequest)
            .Answer("VisualTree.enumerate", RawTree);

        var (_, authored) = await RunAsync(new DevToolsInspectCommand(), agent, ["--depth", "2", "--json"]);
        using var doc = JsonDocument.Parse(authored);
        var root = doc.RootElement.GetProperty("elements")[0];

        Assert.AreEqual("Root", root.GetProperty("name").GetString());
        Assert.AreEqual(
            "SubmitButton",
            root.GetProperty("children")[0].GetProperty("name").GetString(),
            "In the authored view the app's Button is a DIRECT child; the template levels are skipped, not counted.");
        Assert.AreEqual(1, root.GetProperty("childCount").GetInt32(),
            "childCount describes AUTHORED children in this view, so '+more' cannot promise template parts.");
    }

    /// <summary>--all is the opt-out, and it must reach the tap as a plain raw enumerate.</summary>
    [TestMethod]
    public async Task Inspect_AllShowsTheRawFrameworkTree()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredEnvelope(AuthoredTree), IsAuthoredRequest)
            .Answer("VisualTree.enumerate", RawTree);

        var (exit, output) = await RunAsync(new DevToolsInspectCommand(), agent, ["--all"]);

        Assert.AreEqual(0, exit);
        Assert.IsFalse(agent.ReceivedRequests.Any(IsAuthoredRequest),
            "--all must not ask for a projection; raw depth semantics are the whole point of the flag.");
        Assert.Contains("ContentPresenter", output, "--all exposes the control-template internals.");
        Assert.Contains("all elements", output);
    }

    /// <summary>
    /// An app that was already running when we attached carries no XAML source information, so nothing can be
    /// classified. That is a fact about the LAUNCH, not the markup: the command must fall back to the raw tree
    /// AND say why, because an empty result reads as "your app has no elements" and sends someone to debug
    /// XAML that is fine.
    /// </summary>
    [TestMethod]
    public async Task Inspect_UninstrumentedApp_FallsBackToTheRawTreeAndSaysWhy()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredEnvelope("[]", sourceInstrumented: false), IsAuthoredRequest)
            .Answer("VisualTree.enumerate", RawTree);

        var (exit, output) = await RunAsync(new DevToolsInspectCommand(), agent, []);

        Assert.AreEqual(0, exit, "A fallback is still a successful read of the tree.");
        Assert.Contains("no XAML source information", output);
        Assert.Contains("winapp run --devtools on", output, "The message must say how to enable the authored view.");
        Assert.Contains("ContentPresenter", output, "The raw tree is shown rather than nothing.");
    }

    /// <summary>The fallback has to be machine-readable too, or a --json caller silently believes it saw the app's XAML.</summary>
    [TestMethod]
    public async Task Inspect_FallbackIsExplicitInJson()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredEnvelope("[]", sourceInstrumented: false), IsAuthoredRequest)
            .Answer("VisualTree.enumerate", RawTree);

        var (_, output) = await RunAsync(new DevToolsInspectCommand(), agent, ["--json"]);

        using var doc = JsonDocument.Parse(output);
        Assert.IsTrue(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.IsFalse(doc.RootElement.GetProperty("appAuthored").GetBoolean(),
            "The payload must not claim an authored view it did not get.");
        Assert.IsTrue(doc.RootElement.GetProperty("fallback").GetBoolean());
        Assert.Contains(
            "no XAML source information",
            doc.RootElement.GetProperty("fallbackReason").GetString()!);
    }

    /// <summary>
    /// A protocol failure that is NOT "nothing to classify" must surface as a failure. Retrying every error
    /// against the raw tree would turn a broken agent into a silently degraded one.
    /// </summary>
    [TestMethod]
    public async Task Inspect_ARealProtocolFailure_IsNotPaperedOverByTheFallback()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Error("VisualTree.enumerate", -32011, "no-tree", "no live visual tree");

        var (exit, output) = await RunAsync(new DevToolsInspectCommand(), agent, []);

        Assert.AreEqual(1, exit);
        Assert.Contains("Error:", output);
        Assert.AreEqual(1, agent.ReceivedRequests.Count(r => r.Contains("VisualTree.enumerate", StringComparison.Ordinal)),
            "A real failure must not trigger a second, quieter attempt.");
    }

    // ---- 2. selectors -------------------------------------------------------------------------------------

    /// <summary>A unique x:Name may collide with another element's AutomationId, so print a checkable slug.</summary>
    [TestMethod]
    public void Display_UsesASlugEvenForAUniqueName()
    {
        Assert.AreEqual(
            "button-submitbutton-bbbbbbbbbb",
            DevToolsSelector.Display("42", "Microsoft.UI.Xaml.Controls.Button", "SubmitButton", "bbbbbbbbbb"));
    }

    /// <summary>
    /// A DUPLICATE name cannot be promoted: two DataTemplate rows would print the same selector and neither
    /// would resolve. They fall to slugs, and the slugs differ because identity is a fold over the PATH.
    /// </summary>
    [TestMethod]
    public void Display_DuplicateNamesGetDistinctSlugs()
    {
        var first = DevToolsSelector.Display("51", "Microsoft.UI.Xaml.Controls.Button", "DeleteButton", "1111111111");
        var second = DevToolsSelector.Display("52", "Microsoft.UI.Xaml.Controls.Button", "DeleteButton", "2222222222");

        Assert.AreEqual("button-deletebutton-1111111111", first);
        Assert.AreEqual("button-deletebutton-2222222222", second);
        Assert.AreNotEqual(first, second, "Two same-named elements must be individually addressable.");
    }

    /// <summary>An unnamed element still gets a readable, re-typeable selector rather than a bare decimal.</summary>
    [TestMethod]
    public void Display_UnnamedElementGetsATypeAndHashSlug()
    {
        Assert.AreEqual(
            "contentpresenter-dddddddddd",
            DevToolsSelector.Display("12", "Microsoft.UI.Xaml.Controls.ContentPresenter", "", "dddddddddd"));
    }

    /// <summary>
    /// Without an identity there is nothing to validate against, so the raw handle stays the printed form.
    /// Inventing a slug that cannot be checked would be worse than the decimal it replaced.
    /// </summary>
    [TestMethod]
    public void Display_FallsBackToTheHandleWhenTheTapGaveNoIdentity()
    {
        Assert.AreEqual("42", DevToolsSelector.Display("42", "Microsoft.UI.Xaml.Controls.Button", "Save", null));
    }

    /// <summary>
    /// The slug's own grammar. The 10-hex suffix is what makes a slug unmistakable: without it, an x:Name that
    /// happens to contain a dash would parse as a slug and be validated against an identity it never carried.
    /// </summary>
    [TestMethod]
    public void Parse_RequiresTheIdentitySuffix()
    {
        Assert.IsNotNull(DevToolsSlug.Parse("button-deletebutton-1111111111"));
        Assert.IsNotNull(DevToolsSlug.Parse("contentpresenter-dddddddddd"));
        Assert.IsNull(DevToolsSlug.Parse("submit-button"), "A hyphenated x:Name is not a slug.");
        Assert.IsNull(DevToolsSlug.Parse("button-111111111"), "Nine hex digits is not the identity width.");
        Assert.IsNull(DevToolsSlug.Parse("button-11111111111"), "Eleven hex digits is not the identity width.");
        Assert.IsNull(DevToolsSlug.Parse("button-ZZZZZZZZZZ"), "The identity is lowercase hex.");
        Assert.IsNull(DevToolsSlug.Parse("SubmitButton"));
    }

    /// <summary>
    /// The width is a shared contract with the tap (<c>DevToolsTreeLayout::kIdentityHexDigits</c>). If the two ever
    /// disagree, every slug silently degrades to a text query and resolves whatever happens to match, the
    /// exact failure mode selectors exist to remove.
    /// <para>
    /// Asserted through BEHAVIOUR rather than by comparing the constant to itself: what has to hold is that a
    /// token of the tap's width round-trips and one of a different width does not, which is the property a
    /// drifted constant would actually break.
    /// </para>
    /// </summary>
    /// <summary>The CLI's slug width is the tap's: read from the C++ constant itself, so changing one alone fails here.</summary>
    [TestMethod]
    public void IdentityWidth_IsTheTapsConstant()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        var header = File.ReadAllText(Path.Combine(root, "src", "winapp-devtools", "native", "WinApp.DevTools.Native", "DevToolsTreeLayout.h"));
        var match = System.Text.RegularExpressions.Regex.Match(header, @"constexpr int kIdentityHexDigits = (\d+);");
        Assert.IsTrue(match.Success, "DevToolsTreeLayout.h no longer declares kIdentityHexDigits.");
        Assert.AreEqual(DevToolsSlug.IdentityHexDigits, int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
    }

    [TestMethod]
    public void IdentityWidth_MatchesTheTapAndIsWideEnoughForTheCensus()
    {
        // 40 bits, as the tap mints it. A UIA slug's 16 bits collide essentially always over a 20,000-node
        // DevTools census (birthday bound ~300 nodes), so a narrower token would be worse than the raw handle.
        const string tapMintedIdentity = "3f2a91cd04";
        Assert.AreEqual(40, tapMintedIdentity.Length * 4, "The tap's token is 40 bits wide.");

        var slug = DevToolsSelector.Display("42", "Microsoft.UI.Xaml.Controls.Button", "", tapMintedIdentity);
        Assert.AreEqual("button-" + tapMintedIdentity, slug, "A tap identity must survive into the slug whole.");

        var parsed = DevToolsSlug.Parse(slug);
        Assert.IsNotNull(parsed, "The CLI must parse a slug built from the width the tap actually mints.");
        Assert.AreEqual(tapMintedIdentity, parsed.Value.Identity);

        Assert.IsNull(DevToolsSlug.Parse("button-" + tapMintedIdentity[..^1]),
            "One digit narrower is not the tap's identity and must not be read as one.");
        Assert.IsNull(DevToolsSlug.Parse("button-" + tapMintedIdentity + "0"),
            "One digit wider is not the tap's identity either.");
    }

    /// <summary>A slug resolves through the live tree, and the handle it yields is the tap's own.</summary>
    [TestMethod]
    public void Resolve_ASlugResolvesToItsElement()
    {
        using var agent = new FakeDevToolsProtocolAgent().Answer("VisualTree.find", SubmitButtonMatch);
        var tap = new VisualTreeTap((uint)agent.Pid);

        var resolved = DevToolsSelector.Resolve(tap, "button-submitbutton-bbbbbbbbbb");

        Assert.IsTrue(resolved.Ok, resolved.Error);
        Assert.AreEqual("42", resolved.Handle);
    }

    private const string UnnamedButtons =
        """
        {"matches":[
          {"handle":"61","name":"","type":"Microsoft.UI.Xaml.Controls.Button","id":"3333333333","depth":4},
          {"handle":"62","name":"","type":"Microsoft.UI.Xaml.Controls.Button","id":"4444444444","depth":4}],
         "query":"StartButton","appAuthoredOnly":false,"searchedNodes":2,"censusNodes":2,"truncated":false}
        """;

    /// <summary>The AutomationId `winapp ui` selects by also selects the element in devtools; a shared one is refused.</summary>
    [TestMethod]
    [DataRow("""{"handle":"62","preview":"","automationId":"StartButton"}""", "62")]
    [DataRow("""{"handle":"61","preview":"","automationId":"StartButton"},{"handle":"62","preview":"","automationId":"StartButton"}""", null)]
    public void Resolve_AnAutomationIdResolvesWhenUnique(string previews, string? expected)
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find", UnnamedButtons)
            .Answer("VisualTree.getPreviews", $$"""{"previews":[{{previews}}],"requested":2,"returned":2,"truncated":false}""");
        var tap = new VisualTreeTap((uint)agent.Pid);

        var resolved = DevToolsSelector.Resolve(tap, "StartButton");

        Assert.AreEqual(expected, resolved.Handle, resolved.Error);
        if (expected is null)
        {
            Assert.IsNotNull(resolved.Error);
            Assert.Contains("2 elements have AutomationId 'StartButton'", resolved.Error);
            Assert.HasCount(2, resolved.Candidates);
        }
    }

    [TestMethod]
    [DataRow("", "42")]
    [DataRow("""{"handle":"42","automationId":"SubmitButton"}""", "42")]
    [DataRow("""{"handle":"43","automationId":"SubmitButton"}""", null)]
    public void Resolve_ConsidersNameAndAutomationIdTogether(string previews, string? expected)
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find", Find("""
                [{"handle":"42","name":"SubmitButton","type":"Button","id":"bbbbbbbbbb","uniqueName":true},
                 {"handle":"43","name":"OtherButton","type":"Button","id":"cccccccccc","uniqueName":true},
                 {"handle":"42","name":"SubmitButton","type":"Button","id":"bbbbbbbbbb","uniqueName":true}]
                """))
            .Answer("VisualTree.getPreviews", $$"""{"previews":[{{previews}}],"truncated":false}""");

        var resolved = DevToolsSelector.Resolve(new VisualTreeTap((uint)agent.Pid), "SubmitButton");

        Assert.AreEqual(expected, resolved.Handle, resolved.Error);
        if (expected is null)
        {
            Assert.HasCount(2, resolved.Candidates);
            Assert.IsNotNull(resolved.Error);
            Assert.Contains("x:Name or AutomationId", resolved.Error);
            Assert.AreSequenceEqual(CollisionSelectors,
                resolved.Candidates.Select(candidate => candidate.Selector).ToArray(),
                SequenceOrder.InAnyOrder);
        }
        using var request = JsonDocument.Parse(agent.ReceivedRequests.Last());
        Assert.AreEqual(2, request.RootElement.GetProperty("params").GetProperty("handles").GetArrayLength());
    }

    [TestMethod]
    public async Task Set_CrossIdentityCollisionStopsBeforePropertyReadOrMutation()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find", Find("""
                [{"handle":"42","name":"SubmitButton","type":"Button","id":"bbbbbbbbbb","uniqueName":true},
                 {"handle":"43","name":"OtherButton","type":"Button","id":"cccccccccc","uniqueName":true}]
                """))
            .Answer("VisualTree.getPreviews", """{"previews":[{"handle":"43","automationId":"SubmitButton"}],"truncated":false}""");

        var (exit, output) = await RunAsync(new DevToolsSetPropertyCommand(), agent, ["SubmitButton", "Content", "Updated", "--json"]);

        Assert.AreEqual(1, exit);
        using var document = JsonDocument.Parse(output);
        Assert.AreEqual("selector", document.RootElement.GetProperty("error").GetProperty("token").GetString());
        Assert.AreEqual(2, document.RootElement.GetProperty("candidates").GetArrayLength());
        Assert.AreSequenceEqual(IdentityRequests, agent.Received.ToArray());
    }

    private static readonly string[] CollisionSelectors = ["button-submitbutton-bbbbbbbbbb", "button-otherbutton-cccccccccc"];
    private static readonly string[] IdentityRequests = ["VisualTree.find", "VisualTree.getPreviews"];

    [TestMethod]
    [DataRow("SubmitButton", "SubmitButton", "")]
    [DataRow("SubmitButton", "OtherButton", "SubmitButton")]
    [DataRow("SubmitButton", "SubmitButton", "SubmitButton")]
    [DataRow("42", "SubmitButton", "")]
    [DataRow("button-submitbutton-bbbbbbbbbb", "SubmitButton", "")]
    public async Task Set_UniqueIdentitiesHandlesAndSlugsStillMutate(string selector, string name, string automationId)
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find", SubmitButtonMatch.Replace("SubmitButton", name, StringComparison.Ordinal))
            .Answer("VisualTree.getPreviews", $$"""{"previews":[{"handle":"42","automationId":"{{automationId}}"}],"truncated":false}""")
            .Answer("Property.get", """{"handle":"42","props":[{"name":"Content","value":"Updated","valueType":"String","writeType":"String"}]}""")
            .Answer("HotReload.setProperty", "null");

        var (exit, output) = await RunAsync(new DevToolsSetPropertyCommand(), agent, [selector, "Content", "Updated", "--json"]);

        Assert.AreEqual(0, exit, output);
        Assert.AreEqual(1, agent.Received.Count(method => method == "HotReload.setProperty"));
        using var request = JsonDocument.Parse(agent.ReceivedRequests.Single(request => request.Contains("HotReload.setProperty", StringComparison.Ordinal)));
        Assert.AreEqual("42", request.RootElement.GetProperty("params").GetProperty("handle").GetString());
    }

    [TestMethod]
    public async Task Set_UnreadableIdentityFactsStopsBeforeMutation()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find", SubmitButtonMatch)
            .Error("VisualTree.getPreviews", -32000, "ui-thread", "Could not read identities");

        var (exit, output) = await RunAsync(new DevToolsSetPropertyCommand(), agent, ["SubmitButton", "Content", "Updated", "--json"]);

        Assert.AreEqual(1, exit);
        Assert.Contains("Could not read identities", output);
        Assert.IsFalse(agent.Received.Contains("HotReload.setProperty"));
    }

    /// <summary>Inspect prints a confirmed declaration's line and the AutomationId, and JSON carries both.</summary>
    [TestMethod]
    public async Task Inspect_ShowsConfirmedLineAndAutomationId()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredEnvelope(AuthoredTree), IsAuthoredRequest)
            .Answer("VisualTree.getPreviews", """
                {"previews":[{"handle":"42","preview":"","automationId":"SubmitAid","file":"Views/MainWindow.xaml","line":24,"endLine":26,"column":13},
                             {"handle":"10","preview":""}],"requested":2,"returned":2,"truncated":false}
                """);

        var (_, human) = await RunAsync(new DevToolsInspectCommand(), agent, []);
        var (_, json) = await RunAsync(new DevToolsInspectCommand(), agent, ["--json"]);

        Assert.Contains("[button-submitbutton-bbbbbbbbbb] Button x:Name=\"SubmitButton\" Views/MainWindow.xaml:24 aid=SubmitAid", human);
        Assert.Contains("[grid-root-aaaaaaaaaa] Grid x:Name=\"Root\" MainWindow.xaml" + Environment.NewLine, human,
            "An unconfirmed element shows its file only.");
        using var document = JsonDocument.Parse(json);
        var button = document.RootElement.GetProperty("elements")[0].GetProperty("children")[0];
        Assert.AreEqual("Views/MainWindow.xaml", button.GetProperty("file").GetString());
        Assert.AreEqual(24, button.GetProperty("line").GetInt32());
        Assert.AreEqual(26, button.GetProperty("endLine").GetInt32());
        Assert.AreEqual("SubmitAid", button.GetProperty("automationId").GetString());
        Assert.IsFalse(document.RootElement.GetProperty("elements")[0].TryGetProperty("line", out _));
    }

    /// <summary>
    /// The staleness gate. A slug whose type and name still match a live element but whose IDENTITY does not
    /// names an element that MOVED, and the similar one still there is not it. Resolving to it would be the
    /// silent wrong-element write the whole design exists to prevent.
    /// </summary>
    [TestMethod]
    public void Resolve_AStaleSlugIsRefused_NotResolvedToTheSimilarElement()
    {
        using var agent = new FakeDevToolsProtocolAgent().Answer("VisualTree.find", SubmitButtonMatch);
        var tap = new VisualTreeTap((uint)agent.Pid);

        var resolved = DevToolsSelector.Resolve(tap, "button-submitbutton-0000000000");

        Assert.IsFalse(resolved.Ok, "A tampered/stale identity must never resolve.");
        Assert.IsNotNull(resolved.Error);
        Assert.Contains("stale", resolved.Error);
        Assert.Contains("inspect", resolved.Error, "The refusal must say how to get a current selector.");
        Assert.AreEqual(1, resolved.Candidates.Length, "The near miss is offered as a candidate, not silently used.");
        Assert.AreEqual("button-submitbutton-bbbbbbbbbb", resolved.Candidates[0].Selector);
    }

    /// <summary>
    /// After navigation a Reactor app renders &lt;OverlaysPage&gt; into the Border that held &lt;HomePage&gt;. The tap
    /// folds the component into that Border's identity, so the selector printed for &lt;HomePage&gt; must not resolve
    /// to the new component (set-state would write into it).
    /// </summary>
    [TestMethod]
    public void Resolve_AReactorSlugAfterNavigation_IsStale_NotTheComponentNowInItsPlace()
    {
        const string afterNavigation = """
            {"matches":[{"handle":"77","name":"","type":"Microsoft.UI.Xaml.Controls.Border","id":"5d10e2c4a7","depth":7,
              "reactor":{"element":"Component","component":"OverlaysPage","file":"C:\\src\\MainShell.cs","line":31}}],
             "query":"border","appAuthoredOnly":false,"searchedNodes":40,"censusNodes":40,"truncated":false}
            """;
        using var agent = new FakeDevToolsProtocolAgent().Answer("VisualTree.find", afterNavigation);
        var tap = new VisualTreeTap((uint)agent.Pid);

        var homePage = DevToolsSelector.Resolve(tap, "border-2c606cd91b");
        var overlaysPage = DevToolsSelector.Resolve(tap, "border-5d10e2c4a7");

        Assert.IsFalse(homePage.Ok, "the <HomePage> selector must not resolve to <OverlaysPage>");
        Assert.Contains("stale", homePage.Error!);
        Assert.AreEqual("77", overlaysPage.Handle, "the new component's own selector resolves");
    }

    /// <summary>
    /// In a Reactor app a stale selector usually names a component that is no longer rendered. Listing every live
    /// Border (most of them template parts) as "the same type at a different place" sends the reader the wrong way.
    /// </summary>
    [TestMethod]
    public void Resolve_AStaleSlugInAReactorApp_SaysItIsNoLongerRendered_AndListsNoUnrelatedElements()
    {
        const string borders = """
            {"matches":[
              {"handle":"77","name":"","type":"Microsoft.UI.Xaml.Controls.Border","id":"5d10e2c4a7","depth":7},
              {"handle":"78","name":"","type":"Microsoft.UI.Xaml.Controls.Border","id":"6e21f3d5b8","depth":9,"file":"ms-appx:///themeresources.xaml"}],
             "query":"border","appAuthoredOnly":false,"searchedNodes":40,"censusNodes":40,"truncated":false}
            """;
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find", borders)
            .Answer("Reactor.describe", """{"state":"ok","nodes":[],"files":[],"unmapped":0,"truncated":false}""");
        var tap = new VisualTreeTap((uint)agent.Pid);

        var resolved = DevToolsSelector.Resolve(tap, "border-3fad591266");

        Assert.IsFalse(resolved.Ok);
        Assert.Contains("may have moved or been removed", resolved.Error!);
        Assert.Contains("winapp devtools search", resolved.Error!);
        Assert.AreEqual(0, resolved.Candidates.Length, "unrelated elements of the same type are not offered");
        Assert.IsTrue(resolved.Absent,
            "the scan found no matching slug; the ui wait-for bridge still treats a stale generated identity as unknown");
    }

    /// <summary>A slug for an element that is simply gone is refused with rerun guidance, not a near-miss claim.</summary>
    [TestMethod]
    public void Resolve_AnUnknownSlugSaysToRerunInspect()
    {
        using var agent = new FakeDevToolsProtocolAgent().Answer("VisualTree.find", SubmitButtonMatch)
            .Answer("VisualTree.enumerate", "[]");
        var tap = new VisualTreeTap((uint)agent.Pid);

        var resolved = DevToolsSelector.Resolve(tap, "checkbox-missing-9999999999");

        Assert.IsFalse(resolved.Ok);
        Assert.IsNotNull(resolved.Error);
        Assert.Contains("re-run", resolved.Error);
        Assert.IsFalse(resolved.Error!.Contains("stale", StringComparison.OrdinalIgnoreCase),
            "Nothing of that type and name is live, so calling it stale would be a guess.");
    }

    /// <summary>Two rows of one DataTemplate are separately addressable by their slugs.</summary>
    [TestMethod]
    public void Resolve_DuplicateNamesAreIndividuallyAddressableBySlug()
    {
        using var agent = new FakeDevToolsProtocolAgent().Answer("VisualTree.find", DuplicateNameMatches);
        var tap = new VisualTreeTap((uint)agent.Pid);

        Assert.AreEqual("51", DevToolsSelector.Resolve(tap, "button-deletebutton-1111111111").Handle);
        Assert.AreEqual("52", DevToolsSelector.Resolve(tap, "button-deletebutton-2222222222").Handle);
    }

    /// <summary>The selectors the two duplicate-named rows must be offered under.</summary>
    private static readonly string[] DuplicateRowSelectors =
        ["button-deletebutton-1111111111", "button-deletebutton-2222222222"];

    private const string ReactorNamedMatches =
        """
        {"matches":[
          {"handle":"61","type":"Microsoft.UI.Xaml.Controls.Button","id":"6161616161","depth":4,
           "reactor":{"element":"Button","owner":"Counter","name":"incrementButton","nameSource":"csharp-variable","file":"C:\\src\\App.cs","line":67}},
          {"handle":"62","type":"Microsoft.UI.Xaml.Controls.Button","id":"6262626262","depth":4,
           "reactor":{"element":"Button","owner":"Counter","file":"C:\\src\\App.cs","line":68}}],
         "query":"incrementbutton","appAuthoredOnly":false,"searchedNodes":2,"censusNodes":2,"truncated":false}
        """;

    /// <summary>
    /// A Reactor element assigned to a C# variable is selected by that name, bare or as <c>#name</c>, exactly like
    /// an x:Name: the tree prints <c>Button #incrementButton</c>, so that is what a reader types back.
    /// </summary>
    [TestMethod]
    public void Resolve_AReactorElementsCSharpNameSelectsIt()
    {
        using var agent = new FakeDevToolsProtocolAgent().Answer("VisualTree.find", ReactorNamedMatches)
            .Answer("VisualTree.getPreviews", """{"previews":[],"truncated":false}""");
        var tap = new VisualTreeTap((uint)agent.Pid);

        Assert.AreEqual("61", DevToolsSelector.Resolve(tap, "incrementButton").Handle);
        Assert.AreEqual("61", DevToolsSelector.Resolve(tap, "#incrementButton").Handle, "#name reads the way the tree prints it");
        Assert.AreEqual("61", DevToolsSelector.Resolve(tap, "IncrementButton").Handle, "a unique name matches case-insensitively, like an x:Name");
        var missing = DevToolsSelector.Resolve(tap, "#resetButton");
        Assert.IsFalse(missing.Ok);
        Assert.Contains("C# variable", missing.Error!);
    }

    /// <summary>One C# name reused by several elements (a list row built by one method) is ambiguous, as an x:Name is.</summary>
    [TestMethod]
    public void Resolve_ACSharpNameSharedByTwoElementsListsThem()
    {
        const string rows =
            """
            {"matches":[
              {"handle":"71","type":"Microsoft.UI.Xaml.Controls.Grid","id":"7171717171","depth":5,
               "reactor":{"element":"Grid","owner":"TaskList","key":"t1","name":"Row","nameSource":"csharp-source-text","file":"C:\\src\\App.cs","line":90}},
              {"handle":"72","type":"Microsoft.UI.Xaml.Controls.Grid","id":"7272727272","depth":5,
               "reactor":{"element":"Grid","owner":"TaskList","key":"t2","name":"Row","nameSource":"csharp-source-text","file":"C:\\src\\App.cs","line":90}}],
             "query":"row","appAuthoredOnly":false,"searchedNodes":2,"censusNodes":2,"truncated":false}
            """;
        using var agent = new FakeDevToolsProtocolAgent().Answer("VisualTree.find", rows)
            .Answer("VisualTree.getPreviews", """{"previews":[],"truncated":false}""");
        var tap = new VisualTreeTap((uint)agent.Pid);

        var resolved = DevToolsSelector.Resolve(tap, "#Row");

        Assert.IsFalse(resolved.Ok);
        Assert.Contains("2 elements are named", resolved.Error!);
        Assert.AreEqual(2, resolved.Candidates.Length);
        Assert.Contains("#Row", resolved.Candidates[0].Detail!);
        Assert.Contains("key=t1", resolved.Candidates[0].Detail!, "each candidate says which row it is");
    }

    /// <summary>
    /// The bare NAME of a duplicated element is refused, and the refusal lists selectors that DO work, the
    /// `winapp ui` shape: never guess, always hand back something copy-pasteable.
    /// </summary>
    [TestMethod]
    public void Resolve_ADuplicatedNameIsRefusedWithUsableCandidates()
    {
        using var agent = new FakeDevToolsProtocolAgent().Answer("VisualTree.find", DuplicateNameMatches)
            .Answer("VisualTree.getPreviews", """{"previews":[],"truncated":false}""");
        var tap = new VisualTreeTap((uint)agent.Pid);

        var resolved = DevToolsSelector.Resolve(tap, "DeleteButton");

        Assert.IsFalse(resolved.Ok);
        Assert.IsNotNull(resolved.Error);
        Assert.Contains("2 elements are named", resolved.Error);
        Assert.AreSequenceEqual(
            DuplicateRowSelectors,
            resolved.Candidates.Select(c => c.Selector).ToArray(),
            SequenceOrder.InAnyOrder,
            "Candidates must be offered as SELECTORS, not as decimals the reader has to trust blindly.");
    }

    /// <summary>
    /// The narrowing search is an OPTIMISATION, never the last word. <c>VisualTree.find</c> matches a plain
    /// substring against the type as the runtime spells it, while the slug's type token has had every
    /// non-alphanumeric character stripped, so an ordinary <c>UserControl</c> class name like
    /// <c>My_Control</c> cannot match its own token, and the search returns nothing for a live, unmoved
    /// element. Reporting "no element matches, re-run inspect" there would be a loop: inspect reprints the
    /// same selector. The resolver must fall back to the whole tree before concluding anything.
    /// <para>
    /// The fake serves a find reply MISSING the element and an enumerate reply containing it: exactly the
    /// asymmetry the real tap produces for such a type.
    /// </para>
    /// </summary>
    [TestMethod]
    public void Resolve_ASlugTheNarrowedSearchCannotSee_IsFoundInTheWholeTree()
    {
        const string underscoreTree =
            """
            [{"handle":"70","type":"My_Control","id":"cafebabe01","childCount":0,"children":[]}]
            """;
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find", Find("[]"))
            .Answer("VisualTree.enumerate", underscoreTree);
        var tap = new VisualTreeTap((uint)agent.Pid);

        var resolved = DevToolsSelector.Resolve(tap, "mycontrol-cafebabe01");

        Assert.IsTrue(resolved.Ok, resolved.Error);
        Assert.AreEqual("70", resolved.Handle);
        Assert.Contains("VisualTree.enumerate", agent.Received,
            "A miss in the narrowed search must be re-checked against the whole tree, not reported as absent.");
    }

    /// <summary>
    /// The fallback must not turn a transport failure into a claim about the tree. When the whole-tree read
    /// itself fails there is nothing new to say, so the narrowed search's verdict stands.
    /// </summary>
    [TestMethod]
    public void Resolve_AnUnreadableTreeDoesNotBecomeAClaimThatTheElementIsGone()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find", Find("[]"))
            .Error("VisualTree.enumerate", -32011, "no-tree", "no live visual tree");
        var tap = new VisualTreeTap((uint)agent.Pid);

        var resolved = DevToolsSelector.Resolve(tap, "mycontrol-cafebabe01");

        Assert.IsFalse(resolved.Ok);
        Assert.AreEqual(new DevToolsProtocolError(-32011, "no-tree", "no live visual tree"), resolved.RemoteError);
    }

    /// <summary>
    /// The classifier resolves missing source info in bounded batches, so a freshly attached app can be
    /// classified only partly, and the missing elements are the app's OWN. A view that omits them while
    /// saying nothing presents a partial answer as the whole truth, which is the failure the tap's own
    /// "truncation is REPORTED, never silent" rule exists to prevent.
    /// <para>
    /// The state comes from the SAME reply as the nodes, so this fixture cannot express the mismatch the old
    /// two-call shape allowed: a truncated pass and the tree it produced are one object.
    /// </para>
    /// </summary>
    [TestMethod]
    public async Task Inspect_UnfinishedClassification_IsReportedInBothShapes()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer(
                "VisualTree.enumerate",
                AuthoredEnvelope(AuthoredTree, classificationTruncated: true, classifiedNodes: 100),
                IsAuthoredRequest)
            .Answer("VisualTree.enumerate", RawTree);

        var (exit, output) = await RunAsync(new DevToolsInspectCommand(), agent, []);
        Assert.AreEqual(0, exit);
        Assert.Contains("not finished classifying", output);

        var (_, jsonOut) = await RunAsync(new DevToolsInspectCommand(), agent, ["--json"]);
        using var doc = JsonDocument.Parse(jsonOut);
        Assert.IsTrue(doc.RootElement.GetProperty("classificationTruncated").GetBoolean(),
            "A --json consumer must not read `truncated:false` for a demonstrably partial view.");
    }

    /// <summary>
    /// The completeness statement must come from the pass that produced the tree. Asking a SECOND time (the
    /// shape this replaced) lets a later pass finish the backfill and answer "complete" about a tree the
    /// FIRST pass had already rendered incomplete. The gate is that the command never asks again.
    /// </summary>
    [TestMethod]
    public async Task Inspect_ReadsCompletenessFromTheSamePassAsTheTree()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer(
                "VisualTree.enumerate",
                AuthoredEnvelope(AuthoredTree, classificationTruncated: true, classifiedNodes: 100),
                IsAuthoredRequest)
            .Answer("VisualTree.enumerate", RawTree)
            // A second pass that would claim the classification is finished. If the command consults it, the
            // warning above disappears and a partial tree is presented as whole.
            .Answer(
                "VisualTree.getAppAuthored",
                """
                {"appAuthored":["10","42"],"sourceInstrumented":true,"truncated":false,
                 "classifiedNodes":800,"censusNodes":800,"classifier":"allowlist"}
                """);

        var (_, output) = await RunAsync(new DevToolsInspectCommand(), agent, []);

        Assert.DoesNotContain("VisualTree.getAppAuthored", agent.Received,
            "The tree's own reply carries its classification state; a second pass describes a different tree.");
        Assert.Contains("not finished classifying", output,
            "The warning must follow the pass that produced these nodes, not a later, luckier one.");
    }

    /// <summary>
    /// An empty authored result while the classifier is still working is NOT "your app authored nothing".
    /// The tap therefore stops refusing with `no-authored` mid-classification, and the CLI must say which of
    /// the three empty cases it hit, otherwise a fresh attach tells a developer their markup is missing.
    /// </summary>
    [TestMethod]
    public async Task Inspect_EmptyAuthoredResultWhileClassifying_SaysNotFinished_NotThatNothingIsAuthored()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer(
                "VisualTree.enumerate",
                AuthoredEnvelope("[]", classificationTruncated: true, classifiedNodes: 100),
                IsAuthoredRequest)
            .Answer("VisualTree.enumerate", RawTree);

        var (exit, output) = await RunAsync(new DevToolsInspectCommand(), agent, ["--json"]);

        Assert.AreEqual(0, exit, "Falling back to the raw tree is still a successful read.");
        using var doc = JsonDocument.Parse(output);
        Assert.IsTrue(doc.RootElement.GetProperty("fallback").GetBoolean());
        var reason = doc.RootElement.GetProperty("fallbackReason").GetString();
        Assert.IsNotNull(reason);
        Assert.Contains("not finished classifying", reason);
        Assert.IsFalse(reason!.Contains("classified no live element", StringComparison.Ordinal),
            "'Still working' must never be reported as 'your XAML contributed nothing'.");
    }

    /// <summary>
    /// An uninstrumented app is recognised as such on the FIRST call, even while the classifier is still
    /// backfilling. The runtime banks a source file as each element is added, so absence is evidence about
    /// the launch rather than about progress, and leading with "still classifying" would tell a developer to
    /// wait for something that will never arrive, when the fix is to relaunch with `--devtools`. This is the
    /// exact shape the live gate hit: the first inspect said "not finished", the second said the truth.
    /// </summary>
    [TestMethod]
    public async Task Inspect_UninstrumentedAndStillClassifying_NamesTheLaunch_NotTheProgress()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer(
                "VisualTree.enumerate",
                AuthoredEnvelope("[]", sourceInstrumented: false, classificationTruncated: true, classifiedNodes: 100),
                IsAuthoredRequest)
            .Answer("VisualTree.enumerate", RawTree);

        var (exit, output) = await RunAsync(new DevToolsInspectCommand(), agent, []);

        Assert.AreEqual(0, exit);
        Assert.Contains("no XAML source information", output);
        Assert.Contains("winapp run --devtools on", output, "The actionable next step is a relaunch.");
        Assert.IsFalse(output.Contains("cannot yet say which elements are yours", StringComparison.Ordinal),
            "Waiting is the wrong advice for an app that will never report source info.");
    }

    /// <summary>The genuinely-all-framework case still reads as itself, so the distinction stays meaningful.</summary>
    [TestMethod]
    public async Task Inspect_EmptyAuthoredResultAfterAFinishedPass_SaysNothingIsAuthored()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredEnvelope("[]"), IsAuthoredRequest)
            .Answer("VisualTree.enumerate", RawTree);

        var (_, output) = await RunAsync(new DevToolsInspectCommand(), agent, ["--json"]);

        using var doc = JsonDocument.Parse(output);
        Assert.Contains("classified no live element", doc.RootElement.GetProperty("fallbackReason").GetString()!);
    }

    /// <summary>
    /// The empty-result path returns BEFORE the footer, so a warning that only lives in the footer never
    /// reaches the reader on exactly the run that needs it: "no elements matched" while the classifier is
    /// still backfilling, followed by a second run that finds them.
    /// </summary>
    [TestMethod]
    public async Task Inspect_EmptyFilterResultWhileClassifying_StillSaysTheClassifierIsUnfinished()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer(
                "VisualTree.enumerate",
                AuthoredEnvelope(AuthoredTree, classificationTruncated: true, classifiedNodes: 100),
                IsAuthoredRequest)
            .Answer("VisualTree.enumerate", RawTree);

        var (exit, output) = await RunAsync(
            new DevToolsInspectCommand(), agent, ["--filter", "__definitely_missing__"]);
        Assert.AreEqual(1, exit);
        Assert.Contains("not finished classifying", output);

        var (_, jsonOut) = await RunAsync(
            new DevToolsInspectCommand(), agent, ["--filter", "__definitely_missing__", "--json"]);
        using var doc = JsonDocument.Parse(jsonOut);
        Assert.Contains("not finished classifying",
            doc.RootElement.GetProperty("error").GetProperty("message").GetString()!);
    }

    /// <summary>The same hole in search: an empty match list is where the reason matters most.</summary>
    [TestMethod]
    public async Task Search_EmptyResultWhileClassifying_StillSaysTheClassifierIsUnfinished()
    {
        using var agent = new FakeDevToolsProtocolAgent().Answer(
            "VisualTree.find",
            """
            {"matches":[],"query":"submit","appAuthoredOnly":true,"searchedNodes":2,"censusNodes":800,
             "truncated":false,"sourceInstrumented":true,"classificationTruncated":true}
            """);

        var (exit, output) = await RunAsync(new DevToolsSearchCommand(), agent, ["Submit"]);
        Assert.AreEqual(1, exit);
        Assert.Contains("not finished classifying", output);

        var (_, jsonOut) = await RunAsync(new DevToolsSearchCommand(), agent, ["Submit", "--json"]);
        using var doc = JsonDocument.Parse(jsonOut);
        Assert.Contains("not finished classifying",
            doc.RootElement.GetProperty("error").GetProperty("message").GetString()!);
    }

    /// <summary>Items created from data have no XAML source; a search for their text must still find them.</summary>
    [TestMethod]
    public async Task Search_NoAuthoredMatch_FindsGeneratedItemsAndSaysSo()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find",
                """{"matches":[],"query":"phi","appAuthoredOnly":true,"searchedNodes":2,"censusNodes":20,"truncated":false,"sourceInstrumented":true,"classificationTruncated":false}""",
                request => request.Contains("\"appAuthoredOnly\":true", StringComparison.Ordinal))
            .Answer("VisualTree.find",
                """{"matches":[{"handle":"42","name":"","type":"Microsoft.UI.Xaml.Controls.NavigationViewItem","depth":9}],"query":"phi","appAuthoredOnly":false,"searchedNodes":20,"censusNodes":20,"truncated":false}""");

        var (exit, output) = await RunAsync(new DevToolsSearchCommand(), agent, ["Phi 3 Medium"]);
        Assert.AreEqual(0, exit, output);
        Assert.Contains("NavigationViewItem", output);
        Assert.Contains("Nothing in your XAML matches", output);

        var (_, jsonOut) = await RunAsync(new DevToolsSearchCommand(), agent, ["Phi 3 Medium", "--json"]);
        using var doc = JsonDocument.Parse(jsonOut);
        Assert.IsTrue(doc.RootElement.GetProperty("fallback").GetBoolean());
        Assert.AreEqual(1, doc.RootElement.GetProperty("matchCount").GetInt32());
    }

    [TestMethod]
    public async Task Search_NoMatchAnywhere_DoesNotClaimTextIsUnsearched()
    {
        using var agent = new FakeDevToolsProtocolAgent().Answer("VisualTree.find",
            """{"matches":[],"query":"x","appAuthoredOnly":false,"searchedNodes":2,"censusNodes":2,"truncated":false,"sourceInstrumented":true,"classificationTruncated":false}""");
        var (exit, output) = await RunAsync(new DevToolsSearchCommand(), agent, ["__missing__"]);
        Assert.AreEqual(1, exit);
        Assert.Contains("displayed text", output);
        Assert.IsFalse(output.Contains("not an element's rendered text", StringComparison.Ordinal));
    }

    /// <summary>
    /// The agent-facing shape has to be actionable. An ambiguity error that carries only a sentence ending in
    /// a colon leaves a `--json` caller with nothing to retry on the duplicate-`x:Name` workflow, where
    /// every candidate has a distinct working selector.
    /// </summary>
    [TestMethod]
    public async Task AmbiguousSelector_JsonCarriesTheCandidatesNotJustTheSentence()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find", DuplicateNameMatches)
            .Answer("VisualTree.getPreviews", """{"previews":[],"truncated":false}""")
            .Answer("VisualTree.enumerate", RawTree);

        var (exit, output) = await RunAsync(new DevToolsGetPropertyCommand(), agent, ["DeleteButton", "--json"]);

        Assert.AreEqual(1, exit);
        using var doc = JsonDocument.Parse(output);
        Assert.IsFalse(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.AreEqual("selector", doc.RootElement.GetProperty("error").GetProperty("token").GetString());

        var candidates = doc.RootElement.GetProperty("candidates").EnumerateArray().ToArray();
        Assert.AreEqual(2, candidates.Length, "Both live elements must be offered.");
        Assert.AreSequenceEqual(
            DuplicateRowSelectors,
            candidates.Select(c => c.GetProperty("selector").GetString()).ToArray(),
            SequenceOrder.InAnyOrder,
            "A caller must be able to retry with a selector, not re-derive one from prose.");
        foreach (var candidate in candidates)
        {
            Assert.IsTrue(DevToolsSelector.IsHandle(candidate.GetProperty("handle").GetString()!),
                "The exact protocol identity travels alongside, so a stale selector is never a dead end.");
            Assert.IsTrue(candidate.TryGetProperty("type", out _));
            Assert.IsTrue(candidate.TryGetProperty("id", out _));
        }
    }

    /// <summary>
    /// A truncated narrowed search cannot support a confident "stale" verdict: the element the selector names
    /// may be outside the cap, and the similar one we happened to see is not evidence about it. The rescan has
    /// to run even when a near miss is present.
    /// </summary>
    [TestMethod]
    public void Resolve_ATruncatedSearchWithANearMissStillRescansTheWholeTree()
    {
        const string nearMissOnly =
            """
            {"matches":[{"handle":"90","name":"","type":"Microsoft.UI.Xaml.Controls.Button",
              "id":"9999999999","depth":3}],
             "query":"button","appAuthoredOnly":false,"searchedNodes":2,"censusNodes":20000,"truncated":true}
            """;
        const string treeWithTheRealOne =
            """
            [{"handle":"91","type":"Microsoft.UI.Xaml.Controls.Button","id":"abcdef0123","childCount":0,"children":[]}]
            """;
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find", nearMissOnly)
            .Answer("VisualTree.enumerate", treeWithTheRealOne);
        var tap = new VisualTreeTap((uint)agent.Pid);

        var resolved = DevToolsSelector.Resolve(tap, "button-abcdef0123");

        Assert.IsTrue(resolved.Ok, resolved.Error);
        Assert.AreEqual("91", resolved.Handle);
    }

    /// <summary>
    /// The whole-tree scan has the same element limit as the search it backs up. A miss in both must not read as gone
    /// or stale: <c>winapp ui wait-for &lt;selector&gt; --gone</c> would report an element that is still on screen gone.
    /// </summary>
    [TestMethod]
    [DataRow("[]", DisplayName = "nothing like it was seen")]
    [DataRow("""[{"handle":"90","name":"","type":"Microsoft.UI.Xaml.Controls.Button","id":"9999999999","depth":3}]""",
        DisplayName = "only a similar element was seen")]
    public void Resolve_AMissInATruncatedTreeIsIncompleteNotAbsent(string matches)
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find", $$"""
                {"matches":{{matches}},"query":"button","appAuthoredOnly":false,"searchedNodes":20000,"censusNodes":21000,"truncated":true}
                """)
            .Answer("VisualTree.enumerate", """
                [{"handle":"90","type":"Microsoft.UI.Xaml.Controls.Button","id":"9999999999","childCount":0,"children":[]}]
                """);
        var tap = new VisualTreeTap((uint)agent.Pid);

        var resolved = DevToolsSelector.Resolve(tap, "button-abcdef0123");

        Assert.IsFalse(resolved.Ok);
        Assert.IsTrue(resolved.Incomplete, resolved.Error);
        Assert.IsFalse(resolved.Absent);
    }

    /// <summary>
    /// Search carries the same fact from the tap's own reply, where it is a SEPARATE field from the
    /// 20,000-node flatten cap: the two are independent incompletenesses and collapsing them would report one
    /// while hiding the other.
    /// </summary>
    [TestMethod]
    public async Task Search_UnfinishedClassification_IsReportedSeparatelyFromTheNodeCap()
    {
        using var agent = new FakeDevToolsProtocolAgent().Answer(
            "VisualTree.find",
            """
            {"matches":[{"handle":"42","name":"SubmitButton","type":"Microsoft.UI.Xaml.Controls.Button",
              "id":"bbbbbbbbbb","uniqueName":true,"depth":2}],
             "query":"submit","appAuthoredOnly":true,"searchedNodes":2,"censusNodes":800,
             "truncated":false,"classificationTruncated":true}
            """);

        var (exit, output) = await RunAsync(new DevToolsSearchCommand(), agent, ["Submit"]);
        Assert.AreEqual(0, exit);
        Assert.Contains("Source detection is incomplete", output);
        Assert.Contains("--all", output);
        Assert.IsFalse(output.Contains("node limit truncated the search", StringComparison.Ordinal),
            "The node cap was not hit; only the classification is incomplete.");

        var (_, jsonOut) = await RunAsync(new DevToolsSearchCommand(), agent, ["Submit", "--json"]);
        using var doc = JsonDocument.Parse(jsonOut);
        Assert.IsFalse(doc.RootElement.GetProperty("truncated").GetBoolean());
        Assert.IsTrue(doc.RootElement.GetProperty("classificationTruncated").GetBoolean());
    }

    /// <summary>The raw handle stays the escape hatch, and costs no lookup at all.</summary>
    [TestMethod]
    public void Resolve_ARawHandleStillWorksWithoutASearch()
    {
        using var agent = new FakeDevToolsProtocolAgent().Answer("VisualTree.find", SubmitButtonMatch);
        var tap = new VisualTreeTap((uint)agent.Pid);

        var resolved = DevToolsSelector.Resolve(tap, "42");

        Assert.IsTrue(resolved.Ok);
        Assert.AreEqual("42", resolved.Handle);
        Assert.AreEqual(0, agent.Received.Count, "A handle is the protocol identity; resolving it needs no search.");
    }

    /// <summary>
    /// Both identities travel in <c>--json</c>: the readable one and the exact one. Carrying only the selector
    /// would leave a caller with no way to address an element whose selector has gone stale; carrying only the
    /// handle is the opaque-decimal problem this change set out to fix.
    /// </summary>
    [TestMethod]
    public async Task Inspect_JsonCarriesBothSelectorAndHandle()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredEnvelope(AuthoredTree), IsAuthoredRequest)
            .Answer("VisualTree.enumerate", AuthoredTree);

        var (_, output) = await RunAsync(new DevToolsInspectCommand(), agent, ["--json"]);

        using var doc = JsonDocument.Parse(output);
        var button = doc.RootElement.GetProperty("elements")[0].GetProperty("children")[0];
        Assert.AreEqual("button-submitbutton-bbbbbbbbbb", button.GetProperty("selector").GetString());
        Assert.AreEqual("42", button.GetProperty("handle").GetString());
        Assert.AreEqual("bbbbbbbbbb", button.GetProperty("id").GetString());
        Assert.IsTrue(button.GetProperty("uniqueName").GetBoolean());
    }

    /// <summary>The human tree prints a checkable selector alongside the original x:Name.</summary>
    [TestMethod]
    public async Task Inspect_HumanOutputLeadsWithTheSelector()
    {
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.enumerate", AuthoredEnvelope(AuthoredTree), IsAuthoredRequest)
            .Answer("VisualTree.enumerate", AuthoredTree);

        var (_, output) = await RunAsync(new DevToolsInspectCommand(), agent, []);

        Assert.Contains("[button-submitbutton-bbbbbbbbbb] Button x:Name=\"SubmitButton\"", output);
    }

    /// <summary>Search speaks the same vocabulary, so a selector copied from a search result works verbatim.</summary>
    [TestMethod]
    public async Task Search_PrintsSelectorsAndCarriesBothIdentitiesInJson()
    {
        using var agent = new FakeDevToolsProtocolAgent().Answer("VisualTree.find", SubmitButtonMatch);

        var (exit, output) = await RunAsync(new DevToolsSearchCommand(), agent, ["Submit", "--json"]);

        Assert.AreEqual(0, exit);
        using var doc = JsonDocument.Parse(output);
        var match = doc.RootElement.GetProperty("matches")[0];
        Assert.AreEqual("button-submitbutton-bbbbbbbbbb", match.GetProperty("selector").GetString());
        Assert.AreEqual("42", match.GetProperty("handle").GetString());
    }

    [TestMethod]
    [DataRow("bbbbbbbbbb", "button-submitbutton-bbbbbbbbbb")]
    [DataRow(null, "42")]
    public async Task SearchAndProperty_PrintedSelectorsRoundTripDespiteCrossIdentityCollision(string? identity, string expectedSelector)
    {
        var button = $$"""
            {"handle":"42","name":"SubmitButton","type":"Button","id":{{JsonSerializer.Serialize(identity)}},"uniqueName":true}
            """;
        using var agent = new FakeDevToolsProtocolAgent()
            .Answer("VisualTree.find", Find($$"""
                [{{button}},{"handle":"43","name":"OtherButton","type":"Button","id":"cccccccccc","uniqueName":true}]
                """))
            .Answer("VisualTree.enumerate", $"[{button}]")
            .Answer("VisualTree.getPreviews", """
                {"previews":[{"handle":"42","automationId":"UniqueButtonId"},
                             {"handle":"43","automationId":"SubmitButton"}],"truncated":false}
                """)
            .Answer("Property.get", """{"handle":"42","props":[{"name":"Content","value":"Updated","valueType":"String","writeType":"String"}]}""")
            .Answer("HotReload.setProperty", "null");

        var (searchExit, searchOutput) = await RunAsync(new DevToolsSearchCommand(), agent, ["SubmitButton", "--all", "--json"]);
        Assert.AreEqual(0, searchExit, searchOutput);
        using var search = JsonDocument.Parse(searchOutput);
        var match = search.RootElement.GetProperty("matches")[0];
        var searchSelector = match.GetProperty("selector").GetString()!;
        Assert.AreEqual(expectedSelector, searchSelector);
        Assert.IsTrue(match.GetProperty("uniqueName").GetBoolean(), "Name-only uniqueness remains a separate fact.");

        var (getExit, getOutput) = await RunAsync(new DevToolsGetPropertyCommand(), agent, ["UniqueButtonId", "Content", "--json"]);
        Assert.AreEqual(0, getExit, getOutput);
        using var properties = JsonDocument.Parse(getOutput);
        var propertySelector = properties.RootElement.GetProperty("selector").GetString()!;
        Assert.AreEqual(expectedSelector, propertySelector);

        foreach (var selector in new[] { searchSelector, propertySelector })
        {
            var (readExit, readOutput) = await RunAsync(new DevToolsGetPropertyCommand(), agent, [selector, "Content", "--json"]);
            Assert.AreEqual(0, readExit, readOutput);
            using var read = JsonDocument.Parse(readOutput);
            Assert.AreEqual("42", read.RootElement.GetProperty("handle").GetString());

            var (writeExit, writeOutput) = await RunAsync(new DevToolsSetPropertyCommand(), agent, [selector, "Content", "Updated", "--json"]);
            Assert.AreEqual(0, writeExit, writeOutput);
        }

        foreach (var request in agent.ReceivedRequests.Where(request => request.Contains("HotReload.setProperty", StringComparison.Ordinal)))
        {
            using var write = JsonDocument.Parse(request);
            Assert.AreEqual("42", write.RootElement.GetProperty("params").GetProperty("handle").GetString());
        }
        Assert.AreEqual(2, agent.Received.Count(method => method == "HotReload.setProperty"));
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
            DevToolsSetPropertyCommand => new DevToolsSetPropertyCommand.Handler(agent.Resolver(), console),
            _ => throw new NotSupportedException(command.Name),
        };

        command.Action = handler;
        var exitCode = await command.Parse(args).InvokeAsync();
        return (exitCode, console.Output);
    }
}

// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using WinApp.Cli.Commands;
using WinApp.Cli.Models;

namespace WinApp.Cli.Tests;

/// <summary>
/// Covers <c>winapp ui wait-for</c>: missing-app / missing-selector, the --gone branch (JSON and
/// non-JSON), --value matching via an explicit --property and via the smart get-text fallback
/// (with --contains), the JSON timeout envelope, cancellation, and the COMException / generic
/// error branches. All fast and deterministic — tiny timeouts or first-poll resolution.
/// </summary>
public partial class UiCommandTests
{
    [TestMethod]
    public async Task WaitFor_MissingApp_ReturnsError()
    {
        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["#el"]);
        Assert.AreEqual(1, exitCode);
    }

    [TestMethod]
    public async Task WaitFor_MissingSelector_ReturnsError()
    {
        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["-a", "TestApp"]);
        Assert.AreEqual(1, exitCode);
    }

    [TestMethod]
    public async Task WaitFor_Gone_NonJson_Succeeds()
    {
        _fakeUia.FindSingleResult = null; // absent → disappeared on first poll
        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["#el", "-a", "TestApp", "--gone", "--timeout", "1000"]);
        Assert.AreEqual(0, exitCode);
    }

    [TestMethod]
    public async Task WaitFor_Gone_Json_Succeeds()
    {
        _fakeUia.FindSingleResult = null;
        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["#el", "-a", "TestApp", "--gone", "--json", "--timeout", "1000"]);
        Assert.AreEqual(0, exitCode);
        Assert.Contains("\"found\": false", TestAnsiConsole.Output);
    }

    [TestMethod]
    public async Task WaitFor_Gone_DevToolsAmbiguity_IsNotDisappearance()
    {
        var ambiguous = new UiAmbiguousSelectorException("key=save matches 2 rendered elements.");
        ambiguous.Data[Services.DevTools.DevToolsSelectorUiAutomation.DevToolsKey] = true;
        _fakeUia.FindSingleThrow = ambiguous;
        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["key=save", "-a", "TestApp", "--gone", "--json", "--timeout", "1000"]);
        Assert.AreEqual(1, exitCode);
        Assert.IsFalse(TestAnsiConsole.Output.Contains("\"found\": false", StringComparison.Ordinal), TestAnsiConsole.Output);
    }

    [TestMethod]
    public async Task WaitFor_Gone_IncompleteDevToolsSearch_KeepsLookingUntilTheTimeout()
    {
        var incomplete = new InvalidOperationException("Not every window answered.");
        incomplete.Data[Services.DevTools.DevToolsSelectorUiAutomation.IncompleteKey] = true;
        _fakeUia.FindSingleThrow = incomplete;
        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["key=save", "-a", "TestApp", "--gone", "--json", "--timeout", "150"]);
        Assert.AreNotEqual(0, exitCode);
        Assert.IsFalse(TestAnsiConsole.Output.Contains("\"timedOut\": false", StringComparison.Ordinal), TestAnsiConsole.Output);
        Assert.IsTrue(_fakePollDelay.CallCount >= 1, "an incomplete search is looked at again");
    }

    private const string CutShortSearch = """{"matches":[],"truncated":true}""";
    private const string SharedNameSearch = """{"matches":[{"handle":"42","name":"","type":"Button","reactor":{"element":"Button","name":"Loading"}},{"handle":"43","name":"","type":"Button","reactor":{"element":"Button","name":"Loading"}}]}""";

    /// <summary>A running Reactor app in which no on-screen text matches; a null search times out.</summary>
    private FakeDevToolsProtocolAgent ReactorApp(string? search, string? nodes = null, string flags = "\"complete\":true")
    {
        _fakeTargetResolver.TargetResult = new UiTarget { ProcessId = Environment.ProcessId, WindowHandle = 0 };
        var agent = new FakeDevToolsProtocolAgent()
            .Answer("DevTools.negotiate", """{"protocolVersion":"0","reactor":{"present":true,"agent":"ok"}}""");
        agent = search is null
            ? agent.Error("VisualTree.find", -32000, "no-response", "The DevTools request timed out.")
            : agent.Answer("VisualTree.find", search);
        return nodes is null ? agent : agent.Answer("Reactor.describe",
            $$"""{"state":"ok","nodes":[{"handle":"42","element":"Button","name":"{{nodes}}"}],"files":[],{{flags}}}""");
    }

    [TestMethod]
    [DataRow(CutShortSearch, "saveButton", "\"complete\":true", 0)]
    [DataRow(null, "saveButton", "\"complete\":true", 0)]
    [DataRow(CutShortSearch, "Loading", "\"complete\":true", 1)]
    [DataRow(CutShortSearch, "saveButton", "\"complete\":true,\"truncated\":true", 1)]
    [DataRow(CutShortSearch, "saveButton", "\"complete\":false", 1)]
    [DataRow(CutShortSearch, null, "", 1)]
    public async Task WaitFor_Gone_WhenTheNameSearchIsUnfinished_NeedsACompleteListWithoutTheName(string? search, string? listed, string flags, int expected)
    {
        using var agent = ReactorApp(search, listed, flags);
        var command = GetRequiredService<UiWaitForCommand>();

        Assert.AreEqual(expected, await ParseAndInvokeWithCaptureAsync(command, ["Loading", "-a", "TestApp", "--gone", "--timeout", "150"]));
    }

    [TestMethod]
    public async Task WaitFor_Gone_WhenTheTextIsBackAfterTheFullList_KeepsWaiting()
    {
        using var agent = ReactorApp(CutShortSearch, "saveButton");
        var searches = 0;
        _fakeUia.OnFindSingle = () => _fakeUia.FindSingleResult = ++searches > 1 ? new UiElement { Selector = "lbl-loading-1111" } : null;
        var command = GetRequiredService<UiWaitForCommand>();

        Assert.AreEqual(1, await ParseAndInvokeWithCaptureAsync(command, ["Loading", "-a", "TestApp", "--gone", "--timeout", "150"]));
    }

    [TestMethod]
    [DataRow(CutShortSearch, "sidebar", "sidebar", 1)]
    [DataRow(CutShortSearch, "sidebar", "Loading", 1)]
    [DataRow(CutShortSearch, "Export dialog", "sidebar", 0)]
    [DataRow(SharedNameSearch, "Export dialog", "Loading", 0)]
    public async Task WaitFor_Gone_InARoot_AlsoRulesOutTheRootsName_ButKeepsASharedNameAsText(string search, string root, string listed, int expected)
    {
        using var agent = ReactorApp(search, listed);
        var command = GetRequiredService<UiWaitForCommand>();

        Assert.AreEqual(expected, await ParseAndInvokeWithCaptureAsync(command,
            ["Loading", "--root", root, "-a", "TestApp", "--gone", "--timeout", "150"]));
    }

    [TestMethod]
    public async Task WaitFor_ANameThatSeveralVisibleElementsShare_IsNotGone_ButItsTextIsStillWaitedFor()
    {
        using var agent = ReactorApp(SharedNameSearch);
        var command = GetRequiredService<UiWaitForCommand>();

        Assert.AreEqual(1, await ParseAndInvokeWithCaptureAsync(command, ["Loading", "-a", "TestApp", "--gone", "--timeout", "1000"]));
        Assert.Contains("2 rendered Reactor elements are named 'Loading'", ConsoleStdErr.ToString());

        var polls = 0;
        _fakeUia.OnFindSingle = () => _fakeUia.FindSingleResult = ++polls > 1 ? new UiElement { Selector = "lbl-loading-1111" } : null;
        Assert.AreEqual(0, await ParseAndInvokeWithCaptureAsync(command, ["Loading", "--type", "Text", "-a", "TestApp", "--timeout", "5000"]));
    }

    [TestMethod]
    [DataRow(true, "Could not tell whether 'loadingRing' is gone")]
    [DataRow(false, "Could not tell whether 'loadingRing' is there")]
    public async Task WaitFor_IncompleteDevToolsSearch_SaysWhyAtTheTimeout(bool gone, string expected)
    {
        var incomplete = new InvalidOperationException("This app has too many elements.");
        incomplete.Data[Services.DevTools.DevToolsSelectorUiAutomation.IncompleteKey] = true;
        _fakeUia.FindSingleThrow = incomplete;
        var command = GetRequiredService<UiWaitForCommand>();
        string[] args = ["loadingRing", "-a", "TestApp", "--timeout", "150"];

        Assert.AreEqual(1, await ParseAndInvokeWithCaptureAsync(command, gone ? [.. args, "--gone"] : args));

        Assert.Contains(expected, ConsoleStdErr.ToString());
        Assert.Contains("too many elements", ConsoleStdErr.ToString());
    }

    [TestMethod]
    public async Task WaitFor_Value_WithProperty_NonJson_Matches()
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "Edit", Name = "Field", Selector = "edit-1" };
        _fakeUia.PropertiesResult = new Dictionary<string, object?> { ["Name"] = "Ready" };

        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command,
            ["edit-1", "-a", "TestApp", "--value", "Ready", "--property", "Name", "--timeout", "1000"]);

        Assert.AreEqual(0, exitCode);
    }

    [TestMethod]
    public async Task WaitFor_Value_SmartFallback_Contains_Json_Matches()
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "Document", Name = "Doc", Selector = "doc-1" };
        _fakeUia.GetTextResult = "hello world";

        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command,
            ["doc-1", "-a", "TestApp", "--value", "ELLO", "--contains", "--json", "--timeout", "1000"]);

        Assert.AreEqual(0, exitCode);
        Assert.Contains("\"found\": true", TestAnsiConsole.Output);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task WaitFor_EmptyValue_MatchesFreshOrClearedField(bool clearAfterEditing)
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "Edit", Name = "Title, required", Selector = "edit-1" };
        if (clearAfterEditing)
        {
            _fakeUia.GetTextResults.Enqueue("Edited title");
        }
        _fakeUia.GetTextResult = "";

        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command,
            ["edit-1", "-a", "TestApp", "--value", "", "--json", "--timeout", "2000"]);

        Assert.AreEqual(0, exitCode);
        using var document = System.Text.Json.JsonDocument.Parse(TestAnsiConsole.Output);
        Assert.IsTrue(document.RootElement.GetProperty("found").GetBoolean());
        Assert.IsFalse(document.RootElement.GetProperty("timedOut").GetBoolean());
        Assert.AreEqual(clearAfterEditing ? 1 : 0, _fakePollDelay.CallCount);
    }

    [TestMethod]
    public async Task WaitFor_Timeout_Json_ReturnsError()
    {
        _fakeUia.FindSingleResult = null; // never appears
        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["#el", "-a", "TestApp", "--json", "--timeout", "150"]);
        Assert.AreEqual(1, exitCode);
        Assert.Contains("\"timedOut\": true", TestAnsiConsole.Output);
    }

    [TestMethod]
    public async Task WaitFor_Cancelled_ReturnsError()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel(); // pre-cancelled → ThrowIfCancellationRequested trips on the first poll
        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["#el", "-a", "TestApp", "--timeout", "1000"], cts.Token);
        Assert.AreEqual(1, exitCode);
    }

    [TestMethod]
    public async Task WaitFor_Com_ReturnsError()
    {
        // FindSingle exceptions are swallowed by the inner catch, so drive the COM path via GetText
        // (the smart-fallback value read), which is inside the outer try.
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "Document", Name = "Doc" };
        _fakeUia.GetTextThrow = FakeComException;

        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["#el", "-a", "TestApp", "--value", "x", "--timeout", "1000"]);
        Assert.AreEqual(1, exitCode);
    }

    [TestMethod]
    public async Task WaitFor_Generic_ReturnsError()
    {
        _fakeTargetResolver.ResolveThrow = FakeGenericException;
        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["#el", "-a", "TestApp", "--timeout", "1000"]);
        Assert.AreEqual(1, exitCode);
    }

    // ---- Retry-loop continuations (the poll-again paths), driven deterministically through the
    //      IPollDelay seam + stateful fakes so no wall-clock timing is involved. -----------------

    [TestMethod]
    public async Task WaitFor_Appear_TransientFindFailure_KeepsPollingThenSucceeds()
    {
        // The first poll's FindSingleElementAsync throws (element not ready yet); the loop's per-poll
        // catch swallows it (element = null) and keeps polling. The element resolves on the next poll,
        // so wait-for succeeds — covers the catch → keep-polling continuation.
        _fakeUia.FindSingleThrowCount = 1; // throw once, then behave normally
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "Button", Name = "OK", Selector = "btn-ok" };

        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["btn-ok", "-a", "TestApp", "--timeout", "2000"]);

        Assert.AreEqual(0, exitCode);
        Assert.IsTrue(_fakePollDelay.CallCount >= 1,
            "the transient failure must drive at least one keep-polling continuation");
    }

    [TestMethod]
    public async Task WaitFor_Gone_PresentThenAbsent_KeepsPollingUntilGone()
    {
        // --gone with the element still present on the first poll: the loop must NOT return yet (present
        // ≠ gone) and keep polling; when it disappears on the next poll wait-for succeeds — covers the
        // gone-branch present → keep-polling continuation.
        var seq = new Queue<UiElement?>();
        seq.Enqueue(new UiElement { Id = "e0", Type = "Window", Selector = "panel-1" }); // present on poll 1
        seq.Enqueue(null);                                                               // gone on poll 2
        _fakeUia.MovingResults["panel-1"] = seq;

        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command,
            ["panel-1", "-a", "TestApp", "--gone", "--timeout", "2000"]);

        Assert.AreEqual(0, exitCode);
        Assert.IsTrue(_fakePollDelay.CallCount >= 1,
            "the still-present element must drive a keep-polling continuation before it disappears");
    }

    [TestMethod]
    public async Task WaitFor_Value_ChangesAcrossPolls_KeepsPollingUntilMatch()
    {
        // --value with the smart get-text fallback: the value is "old" on the first poll (no match →
        // keep polling) and becomes "target" on the next poll → match → success. Covers the
        // value-not-yet-matched continuation the first-poll-match tests never reach.
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "Edit", Name = "Field", Selector = "edit-1" };
        _fakeUia.GetTextResults.Enqueue("old");    // poll 1 — no match
        _fakeUia.GetTextResults.Enqueue("target"); // poll 2 — match

        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command,
            ["edit-1", "-a", "TestApp", "--value", "target", "--json", "--timeout", "2000"]);

        Assert.AreEqual(0, exitCode);
        Assert.Contains("\"found\": true", TestAnsiConsole.Output);
        Assert.IsTrue(_fakePollDelay.CallCount >= 1,
            "the value-not-yet-matched poll must drive a keep-polling continuation");
    }

    [TestMethod]
    public async Task WaitFor_Value_Mismatch_Timeout_ReportsActualValue()
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "Text", Name = "PreviewSummary", Selector = "PreviewSummary" };
        _fakeUia.GetTextResult = "markers=0";

        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command,
            ["PreviewSummary", "-a", "TestApp", "--value", "markers=1", "--timeout", "150"]);

        Assert.AreEqual(1, exitCode);
        var stderr = ConsoleStdErr.ToString();
        Assert.Contains("'PreviewSummary' found, but its value was \"markers=0\" (expected \"markers=1\") after 150ms", stderr);
        Assert.IsFalse(stderr.Contains("not found", StringComparison.Ordinal), stderr);
    }

    [TestMethod]
    public async Task WaitFor_Value_NotFound_Timeout_ReportsNotFound()
    {
        _fakeUia.FindSingleResult = null;

        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command,
            ["NoSuchThing", "-a", "TestApp", "--value", "markers=1", "--timeout", "150"]);

        Assert.AreEqual(1, exitCode);
        Assert.Contains("'NoSuchThing' not found after 150ms", ConsoleStdErr.ToString());
    }

    [TestMethod]
    public async Task WaitFor_Value_WithPropertyAndContains_Mismatch_ReportsPropertyAndExpectation()
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "Button", Name = "Save", Selector = "BtnSave" };
        _fakeUia.PropertiesResult = new Dictionary<string, object?> { ["IsEnabled"] = "False" };

        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command,
            ["BtnSave", "-a", "TestApp", "--property", "IsEnabled", "--value", "True", "--contains", "--timeout", "150"]);

        Assert.AreEqual(1, exitCode);
        Assert.Contains("'BtnSave' found, but its IsEnabled was \"False\" (expected to contain \"True\") after 150ms",
            ConsoleStdErr.ToString());
    }

    [TestMethod]
    public async Task WaitFor_Value_NullActualValue_Timeout_ReportsNone()
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "Text", Name = "Status", Selector = "Status" };
        _fakeUia.GetTextResult = null;

        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command,
            ["Status", "-a", "TestApp", "--value", "Ready", "--timeout", "150"]);

        Assert.AreEqual(1, exitCode);
        Assert.Contains("'Status' found, but its value was (none) (expected \"Ready\") after 150ms",
            ConsoleStdErr.ToString());
    }

    [TestMethod]
    public async Task WaitFor_Value_ElementDisappearsAfterMismatch_Timeout_ReportsNotFound()
    {
        var seq = new Queue<UiElement?>();
        seq.Enqueue(new UiElement { Id = "e0", Type = "Text", Name = "PreviewSummary", Selector = "PreviewSummary" });
        seq.Enqueue(null);
        _fakeUia.MovingResults["PreviewSummary"] = seq;
        _fakeUia.GetTextResult = "markers=0";

        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command,
            ["PreviewSummary", "-a", "TestApp", "--value", "markers=1", "--timeout", "400"]);

        Assert.AreEqual(1, exitCode);
        Assert.Contains("'PreviewSummary' not found after 400ms", ConsoleStdErr.ToString());
    }

    [TestMethod]
    public async Task WaitFor_Value_EmptyActualValue_Timeout_ReportsEmptyQuotes()
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "Edit", Name = "Field", Selector = "Field" };
        _fakeUia.GetTextResult = "";

        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command,
            ["Field", "-a", "TestApp", "--value", "Ready", "--timeout", "150"]);

        Assert.AreEqual(1, exitCode);
        Assert.Contains("'Field' found, but its value was \"\" (expected \"Ready\") after 150ms",
            ConsoleStdErr.ToString());
    }

    [TestMethod]
    public async Task WaitFor_Value_ChangesAcrossPollsWithoutMatching_Timeout_ReportsLatestValue()
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "Text", Name = "Status", Selector = "Status" };
        _fakeUia.GetTextResults.Enqueue("loading");
        _fakeUia.GetTextResult = "still-loading";

        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command,
            ["Status", "-a", "TestApp", "--value", "ready", "--timeout", "400"]);

        Assert.AreEqual(1, exitCode);
        Assert.Contains("'Status' found, but its value was \"still-loading\" (expected \"ready\") after 400ms",
            ConsoleStdErr.ToString());
    }

    [TestMethod]
    public async Task WaitFor_Value_MultilineAndLongActualValue_Timeout_EscapesAndTruncates()
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "Document", Name = "Doc", Selector = "Doc" };
        _fakeUia.GetTextResult = "line1\r\nline2\n" + new string('a', 250);

        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command,
            ["Doc", "-a", "TestApp", "--value", "need\nle", "--contains", "--timeout", "150"]);

        Assert.AreEqual(1, exitCode);
        var stderr = ConsoleStdErr.ToString();
        Assert.Contains("line1\\r\\nline2\\n", stderr);
        Assert.Contains("...\" (expected to contain \"need\\nle\") after 150ms", stderr);
        Assert.IsFalse(stderr.Contains(new string('a', 210), StringComparison.Ordinal), stderr);
    }

    [TestMethod]
    public async Task WaitFor_Value_TruncatesBeforeSurrogatePairBoundary()
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "Document", Name = "Doc", Selector = "Doc" };
        // Place a UTF-16 surrogate pair (😀) straddling the 200-char boundary: indices 199 and 200.
        _fakeUia.GetTextResult = new string('x', 199) + "\U0001F600" + "tail";

        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command,
            ["Doc", "-a", "TestApp", "--value", "other", "--timeout", "150"]);

        Assert.AreEqual(1, exitCode);
        var stderr = ConsoleStdErr.ToString();
        Assert.Contains($"\"{new string('x', 199)}...\"", stderr);
        Assert.IsFalse(stderr.Any(char.IsSurrogate), stderr);
    }

    [TestMethod]
    public async Task WaitFor_Value_ConstrainedElementDisappearsDuringRead_Timeout_ReportsNotFound()
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "Text", Name = "PreviewSummary", Selector = "PreviewSummary" };
        _fakeUia.GetTextResult = "markers=0";
        var polls = 0;
        _fakeUia.OnFindSingle = () =>
        {
            polls++;
            if (polls >= 2)
            {
                _fakeUia.GetTextThrow = new UiElementNotFoundException("Element disappeared during read.");
            }
        };

        var command = GetRequiredService<UiWaitForCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command,
            ["PreviewSummary", "-a", "TestApp", "--type", "Text", "--value", "markers=1", "--timeout", "400"]);

        Assert.AreEqual(1, exitCode);
        Assert.IsTrue(polls >= 2, "must exercise at least two polls");
        Assert.Contains("not found after 400ms", ConsoleStdErr.ToString());
    }
}

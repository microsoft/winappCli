// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using WinApp.Cli.Commands;
using WinApp.Cli.Models;

namespace WinApp.Cli.Tests;

public partial class UiCommandTests
{
    // ---------------------------------------------------------------------
    // drag (#498) — mouse drag gesture: drag <from> <to>, each a selector
    // (element center) or screen x,y coordinates
    // ---------------------------------------------------------------------

    [TestMethod]
    public async Task Drag_RightButton_SetsButton()
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "Image", Selector = "img-canvas-1234", X = 0, Y = 0, Width = 100, Height = 100 };

        var command = GetRequiredService<UiDragCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["img-canvas-1234", "200,200", "-a", "TestApp", "--right", "--json"]);
        Assert.AreEqual(0, exitCode);

        Assert.AreEqual(1, _fakeMouse.DragCalls.Count);
        Assert.IsTrue(_fakeMouse.DragCalls[0].RightButton);

        var result = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(TestAnsiConsole.Output);
        Assert.AreEqual("right", result.GetProperty("button").GetString());
    }

    [TestMethod]
    public async Task Drag_MissingApp_ReturnsError()
    {
        var command = GetRequiredService<UiDragCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["100,100", "200,200", "--json"]);
        Assert.AreEqual(1, exitCode);
        Assert.AreEqual(0, _fakeMouse.DragCalls.Count);
    }

    [TestMethod]
    public async Task Drag_MissingArgs_ReturnsError()
    {
        var command = GetRequiredService<UiDragCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["-a", "TestApp", "--json"]);
        Assert.AreEqual(1, exitCode);
        Assert.AreEqual(0, _fakeMouse.DragCalls.Count);
    }

    // ---- drag <from> <to> where each is a selector (center) or x,y screen coords ----

    [TestMethod]
    public async Task Drag_TwoArg_SelectorToCoordinates_UsesElementCenter()
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "Image", Selector = "img-canvas-1234", X = 50, Y = 60, Width = 200, Height = 200 };

        var command = GetRequiredService<UiDragCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["img-canvas-1234", "300,400", "-a", "TestApp", "--json"]);
        Assert.AreEqual(0, exitCode);

        var result = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(TestAnsiConsole.Output);
        Assert.AreEqual("img-canvas-1234", result.GetProperty("from").GetString());
        Assert.AreEqual("300,400", result.GetProperty("to").GetString());
        Assert.AreEqual(150, result.GetProperty("fromX").GetInt32());  // 50 + 200/2
        Assert.AreEqual(160, result.GetProperty("fromY").GetInt32());  // 60 + 200/2
        Assert.AreEqual(300, result.GetProperty("toX").GetInt32());
        Assert.AreEqual(400, result.GetProperty("toY").GetInt32());

        Assert.AreEqual(1, _fakeMouse.DragCalls.Count);
        var drag = _fakeMouse.DragCalls[0];
        Assert.AreEqual(150, drag.FromX);
        Assert.AreEqual(160, drag.FromY);
        Assert.AreEqual(300, drag.ToX);
        Assert.AreEqual(400, drag.ToY);
    }

    [TestMethod]
    public async Task Drag_TwoArg_CoordinatesToCoordinates_NoElementLookup()
    {
        // Both endpoints are bare coordinates, so no element is resolved (FindSingleResult stays null).
        _fakeUia.FindSingleResult = null;

        var command = GetRequiredService<UiDragCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["100,200", "300,400", "-a", "TestApp", "--json"]);
        Assert.AreEqual(0, exitCode);

        var result = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(TestAnsiConsole.Output);
        Assert.AreEqual("100,200", result.GetProperty("from").GetString());
        Assert.AreEqual("300,400", result.GetProperty("to").GetString());
        Assert.AreEqual(100, result.GetProperty("fromX").GetInt32());
        Assert.AreEqual(200, result.GetProperty("fromY").GetInt32());
        Assert.AreEqual(300, result.GetProperty("toX").GetInt32());
        Assert.AreEqual(400, result.GetProperty("toY").GetInt32());

        Assert.AreEqual(1, _fakeMouse.DragCalls.Count);
        var drag = _fakeMouse.DragCalls[0];
        Assert.AreEqual(100, drag.FromX);
        Assert.AreEqual(200, drag.FromY);
        Assert.AreEqual(300, drag.ToX);
        Assert.AreEqual(400, drag.ToY);
    }

    [TestMethod]
    public async Task Drag_TwoArg_SelectorToSelector_UsesBothCenters()
    {
        // Distinct from/to elements (via the per-call queue) so reusing one endpoint for both would fail.
        _fakeUia.FindSingleResults.Enqueue(new UiElement { Id = "e0", Type = "ListItem", Selector = "row-1111", X = 10, Y = 20, Width = 100, Height = 80 });   // center 60,60
        _fakeUia.FindSingleResults.Enqueue(new UiElement { Id = "e1", Type = "ListItem", Selector = "row-2222", X = 200, Y = 300, Width = 40, Height = 60 });  // center 220,330

        var command = GetRequiredService<UiDragCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["row-1111", "row-2222", "-a", "TestApp", "--json"]);
        Assert.AreEqual(0, exitCode);

        var result = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(TestAnsiConsole.Output);
        Assert.AreEqual("row-1111", result.GetProperty("from").GetString());
        Assert.AreEqual("row-2222", result.GetProperty("to").GetString());
        Assert.AreEqual(60, result.GetProperty("fromX").GetInt32());   // 10 + 100/2
        Assert.AreEqual(60, result.GetProperty("fromY").GetInt32());   // 20 + 80/2
        Assert.AreEqual(220, result.GetProperty("toX").GetInt32());    // 200 + 40/2
        Assert.AreEqual(330, result.GetProperty("toY").GetInt32());    // 300 + 60/2

        Assert.AreEqual(1, _fakeMouse.DragCalls.Count);
        var drag = _fakeMouse.DragCalls[0];
        Assert.AreEqual(60, drag.FromX);
        Assert.AreEqual(60, drag.FromY);
        Assert.AreEqual(220, drag.ToX);
        Assert.AreEqual(330, drag.ToY);
    }

    [TestMethod]
    public async Task Drag_TwoArg_CoordinatesToSelector_ResolvesOnlyTo()
    {
        // from is bare coords (no lookup); to is a selector resolving to its center.
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "ListItem", Selector = "row-2222", X = 200, Y = 300, Width = 40, Height = 60 };

        var command = GetRequiredService<UiDragCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["100,200", "row-2222", "-a", "TestApp", "--json"]);
        Assert.AreEqual(0, exitCode);

        var result = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(TestAnsiConsole.Output);
        Assert.AreEqual("100,200", result.GetProperty("from").GetString());
        Assert.AreEqual("row-2222", result.GetProperty("to").GetString());
        Assert.AreEqual(100, result.GetProperty("fromX").GetInt32());
        Assert.AreEqual(200, result.GetProperty("fromY").GetInt32());
        Assert.AreEqual(220, result.GetProperty("toX").GetInt32());   // 200 + 40/2
        Assert.AreEqual(330, result.GetProperty("toY").GetInt32());   // 300 + 60/2

        Assert.AreEqual(1, _fakeMouse.DragCalls.Count);
    }

    [TestMethod]
    public async Task Drag_TwoArg_ToSelectorNotFound_ReturnsError()
    {
        // from resolves fine; the second (to) selector lookup returns null → error, no drag.
        _fakeUia.FindSingleResults.Enqueue(new UiElement { Id = "e0", Type = "ListItem", Selector = "row-1111", X = 10, Y = 20, Width = 100, Height = 80 });
        _fakeUia.FindSingleResults.Enqueue(null);

        var command = GetRequiredService<UiDragCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["row-1111", "missing-9999", "-a", "TestApp", "--json"]);
        Assert.AreEqual(1, exitCode);
        Assert.AreEqual(0, _fakeMouse.DragCalls.Count);
    }

    [TestMethod]
    public async Task Drag_TwoArg_MissingTo_ReturnsError()
    {
        var command = GetRequiredService<UiDragCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["100,200", "-a", "TestApp", "--json"]);
        Assert.AreEqual(1, exitCode);
        Assert.AreEqual(0, _fakeMouse.DragCalls.Count);
    }

    [TestMethod]
    public async Task Drag_TwoArg_SelectorEndpointNotFound_ReturnsError()
    {
        _fakeUia.FindSingleResult = null;

        var command = GetRequiredService<UiDragCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["missing-0000", "300,400", "-a", "TestApp", "--json"]);
        Assert.AreEqual(1, exitCode);
        Assert.AreEqual(0, _fakeMouse.DragCalls.Count);
    }

    [TestMethod]
    public async Task Drag_TwoArg_ZeroSizeSelector_ReturnsError()
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "Image", Selector = "img-zero-0000", X = 10, Y = 20, Width = 0, Height = 0 };

        var command = GetRequiredService<UiDragCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["img-zero-0000", "300,400", "-a", "TestApp", "--json"]);
        Assert.AreEqual(1, exitCode);
        Assert.AreEqual(0, _fakeMouse.DragCalls.Count);
    }

    // ---- --hold-ms / --dwell-ms: press-and-hold (long-press) and drop-target dwell ----

    [TestMethod]
    public async Task Drag_HoldMs_FlowsToMouseInput()
    {
        // from == to with --hold-ms is a press-and-hold / long-press gesture.
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "Button", Selector = "btn-tile-9001", X = 100, Y = 100, Width = 80, Height = 40 };

        var command = GetRequiredService<UiDragCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["btn-tile-9001", "btn-tile-9001", "-a", "TestApp", "--hold-ms", "600", "--json"]);
        Assert.AreEqual(0, exitCode);

        Assert.AreEqual(1, _fakeMouse.DragCalls.Count);
        var drag = _fakeMouse.DragCalls[0];
        Assert.AreEqual(600, drag.HoldMs);
        Assert.AreEqual(0, drag.DwellMs);
        Assert.AreEqual(140, drag.FromX); // 100 + 80/2
        Assert.AreEqual(140, drag.ToX);   // same element → long-press, no movement

        var result = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(TestAnsiConsole.Output);
        Assert.AreEqual(600, result.GetProperty("holdMs").GetInt32());
        Assert.AreEqual(0, result.GetProperty("dwellMs").GetInt32());
    }

    [TestMethod]
    public async Task Drag_DwellMs_FlowsToMouseInput()
    {
        // --dwell-ms holds at the destination so a drop target / merge overlay can latch before release.
        var command = GetRequiredService<UiDragCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["100,100", "300,300", "-a", "TestApp", "--dwell-ms", "350", "--json"]);
        Assert.AreEqual(0, exitCode);

        Assert.AreEqual(1, _fakeMouse.DragCalls.Count);
        var drag = _fakeMouse.DragCalls[0];
        Assert.AreEqual(0, drag.HoldMs);
        Assert.AreEqual(350, drag.DwellMs);

        var result = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(TestAnsiConsole.Output);
        Assert.AreEqual(350, result.GetProperty("dwellMs").GetInt32());
    }

    [TestMethod]
    public async Task Drag_HoldAndDwell_BothFlow()
    {
        var command = GetRequiredService<UiDragCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["100,100", "300,300", "-a", "TestApp", "--hold-ms", "120", "--dwell-ms", "200", "--json"]);
        Assert.AreEqual(0, exitCode);

        var drag = _fakeMouse.DragCalls[0];
        Assert.AreEqual(120, drag.HoldMs);
        Assert.AreEqual(200, drag.DwellMs);
    }

    [TestMethod]
    public async Task Drag_DefaultHoldAndDwell_AreZero()
    {
        var command = GetRequiredService<UiDragCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["100,100", "300,300", "-a", "TestApp", "--json"]);
        Assert.AreEqual(0, exitCode);

        var drag = _fakeMouse.DragCalls[0];
        Assert.AreEqual(0, drag.HoldMs);
        Assert.AreEqual(0, drag.DwellMs);
    }

    [TestMethod]
    [DataRow("--hold-ms")]
    [DataRow("--dwell-ms")]
    public async Task Drag_NegativeHoldOrDwell_ReturnsError(string option)
    {
        var command = GetRequiredService<UiDragCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["100,100", "300,300", "-a", "TestApp", option, "-5", "--json"]);
        Assert.AreEqual(1, exitCode);
        Assert.AreEqual(0, _fakeMouse.DragCalls.Count);
    }

    [TestMethod]
    public async Task Drag_ForegroundGuardDenies_AbortsWithoutDragging()
    {
        // The drag must consult the foreground guard before the button-down; a denial (e.g. a locked
        // desktop or the wrong window in front) aborts without injecting anything (M5).
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "Image", Selector = "img-canvas-1234", X = 0, Y = 0, Width = 100, Height = 100, WindowHandle = 7777 };
        _fakeForeground.Allow = false;
_fakeForeground.DenyReason = ForegroundCheck.ForegroundNotTarget;

        var command = GetRequiredService<UiDragCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["img-canvas-1234", "200,200", "-a", "TestApp", "--json"]);

        Assert.AreEqual(1, exitCode);
        Assert.AreEqual(0, _fakeMouse.DragCalls.Count, "no drag should be injected when the foreground guard refuses");
        Assert.AreEqual(0, _fakeMouse.MoveCursorCalls.Count, "the gate denies before the cursor is positioned");
        Assert.AreEqual(1, _fakeForeground.Calls.Count);
        Assert.Contains("refusing to drag", ConsoleStdErr.ToString(),
            "the refusal must name the action the command was attempting");
    }

    [TestMethod]
    public async Task Drag_FromMovesDuringSettle_ReturnsTargetMoved()
    {
        // F3/N5 residual race for the drag from-point: ResolveStableAsync sees it settle (two equal reads),
        // but it drifts during the cursor-settle window before the button-down. The post-settle confirm read
        // must catch the drift and refuse rather than press on empty space (M6). Sequence: initial + stable
        // re-read at X=100, then the confirm read finds X=500.
        const string sel = "row-drift-1234";
        var seq = new Queue<UiElement?>();
        seq.Enqueue(new UiElement { Id = "e0", Type = "ListItem", Selector = sel, X = 100, Y = 20, Width = 40, Height = 30 }); // initial resolve
        seq.Enqueue(new UiElement { Id = "e0", Type = "ListItem", Selector = sel, X = 100, Y = 20, Width = 40, Height = 30 }); // stabilize re-read: settles
        seq.Enqueue(new UiElement { Id = "e0", Type = "ListItem", Selector = sel, X = 500, Y = 20, Width = 40, Height = 30 }); // confirm read: drifted
        _fakeUia.MovingResults[sel] = seq;

        var command = GetRequiredService<UiDragCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, [sel, "300,400", "-a", "TestApp", "--json"]);

        Assert.AreEqual(1, exitCode);
        Assert.AreEqual(0, _fakeMouse.DragCalls.Count, "no button-down should fire when the from-point drifted during the settle");
        Assert.AreEqual(1, _fakeMouse.MoveCursorCalls.Count, "the cursor was positioned before the confirm read");
    }

    [TestMethod]
    [DataRow(1, "before-cursor", false)]
    [DataRow(2, "before-button-down", true)]
    public async Task Drag_ForegroundDenial_RetainsGateAndRequestObservations(
        int rejectingCall, string expectedGate, bool requestSucceeded)
    {
        _fakeTargetResolver.TargetResult.WindowHandle = 4242;
        _fakeUia.FindSingleResult = new UiElement
        {
            Type = "Image", Selector = "ContentSizer.Sizer", X = 100, Y = 200,
            Width = 540, Height = 17, WindowHandle = 7777
        };
        _fakeDesktopForeground.ForegroundRequestSucceeds = requestSucceeded;
        _fakeSystemQuery.ForegroundWindowResult = requestSucceeded ? 7777 : 9000;
        _fakeSystemQuery.ProcessIdByHwnd[9000] = 42;
        var observedAt = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        _fakeForeground.Snapshot = new ForegroundCheckSnapshot(
            observedAt, 7777, 7000, true, 8800, observedAt.AddMilliseconds(1), 9900,
            observedAt.AddMilliseconds(2), 1234, 1234, 88, 99);
        _fakeForeground.CheckResult = _ =>
        {
            // A later query must not replace either the request observation or the guard's snapshot.
            _fakeSystemQuery.ForegroundWindowResult = 5555;
            return _fakeForeground.Calls.Count == rejectingCall
                ? ForegroundCheck.ForegroundNotTarget : ForegroundCheck.Proceed;
        };

        var command = GetRequiredService<UiDragCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command,
            ["ContentSizer.Sizer", "1302,893", "-w", "4242", "--json"]);

        Assert.AreEqual(1, exitCode);
        Assert.AreEqual(0, _fakeMouse.DragCalls.Count);
        Assert.AreEqual(rejectingCall - 1, _fakeMouse.MoveCursorCalls.Count);
        Assert.AreEqual(rejectingCall, _fakeForeground.Calls.Count);
        Assert.AreSequenceEqual(new long[] { 7777 }, _fakeDesktopForeground.ForegroundRequests,
            "Diagnostics must not add another activation request.");
        Assert.IsTrue(string.IsNullOrWhiteSpace(TestAnsiConsole.Output), "A refusal must not emit a drag success.");

        var stderr = ConsoleStdErr.ToString();
        var result = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(
            stderr.AsSpan(stderr.IndexOf('{')).TrimEnd());
        var error = result.GetProperty("error");
        Assert.AreEqual("code,details,message",
            string.Join(',', error.EnumerateObject().Select(p => p.Name).Order()));
        Assert.AreEqual("foreground_not_target", error.GetProperty("code").GetString());
        Assert.AreEqual(
            "Target window is not in the foreground — refusing to drag to avoid acting on the wrong window. Run 'winapp ui focus -w 7777' to bring it forward, check for a blocking dialog, then retry.",
            error.GetProperty("message").GetString());
        Assert.AreEqual(System.Text.Json.JsonValueKind.String, error.GetProperty("details").ValueKind);
        var details = error.GetProperty("details").GetString()!;
        Assert.Contains($"gate={expectedGate};", details);
        Assert.Contains("comparedAtUtc=2026-01-02T03:04:05.0000000+00:00;", details);
        Assert.Contains("targetHwnd=7777; rootHwnd=7000; rootWasCompared=True; foregroundHwnd=8800;", details);
        Assert.Contains("classificationForegroundHwnd=9900;", details);
        Assert.Contains("targetPid=1234; rootPid=1234; foregroundPid=88; classificationForegroundPid=99;", details);
        Assert.Contains("ownershipMetadata=queried-after-decision;", details);
        Assert.Contains("requestedWindowHwnd=4242; resolvedWindowHwnd=4242; resolvedPid=1234;", details);
        Assert.Contains("requestTargetHwnd=7777;", details);
        Assert.Contains($"requestSucceeded={requestSucceeded};", details);
        Assert.Contains($"requestForegroundHwnd={(requestSucceeded ? 7777 : 9000)};", details);
        Assert.Contains($"requestForegroundPid={(requestSucceeded ? 1234 : 42)}", details);
    }

    [TestMethod]
    [DataRow("100,")]
    [DataRow("100,200,300")]
    [DataRow("100,abc")]
    public async Task Drag_MalformedCoordinates_ReturnsErrorNotElementLookup(string badPoint)
    {
        // A comma-separated token that isn't a valid x,y pair must be rejected as bad coordinates, not
        // silently treated as a selector (M7). A valid element is configured on purpose: without the
        // coordinate-shape check the malformed token would resolve to it and the drag would wrongly run.
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "Image", Selector = "img-1", X = 0, Y = 0, Width = 100, Height = 100 };

        var command = GetRequiredService<UiDragCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, [badPoint, "300,400", "-a", "TestApp", "--json"]);

        Assert.AreEqual(1, exitCode);
        Assert.AreEqual(0, _fakeMouse.DragCalls.Count, "a malformed coordinate token must not fall through to a selector lookup");
    }

    // ---------------------------------------------------------------------
    // scroll --wheel (#498) — synthetic mouse-wheel input
    // ---------------------------------------------------------------------

    [TestMethod]
    public async Task Scroll_Wheel_SendsWheelDeltaAtElementCenter()
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "List", Selector = "lst-items-1234", X = 50, Y = 60, Width = 120, Height = 40 };

        var command = GetRequiredService<UiScrollCommand>();
        // --wheel is in notches; -1 notch scales to the -120 WHEEL_DELTA the OS wheel consumes.
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["lst-items-1234", "-a", "TestApp", "--wheel", "-1", "--json"]);
        Assert.AreEqual(0, exitCode);

        Assert.AreEqual(1, _fakeMouse.ScrollWheelCalls.Count);
        var wheel = _fakeMouse.ScrollWheelCalls[0];
        Assert.AreEqual(110, wheel.ScreenX); // 50 + 120/2
        Assert.AreEqual(80, wheel.ScreenY);  // 60 + 40/2
        Assert.AreEqual(-120, wheel.Delta);  // -1 notch * 120 (WHEEL_DELTA)

        var result = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(TestAnsiConsole.Output);
        Assert.AreEqual(-1, result.GetProperty("wheel").GetInt32()); // echoes the notch count the caller passed
    }

    [TestMethod]
    public async Task Scroll_Wheel_MultipleNotches_ScaleByWheelDelta()
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "List", Selector = "lst-items-1234", X = 0, Y = 0, Width = 100, Height = 100 };

        var command = GetRequiredService<UiScrollCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["lst-items-1234", "-a", "TestApp", "--wheel", "3", "--json"]);
        Assert.AreEqual(0, exitCode);

        Assert.AreEqual(1, _fakeMouse.ScrollWheelCalls.Count);
        Assert.AreEqual(360, _fakeMouse.ScrollWheelCalls[0].Delta); // 3 notches * 120
    }

    [TestMethod]
    public async Task Scroll_NoDirectionToOrWheel_ReturnsError()
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "List", Selector = "lst-items-1234", X = 0, Y = 0, Width = 100, Height = 100 };

        var command = GetRequiredService<UiScrollCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["lst-items-1234", "-a", "TestApp", "--json"]);
        Assert.AreEqual(1, exitCode);
        Assert.AreEqual(0, _fakeMouse.ScrollWheelCalls.Count);
    }

    [TestMethod]
    public async Task Scroll_Wheel_ZeroSizeElement_ReturnsError()
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "List", Selector = "lst-tiny-0000", X = 10, Y = 20, Width = 0, Height = 0 };

        var command = GetRequiredService<UiScrollCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["lst-tiny-0000", "-a", "TestApp", "--wheel", "-1", "--json"]);
        Assert.AreEqual(1, exitCode);
        Assert.AreEqual(0, _fakeMouse.ScrollWheelCalls.Count);
    }

    [TestMethod]
    public async Task Scroll_ConflictingModes_ReturnsError()
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "List", Selector = "lst-items-1234", X = 0, Y = 0, Width = 100, Height = 100 };

        var command = GetRequiredService<UiScrollCommand>();
        // --wheel and --direction are mutually exclusive; specifying both must fail rather than
        // silently preferring --wheel.
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["lst-items-1234", "-a", "TestApp", "--wheel", "-1", "--direction", "down", "--json"]);
        Assert.AreEqual(1, exitCode);
        Assert.AreEqual(0, _fakeMouse.ScrollWheelCalls.Count);
    }

    [TestMethod]
    public async Task Scroll_Wheel_ForegroundGuardDenies_AbortsWithoutScrolling()
    {
        // The wheel inject must consult the foreground guard first; a denial aborts without injecting (M5).
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "List", Selector = "lst-items-1234", X = 50, Y = 60, Width = 120, Height = 40, WindowHandle = 7777 };
        _fakeForeground.Allow = false;
_fakeForeground.DenyReason = ForegroundCheck.ForegroundNotTarget;

        var command = GetRequiredService<UiScrollCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["lst-items-1234", "-a", "TestApp", "--wheel", "-1", "--json"]);

        Assert.AreEqual(1, exitCode);
        Assert.AreEqual(0, _fakeMouse.ScrollWheelCalls.Count, "no wheel should be injected when the foreground guard refuses");
        Assert.AreEqual(1, _fakeForeground.Calls.Count);
        Assert.Contains("refusing to scroll --wheel", ConsoleStdErr.ToString(),
            "the refusal must name the action the command was attempting");
    }

    // ---------------------------------------------------------------------
    // scroll --wheel-horizontal (#1092) — synthetic horizontal (tilt) wheel input
    // ---------------------------------------------------------------------

    [TestMethod]
    public async Task Scroll_WheelHorizontal_SendsHorizontalDeltaAtElementCenter()
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "List", Selector = "lst-items-1234", X = 50, Y = 60, Width = 120, Height = 40 };

        var command = GetRequiredService<UiScrollCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["lst-items-1234", "-a", "TestApp", "--wheel-horizontal", "3", "--json"]);
        Assert.AreEqual(0, exitCode);

        Assert.AreEqual(1, _fakeMouse.ScrollWheelCalls.Count);
        var wheel = _fakeMouse.ScrollWheelCalls[0];
        Assert.IsTrue(wheel.Horizontal);
        Assert.AreEqual(110, wheel.ScreenX);
        Assert.AreEqual(80, wheel.ScreenY);
        Assert.AreEqual(360, wheel.Delta); // 3 notches right * 120 (WHEEL_DELTA)

        var result = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(TestAnsiConsole.Output);
        Assert.AreEqual(3, result.GetProperty("wheelHorizontal").GetInt32());
    }

    [TestMethod]
    public async Task Scroll_Wheel_IsVertical()
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "List", Selector = "lst-items-1234", X = 0, Y = 0, Width = 100, Height = 100 };

        var command = GetRequiredService<UiScrollCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["lst-items-1234", "-a", "TestApp", "--wheel", "1", "--json"]);
        Assert.AreEqual(0, exitCode);

        Assert.AreEqual(1, _fakeMouse.ScrollWheelCalls.Count);
        Assert.IsFalse(_fakeMouse.ScrollWheelCalls[0].Horizontal);
    }

    [TestMethod]
    [DataRow("--wheel", "1")]
    [DataRow("--direction", "left")]
    [DataRow("--to", "top")]
    public async Task Scroll_WheelHorizontal_WithAnotherMode_ReturnsError(string otherOption, string otherValue)
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "List", Selector = "lst-items-1234", X = 0, Y = 0, Width = 100, Height = 100 };

        var command = GetRequiredService<UiScrollCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["lst-items-1234", "-a", "TestApp", "--wheel-horizontal", "-1", otherOption, otherValue, "--json"]);
        Assert.AreEqual(1, exitCode);
        Assert.AreEqual(0, _fakeMouse.ScrollWheelCalls.Count);
    }

    [TestMethod]
    public async Task Scroll_WheelHorizontal_ForegroundGuardDenies_NamesTheOption()
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "List", Selector = "lst-items-1234", X = 50, Y = 60, Width = 120, Height = 40, WindowHandle = 7777 };
        _fakeForeground.Allow = false;
        _fakeForeground.DenyReason = ForegroundCheck.ForegroundNotTarget;

        var command = GetRequiredService<UiScrollCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["lst-items-1234", "-a", "TestApp", "--wheel-horizontal", "-1", "--json"]);

        Assert.AreEqual(1, exitCode);
        Assert.AreEqual(0, _fakeMouse.ScrollWheelCalls.Count);
        Assert.Contains("refusing to scroll --wheel-horizontal", ConsoleStdErr.ToString());
    }

    // ---------------------------------------------------------------------
    // click / hover --at x,y (#1091) — act on a screen point instead of an element
    // ---------------------------------------------------------------------

    [TestMethod]
    [DataRow(new string[0], false, false, "click")]
    [DataRow(new[] { "--right" }, false, true, "right-click")]
    [DataRow(new[] { "--double" }, true, false, "double-click")]
    [DataRow(new[] { "--modifiers", "ctrl,alt", "--right" }, false, true, "ctrl+alt+right-click")]
    public async Task Click_At_ClicksThePointWithoutElementLookup(string[] extra, bool expectDouble, bool expectRight, string expectType)
    {
        _fakeTargetResolver.TargetResult.WindowHandle = 4242;
        // No element is configured: an element lookup would fail with element_not_found.
        _fakeUia.FindSingleResult = null;

        var command = GetRequiredService<UiClickCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["--at", "150,250", "-a", "TestApp", "--json", .. extra]);

        Assert.AreEqual(0, exitCode, ConsoleStdErr.ToString());
        Assert.AreEqual(1, _fakeMouse.ClickCalls.Count);
        var click = _fakeMouse.ClickCalls[0];
        Assert.AreEqual(150, click.ScreenX);
        Assert.AreEqual(250, click.ScreenY);
        Assert.AreEqual(expectDouble, click.DoubleClick);
        Assert.AreEqual(expectRight, click.RightClick);
        Assert.AreEqual(expectType.StartsWith("ctrl+alt+", StringComparison.Ordinal)
            ? ClickModifiers.Control | ClickModifiers.Alt
            : ClickModifiers.None, click.Modifiers);
        Assert.Contains(4242L, _fakeDesktopForeground.ForegroundRequests,
            "the session window is brought to the foreground before the click");
        Assert.IsFalse(_fakeDesktopForeground.LastRequestAllowedRetry, "only ui focus may ask again with mouse input");
        Assert.AreEqual(2, _fakeForeground.Calls.Count, "the foreground guard runs before and after the cursor settles");
        Assert.AreEqual(1, _fakeDesktopLock.DesktopSectionEnters, "the click runs inside a desktop section");

        var result = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(TestAnsiConsole.Output);
        Assert.AreEqual(expectType, result.GetProperty("clickType").GetString());
        Assert.AreEqual(150, result.GetProperty("x").GetInt32());
        Assert.AreEqual(250, result.GetProperty("y").GetInt32());
        Assert.AreEqual(4242L, result.GetProperty("hwnd").GetInt64());
        Assert.IsFalse(result.TryGetProperty("warnings", out _), "an in-window point has no warnings");
    }

    [TestMethod]
    [DataRow("win")]
    [DataRow("ctrl,ctrl")]
    [DataRow(",")]
    public async Task Click_InvalidModifiers_FailsBeforeTouchingTheDesktop(string modifiers)
    {
        var exitCode = await InvokeMouseAtAsync("click", ["--at", "100,100", "-a", "TestApp", "--modifiers", modifiers]);

        Assert.AreEqual(1, exitCode);
        AssertJsonErrorCode("invalid_arguments");
        Assert.AreEqual(0, _fakeDesktopLock.DesktopSectionEnters);
        Assert.AreEqual(0, _fakeMouse.ClickCalls.Count);
    }

    [TestMethod]
    public async Task Click_At_FinalForegroundGateDenies_AbortsWithoutClicking()
    {
        _fakeTargetResolver.TargetResult.WindowHandle = 4242;
        _fakeForeground.DenyOnCallNumber = 2;
        _fakeForeground.DenyReason = ForegroundCheck.ForegroundNotTarget;

        var exitCode = await InvokeMouseAtAsync("click", ["--at", "100,100", "-a", "TestApp"]);

        Assert.AreEqual(1, exitCode);
        AssertJsonErrorCode("foreground_not_target");
        Assert.AreEqual(1, _fakeMouse.MoveCursorCalls.Count, "the cursor was positioned before the final gate");
        Assert.AreEqual(0, _fakeMouse.ClickCalls.Count, "the final gate must abort before the button-down");
    }

    [TestMethod]
    public async Task Hover_At_HoversThePointAndDwells()
    {
        _fakeTargetResolver.TargetResult.WindowHandle = 4242;
        _fakeUia.FindSingleResult = null;

        var command = GetRequiredService<UiHoverCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["--at", "300,400", "-a", "TestApp", "--dwell-time", "0", "--json"]);

        Assert.AreEqual(0, exitCode, ConsoleStdErr.ToString());
        Assert.AreEqual(1, _fakeMouse.HoverCalls.Count);
        Assert.AreEqual(300, _fakeMouse.HoverCalls[0].ScreenX);
        Assert.AreEqual(400, _fakeMouse.HoverCalls[0].ScreenY);
        Assert.AreEqual(1, _fakeForeground.Calls.Count);

        var result = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(TestAnsiConsole.Output);
        Assert.AreEqual(300, result.GetProperty("x").GetInt32());
        Assert.AreEqual(400, result.GetProperty("y").GetInt32());
        Assert.AreEqual(0, result.GetProperty("dwellTimeMs").GetInt32());
    }

    [TestMethod]
    [DataRow("click")]
    [DataRow("hover")]
    public async Task MouseAt_PointOutsideWindow_WarnsAndInjects(string verb)
    {
        _fakeTargetResolver.TargetResult.WindowHandle = 4242;
        // Same as touch/pen --at: a point outside the target window is an advisory, not a failure.
        _fakeUia.WindowRect = new PointerRect(0, 0, 800, 600);

        var exitCode = await InvokeMouseAtAsync(verb, ["--at", "5000,5000", "-a", "TestApp"]);

        Assert.AreEqual(0, exitCode, ConsoleStdErr.ToString());
        Assert.AreEqual(1, _fakeMouse.ClickCalls.Count + _fakeMouse.HoverCalls.Count);
        var result = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(TestAnsiConsole.Output);
        Assert.IsTrue(result.TryGetProperty("warnings", out var warnings));
        Assert.Contains("outside the target window", warnings[0].GetString()!);
    }

    [TestMethod]
    [DataRow("click")]
    [DataRow("hover")]
    public async Task MouseAt_ForegroundGuardDenies_AbortsWithoutInput(string verb)
    {
        _fakeTargetResolver.TargetResult.WindowHandle = 4242;
        _fakeForeground.Allow = false;
        _fakeForeground.DenyReason = ForegroundCheck.ForegroundNotTarget;

        var exitCode = await InvokeMouseAtAsync(verb, ["--at", "100,100", "-a", "TestApp"]);

        Assert.AreEqual(1, exitCode);
        AssertJsonErrorCode("foreground_not_target");
        Assert.AreEqual(0, _fakeMouse.ClickCalls.Count + _fakeMouse.HoverCalls.Count);
    }

    [TestMethod]
    [DataRow("click")]
    [DataRow("hover")]
    public async Task MouseAt_TargetWindowRecycled_RefusesBeforeForeground(string verb)
    {
        _fakeTargetResolver.TargetResult.WindowHandle = 4242;
        // The handle now belongs to a different process: Windows reused it while this command queued.
        _fakeSystemQuery.ProcessIdForWindowResult = 9999;

        var exitCode = await InvokeMouseAtAsync(verb, ["--at", "100,100", "-a", "TestApp"]);

        Assert.AreEqual(1, exitCode);
        AssertJsonErrorCode("stale_element");
        Assert.AreEqual(0, _fakeDesktopForeground.ForegroundRequests.Count);
        Assert.AreEqual(0, _fakeMouse.ClickCalls.Count + _fakeMouse.HoverCalls.Count);
    }

    [TestMethod]
    [DataRow("click")]
    [DataRow("hover")]
    public async Task MouseAt_NoTargetWindow_Refuses(string verb)
    {
        _fakeTargetResolver.TargetResult.WindowHandle = 0;

        var exitCode = await InvokeMouseAtAsync(verb, ["--at", "100,100", "-a", "TestApp"]);

        Assert.AreEqual(1, exitCode);
        AssertJsonErrorCode("no_target");
        Assert.AreEqual(0, _fakeMouse.ClickCalls.Count + _fakeMouse.HoverCalls.Count);
    }

    [TestMethod]
    [DataRow("click", new[] { "btn-1234", "--at", "100,100" }, "not both")]
    [DataRow("hover", new[] { "btn-1234", "--at", "100,100" }, "not both")]
    [DataRow("click", new[] { "--at", "100,100", "--type", "Button" }, "cannot be combined with --at")]
    [DataRow("hover", new[] { "--at", "100,100", "--root", "pane-1" }, "cannot be combined with --at")]
    [DataRow("click", new[] { "--at", "100,abc" }, "valid x,y pair")]
    [DataRow("hover", new[] { "--at", "100" }, "valid x,y pair")]
    public async Task MouseAt_InvalidCombination_ReturnsInvalidArguments(string verb, string[] args, string expected)
    {
        _fakeUia.FindSingleResult = StableButton();

        var exitCode = await InvokeMouseAtAsync(verb, [.. args, "-a", "TestApp"]);

        Assert.AreEqual(1, exitCode);
        AssertJsonErrorCode("invalid_arguments");
        Assert.Contains(expected, ConsoleStdErr.ToString());
        Assert.AreEqual(0, _fakeMouse.ClickCalls.Count + _fakeMouse.HoverCalls.Count);
        Assert.AreEqual(0, _fakeDesktopLock.DesktopSectionEnters, "validation fails before taking the desktop");
    }

    [TestMethod]
    [DataRow("click")]
    [DataRow("hover")]
    public async Task MouseAt_NoSelectorAndNoAt_ReturnsMissingSelector(string verb)
    {
        var exitCode = await InvokeMouseAtAsync(verb, ["-a", "TestApp"]);

        Assert.AreEqual(1, exitCode);
        AssertJsonErrorCode("missing_selector");
        foreach (var target in new[] { "--at", "--type", "--class-name" })
        {
            Assert.Contains(target, ConsoleStdErr.ToString());
        }
    }

    [TestMethod]
    [DataRow("click", "--type", "Button")]
    [DataRow("hover", "--type", "Button")]
    [DataRow("click", "--class-name", "CalendarSurface")]
    public async Task MouseFilterOnly_TargetsTheOneMatchingElement(string verb, string option, string value)
    {
        _fakeUia.FindSingleResult = StableButton();

        var exitCode = await InvokeMouseAtAsync(verb, [option, value, "-a", "TestApp"]);

        Assert.AreEqual(0, exitCode, TestAnsiConsole.Output + ConsoleStdErr);
        Assert.IsTrue(_fakeUia.FindSingleRequireUniqueCalls.All(unique => unique));
        Assert.IsTrue(_fakeUia.Queries.All(q => q.Query is null && q.Slug is null));
        Assert.AreEqual(1, _fakeMouse.ClickCalls.Count + _fakeMouse.HoverCalls.Count);
    }

    /// <summary>Runs click or hover with <paramref name="args"/> plus --json; hover also gets --dwell-time 0.</summary>
    private Task<int> InvokeMouseAtAsync(string verb, string[] args) => verb == "click"
        ? ParseAndInvokeWithCaptureAsync(GetRequiredService<UiClickCommand>(), [.. args, "--json"])
        : ParseAndInvokeWithCaptureAsync(GetRequiredService<UiHoverCommand>(), [.. args, "--dwell-time", "0", "--json"]);
}

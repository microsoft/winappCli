// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Spectre.Console;
using Spectre.Console.Testing;
using WinApp.Cli.Commands;
using WinApp.Cli.Helpers;
using WinApp.Cli.Models;

namespace WinApp.Cli.Tests;

public partial class UiCommandTests
{
    private async Task<int> RunWithMinimizedTargetAsync(System.CommandLine.Command command, string[] args, bool minimized = true)
    {
        _fakeTargetResolver.TargetResult.WindowHandle = 4242;
        _fakeTargetResolver.TargetResult.WindowTitle = "Calculator";
        var previous = UiErrors.s_isWindowMinimized;
        UiErrors.s_isWindowMinimized = hwnd => minimized && hwnd == 4242;
        try
        {
            return await ParseAndInvokeWithCaptureAsync(command, args);
        }
        finally
        {
            UiErrors.s_isWindowMinimized = previous;
        }
    }

    [TestMethod]
    public async Task ElementNotFound_MinimizedTarget_TellsHowToRestoreTheWindow()
    {
        _fakeUia.FindSingleResult = null;

        var exitCode = await RunWithMinimizedTargetAsync(
            GetRequiredService<UiInvokeCommand>(), ["num7Button", "-a", "calculator", "--json"]);

        Assert.AreEqual(1, exitCode);
        AssertJsonErrorCode("element_not_found");
        var error = ConsoleStdErr.ToString();
        Assert.Contains("\"recoveryHint\"", error);
        Assert.Contains("is minimized", error);
        Assert.Contains("focus -w 4242", error);
        Assert.IsEmpty(_fakeDesktopForeground.RestoreRequests, "A failed lookup must not restore the window itself.");
    }

    [TestMethod]
    [DoNotParallelize] // redirects the process-wide Console.Error to capture the JSON error envelope
    [DataRow("touch")]
    [DataRow("pen")]
    public async Task PointerElementNotFound_MinimizedTarget_TellsHowToRestoreTheWindow(string verb)
    {
        _fakeUia.FindSingleResult = null;
        System.CommandLine.Command command = verb == "touch"
            ? GetRequiredService<UiTouchCommand>()
            : GetRequiredService<UiPenCommand>();

        // touch and pen write the JSON error straight to Console.Error.
        var previousErr = Console.Error;
        using var errCapture = new StringWriter();
        Console.SetError(errCapture);
        int exitCode;
        try
        {
            exitCode = await RunWithMinimizedTargetAsync(command, ["num7Button", "-a", "calculator", "--json"]);
        }
        finally
        {
            Console.SetError(previousErr);
        }

        Assert.AreEqual(1, exitCode);
        var error = errCapture.ToString();
        AssertJsonErrorCodeIn(error, "element_not_found");
        Assert.Contains("\"recoveryHint\"", error);
        Assert.Contains("focus -w 4242", error);
        Assert.IsEmpty(_fakeDesktopForeground.RestoreRequests, "A failed lookup must not restore the window itself.");
    }

    [TestMethod]
    public async Task ElementNotFound_VisibleTarget_KeepsSelectorAdvice()
    {
        _fakeUia.FindSingleResult = null;

        var exitCode = await RunWithMinimizedTargetAsync(
            GetRequiredService<UiInvokeCommand>(), ["num7Button", "-a", "calculator", "--json"], minimized: false);

        Assert.AreEqual(1, exitCode);
        Assert.IsFalse(ConsoleStdErr.ToString().Contains("minimized", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task Search_NoMatchesInMinimizedTarget_WarnsHowToRestore()
    {
        _fakeUia.SearchResult = [];
        var previousAmbient = AnsiConsole.Console;
        var ambient = new TestConsole();
        AnsiConsole.Console = ambient;
        int exitCode;
        try
        {
            exitCode = await RunWithMinimizedTargetAsync(
                GetRequiredService<UiSearchCommand>(), ["CalculatorResults", "-a", "calculator"]);
        }
        finally
        {
            AnsiConsole.Console = previousAmbient;
        }

        Assert.AreEqual(1, exitCode);
        Assert.Contains("\"Calculator\" (HWND 4242) is minimized", ambient.Output);
        Assert.Contains("focus -w 4242", ambient.Output);
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, false)]
    [DataRow(true, true)]
    [DataRow(false, true)]
    public async Task Search_Json_EmitsRecoveryOnlyForEmptyMinimizedTarget(bool minimized, bool hasMatches)
    {
        _fakeUia.SearchResult = hasMatches
            ? [new UiElement { Type = "Button", Name = "Seven", Selector = "btn-seven-1" }]
            : [];
        var command = new UiSearchCommand();
        var handler = new UiSearchCommand.Handler(
            _fakeTargetResolver, _fakeUia, GetRequiredService<IUiSelectorParser>(),
            TestAnsiConsole, _fakeDesktopLock, NullLogger<UiSearchCommand>.Instance);
        command.SetAction((result, ct) => handler.InvokeAsync(result, ct));

        var exitCode = await RunWithMinimizedTargetAsync(
            command, ["Seven", "-a", "calculator", "--json"], minimized);

        Assert.AreEqual(hasMatches ? 0 : 1, exitCode);
        using var output = JsonDocument.Parse(TestAnsiConsole.Output);
        var result = output.RootElement;
        Assert.AreEqual(3, result.EnumerateObject().Count());
        Assert.AreEqual(hasMatches ? 1 : 0, result.GetProperty("matchCount").GetInt32());
        Assert.IsFalse(result.GetProperty("hasMore").GetBoolean());
        Assert.AreEqual(hasMatches ? 1 : 0, result.GetProperty("matches").GetArrayLength());
        if (hasMatches)
        {
            Assert.AreEqual("btn-seven-1", result.GetProperty("matches")[0].GetProperty("selector").GetString());
        }

        if (minimized && !hasMatches)
        {
            using var error = JsonDocument.Parse(ConsoleStdErr.ToString());
            var info = error.RootElement.GetProperty("error");
            Assert.AreEqual("element_not_found", info.GetProperty("code").GetString());
            Assert.AreEqual("Seven", info.GetProperty("selector").GetString());
            var hint = info.GetProperty("recoveryHint").GetString();
            Assert.IsNotNull(hint);
            Assert.Contains("is minimized", hint);
            Assert.Contains("focus -w 4242", hint);
        }
        else
        {
            Assert.AreEqual("", ConsoleStdErr.ToString());
        }
        Assert.IsEmpty(_fakeDesktopForeground.RestoreRequests, "Search must not restore the window itself.");
    }

    [TestMethod]
    [DataRow("click", "OK")]
    [DataRow("hover", "OK")]
    [DataRow("drag", "OK", "OK")]
    [DataRow("scroll", "OK", "--wheel", "-1")]
    [DataRow("click", "--at", "100,100")]
    [DataRow("send-keys", "enter", "--via", "send-input")]
    public async Task ScreenInput_MinimizedTarget_RefusesAndTellsHowToRestore(string verb, params string[] args)
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "Button", Selector = "OK", X = -31976, Y = -31888, Width = 42, Height = 32 };
        System.CommandLine.Command command = verb switch
        {
            "click" => GetRequiredService<UiClickCommand>(),
            "hover" => GetRequiredService<UiHoverCommand>(),
            "drag" => GetRequiredService<UiDragCommand>(),
            "scroll" => GetRequiredService<UiScrollCommand>(),
            _ => GetRequiredService<UiSendKeysCommand>(),
        };

        // The fake guard says the target is in the foreground, which a minimized window can be.
        var exitCode = await RunWithMinimizedTargetAsync(command, [.. args, "-a", "calculator"]);

        Assert.AreEqual(1, exitCode);
        Assert.Contains("is minimized", ConsoleStdErr.ToString());
        Assert.Contains("focus -w 4242", ConsoleStdErr.ToString());
        Assert.AreEqual(0, _fakeMouse.ClickCalls.Count + _fakeMouse.HoverCalls.Count + _fakeMouse.DragCalls.Count
            + _fakeMouse.ScrollWheelCalls.Count + _fakeMouse.MoveCursorCalls.Count + _fakeKeyboard.SendCalls.Count);
    }

    [TestMethod]
    [DataRow("disabled", "click", "OK")]
    [DataRow("disabled", "hover", "OK")]
    [DataRow("disabled", "drag", "OK", "10,10")]
    [DataRow("disabled", "scroll", "OK", "--wheel", "-1")]
    [DataRow("disabled", "send-keys", "enter", "--via", "send-input")]
    [DataRow("covered", "click", "OK")]
    [DataRow("covered", "hover", "OK")]
    [DataRow("covered", "drag", "10,10", "OK")]
    [DataRow("covered", "scroll", "OK", "--wheel", "-1")]
    [DataRow("covered", "touch", "OK")]
    [DataRow("covered", "pen", "OK")]
    public async Task ScreenInput_NamedElementBlockedByAnotherWindow_SendsNothing(string blocked, string verb, params string[] args)
    {
        var (exitCode, inputs) = await RunWithBlockedElementAsync(blocked, verb, args);

        Assert.AreEqual(1, exitCode);
        Assert.AreEqual(0, inputs);
    }

    [TestMethod]
    [DataRow("disabled", "click", "--at", "120,110")]
    [DataRow("covered", "click", "--at", "120,110")]
    [DataRow("covered", "drag", "10,10", "120,110")]
    [DataRow("covered", "touch", "--at", "120,110")]
    [DataRow("covered", "pen", "--at", "120,110")]
    [DataRow("covered", "send-keys", "enter", "--via", "send-input")]
    public async Task ScreenInput_NoNamedElementUnderAnotherWindow_StillWorks(string blocked, string verb, params string[] args)
    {
        var (exitCode, inputs) = await RunWithBlockedElementAsync(blocked, verb, args);

        Assert.AreEqual(0, exitCode, ConsoleStdErr.ToString());
        Assert.AreNotEqual(0, inputs);
    }

    private async Task<(int ExitCode, int Inputs)> RunWithBlockedElementAsync(string blocked, string verb, string[] args)
    {
        _fakeTargetResolver.TargetResult.WindowHandle = 4242;
        _fakeUia.FindSingleResult = new UiElement
        {
            Id = "e0", Type = "Button", Selector = "OK", X = 100, Y = 100, Width = 40, Height = 20, WindowHandle = 4242,
        };
        System.CommandLine.Command command = verb switch
        {
            "click" => GetRequiredService<UiClickCommand>(),
            "hover" => GetRequiredService<UiHoverCommand>(),
            "drag" => GetRequiredService<UiDragCommand>(),
            "scroll" => GetRequiredService<UiScrollCommand>(),
            "touch" => GetRequiredService<UiTouchCommand>(),
            "pen" => GetRequiredService<UiPenCommand>(),
            _ => GetRequiredService<UiSendKeysCommand>(),
        };
        var disabled = UiInjectionReporting.s_isWindowDisabled;
        var covering = UiInjectionReporting.s_getCoveringWindow;
        UiInjectionReporting.s_isWindowDisabled = hwnd => blocked == "disabled" && hwnd == 4242;
        UiInjectionReporting.s_getCoveringWindow = (hwnd, point) =>
            blocked == "covered" && hwnd == 4242 && point == new PointerPoint(120, 110) ? 777 : 0;
        try
        {
            var exitCode = await ParseAndInvokeWithCaptureAsync(command, [.. args, "-a", "calculator"]);
            return (exitCode, _fakeMouse.ClickCalls.Count + _fakeMouse.HoverCalls.Count + _fakeMouse.DragCalls.Count
                + _fakeMouse.ScrollWheelCalls.Count + _fakeMouse.MoveCursorCalls.Count + _fakeKeyboard.SendCalls.Count
                + _fakePointer.TouchCalls.Count + _fakePointer.PenCalls.Count);
        }
        finally
        {
            UiInjectionReporting.s_isWindowDisabled = disabled;
            UiInjectionReporting.s_getCoveringWindow = covering;
        }
    }

    [TestMethod]
    public async Task InvokeAndPostMessageKeys_MinimizedTarget_StillWork()
    {
        _fakeUia.FindSingleResult = new UiElement { Id = "e0", Type = "Button", Selector = "OK", X = -31976, Y = -31888, Width = 42, Height = 32 };

        Assert.AreEqual(0, await RunWithMinimizedTargetAsync(
            GetRequiredService<UiInvokeCommand>(), ["OK", "-a", "calculator"]), ConsoleStdErr.ToString());
        Assert.AreEqual(0, await RunWithMinimizedTargetAsync(
            GetRequiredService<UiSendKeysCommand>(), ["enter", "-a", "calculator"]), ConsoleStdErr.ToString());
        Assert.AreEqual(1, _fakeKeyboard.SendCalls.Count);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Drag_DropWindowMinimized_RefusesAndNamesTheDropWindow(bool json)
    {
        EnqueueDragAcrossWindows(fromHwnd: 1111, toHwnd: 4242);

        var exitCode = await RunWithMinimizedTargetAsync(
            GetRequiredService<UiDragCommand>(), ["item", "bin", "-a", "calculator", .. json ? ["--json"] : Array.Empty<string>()]);

        Assert.AreEqual(1, exitCode);
        if (json)
        {
            AssertJsonErrorCode("foreground_not_target");
        }
        Assert.Contains("HWND 4242 is minimized", ConsoleStdErr.ToString());
        Assert.Contains("focus -w 4242", ConsoleStdErr.ToString());
        Assert.AreEqual(0, _fakeMouse.MoveCursorCalls.Count + _fakeMouse.DragCalls.Count);
    }

    [TestMethod]
    [DataRow(1111, 2222)]
    [DataRow(1111, 1111)]
    public async Task Drag_OnlyAnUninvolvedWindowMinimized_StillDrags(long fromHwnd, long toHwnd)
    {
        EnqueueDragAcrossWindows(fromHwnd, toHwnd);

        var exitCode = await RunWithMinimizedTargetAsync(
            GetRequiredService<UiDragCommand>(), ["item", "bin", "-a", "calculator"]);

        Assert.AreEqual(0, exitCode, ConsoleStdErr.ToString());
        Assert.AreEqual(1, _fakeMouse.DragCalls.Count);
    }

    private void EnqueueDragAcrossWindows(long fromHwnd, long toHwnd)
    {
        _fakeUia.FindSingleResults.Enqueue(new UiElement { Id = "e0", Type = "ListItem", Selector = "item", X = 10, Y = 20, Width = 40, Height = 20, WindowHandle = fromHwnd });
        _fakeUia.FindSingleResults.Enqueue(new UiElement { Id = "e1", Type = "List", Selector = "bin", X = 200, Y = 20, Width = 40, Height = 20, WindowHandle = toHwnd });
    }
}

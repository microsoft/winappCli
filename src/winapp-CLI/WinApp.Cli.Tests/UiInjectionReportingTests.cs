// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Windows.Forms;
using Microsoft.Extensions.Logging;
using WinApp.Cli.Helpers;

namespace WinApp.Cli.Tests;

/// <summary>
/// CLI presentation for the UI Automation library's pre-injection guards. The library decides
/// whether a gesture may proceed; these cover the text/<c>--json</c> errors the CLI emits for each
/// outcome.
/// </summary>
[TestClass]
public class UiInjectionReportingTests
{
    private sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Messages.Add((logLevel, formatter(state, exception)));
    }

    private sealed class StubGuard(ForegroundCheck outcome) : IForegroundGuard
    {
        public ForegroundCheck CheckForeground(long targetHwnd) => outcome;
        public bool IsRemoteSession() => false;
    }

    [TestMethod]
    public void IsWindowOrItsPopup_AcceptsMenusButNotDialogsOrOtherApps()
    {
        const int Popup = unchecked((int)0x80000000), Caption = 0x00C00000, ToolWindow = 0x80, NoActivate = 0x08000000;
        List<NativeWindow> windows = [];
        nint Hidden(int style, nint owner = 0, int exStyle = 0)
        {
            var window = new NativeWindow();
            window.CreateHandle(new CreateParams { Style = style, ExStyle = exStyle, Parent = owner });
            windows.Add(window);
            return window.Handle;
        }

        try
        {
            var target = Hidden(Popup | Caption);
            var menu = Hidden(Popup, target);
            var submenu = Hidden(Popup, menu);
            var dialog = Hidden(Popup | Caption, target);
            var dialogMenu = Hidden(Popup, dialog);
            var other = Hidden(Popup);
            var electronDropdown = Hidden(Popup, exStyle: ToolWindow | NoActivate);
            var palette = Hidden(Popup, exStyle: ToolWindow);

            Assert.IsTrue(UiInjectionReporting.IsWindowOrItsPopup(target, target));
            Assert.IsTrue(UiInjectionReporting.IsWindowOrItsPopup(menu, target));
            Assert.IsTrue(UiInjectionReporting.IsWindowOrItsPopup(submenu, target));
            Assert.IsFalse(UiInjectionReporting.IsWindowOrItsPopup(dialog, target));
            Assert.IsFalse(UiInjectionReporting.IsWindowOrItsPopup(dialogMenu, target));
            Assert.IsFalse(UiInjectionReporting.IsWindowOrItsPopup(other, target));
            Assert.IsTrue(UiInjectionReporting.IsWindowOrItsPopup(electronDropdown, target));
            Assert.IsFalse(UiInjectionReporting.IsWindowOrItsPopup(palette, target));
        }
        finally
        {
            windows.Reverse();
            windows.ForEach(window => window.DestroyHandle());
        }
    }

    private static UiElement Element()
        => new() { X = 0, Y = 0, Width = 10, Height = 10, Type = "Button", Name = "OK" };

    [TestMethod]
    public void TryEnsureForeground_ProceedsWithoutLogging()
    {
        var logger = new CapturingLogger();

        Assert.IsTrue(new StubGuard(ForegroundCheck.Proceed).TryEnsureForeground(10, logger, json: false, action: "click"));
        Assert.AreEqual(0, logger.Messages.Count);
    }

    [TestMethod]
    public void TryEnsureForeground_ReportsNoInteractiveDesktop()
    {
        var logger = new CapturingLogger();

        Assert.IsFalse(new StubGuard(ForegroundCheck.NoInteractiveDesktop).TryEnsureForeground(10, logger, json: false, action: "drag"));

        Assert.AreEqual(LogLevel.Error, logger.Messages.Single().Level);
        Assert.Contains("No interactive desktop", logger.Messages.Single().Message);
    }

    [TestMethod]
    public void TryEnsureForeground_ReportsForegroundNotTargetWithAction()
    {
        var logger = new CapturingLogger();

        Assert.IsFalse(new StubGuard(ForegroundCheck.ForegroundNotTarget).TryEnsureForeground(10, logger, json: false, action: "scroll --wheel"));

        Assert.AreEqual(LogLevel.Error, logger.Messages.Single().Level);
        Assert.Contains("refusing to scroll --wheel", logger.Messages.Single().Message);
        Assert.Contains("Run 'winapp ui focus -w 10' to bring it forward", logger.Messages.Single().Message);
    }

    [TestMethod]
    public void TryEnsureForeground_TextDiagnosticsAreDebugWhileRefusalRemainsError()
    {
        var logger = new CapturingLogger();

        Assert.IsFalse(new StubGuard(ForegroundCheck.ForegroundNotTarget).TryEnsureForeground(
            10, logger, json: false, action: "drag", gate: "before-cursor"));

        Assert.AreEqual(2, logger.Messages.Count);
        Assert.AreEqual(LogLevel.Debug, logger.Messages[0].Level);
        Assert.Contains("gate=before-cursor", logger.Messages[0].Message);
        Assert.AreEqual(LogLevel.Error, logger.Messages[1].Level);
        Assert.Contains("refusing to drag", logger.Messages[1].Message);
    }

    [TestMethod]
    public void TryEnsureForeground_ExistingGuardWithoutSnapshots_StillRejectsAndReportsUnavailable()
    {
        var logger = new CapturingLogger();
        using var output = new StringWriter();

        Assert.IsFalse(new StubGuard(ForegroundCheck.ForegroundNotTarget).TryEnsureForeground(
            10, logger, json: true, action: "drag", errorOut: output, gate: "before-cursor"));

        using var document = System.Text.Json.JsonDocument.Parse(output.ToString());
        var error = document.RootElement.GetProperty("error");
        Assert.AreEqual("foreground_not_target", error.GetProperty("code").GetString());
        Assert.Contains("guardSnapshot=unavailable", error.GetProperty("details").GetString()!);
    }

    [TestMethod]
    public void TryReport_ReturnsTrueForOkWithoutLogging()
    {
        var logger = new CapturingLogger();
        var result = UiInjectionReporting.TryReport(
            new StableTarget(TargetStatus.Ok, Element(), 5, 5), logger, json: false, selector: "btn", action: "click");

        Assert.IsTrue(result);
        Assert.AreEqual(0, logger.Messages.Count);
    }

    [TestMethod]
    [DataRow((int)TargetStatus.ZeroSize, "collapsed to zero size")]
    [DataRow((int)TargetStatus.NotFound, "could not be re-resolved")]
    [DataRow((int)TargetStatus.Moving, "still moving/resizing")]
    public void TryReport_LogsSpecificAbortReason(int statusValue, string expectedMessage)
    {
        var logger = new CapturingLogger();

        var result = UiInjectionReporting.TryReport(
            new StableTarget((TargetStatus)statusValue, Element(), 5, 5), logger, json: false, selector: "btn", action: "drag");

        Assert.IsFalse(result);
        Assert.Contains(expectedMessage, logger.Messages.Single().Message);
        Assert.Contains("drag", logger.Messages.Single().Message);
    }
}

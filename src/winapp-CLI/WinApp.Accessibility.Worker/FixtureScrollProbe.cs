// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;

namespace WinApp.Accessibility.Worker;

internal sealed record FixtureScrollObservation(
    string Status, string? Error, ScanTarget? Target = null, string? ContainerRuntimeId = null,
    double? BeforePercent = null, double? AfterPercent = null, DateTime? MeasuredUtc = null,
    long? ForegroundBeforeHandle = null, long? ForegroundAfterHandle = null,
    uint? ForegroundAfterProcessId = null, long? ForegroundAfterRoot = null, long? ForegroundAfterOwner = null,
    long? ForegroundBeforeRoot = null, UiDiagnosticScrollState? Before = null, UiDiagnosticScrollState? After = null);

// Test-only subprocess operation. The owning harness supplies deadlines and its fixture identity.
internal static class FixtureScrollProbe
{
    internal static async Task<int> RunAsync(string[] args)
    {
        var observation = new FixtureScrollObservation("unavailable", "fixture_scroll_failed");
        try
        {
            var (expected, operation, expectedContainer, expectedState, destination) = ParseArguments(args);
            using var process = Process.GetProcessById(expected.ProcessId);
            if (process.ProcessName != "WinUiFixture"
                || !string.Equals(Path.GetFileName(process.MainModule?.FileName), "WinUiFixture.exe", StringComparison.OrdinalIgnoreCase))
            {
                throw new ScanException("not_a_test_fixture");
            }
            using var services = new ServiceCollection()
                .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
                .AddWinAppUiAutomation().BuildServiceProvider();
            var system = services.GetRequiredService<ISystemUiQuery>();
            if (AxeWindowScanner.ReadTarget(system, expected.WindowHandle) != expected)
            {
                throw new ScanException("target_changed");
            }
            var foreground = system.GetForegroundWindow();
            var foregroundRoot = system.GetRootWindow(foreground.ToInt64());
            var automation = services.GetRequiredService<IUiAutomation>();
            var diagnostics = (UiAutomationService)automation;
            var target = new UiTarget
            {
                ProcessId = expected.ProcessId,
                WindowHandle = expected.WindowHandle,
                IsExplicitWindow = true,
            };
            var selector = new UiSelector { Query = "A11yFixtureScrollContainer" };
            var container = await automation.FindSingleElementAsync(target, selector, requireUnique: true, CancellationToken.None)
                ?? throw new ScanException("fixture_container_missing");
            if (container.AutomationId != selector.Query || container.IsOffscreen
                || container.Width <= 0 || container.Height <= 0 || container.ScrollDir is not ("v" or "vh"))
            {
                throw new ScanException("fixture_container_unavailable");
            }
            var identity = container.Context is { } context
                ? UiAutomationService.DiagnosticRuntimeId(context.AutomationElement) : null;
            if (identity is null || (expectedContainer is not null && identity != expectedContainer))
            {
                throw new ScanException("fixture_container_changed");
            }
            UiDiagnosticScrollState ReadState()
            {
                var state = diagnostics.ReadDiagnosticScroll(target, container);
                ValidateState(state);
                return state;
            }
            var before = ReadState();
            observation = observation with
            {
                Target = expected,
                ContainerRuntimeId = identity,
                Before = before,
                BeforePercent = before.Percent,
                After = before,
                AfterPercent = before.Percent,
            };
            if (expectedState is not null) { ValidateUnchanged(expectedState, before); }
            var after = before;
            if (operation != "read")
            {
                var requested = operation == "down" ? NextPercent(before) : operation == "top" ? 0 : destination!.Value;
                diagnostics.SetDiagnosticScroll(target, container, requested);
                UiDiagnosticScrollState? previous = null;
                var settled = false;
                for (var poll = 0; poll < 20; poll++)
                {
                    await Task.Delay(100);
                    ValidateForeground(operation, foregroundRoot,
                        system.GetRootWindow(system.GetForegroundWindow().ToInt64()), expected.WindowHandle);
                    after = ReadState();
                    observation = observation with { After = after, AfterPercent = after.Percent };
                    if (Math.Abs(before.ViewSizePercent - after.ViewSizePercent) > 0.0001 || before.Dpi != after.Dpi)
                    {
                        ValidateExtent(before, after);
                    }
                    if (SameExtent(before, after) && Math.Abs(after.Percent - requested) < 0.01 && previous is not null
                        && SameExtent(previous, after) && Math.Abs(after.Percent - previous.Percent) < 0.01)
                    {
                        settled = true;
                        break;
                    }
                    previous = after;
                }
                ValidateExtent(before, after);
                if (!settled) { throw new ScanException(Math.Abs(after.Percent - before.Percent) < 0.01 ? "no_progress" : "scroll_not_settled"); }
                if (operation == "down" && after.Percent - before.Percent > ViewportStep(before))
                {
                    throw new ScanException("scroll_gap_observed");
                }
            }
            var current = await automation.FindSingleElementAsync(target, selector, requireUnique: true, CancellationToken.None);
            if (current is null || !automation.IsSameElement(container, current, CancellationToken.None)
                || AxeWindowScanner.ReadTarget(system, expected.WindowHandle) != expected)
            {
                throw new ScanException("target_changed");
            }
            var foregroundAfter = system.GetForegroundWindow();
            var foregroundAfterRoot = system.GetRootWindow(foregroundAfter.ToInt64());
            observation = new("available", null, expected, identity, before.Percent, after.Percent, DateTime.UtcNow,
                foreground.ToInt64(), foregroundAfter.ToInt64(), system.GetProcessIdForWindow(foregroundAfter.ToInt64()),
                foregroundAfterRoot, system.GetWindowOwner(foregroundAfter.ToInt64()).ToInt64(), foregroundRoot, before, after);
            ValidateForeground(operation, foregroundRoot, foregroundAfterRoot, expected.WindowHandle);
        }
        catch (ScanException ex)
        {
            observation = observation with { Status = "unavailable", Error = ex.Message };
        }
        catch (Exception)
        {
            observation = new("unavailable", "fixture_scroll_failed");
        }
        Console.WriteLine(JsonSerializer.Serialize(observation, WindowScanReport.CompactJsonOptions));
        return observation.Status == "available" ? 0 : 2;
    }

    internal static (ScanTarget Target, string Operation, string? Container, UiDiagnosticScrollState? Expected, double? Destination) ParseArguments(string[] args)
    {
        if (args.Length < 5 || args[0] != "--fixture-scroll"
            || !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out var processId) || processId <= 0
            || !long.TryParse(args[3], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks <= 0 || ticks > DateTime.MaxValue.Ticks || args[4] is not ("read" or "down" or "top" or "restore")
            || (args[4] == "read" ? args.Length is not (5 or 6) : args.Length != (args[4] == "restore" ? 12 : 11)))
        {
            throw new ScanException("invalid_fixture_scroll_arguments");
        }
        var identity = args.Length >= 6 ? args[5] : null;
        if ((args[4] != "read" && identity is null)
            || (identity is not null && FindingProjection.IdentityKey(identity) is null))
        {
            throw new ScanException("fixture_container_identity_required");
        }
        double Number(int index) => double.TryParse(args[index], NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value) ? value : throw new ScanException("invalid_fixture_scroll_arguments");
        UiDiagnosticScrollState? state = null;
        if (args[4] != "read")
        {
            if (!uint.TryParse(args[10], NumberStyles.None, CultureInfo.InvariantCulture, out var dpi))
            {
                throw new ScanException("invalid_fixture_scroll_arguments");
            }
            state = new(Number(6), Number(7), Number(8), Number(9), dpi);
            ValidateState(state);
        }
        double? destination = args[4] == "restore" ? Number(11) : null;
        if (destination is { } percent) { ValidatePosition(percent); }
        return (new(processId, WorkerCommand.ParseWindow(args[1]), new(ticks, DateTimeKind.Utc)), args[4], identity, state, destination);
    }

    internal static void ValidateState(UiDiagnosticScrollState state)
    {
        ValidatePosition(state.Percent);
        if (!double.IsFinite(state.ViewSizePercent) || state.ViewSizePercent is <= 0 or >= 100
            || !double.IsFinite(state.WindowWidth) || state.WindowWidth <= 0 || !double.IsFinite(state.WindowHeight) || state.WindowHeight <= 0 || state.Dpi == 0)
        {
            throw new ScanException("scroll_extent_unavailable");
        }
    }

    private static double ViewportStep(UiDiagnosticScrollState state) => 100 * state.ViewSizePercent / (100 - state.ViewSizePercent);

    internal static double NextPercent(UiDiagnosticScrollState state)
    {
        ValidateState(state);
        // UIA position is relative to the scrollable remainder, not the full content height.
        var next = Math.Min(100, state.Percent + ViewportStep(state) * 0.75);
        if (next - state.Percent <= 0.01) { throw new ScanException("scroll_step_unobservable"); }
        return next;
    }

    internal static void ValidateExtent(UiDiagnosticScrollState expected, UiDiagnosticScrollState actual)
    {
        ValidateState(expected);
        ValidateState(actual);
        if (!SameExtent(expected, actual))
        {
            throw new ScanException("scroll_extent_changed");
        }
    }

    private static bool SameExtent(UiDiagnosticScrollState expected, UiDiagnosticScrollState actual) =>
        Math.Abs(expected.ViewSizePercent - actual.ViewSizePercent) <= 0.0001
        && Math.Abs(expected.WindowWidth - actual.WindowWidth) <= 0.01 && Math.Abs(expected.WindowHeight - actual.WindowHeight) <= 0.01 && expected.Dpi == actual.Dpi;

    internal static void ValidateUnchanged(UiDiagnosticScrollState expected, UiDiagnosticScrollState actual)
    {
        ValidateExtent(expected, actual);
        if (Math.Abs(expected.Percent - actual.Percent) >= 0.01) { throw new ScanException("scroll_position_changed"); }
    }

    internal static void ValidatePosition(double position)
    {
        if (!double.IsFinite(position) || position < 0 || position > 100)
        {
            throw new ScanException("scroll_position_unavailable");
        }
    }

    internal static void ValidateForeground(string operation, long before, long after, long fixtureWindow)
    {
        if (before != after && !(operation is "down" or "top" or "restore" && after == fixtureWindow))
        {
            throw new ScanException("foreground_changed");
        }
    }
}

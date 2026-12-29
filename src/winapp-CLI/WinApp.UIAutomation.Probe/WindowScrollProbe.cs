// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;

namespace WinApp.UIAutomation.Probe;

// Internal subprocess operation; the coordinator supplies the authorized target and deadlines.
internal static partial class WindowScrollProbe
{
    internal static async Task<int> RunAsync(string[] args)
    {
        var observation = new WindowScrollObservation("unavailable", "scroll_probe_failed");
        try
        {
            var (expected, operation, expectedContainer, expectedState, destination) = ParseArguments(args);
            using var process = Process.GetProcessById(expected.ProcessId);
            var resolve = args[0] == "--resolve-scroll-window";
            var horizontal = args[0] == "--scroll-horizontal-window";
            using var services = new ServiceCollection()
                .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
                .AddWinAppUiAutomation().BuildServiceProvider();
            var system = services.GetRequiredService<ISystemUiQuery>();
            if (ReadTarget(system, expected.WindowHandle) != expected)
            {
                throw new UiProbeException("target_changed");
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
            var selector = new UiSelector { Query = expectedContainer! };
            async Task<UiElement> FindContainer() => resolve
                ? await automation.FindSingleElementAsync(target, selector, requireUnique: true, CancellationToken.None)
                    ?? throw new UiProbeException("scroll_container_missing")
                : diagnostics.FindDiagnosticScrollContainer(target, expectedContainer!);
            var container = await FindContainer();
            if (resolve && (container.IsOffscreen
                || container.Width <= 0 || container.Height <= 0 || container.ScrollDir is not ("v" or "vh")))
            {
                throw new UiProbeException("scroll_container_unavailable");
            }
            var identity = container.Context is { } context
                ? UiAutomationService.DiagnosticRuntimeId(context.AutomationElement) : null;
            if (identity is null || (!resolve && identity != expectedContainer))
            {
                throw new UiProbeException("scroll_container_changed");
            }
            UiDiagnosticScrollState ReadState()
            {
                var state = diagnostics.ReadDiagnosticScroll(target, container, horizontal);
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
                ValidateForeground("read", foregroundRoot, system.GetRootWindow(system.GetForegroundWindow().ToInt64()), expected.WindowHandle);
                if (ReadTarget(system, expected.WindowHandle) != expected) { throw new UiProbeException("target_changed"); }
                diagnostics.SetDiagnosticScroll(target, container, requested, horizontal);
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
                if (!settled) { throw new UiProbeException(Math.Abs(after.Percent - before.Percent) < 0.01 ? "no_progress" : "scroll_not_settled"); }
                if (operation == "down" && after.Percent - before.Percent > ViewportStep(before))
                {
                    throw new UiProbeException("scroll_gap_observed");
                }
            }
            var current = await FindContainer();
            if (current is null || !automation.IsSameElement(container, current, CancellationToken.None)
                || ReadTarget(system, expected.WindowHandle) != expected)
            {
                throw new UiProbeException("target_changed");
            }
            var foregroundAfter = system.GetForegroundWindow();
            var foregroundAfterRoot = system.GetRootWindow(foregroundAfter.ToInt64());
            observation = new("available", null, expected, identity, before.Percent, after.Percent, DateTime.UtcNow,
                foreground.ToInt64(), foregroundAfter.ToInt64(), system.GetProcessIdForWindow(foregroundAfter.ToInt64()),
                foregroundAfterRoot, system.GetWindowOwner(foregroundAfter.ToInt64()).ToInt64(), foregroundRoot, before, after);
            ValidateForeground(operation, foregroundRoot, foregroundAfterRoot, expected.WindowHandle);
        }
        catch (UiProbeException ex)
        {
            observation = observation with { Status = "unavailable", Error = ex.Message };
        }
        catch (InvalidOperationException ex) when (ex.Message is "explicit_scroll_target_required"
            or "direct_scroll_pattern_unavailable" or "scroll_root_unavailable" or "scroll_root_unverified"
            or "scroll_root_changed" or "scroll_container_missing" or "scroll_collection_limit"
            or "scroll_element_outside_target" or "scroll_identity_ambiguous" or "scroll_container_unavailable"
            or "scroll_state_unavailable")
        {
            observation = observation with { Status = "unavailable", Error = ex.Message };
        }
        catch (Exception)
        {
            observation = new("unavailable", "scroll_probe_failed");
        }
        Console.WriteLine(JsonSerializer.Serialize(observation, ProbeJsonContext.Default.WindowScrollObservation));
        return observation.Status == "available" ? 0 : 2;
    }

    internal static (ProbeWindowTarget Target, string Operation, string? Container, UiDiagnosticScrollState? Expected, double? Destination) ParseArguments(string[] args)
    {
        if (args.Length < 6 || args[0] is not ("--resolve-scroll-window" or "--scroll-window" or "--scroll-horizontal-window")
            || !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out var processId) || processId <= 0
            || !long.TryParse(args[3], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks <= 0 || ticks > DateTime.MaxValue.Ticks || args[4] is not ("read" or "down" or "top" or "restore")
            || (args[0] == "--resolve-scroll-window" && args[4] != "read")
            || (args[4] == "read" ? args.Length != 6 : args.Length != (args[4] == "restore" ? 12 : 11)))
        {
            throw new UiProbeException("invalid_scroll_arguments");
        }
        var identity = args.Length >= 6 ? args[5] : null;
        if (string.IsNullOrWhiteSpace(identity)
            || (args[0] != "--resolve-scroll-window" && (identity.Length > 512 || !RuntimeIdFormat().IsMatch(identity)
                || identity[1..^1].Split(',').Any(part => !uint.TryParse(part, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _)))))
        {
            throw new UiProbeException("scroll_container_identity_required");
        }
        double Number(int index) => double.TryParse(args[index], NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value) ? value : throw new UiProbeException("invalid_scroll_arguments");
        UiDiagnosticScrollState? state = null;
        if (args[4] != "read")
        {
            if (!uint.TryParse(args[10], NumberStyles.None, CultureInfo.InvariantCulture, out var dpi))
            {
                throw new UiProbeException("invalid_scroll_arguments");
            }
            state = new(Number(6), Number(7), Number(8), Number(9), dpi);
            ValidateState(state);
        }
        double? destination = args[4] == "restore" ? Number(11) : null;
        if (destination is { } percent) { ValidatePosition(percent); }
        if (!long.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var window)
            || window <= 0 || (IntPtr.Size == 4 && window > uint.MaxValue))
        {
            throw new UiProbeException("invalid_window_handle");
        }
        return (new(processId, window, new(ticks, DateTimeKind.Utc)), args[4], identity, state, destination);
    }

    internal static void ValidateState(UiDiagnosticScrollState state)
    {
        ValidatePosition(state.Percent);
        if (!double.IsFinite(state.ViewSizePercent) || state.ViewSizePercent is <= 0 or >= 100
            || !double.IsFinite(state.WindowWidth) || state.WindowWidth <= 0 || !double.IsFinite(state.WindowHeight) || state.WindowHeight <= 0 || state.Dpi == 0)
        {
            throw new UiProbeException("scroll_extent_unavailable");
        }
    }

    private static double ViewportStep(UiDiagnosticScrollState state) => 100 * state.ViewSizePercent / (100 - state.ViewSizePercent);

    internal static double NextPercent(UiDiagnosticScrollState state)
    {
        ValidateState(state);
        // UIA position is relative to the scrollable remainder, not the full content height.
        var next = Math.Min(100, state.Percent + ViewportStep(state) * 0.75);
        if (next - state.Percent <= 0.01) { throw new UiProbeException("scroll_step_unobservable"); }
        return next;
    }

    internal static void ValidateExtent(UiDiagnosticScrollState expected, UiDiagnosticScrollState actual)
    {
        ValidateState(expected);
        ValidateState(actual);
        if (!SameExtent(expected, actual))
        {
            throw new UiProbeException("scroll_extent_changed");
        }
    }

    private static bool SameExtent(UiDiagnosticScrollState expected, UiDiagnosticScrollState actual) =>
        Math.Abs(expected.ViewSizePercent - actual.ViewSizePercent) <= 0.0001
        && Math.Abs(expected.WindowWidth - actual.WindowWidth) <= 0.01 && Math.Abs(expected.WindowHeight - actual.WindowHeight) <= 0.01 && expected.Dpi == actual.Dpi;

    internal static void ValidateUnchanged(UiDiagnosticScrollState expected, UiDiagnosticScrollState actual)
    {
        ValidateExtent(expected, actual);
        if (Math.Abs(expected.Percent - actual.Percent) >= 0.01) { throw new UiProbeException("scroll_position_changed"); }
    }

    internal static void ValidatePosition(double position)
    {
        if (!double.IsFinite(position) || position < 0 || position > 100)
        {
            throw new UiProbeException("scroll_position_unavailable");
        }
    }

    internal static void ValidateForeground(string operation, long before, long after, long fixtureWindow)
    {
        if (before != after && !(operation is "down" or "top" or "restore" && after == fixtureWindow))
        {
            throw new UiProbeException("foreground_changed");
        }
    }

    internal static ProbeWindowTarget ReadTarget(ISystemUiQuery system, long windowHandle)
    {
        var processId = system.GetProcessIdForWindow(windowHandle);
        if (processId == 0 || system.GetRootWindow(windowHandle) != windowHandle)
        {
            throw new UiProbeException("invalid_top_level_window");
        }
        using var process = Process.GetProcessById(checked((int)processId));
        return new(process.Id, windowHandle, process.StartTime.ToUniversalTime());
    }

    [GeneratedRegex(@"\A\[(?:[0-9A-Fa-f]+,)*[0-9A-Fa-f]+\]\z", RegexOptions.CultureInvariant)]
    private static partial Regex RuntimeIdFormat();

    internal static bool IsRuntimeId(string value) => value.Length is > 0 and <= 512 && RuntimeIdFormat().IsMatch(value)
        && value[1..^1].Split(',').All(part => uint.TryParse(part, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _));
}

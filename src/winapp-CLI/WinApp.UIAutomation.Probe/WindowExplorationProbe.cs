// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;

namespace WinApp.UIAutomation.Probe;

internal sealed record WindowExplorationObservation(string Status, string? Error,
    ProbeWindowTarget? Target = null, UiExplorationSnapshot? Snapshot = null, bool ActionApplied = false,
    string? FailureIdentity = null, string? FailureParent = null, string? FailureClass = null);

internal static class WindowExplorationProbe
{
    internal static (ProbeWindowTarget Target, bool Select) ParseArguments(string[] args)
    {
        var select = args.Length > 0 && args[0] == "--select-tab-window";
        var navigate = args.Length > 0 && args[0] == "--navigate-window";
        if (args.Length != (navigate ? 8 : select ? 7 : 4) || (!select && !navigate && args[0] != "--discover-window")
            || !long.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var hwnd) || hwnd <= 0
            || !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid <= 0
            || !long.TryParse(args[3], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks <= 0 || ticks > DateTime.MaxValue.Ticks
            || (select && args.Skip(4).Any(id => !WindowScrollProbe.IsRuntimeId(id)))
            || (navigate && (!WindowScrollProbe.IsRuntimeId(args[4]) || !WindowScrollProbe.IsRuntimeId(args[5])
                || args[6] is not ("select" or "expand" or "collapse" or "reveal")
                || args[7] is not ("none" or "ExpandCollapseState_Collapsed" or "ExpandCollapseState_Expanded"))))
        {
            throw new UiProbeException("invalid_exploration_arguments");
        }
        return (new(pid, hwnd, new(ticks, DateTimeKind.Utc)), select);
    }

    internal static Task<int> RunAsync(string[] args)
    {
        var observation = new WindowExplorationObservation("unavailable", "exploration_probe_failed");
        try
        {
            var (expected, select) = ParseArguments(args);
            using var services = new ServiceCollection()
                .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
                .AddWinAppUiAutomation().BuildServiceProvider();
            var system = services.GetRequiredService<ISystemUiQuery>();
            if (WindowScrollProbe.ReadTarget(system, expected.WindowHandle) != expected) { throw new UiProbeException("target_changed"); }
            var foreground = system.GetRootWindow(system.GetForegroundWindow().ToInt64());
            if (foreground == 0) { throw new UiProbeException("foreground_unavailable"); }
            if (foreground != expected.WindowHandle) { throw new UiProbeException("foreground_changed"); }
            var automation = (UiAutomationService)services.GetRequiredService<IUiAutomation>();
            var target = new UiTarget { ProcessId = expected.ProcessId, WindowHandle = expected.WindowHandle, IsExplicitWindow = true };
            if (select)
            {
                automation.SelectExplorationTab(target, args[4], args[5], args[6], foreground);
                observation = observation with { ActionApplied = true };
            }
            if (args[0] == "--navigate-window")
            {
                automation.ApplyExplorationNavigation(target, args[4], args[5], args[6], args[7], foreground);
                observation = observation with { ActionApplied = true };
            }
            var snapshot = automation.ObserveExploration(target);
            if (WindowScrollProbe.ReadTarget(system, expected.WindowHandle) != expected) { throw new UiProbeException("target_changed"); }
            var after = system.GetRootWindow(system.GetForegroundWindow().ToInt64());
            if (foreground != after) { throw new UiProbeException("foreground_changed"); }
            observation = observation with { Status = "available", Error = null, Target = expected, Snapshot = snapshot };
        }
        catch (UiProbeException ex) { observation = observation with { Error = ex.Message }; }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("exploration_", StringComparison.Ordinal)
            || ex.Message is "tab_transition_unverified" or "unsupported_tab_selection")
        {
            observation = observation with { Error = ex.Message, FailureIdentity = ex.Data["identity"] as string,
                FailureParent = ex.Data["parent"] as string, FailureClass = ex.Data["class"] as string };
        }
        catch (Exception ex)
        {
            observation = observation with { Error = "exploration_probe_failed", FailureClass = ex.GetType().Name,
                FailureIdentity = ex.HResult.ToString("X8", CultureInfo.InvariantCulture), FailureParent = ex.Message };
        }
        Console.WriteLine(JsonSerializer.Serialize(observation, ProbeJsonContext.Default.WindowExplorationObservation));
        return Task.FromResult(observation.Status == "available" ? 0 : 2);
    }
}

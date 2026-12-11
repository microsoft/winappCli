// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Globalization;
using Axe.Windows.Automation;
using Axe.Windows.Automation.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;
using WinApp.Cli.Helpers;

namespace WinApp.Accessibility.Worker;

internal static class AxeWindowScanner
{
    internal static async Task<WindowScanReport> ScanAsync(long windowHandle, CancellationToken cancellationToken,
        Action<WindowScanReport>? checkpoint = null, bool includeScreenshot = false)
    {
        using var services = new ServiceCollection()
            .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
            .AddWinAppUiAutomation().BuildServiceProvider();
        var system = services.GetRequiredService<ISystemUiQuery>();
        var target = ReadTarget(system, windowHandle);
        if (target.ProcessId == Environment.ProcessId)
        {
            throw new ScanException("cannot_scan_worker");
        }

        var automation = services.GetRequiredService<IUiAutomation>();
        var uiTarget = new UiTarget
        {
            ProcessId = target.ProcessId,
            WindowHandle = windowHandle,
            IsExplicitWindow = true,
        };
        var roots = await automation.InspectAsync(uiTarget, null, 0, cancellationToken);
        if (roots.Length != 1)
        {
            throw new ScanException("window_root_unavailable");
        }

        var config = Config.Builder.ForProcessId(target.ProcessId)
            .WithOutputFileFormat(OutputFileFormat.None).Build();
        var scanner = ScannerFactory.CreateScanner(config);
        var execution = new EngineExecutionCollector();
        ScanOutput output;
        Axe.Windows.Telemetry.Logger.SetTelemetrySink(execution);
        try
        {
            output = await scanner.ScanAsync(new ScanOptions("winapp-internal", (nint)windowHandle), cancellationToken);
        }
        finally
        {
            Axe.Windows.Telemetry.Logger.SetTelemetrySink(null);
        }
        cancellationToken.ThrowIfCancellationRequested();

        var after = ReadTarget(system, windowHandle);
        var currentRoots = await automation.InspectAsync(uiTarget, null, 0, cancellationToken);
        if (target != after || currentRoots.Length != 1
            || !automation.IsSameElement(roots[0], currentRoots[0], cancellationToken))
        {
            throw new ScanException("target_changed");
        }

        var groups = new List<ScanGroup>();
        foreach (var group in output.WindowScanOutputs)
        {
            var findings = new List<ScanFinding>();
            foreach (var error in group.Errors)
            {
                VerifyFindingScope(error.Element, target, system);
                findings.Add(FindingProjection.Create(
                    error.Rule.ID.ToString(), error.Rule.Description, error.Rule.HowToFix,
                    error.Rule.Standard.ToString(), error.Element.Properties));
            }
            groups.Add(new(group.ErrorCount, findings));
        }
        var report = WindowScanReport.FromEngineResults(target, WindowScanReport.EngineVersionValue, groups,
            execution.Snapshot(groups.Count));
        checkpoint?.Invoke(report);
        try
        {
            var evidence = ((UiAutomationService)automation).CollectDiagnostics(windowHandle, target.ProcessId, cancellationToken);
            if (ReadTarget(system, windowHandle) != target)
            {
                evidence = UiDiagnosticSnapshot.Unavailable("target_changed");
            }
            report = report.WithEvidence(evidence);
        }
        catch (Exception)
        {
            report = report.WithEvidence(UiDiagnosticSnapshot.Unavailable("collection_failed"));
        }
        if (!includeScreenshot) { return report; }
        checkpoint?.Invoke(report);
        try
        {
            var native = (UiAutomationService)automation;
            var frame = native.CaptureDiagnosticWindow(windowHandle, target.ProcessId, report.Evidence!);
            var png = PngImage.Encode(frame.Pixels, frame.Width, frame.Height);
            var latest = native.CollectDiagnostics(windowHandle, target.ProcessId, cancellationToken);
            if (ReadTarget(system, windowHandle) != target)
            {
                return report with { Screenshot = WindowScreenshot.Unavailable("target_changed") };
            }
            return report with { Screenshot = WindowScreenshot.Create(report, frame, png, latest) };
        }
        catch (InvalidOperationException ex) when (ex.Message is "metadata_unavailable" or "physical_coordinates_unavailable"
            or "target_changed" or "window_minimized" or "window_not_visible" or "capture_protected_or_unknown"
            or "bounds_unavailable" or "capture_size_unsupported" or "rendering_coordinates_unavailable"
            or "window_moved_or_resized" or "uniform_frame")
        {
            return report with { Screenshot = WindowScreenshot.Unavailable(ex.Message) };
        }
        catch (Exception)
        {
            return report with { Screenshot = WindowScreenshot.Unavailable("capture_failed") };
        }
    }

    internal static ScanTarget ReadTarget(ISystemUiQuery system, long windowHandle)
    {
        var processId = system.GetProcessIdForWindow(windowHandle);
        if (processId == 0 || system.GetRootWindow(windowHandle) != windowHandle)
        {
            throw new ScanException("invalid_top_level_window");
        }
        using var process = Process.GetProcessById(checked((int)processId));
        return new(process.Id, windowHandle, process.StartTime.ToUniversalTime());
    }

    internal static void VerifyFindingScope(ElementInfo element, ScanTarget target, ISystemUiQuery system)
    {
        var windowVerified = false;
        var ancestors = new HashSet<ElementInfo>(ReferenceEqualityComparer.Instance);
        for (var current = element; current is not null; current = current.Parent)
        {
            if (!ancestors.Add(current))
            {
                throw new ScanException("invalid_element_ancestry");
            }
            var properties = current.Properties;
            if (properties is null)
            {
                throw new ScanException("missing_element_properties");
            }
            if (properties.TryGetValue("ProcessId", out var pid)
                && (!int.TryParse(pid, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                    || value != target.ProcessId))
            {
                throw new ScanException("result_outside_target_process");
            }
            if (properties.TryGetValue("NativeWindowHandle", out var hwnd)
                && long.TryParse(hwnd, NumberStyles.Integer, CultureInfo.InvariantCulture, out var handle)
                && handle != 0)
            {
                if (system.GetRootWindow(handle) != target.WindowHandle)
                {
                    throw new ScanException("result_outside_target_window");
                }
                windowVerified = true;
            }
        }
        if (!windowVerified)
        {
            throw new ScanException("result_window_unverified");
        }
    }
}

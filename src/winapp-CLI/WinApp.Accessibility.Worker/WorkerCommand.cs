// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;

namespace WinApp.Accessibility.Worker;

internal static class WorkerCommand
{
    internal static async Task<int> RunAsync(string[] args)
    {
        WindowScanReport report;
        try
        {
            if (args.Length > 0 && args[0] == "--fixture-scroll")
            {
                return await FixtureScrollProbe.RunAsync(args);
            }
            if (args.Length is 2 or 3 && args[0] == "--scan-window"
                && (args.Length == 2 || args[2] == "--include-screenshot"))
            {
                static void Emit(WindowScanReport value)
                {
                    Console.WriteLine(JsonSerializer.Serialize(value, WindowScanReport.CompactJsonOptions));
                    Console.Out.Flush();
                }
                report = await AxeWindowScanner.ScanAsync(ParseWindow(args[1]), CancellationToken.None, Emit, args.Length == 3);
                Emit(report);
                return 2;
            }
            else
            {
                var (window, timeout, output, includeScreenshot) = ParseArguments(args);
                var directory = output is null ? null : ScanReportWriter.PrepareDirectory(output);
                var start = CreateChildStart(window, includeScreenshot);
                using var cancellation = new CancellationTokenSource();
                ConsoleCancelEventHandler cancel = (_, e) =>
                {
                    e.Cancel = true;
                    cancellation.Cancel();
                };
                Console.CancelKeyPress += cancel;
                try
                {
                    var result = await RunChildAsync(start, TimeSpan.FromSeconds(timeout), cancellation.Token, includeScreenshot);
                    if (directory is not null)
                    {
                        ScanReportWriter.Write(directory, result.Json);
                    }
                    Console.WriteLine(result.Json);
                    return result.ExitCode;
                }
                finally
                {
                    Console.CancelKeyPress -= cancel;
                }
            }
        }
        catch (ScanException ex)
        {
            report = WindowScanReport.Failed(ex.Message);
        }
        catch (Exception)
        {
            // Provider exceptions can contain application text; never copy them to output.
            report = WindowScanReport.Failed("scan_failed");
        }
        Console.WriteLine(args.Length > 0 && args[0] == "--scan-window"
            ? JsonSerializer.Serialize(report, WindowScanReport.CompactJsonOptions)
            : report.ToJson());
        return 2;
    }

    internal static (long Window, int TimeoutSeconds, string? OutputDirectory, bool IncludeScreenshot) ParseArguments(string[] args)
    {
        if (args.Length < 2 || args[0] != "--window")
        {
            throw new ScanException("expected_--window_<decimal-hwnd>_[--timeout-seconds_<1..120>]_[--output_<new-directory>]_[--include-screenshot]");
        }
        var window = ParseWindow(args[1]);
        var timeout = 30;
        string? output = null;
        var includeScreenshot = false;
        var options = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 2; index < args.Length; index++)
        {
            if (!options.Add(args[index]))
            {
                throw new ScanException("duplicate_option");
            }
            if (args[index] == "--include-screenshot")
            {
                includeScreenshot = true;
                continue;
            }
            if (index + 1 >= args.Length) { throw new ScanException("missing_option_value"); }
            switch (args[index])
            {
                case "--timeout-seconds":
                    if (!int.TryParse(args[index + 1], NumberStyles.None, CultureInfo.InvariantCulture, out timeout)
                        || timeout is < 1 or > 120)
                    {
                        throw new ScanException("invalid_timeout");
                    }
                    break;
                case "--output":
                    if (string.IsNullOrWhiteSpace(args[index + 1]))
                    {
                        throw new ScanException("invalid_output_directory");
                    }
                    output = args[index + 1];
                    break;
                default:
                    throw new ScanException("unknown_option");
            }
            index++;
        }
        if (includeScreenshot && output is null) { throw new ScanException("screenshot_requires_output_directory"); }
        return (window, timeout, output, includeScreenshot);
    }

    internal static long ParseWindow(string value)
    {
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var window)
            || window <= 0 || (IntPtr.Size == 4 && window > uint.MaxValue))
        {
            throw new ScanException("invalid_window_handle");
        }
        return window;
    }

    private static ProcessStartInfo CreateChildStart(long window, bool includeScreenshot)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("executable_unavailable");
        var start = new ProcessStartInfo(executable);
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        }
        start.ArgumentList.Add("--scan-window");
        start.ArgumentList.Add(window.ToString(CultureInfo.InvariantCulture));
        if (includeScreenshot) { start.ArgumentList.Add("--include-screenshot"); }
        return start;
    }

    internal static async Task<(int ExitCode, string Json)> RunChildAsync(
        ProcessStartInfo start, TimeSpan timeout, CancellationToken cancellationToken, bool includeScreenshot = false)
    {
        start.UseShellExecute = false;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.CreateNoWindow = true;
        using var child = Process.Start(start) ?? throw new InvalidOperationException("worker_start_failed");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        var stderr = child.StandardError.ReadToEndAsync(deadline.Token);
        WindowScanReport? checkpoint = null;
        WindowScanReport Interrupted(string error) => checkpoint is null
            ? WindowScanReport.Failed(error) with
            {
                Screenshot = includeScreenshot ? WindowScreenshot.Unavailable("core_not_completed") : null,
            }
            : checkpoint with
            {
                Evidence = checkpoint.Evidence ?? UiDiagnosticSnapshot.Unavailable(error),
                Screenshot = includeScreenshot ? WindowScreenshot.Unavailable(error) : null,
            };
        try
        {
            WindowScanReport? report = null;
            var messages = 0;
            while (await child.StandardOutput.ReadLineAsync(deadline.Token) is { } line)
            {
                if (++messages > 3) { throw new ScanException("invalid_worker_output"); }
                report = JsonSerializer.Deserialize<WindowScanReport>(line, WindowScanReport.JsonOptions);
                if (report is null || report.SchemaVersion != 2 || report.Status is not ("partial" or "incomplete")
                    || (checkpoint is not null && report.Target != checkpoint.Target))
                {
                    throw new ScanException("invalid_worker_output");
                }
                if (report.EngineCompleted && report.Target is not null) { checkpoint = report; }
            }
            await Task.WhenAll(child.WaitForExitAsync(deadline.Token), stderr);
            if (report is null || child.ExitCode != 2) { throw new ScanException("invalid_worker_output"); }
            if (report.EngineCompleted && report.Evidence is null)
            {
                report = report.WithEvidence(UiDiagnosticSnapshot.Unavailable("worker_ended_before_evidence"));
            }
            if (includeScreenshot && report.Screenshot is null)
            {
                report = report with
                {
                    Screenshot = WindowScreenshot.Unavailable(report.EngineCompleted ? "worker_ended_before_capture" : "core_not_completed"),
                };
            }
            return (child.ExitCode, report.ToJson());
        }
        catch (OperationCanceledException)
        {
            var error = cancellationToken.IsCancellationRequested ? "cancelled" : "timeout";
            return (2, Interrupted(error).ToJson());
        }
        catch (Exception)
        {
            return (2, Interrupted(checkpoint is null ? "invalid_worker_output" : "collection_failed").ToJson());
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync(CancellationToken.None);
            }
        }
    }
}

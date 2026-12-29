// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;
using WinApp.UIAutomation.Probe;

namespace WinApp.UIAutomation.Probe.Exploration;

internal interface IUiExploreWorker
{
    ProbeWindowTarget Target { get; }
    TimeSpan Timeout { get; set; }
    void VerifyTarget();
    Task<UiExplorationSnapshot> ObserveAsync(CancellationToken cancellationToken);
    Task<UiExplorationSnapshot> NavigateAsync(string scope, string destination, string operation,
        string expansion, CancellationToken cancellationToken);
    Task<UiExplorationSnapshot> SelectTabAsync(string group, string current, string destination,
        CancellationToken cancellationToken);
    Task<WindowScrollObservation> ScrollAsync(string identity, string axis, string operation,
        UiDiagnosticScrollState? expected, double? destination, CancellationToken cancellationToken);
}

internal sealed class UiExploreWorker(ProbeWindowTarget target, ISystemUiQuery system,
    Func<CancellationToken, Task<IAsyncDisposable>> enterDesktop) : IUiExploreWorker
{
    internal const string InternalVerb = "--ui-exploration-worker";
    public ProbeWindowTarget Target { get; } = target;
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

    public void VerifyTarget()
    {
        try
        {
            using var process = Process.GetProcessById(Target.ProcessId);
            if (process.HasExited || process.StartTime.ToUniversalTime() != Target.ProcessStartedUtc
                || system.GetProcessIdForWindow(Target.WindowHandle) != Target.ProcessId
                || system.GetRootWindow(Target.WindowHandle) != Target.WindowHandle)
            {
                throw new UiExploreStoppedException("target_changed");
            }
        }
        catch (ArgumentException) { throw new UiExploreStoppedException("target_changed"); }
        catch (InvalidOperationException) { throw new UiExploreStoppedException("target_changed"); }
        if (system.GetRootWindow(system.GetForegroundWindow().ToInt64()) != Target.WindowHandle)
        {
            throw new UiExploreStoppedException("foreground_changed");
        }
    }

    public Task<UiExplorationSnapshot> ObserveAsync(CancellationToken cancellationToken) =>
        ExploreAsync("--discover-window", [], false, cancellationToken);

    public Task<UiExplorationSnapshot> NavigateAsync(string scope, string destination, string operation,
        string expansion, CancellationToken cancellationToken) =>
        ExploreAsync("--navigate-window", [scope, destination, operation, expansion], true, cancellationToken);

    public Task<UiExplorationSnapshot> SelectTabAsync(string group, string current, string destination,
        CancellationToken cancellationToken) =>
        ExploreAsync("--select-tab-window", [group, current, destination], true, cancellationToken);

    private async Task<UiExplorationSnapshot> ExploreAsync(string operation, string[] arguments, bool mutation,
        CancellationToken cancellationToken)
    {
        var text = await ExecuteAsync(operation, arguments, cancellationToken);
        var result = JsonSerializer.Deserialize(text, ProbeJsonContext.Default.WindowExplorationObservation)
            ?? throw new UiExploreStoppedException("invalid_worker_observation");
        if (result.Status != "available" || result.Target != Target || result.Snapshot?.Nodes is null
            || (mutation && !result.ActionApplied))
        {
            var failure = new UiExploreStoppedException(result.Error ?? "invalid_worker_observation");
            if (result.FailureClass is not null)
            {
                failure.Data["workerFailure"] = $"{result.FailureClass}: {result.FailureIdentity}: {result.FailureParent}";
            }
            throw failure;
        }
        return result.Snapshot;
    }

    public async Task<WindowScrollObservation> ScrollAsync(string identity, string axis, string operation,
        UiDiagnosticScrollState? expected, double? destination, CancellationToken cancellationToken)
    {
        var arguments = new List<string> { operation, identity };
        if (expected is not null)
        {
            arguments.AddRange(new[] { expected.Percent, expected.ViewSizePercent, expected.WindowWidth,
                expected.WindowHeight, expected.Dpi }.Select(value => value.ToString("R", CultureInfo.InvariantCulture)));
        }
        if (destination is not null) { arguments.Add(destination.Value.ToString("R", CultureInfo.InvariantCulture)); }
        var text = await ExecuteAsync(axis == "horizontal" ? "--scroll-horizontal-window" : "--scroll-window",
            arguments.ToArray(), cancellationToken);
        var result = JsonSerializer.Deserialize(text, ProbeJsonContext.Default.WindowScrollObservation)
            ?? throw new UiExploreStoppedException("invalid_scroll_observation");
        if (result.Status != "available" || result.Target != Target || result.ContainerRuntimeId != identity
            || result.After is null)
        {
            throw new UiExploreStoppedException(result.Error ?? "invalid_scroll_observation");
        }
        return result;
    }

    private async Task<string> ExecuteAsync(string operation, string[] arguments, CancellationToken cancellationToken)
    {
        VerifyTarget();
        cancellationToken.ThrowIfCancellationRequested();
        if (Timeout <= TimeSpan.Zero) { throw new UiExploreStoppedException("session_deadline"); }
        var parentToken = cancellationToken;
        using var phase = CancellationTokenSource.CreateLinkedTokenSource(parentToken);
        phase.CancelAfter(TimeSpan.FromSeconds(Math.Min(10, Timeout.TotalSeconds)));
        cancellationToken = phase.Token;
        IAsyncDisposable desktop;
        try { desktop = await enterDesktop(cancellationToken); }
        catch (OperationCanceledException) when (!parentToken.IsCancellationRequested) { throw new UiExploreStoppedException("phase_timeout"); }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw new UiExploreInfrastructureException(ex); }
        await using var desktopSection = desktop;
        VerifyTarget();
        var executable = Environment.ProcessPath ?? throw new UiExploreStoppedException("worker_executable_unavailable");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var argument in new[] { InternalVerb, operation, Target.WindowHandle.ToString(CultureInfo.InvariantCulture),
            Target.ProcessId.ToString(CultureInfo.InvariantCulture), Target.ProcessStartedUtc.Ticks.ToString(CultureInfo.InvariantCulture) }
            .Concat(arguments))
        {
            start.ArgumentList.Add(argument);
        }
        using var child = Process.Start(start) ?? throw new UiExploreStoppedException("worker_start_failed");
        try
        {
            var output = child.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = child.StandardError.ReadToEndAsync(cancellationToken);
            var clock = Stopwatch.StartNew();
            var limit = TimeSpan.FromSeconds(Math.Min(10, Timeout.TotalSeconds));
            while (!child.HasExited)
            {
                VerifyTarget();
                if (clock.Elapsed >= limit) { throw new UiExploreStoppedException("phase_timeout"); }
                await Task.Delay(50, cancellationToken);
            }
            VerifyTarget();
            var text = await output;
            _ = await error;
            if (child.ExitCode is not (0 or 2) || string.IsNullOrWhiteSpace(text))
            {
                throw new UiExploreStoppedException("worker_failed");
            }
            return text;
        }
        catch (OperationCanceledException) when (!parentToken.IsCancellationRequested)
        {
            throw new UiExploreStoppedException("phase_timeout");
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

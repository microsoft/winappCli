// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Diagnostics.Tracing;
using Microsoft.Diagnostics.NETCore.Client;
using WinApp.Cli.Services.Performance;

namespace WinApp.PerfCollector;

internal static class ManagedCollector
{
    private const string SizeLimitMessage = "Managed stack collection reached its size limit. Shorten the scenario or increase the capture size limit (up to 64 MiB for stacks).";

    public static async Task RunAsync(Process target, CaptureStore store, CancellationToken token)
    {
        var state = new PerfStackSource(State: "starting");
        store.Update(state);
        var trace = Path.Join(store.Directory, "managed.nettrace");
        var samples = Path.Join(store.Directory, PerfStackModes.SampleFile);
        EventPipeSession? session = null;
        Task? drain = null;
        using var drainCancellation = new CancellationTokenSource();
        var full = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await using (var output = new FileStream(trace, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 65536, true))
            {
                try
                {
                    using var startTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    startTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                    var before = Stopwatch.GetTimestamp();
                    session = await new DiagnosticsClient(target.Id).StartEventPipeSessionAsync(
                    [
                        new("Microsoft-DotNETCore-SampleProfiler", EventLevel.Informational),
                        new("Microsoft-Windows-DotNETRuntime", EventLevel.Informational, 0x18),
                    ], requestRundown: true, circularBufferMB: 16, startTimeout.Token);
                    var after = Stopwatch.GetTimestamp();
                    state = state with { State = "recording", StartQpc = after, AttachBeforeQpc = before, AttachAfterQpc = after };
                    store.Update(state);
                    drain = CopyBoundedAsync(session.EventStream, output, store.MaximumBytes, full, drainCancellation.Token);
                    while (!token.IsCancellationRequested && !target.HasExited && !full.Task.IsCompleted && !drain.IsCompleted)
                    {
                        await Task.Delay(50, CancellationToken.None);
                    }
                    state = state with { EndQpc = Stopwatch.GetTimestamp(), SizeLimited = full.Task.IsCompleted };
                }
                finally
                {
                    if (session is not null)
                    {
                        try
                        {
                            try
                            {
                                using var stopTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                                await session.StopAsync(stopTimeout.Token);
                            }
                            catch (Exception ex) when (ex is ServerNotAvailableException or IOException)
                            {
                                state = state with
                                {
                                    Errors = state.Errors + 1,
                                    Error = PerfStackModes.BoundName("EventPipe shutdown did not complete. " + ex.Message),
                                };
                            }
                            if (drain is not null)
                            {
                                await drain.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
                            }
                        }
                        finally
                        {
                            drainCancellation.Cancel();
                            session.Dispose();
                            if (drain is not null)
                            {
                                await drain.WaitAsync(TimeSpan.FromSeconds(3), CancellationToken.None);
                            }
                        }
                    }
                }
            }
            state = state with
            {
                State = "decoding",
                EndQpc = state.EndQpc ?? Stopwatch.GetTimestamp(),
                SizeLimited = full.Task.IsCompleted,
                Error = full.Task.IsCompleted ? PerfStackModes.BoundName(SizeLimitMessage + " " + state.Error) : state.Error,
            };
            store.Update(state);
            state = Decode(trace, samples, target.Id, store.MaximumBytes, state);
        }
        catch (Exception ex)
        {
            state = state with
            {
                State = "failed",
                SizeLimited = full.Task.IsCompleted,
                Error = PerfStackModes.BoundName((full.Task.IsCompleted ? SizeLimitMessage + " " : "") + ex.Message),
                EndQpc = Stopwatch.GetTimestamp(),
            };
        }
        if (File.Exists(samples))
        {
            state = state with { Sha256 = PerfStackModes.HashFile(samples) };
        }
        store.Update(state);
    }

    internal static async Task CopyBoundedAsync(Stream input, Stream output, long maximum,
        TaskCompletionSource full, CancellationToken token)
    {
        var buffer = new byte[65536];
        var stopAt = maximum - Math.Min(maximum / 4, 4L * 1024 * 1024);
        long written = 0;
        while (true)
        {
            var count = await input.ReadAsync(buffer, token);
            if (count == 0)
            {
                return;
            }
            var keep = (int)Math.Min(count, maximum - written);
            if (keep > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, keep), token);
            }
            written += keep;
            if (written >= stopAt)
            {
                full.TrySetResult();
            }
            // Reserve room for method rundown, and keep draining even if it exceeds the hard disk cap.
        }
    }

    internal static PerfStackSource Decode(string trace, string samples, int pid, long maximum, PerfStackSource state) =>
        PerfEventPipeDecoder.Decode(trace, samples, pid, maximum, state);

    internal static void Rebuild(string directory, long maximum)
    {
        var capture = PerfStackCapture.Load(directory);
        if (capture.SchemaVersion != 1 || !capture.Finalized || capture.Mode != PerfStackModes.Managed ||
            capture.Pid <= 0 || !Guid.TryParseExact(capture.CaptureId, "N", out _) ||
            capture.Frequency != Stopwatch.Frequency || maximum is <= 0 or > PerfStackModes.MaximumFileBytes)
        {
            throw new InvalidDataException("Rebuilding requires finalized managed stack metadata and a valid size limit.");
        }
        var stacks = Path.Join(directory, "stacks");
        var temporary = Path.Join(stacks, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var previous = capture.Managed;
            var state = Decode(Path.Join(stacks, "managed.nettrace"), temporary, capture.Pid, maximum,
                previous with
                {
                    State = "decoding", Samples = 0, Sha256 = null, EventsLost = null, TraceStartQpc = null,
                    Error = previous.State == "failed" && previous.Errors == 0 ? null : previous.Error,
                });
            state = state with { Sha256 = PerfStackModes.HashFile(temporary) };
            File.Move(temporary, Path.Join(stacks, PerfStackModes.SampleFile), overwrite: true);
            new CaptureStore(stacks, capture, maximum).Update(state);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}

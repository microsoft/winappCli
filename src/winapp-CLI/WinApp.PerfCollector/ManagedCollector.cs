// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Reflection;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.EventPipe;
using WinApp.Cli.Services.Performance;

namespace WinApp.PerfCollector;

internal static class ManagedCollector
{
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
            state = state with { State = "decoding", EndQpc = state.EndQpc ?? Stopwatch.GetTimestamp() };
            store.Update(state);
            state = Decode(trace, samples, target.Id, store.MaximumBytes, state);
        }
        catch (Exception ex)
        {
            state = state with { State = "failed", Error = PerfStackModes.BoundName(ex.Message), EndQpc = Stopwatch.GetTimestamp() };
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
            if (written == maximum)
            {
                full.TrySetResult();
            }
            // Keep draining after the disk cap so StopAsync and runtime rundown cannot deadlock.
        }
    }

    private static PerfStackSource Decode(string trace, string samples, int pid, long maximum, PerfStackSource state)
    {
        var etlx = trace + ".etlx";
        try
        {
            using var conversion = new StreamWriter(trace + ".conversion.log", false);
            TraceLog.CreateFromEventPipeDataFile(trace, etlx, new TraceLogOptions { ConversionLog = conversion });
            using var log = new TraceLog(etlx);
            var (start, frequency) = ReadClock(log);
            if (frequency != Stopwatch.Frequency || start < state.AttachBeforeQpc || start > state.AttachAfterQpc)
            {
                throw new InvalidDataException("The EventPipe header clock does not match the capture attachment.");
            }
            using var writer = new SampleWriter(samples, maximum);
            using var dispatcher = log.Events.GetSource();
            var parser = new SampleProfilerTraceEventParser(dispatcher);
            parser.ThreadSample += data =>
            {
                if (data.ProcessID != pid)
                {
                    return;
                }
                var type = data.Type switch
                {
                    ClrThreadSampleType.Managed => "managed",
                    ClrThreadSampleType.External => "external",
                    _ => "error",
                };
                var frames = new List<string>();
                var unresolved = 0;
                var truncated = false;
                var stack = type == "managed" ? data.CallStack() : null;
                while (stack is not null && frames.Count < PerfStackModes.MaximumFrames)
                {
                    var name = stack.CodeAddress.FullMethodName;
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        name = $"[unresolved:0x{stack.CodeAddress.Address:x}]";
                        unresolved++;
                    }
                    truncated |= name.Length > PerfStackModes.MaximumNameLength;
                    frames.Add(PerfStackModes.BoundName(name));
                    stack = stack.Caller;
                }
                var qpc = start + (long)Math.Round(data.TimeStampRelativeMSec * frequency / 1000);
                if (!writer.Write(new(qpc, checked((uint)data.ThreadID), type, frames.ToArray(), unresolved,
                    truncated || stack is not null)))
                {
                    dispatcher.StopProcessing();
                }
            };
            dispatcher.Process();
            return state with
            {
                State = state.Errors != 0 || state.SizeLimited || writer.SizeLimited || log.EventsLost != 0 ? "partial" : "completed",
                TraceStartQpc = start, Samples = writer.Count,
                SizeLimited = state.SizeLimited || writer.SizeLimited, EventsLost = log.EventsLost,
            };
        }
        finally
        {
            if (File.Exists(etlx))
            {
                File.Delete(etlx);
            }
        }
    }

    private static (long Start, long Frequency) ReadClock(TraceEventSource source)
    {
        // TraceEvent 4.0.0 keeps its header QPC internal; this collector runs on the JIT, never NativeAOT.
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        if (typeof(TraceEventSource).GetField("sessionStartTimeQPC", flags)?.GetValue(source) is not long start ||
            typeof(TraceEventSource).GetProperty("QPCFreq", flags)?.GetValue(source) is not long frequency)
        {
            throw new InvalidDataException("The pinned TraceEvent header clock accessors are unavailable.");
        }
        return (start, frequency);
    }
}

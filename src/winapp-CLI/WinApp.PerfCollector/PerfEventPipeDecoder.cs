// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.EventPipe;
using WinApp.Cli.Services.Performance;

namespace WinApp.PerfCollector;

internal static class PerfEventPipeDecoder
{
    internal static unsafe PerfStackSource Decode(string trace, string samples, int pid, long maximum, PerfStackSource state)
    {
        var methods = new PerfMethodMap();
        long start;
        int lost;
        // Keep the file open against writes across both passes.
        using var input = new FileStream(trace, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > PerfStackModes.MaximumFileBytes)
        {
            throw new InvalidDataException("The EventPipe trace exceeds 64 MiB.");
        }
        using (var source = new EventPipeEventSource(trace))
        {
            ValidateClock(source, state);
            source.RawEvent += (EventPipeMetadata metadata, ref EventPipeEventHeader header) =>
            {
                if (IsTarget(header, pid) && metadata.EventId is 143 or 144 &&
                    metadata.ProviderName is "Microsoft-Windows-DotNETRuntime" or "Microsoft-Windows-DotNETRuntimeRundown")
                {
                    ReadMethod(methods, metadata, ref header);
                }
            };
            source.Process(allowTruncated: state.SizeLimited);
            start = source.StartQpc;
            lost = source.EventsLost;
        }

        methods.Complete();
        using var writer = new SampleWriter(samples, maximum);
        using (var source = new EventPipeEventSource(trace))
        {
            ValidateClock(source, state);
            if (source.StartQpc != start)
            {
                throw new InvalidDataException("The EventPipe trace changed between decoding passes.");
            }
            source.RawEvent += (EventPipeMetadata metadata, ref EventPipeEventHeader header) =>
            {
                if (IsTarget(header, pid) && metadata.ProviderName == "Microsoft-DotNETCore-SampleProfiler" &&
                    metadata.EventId == 0)
                {
                    if (!writer.Write(ReadSample(methods, source.PointerSize, ref header)))
                    {
                        source.stopProcessing = true;
                    }
                }
            };
            source.Process(allowTruncated: state.SizeLimited);
        }
        var limited = state.SizeLimited || writer.SizeLimited || methods.SizeLimited;
        return state with
        {
            State = state.Errors != 0 || state.Error is not null || limited || lost != 0 ? "partial" : "completed",
            TraceStartQpc = start,
            Samples = writer.Count,
            EventsLost = lost,
            SizeLimited = limited,
        };
    }

    private static bool IsTarget(in EventPipeEventHeader header, int pid) =>
        header.ProcessId <= 0 || header.ProcessId == pid;

    private static void ValidateClock(EventPipeEventSource source, PerfStackSource state)
    {
        if (source.Frequency != Stopwatch.Frequency || state.AttachBeforeQpc is not long before ||
            state.AttachAfterQpc is not long after || source.StartQpc < before || source.StartQpc > after)
        {
            throw new InvalidDataException("The EventPipe header clock does not match the capture attachment.");
        }
    }

    private static unsafe PerfStackSample ReadSample(PerfMethodMap methods, int pointerSize, ref EventPipeEventHeader header)
    {
        if (header.PayloadSize != sizeof(int))
        {
            throw new InvalidDataException("Invalid sample-profiler payload length.");
        }
        var kind = BinaryPrimitives.ReadInt32LittleEndian(new ReadOnlySpan<byte>((void*)header.Payload, header.PayloadSize));
        var type = kind switch { 2 => "managed", 1 => "external", _ => "error" };
        var frames = Array.Empty<string>();
        var unresolved = 0;
        var truncated = false;
        if (kind == 2 && header.StackBytesSize != 0)
        {
            if (header.StackBytesSize < 0 || header.StackBytesSize > PerfStackModes.MaximumFileBytes ||
                header.StackBytesSize % pointerSize != 0 || header.StackBytes == IntPtr.Zero)
            {
                throw new InvalidDataException("Invalid sample-profiler stack length.");
            }
            var count = header.StackBytesSize / pointerSize;
            frames = new string[Math.Min(count, PerfStackModes.MaximumFrames)];
            truncated = count > frames.Length;
            var stack = new ReadOnlySpan<byte>((void*)header.StackBytes, header.StackBytesSize);
            for (var i = 0; i < frames.Length; i++)
            {
                var address = pointerSize == 8 ? BinaryPrimitives.ReadUInt64LittleEndian(stack[(i * 8)..]) :
                    BinaryPrimitives.ReadUInt32LittleEndian(stack[(i * 4)..]);
                var method = methods.Resolve(address, header.TimeStamp);
                if (method is null)
                {
                    frames[i] = $"[unresolved:0x{address:x}]";
                    unresolved++;
                }
                else
                {
                    frames[i] = method.Name;
                    truncated |= method.Truncated;
                }
            }
        }
        return new(header.TimeStamp, checked((uint)header.ThreadId), type, frames, unresolved, truncated);
    }

    private static unsafe void ReadMethod(PerfMethodMap methods, EventPipeMetadata metadata, ref EventPipeEventHeader header)
    {
        var version = header.VersionOverride ?? metadata.Version;
        if (version is null or < 0 or > 2)
        {
            throw new InvalidDataException("Unsupported CLR verbose-method event version.");
        }
        if (header.PayloadSize < 36)
        {
            throw new InvalidDataException("Invalid CLR verbose-method payload length.");
        }
        var payload = new ReadOnlySpan<byte>((void*)header.Payload, header.PayloadSize);
        var methodId = BinaryPrimitives.ReadUInt64LittleEndian(payload);
        var moduleId = BinaryPrimitives.ReadUInt64LittleEndian(payload[8..]);
        var address = BinaryPrimitives.ReadUInt64LittleEndian(payload[16..]);
        var size = BinaryPrimitives.ReadUInt32LittleEndian(payload[24..]);
        var text = payload[36..];
        var ns = ReadString(ref text);
        var name = ReadString(ref text);
        var signature = ReadString(ref text);
        var trailingBytes = version switch { 0 => 0, 1 => 2, _ => 10 };
        if (text.Length != trailingBytes || size > ulong.MaxValue - address)
        {
            throw new InvalidDataException("Invalid CLR verbose-method layout.");
        }
        var rejitId = version == 2 ? BinaryPrimitives.ReadUInt64LittleEndian(text[2..]) : 0;
        var parameters = signature.IndexOf('(');
        var fullName = (ns.Length == 0 ? "" : ns + ".") + name + (parameters < 0 ? "" : signature[parameters..]);
        if (size != 0 && !string.IsNullOrWhiteSpace(name))
        {
            methods.Add(address, address + size, methodId, moduleId, rejitId, fullName, header.TimeStamp,
                metadata.ProviderName == "Microsoft-Windows-DotNETRuntimeRundown", metadata.EventId == 144);
        }
    }

    private static string ReadString(ref ReadOnlySpan<byte> payload)
    {
        const int maximumStringBytes = 128 * 1024;
        var length = 0;
        while (length + 1 < payload.Length && length <= maximumStringBytes)
        {
            if (payload[length] == 0 && payload[length + 1] == 0)
            {
                var value = Encoding.Unicode.GetString(payload[..length]);
                payload = payload[(length + 2)..];
                return value;
            }
            length += 2;
        }
        throw new InvalidDataException("Unterminated or oversized CLR method string.");
    }
}

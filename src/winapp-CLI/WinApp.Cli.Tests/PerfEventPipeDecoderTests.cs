// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

extern alias perfcollector;

using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ManagedCollector = perfcollector::WinApp.PerfCollector.ManagedCollector;
using CollectorSource = perfcollector::WinApp.Cli.Services.Performance.PerfStackSource;
using CollectorSample = perfcollector::WinApp.Cli.Services.Performance.PerfStackSample;
using CollectorJson = perfcollector::WinApp.Cli.Services.Performance.PerfStackJsonContext;
using CollectorCapture = perfcollector::WinApp.Cli.Services.Performance.PerfStackCapture;
using CollectorModes = perfcollector::WinApp.Cli.Services.Performance.PerfStackModes;
using CaptureStore = perfcollector::WinApp.PerfCollector.CaptureStore;

namespace WinApp.Cli.Tests;

[TestClass]
public sealed class PerfEventPipeDecoderTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void OfflineRebuildReplacesMissingOrDamagedSamplesAfterADecodeFailure(bool damaged)
    {
        using var trace = new TraceFixture();
        trace.Sample(110, [0x1005]);
        trace.Method(200, "Rebuilt", rundown: true);
        var directory = Path.GetDirectoryName(trace.Input)!;
        var stacks = Directory.CreateDirectory(Path.Join(directory, "stacks")).FullName;
        var raw = Path.Join(stacks, "managed.nettrace");
        File.WriteAllBytes(raw, trace.Bytes());
        var hash = CollectorModes.HashFile(raw);
        var samples = Path.Join(stacks, CollectorModes.SampleFile);
        if (damaged)
        {
            File.WriteAllText(samples, "damaged");
        }
        var capture = new CollectorCapture
        {
            CaptureId = Guid.NewGuid().ToString("N"), Pid = 123, Mode = CollectorModes.Managed,
            Frequency = Stopwatch.Frequency, Finalized = true,
            Managed = new("failed", 100, 300, Error: "Previous decoder failed.", AttachBeforeQpc: 99, AttachAfterQpc: 101),
        };
        new CaptureStore(stacks, capture, 1024 * 1024).Save();

        ManagedCollector.Rebuild(directory, 1024 * 1024);

        var rebuilt = CollectorCapture.Load(directory);
        Assert.AreEqual("completed", rebuilt.Managed.State);
        Assert.IsNull(rebuilt.Managed.Error);
        Assert.AreEqual(1L, rebuilt.Managed.Samples);
        Assert.AreEqual(CollectorModes.HashFile(samples), rebuilt.Managed.Sha256);
        var sample = JsonSerializer.Deserialize(File.ReadAllText(samples), CollectorJson.Default.PerfStackSample)!;
        Assert.AreEqual("Example.Generic`1.Rebuilt(!0)", sample.Frames.Single());
        Assert.AreEqual(hash, CollectorModes.HashFile(raw));
        Assert.IsEmpty(Directory.GetFiles(stacks, "*.tmp"));

        File.WriteAllBytes(raw, trace.Bytes()[..^1]);
        var before = File.ReadAllText(samples);
        var metadata = File.ReadAllText(Path.Join(stacks, "capture.json"));
        Assert.ThrowsExactly<FormatException>(() => ManagedCollector.Rebuild(directory, 1024 * 1024));
        Assert.AreEqual(before, File.ReadAllText(samples));
        Assert.AreEqual(metadata, File.ReadAllText(Path.Join(stacks, "capture.json")));
        Assert.IsEmpty(Directory.GetFiles(stacks, "*.tmp"));
    }

    [TestMethod]
    public void RundownNamesResolveWhileUnknownAddressesAndMissingStacksStayExplicit()
    {
        using var trace = new TraceFixture();
        trace.Sample(110, [0x1005, 0xdead]);
        trace.Sample(120, []);
        trace.Sample(130, [0x1005], kind: 1);
        trace.Sample(140, [], kind: 7);
        trace.Sample(150, [0x1005], threadIndex: 2);
        trace.Method(200, "Run", rundown: true);

        var (state, rows) = trace.Decode();

        Assert.AreEqual("completed", state.State);
        Assert.AreEqual(4L, state.Samples);
        Assert.AreEqual(100L, state.TraceStartQpc);
        Assert.AreEqual(110L, rows[0].Qpc);
        Assert.AreEqual(42U, rows[0].ThreadId);
        Assert.AreSequenceEqual<string>(["Example.Generic`1.Run(!0)", "[unresolved:0xdead]"], rows[0].Frames);
        Assert.AreEqual(1, rows[0].UnresolvedFrames);
        Assert.IsEmpty(rows[1].Frames);
        Assert.AreEqual("external", rows[2].Type);
        Assert.IsEmpty(rows[2].Frames);
        Assert.AreEqual("error", rows[3].Type);
    }

    [TestMethod]
    public void AddressReuseRespectsRuntimeLoadsAndUnloadsInsteadOfBackdatingRundown()
    {
        using var trace = new TraceFixture();
        trace.Sample(105, [0x1005]);
        trace.Sample(110, [0x1005]);
        trace.Method(110, "Old", methodId: 1);
        trace.Sample(120, [0x1005]);
        trace.Method(130, "Old", methodId: 1, unload: true);
        trace.Sample(135, [0x1005]);
        trace.Method(140, "New", methodId: 2);
        trace.Sample(150, [0x1005]);
        trace.Method(200, "New", methodId: 2, rundown: true);

        var (_, rows) = trace.Decode();

        Assert.AreSequenceEqual<string>(["[unresolved:0x1005]"], rows[0].Frames);
        Assert.AreSequenceEqual<string>(["[unresolved:0x1005]"], rows[1].Frames);
        Assert.AreSequenceEqual<string>(["Example.Generic`1.Old(!0)"], rows[2].Frames);
        Assert.AreSequenceEqual<string>(["[unresolved:0x1005]"], rows[3].Frames);
        Assert.AreSequenceEqual<string>(["Example.Generic`1.New(!0)"], rows[4].Frames);
    }

    [TestMethod]
    public void ConflictingRundownOrOverlappingLiveMethodsRemainUnresolved()
    {
        using var trace = new TraceFixture();
        trace.Method(110, "First", methodId: 1);
        trace.Method(120, "Second", methodId: 2);
        trace.Sample(130, [0x1005, 0x2005]);
        trace.Method(140, "Second", methodId: 2, unload: true);
        trace.Sample(150, [0x1005, 0x2005]);
        trace.Method(200, "RundownA", methodId: 3, address: 0x2000, rundown: true);
        trace.Method(210, "RundownB", methodId: 4, address: 0x2000, rundown: true);

        var (_, rows) = trace.Decode();

        Assert.AreEqual(2, rows[0].UnresolvedFrames);
        Assert.AreSequenceEqual<string>(["[unresolved:0x1005]", "[unresolved:0x2005]"], rows[0].Frames);
        Assert.AreSequenceEqual(rows[0].Frames, rows[1].Frames);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(2)]
    public void SequenceLossIsCountedOnceAcrossBothPasses(int missing)
    {
        using var trace = new TraceFixture();
        trace.Sample(110, [], sequence: 1);
        trace.Sample(120, [], sequence: 2 + missing);

        var (state, rows) = trace.Decode();

        Assert.AreEqual(missing, state.EventsLost);
        Assert.AreEqual(missing == 0 ? "completed" : "partial", state.State);
        Assert.HasCount(2, rows);
    }

    [TestMethod]
    public void ReusedStackIdentifiersAfterSequencePointUseTheNewStack()
    {
        using var trace = new TraceFixture();
        trace.Sample(110, [0x1005]);
        trace.Checkpoint(120);
        trace.Sample(130, [0x2005]);
        trace.Method(200, "First", methodId: 1, rundown: true);
        trace.Method(210, "Second", methodId: 2, address: 0x2000, rundown: true);

        var (state, rows) = trace.Decode();

        Assert.AreEqual(0, state.EventsLost);
        Assert.AreEqual("Example.Generic`1.First(!0)", rows[0].Frames[0]);
        Assert.AreEqual("Example.Generic`1.Second(!0)", rows[1].Frames[0]);
    }

    [TestMethod]
    public void RemovingAThreadUsesItsIndexInsteadOfAnotherThreadsOperatingSystemId()
    {
        using var trace = new TraceFixture();
        trace.Thread(42, 84);
        trace.Sample(110, []);
        trace.RemoveThread(1, 1);
        trace.Checkpoint(120, checkpointThread: false);
        trace.Sample(130, [], sequence: 1, threadIndex: 42, captureThreadIndex: 42);

        var (state, rows) = trace.Decode();

        Assert.AreEqual("completed", state.State);
        Assert.AreEqual(0, state.EventsLost);
        Assert.AreSequenceEqual<uint>([42, 84], rows.Select(row => row.ThreadId).ToArray());
    }

    [TestMethod]
    [DataRow(1, 2)]
    [DataRow(40, 1)]
    public void KnownSizeLimitedTailsKeepCompleteSamplesWithoutClaimingCompleteCoverage(int removed, int expected)
    {
        using var trace = new TraceFixture();
        trace.Method(105, "Before");
        trace.Sample(110, [0x1005]);
        trace.Sample(120, [0x1005]);
        File.WriteAllBytes(trace.Input, trace.Bytes()[..^removed]);

        var (state, rows) = trace.DecodeExisting(sizeLimited: true);

        Assert.AreEqual("partial", state.State);
        Assert.IsTrue(state.SizeLimited);
        Assert.HasCount(expected, rows);
        Assert.IsTrue(rows.All(row => row.Frames[0] == "Example.Generic`1.Before(!0)"));
    }

    [TestMethod]
    public void SizeLimitedRundownKeepsSamplesAndMarksMissingNamesUnresolved()
    {
        using var trace = new TraceFixture();
        trace.Sample(110, [0x1005]);
        trace.Method(200, "Incomplete", rundown: true);
        File.WriteAllBytes(trace.Input, trace.Bytes()[..^40]);

        var (state, rows) = trace.DecodeExisting(sizeLimited: true);

        Assert.AreEqual("partial", state.State);
        Assert.HasCount(1, rows);
        Assert.AreEqual(1, rows[0].UnresolvedFrames);
        Assert.AreEqual("[unresolved:0x1005]", rows[0].Frames[0]);
    }

    [TestMethod]
    public void FrameAndNameLimitsAreVisibleAndOutputLimitStopsWriting()
    {
        using var trace = new TraceFixture();
        trace.Sample(110, Enumerable.Repeat(0x1005UL, 129).ToArray());
        trace.Method(200, new string('M', 300), rundown: true);

        var (_, rows) = trace.Decode();

        Assert.HasCount(128, rows[0].Frames);
        Assert.IsTrue(rows[0].Truncated);
        Assert.IsLessThanOrEqualTo(256, rows[0].Frames[0].Length);
        Assert.Contains("[truncated:", rows[0].Frames[0]);
        var (limited, empty) = trace.Decode(maximum: 1);
        Assert.AreEqual("partial", limited.State);
        Assert.IsTrue(limited.SizeLimited);
        Assert.IsEmpty(empty);
    }

    [TestMethod]
    public void TruncatedTraceAndOversizedBlockAreRejectedBeforeReportingCompletion()
    {
        using var trace = new TraceFixture();
        trace.Sample(110, [0x1005]);
        var bytes = trace.Bytes();
        File.WriteAllBytes(trace.Input, bytes[..^1]);
        Assert.ThrowsExactly<FormatException>(() => trace.DecodeExisting());

        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(20), (1 << 24) | 0xffffff);
        File.WriteAllBytes(trace.Input, bytes[..60]);
        Assert.ThrowsExactly<FormatException>(() => trace.DecodeExisting());
        Assert.ThrowsExactly<FormatException>(() => trace.DecodeExisting(sizeLimited: true));
    }

    [TestMethod]
    public void UnsupportedMethodVersionAndClockMismatchAreRejected()
    {
        using var trace = new TraceFixture(methodVersion: 3);
        trace.Sample(110, [0x1005]);
        trace.Method(200, "Future", rundown: true);
        Assert.ThrowsExactly<InvalidDataException>(() => trace.Decode());

        var bytes = trace.Bytes();
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(48), Stopwatch.Frequency + 1);
        File.WriteAllBytes(trace.Input, bytes);
        Assert.ThrowsExactly<InvalidDataException>(() => trace.DecodeExisting());
    }

    // Small format-6 traces built from the released Microsoft reader's wire layout.
    // No captured application trace or external fixture generator is needed.
    private sealed class TraceFixture : IDisposable
    {
        private readonly string directory = Path.Join(Environment.CurrentDirectory, "artifacts",
            "decoder-tests", Guid.NewGuid().ToString("N"));
        private readonly List<byte[]> blocks = [];
        private int sequence;
        private int stackId;
        internal string Input => Path.Join(directory, "input.nettrace");

        internal TraceFixture(byte methodVersion = 0)
        {
            Directory.CreateDirectory(directory);
            blocks.Add(Block(1, writer =>
            {
                foreach (short value in new short[] { 2026, 12, 3, 16, 0, 0, 0, 0 })
                {
                    writer.Write(value);
                }
                writer.Write(100L);
                writer.Write(Stopwatch.Frequency);
                writer.Write(8);
                writer.Write(0);
            }));
            Thread(1, 42);
            Thread(2, 42, pid: 999);
            blocks.Add(Block(3, writer =>
            {
                writer.Write((ushort)0);
                Metadata(writer, 1, "Microsoft-DotNETCore-SampleProfiler", 0, 0);
                Metadata(writer, 2, "Microsoft-Windows-DotNETRuntime", 143, methodVersion);
                Metadata(writer, 3, "Microsoft-Windows-DotNETRuntime", 144, methodVersion);
                Metadata(writer, 4, "Microsoft-Windows-DotNETRuntimeRundown", 143, methodVersion);
            }));
        }

        internal void Thread(uint index, uint threadId, uint pid = 123)
        {
            blocks.Add(Block(6, writer =>
            {
                var thread = Payload(data =>
                {
                    VarUInt(data, index);
                    data.Write((byte)2);
                    VarUInt(data, pid);
                    data.Write((byte)3);
                    VarUInt(data, threadId);
                });
                writer.Write((ushort)thread.Length);
                writer.Write(thread);
            }));
        }

        internal void RemoveThread(uint index, uint sequence)
        {
            blocks.Add(Block(7, writer =>
            {
                VarUInt(writer, index);
                VarUInt(writer, sequence);
            }));
        }

        internal void Sample(long timestamp, ulong[] addresses, int kind = 2, int? sequence = null,
            long threadIndex = 1, long captureThreadIndex = 1)
        {
            var id = addresses.Length == 0 ? 0 : ++stackId;
            if (id != 0)
            {
                blocks.Add(Block(5, writer =>
                {
                    writer.Write(id);
                    writer.Write(1);
                    writer.Write(addresses.Length * sizeof(ulong));
                    foreach (var address in addresses)
                    {
                        writer.Write(address);
                    }
                }));
            }
            Event(1, timestamp, Payload(writer => writer.Write(kind)), id, sequence, threadIndex, captureThreadIndex);
        }

        internal void Method(long timestamp, string name, ulong methodId = 1, ulong address = 0x1000,
            bool rundown = false, bool unload = false)
        {
            Event(rundown ? 4 : unload ? 3 : 2, timestamp, Payload(writer =>
            {
                writer.Write(methodId);
                writer.Write(1UL);
                writer.Write(address);
                writer.Write(32U);
                writer.Write(0U);
                writer.Write(0U);
                writer.Write(Encoding.Unicode.GetBytes("Example.Generic`1\0" + name + "\0void (!0)\0"));
            }));
        }

        internal void Checkpoint(long timestamp, bool checkpointThread = true)
        {
            blocks.Add(Block(4, writer =>
            {
                writer.Write(timestamp);
                writer.Write(0U);
                writer.Write(checkpointThread ? 1U : 0U);
                if (checkpointThread)
                {
                    VarUInt(writer, 1);
                    VarUInt(writer, (uint)sequence);
                }
            }));
            stackId = 0;
        }

        private void Event(int metadata, long timestamp, byte[] payload, int stack = 0, int? number = null,
            long thread = 1, long captureThread = 1)
        {
            sequence = number ?? sequence + 1;
            blocks.Add(Block(2, writer =>
            {
                writer.Write((ushort)20);
                writer.Write((ushort)0);
                writer.Write(timestamp);
                writer.Write(timestamp);
                writer.Write(48 + payload.Length);
                writer.Write(metadata);
                writer.Write(sequence);
                writer.Write(thread);
                writer.Write(captureThread);
                writer.Write(0);
                writer.Write(stack);
                writer.Write(timestamp);
                writer.Write(0);
                writer.Write(payload.Length);
                writer.Write(payload);
            }));
        }

        internal byte[] Bytes() => Payload(writer =>
        {
            writer.Write("Nettrace"u8);
            writer.Write(0);
            writer.Write(6);
            writer.Write(0);
            foreach (var block in blocks)
            {
                writer.Write(block);
            }
            writer.Write(0); // End-of-stream block.
        });

        internal (CollectorSource State, CollectorSample[] Rows) Decode(long maximum = 1024 * 1024)
        {
            File.WriteAllBytes(Input, Bytes());
            return DecodeExisting(maximum);
        }

        internal (CollectorSource State, CollectorSample[] Rows) DecodeExisting(long maximum = 1024 * 1024,
            bool sizeLimited = false)
        {
            var output = Path.Join(directory, Guid.NewGuid().ToString("N") + ".ndjson");
            var state = ManagedCollector.Decode(Input, output, 123, maximum,
                new CollectorSource(SizeLimited: sizeLimited, AttachBeforeQpc: 99, AttachAfterQpc: 101));
            var rows = File.ReadLines(output)
                .Select(line => JsonSerializer.Deserialize(line, CollectorJson.Default.PerfStackSample)!).ToArray();
            return (state, rows);
        }

        private static void Metadata(BinaryWriter writer, uint id, string provider, uint eventId, byte version)
        {
            var metadata = Payload(data =>
            {
                VarUInt(data, id);
                Utf8(data, provider);
                VarUInt(data, eventId);
                Utf8(data, "");
                data.Write((ushort)0); // Payload fields are irrelevant to fixed-layout sample/CLR records.
                data.Write((ushort)2);
                data.Write((byte)9);
                data.Write(version);
            });
            writer.Write((ushort)metadata.Length);
            writer.Write(metadata);
        }

        private static byte[] Block(int kind, Action<BinaryWriter> write)
        {
            var payload = Payload(write);
            return Payload(writer =>
            {
                writer.Write((kind << 24) | payload.Length);
                writer.Write(payload);
            });
        }

        private static byte[] Payload(Action<BinaryWriter> write)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            write(writer);
            writer.Flush();
            return stream.ToArray();
        }

        private static void Utf8(BinaryWriter writer, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            VarUInt(writer, (uint)bytes.Length);
            writer.Write(bytes);
        }

        private static void VarUInt(BinaryWriter writer, uint value)
        {
            while (value >= 128)
            {
                writer.Write((byte)(value | 0x80));
                value >>= 7;
            }
            writer.Write((byte)value);
        }

        public void Dispose() => Directory.Delete(directory, recursive: true);
    }
}

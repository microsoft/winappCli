// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using WinApp.Cli.Services.Performance;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace WinApp.PerfCollector;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Length == 3 && args[0] == "rebuild" &&
                long.TryParse(args[2], out var maximum) && maximum is > 0 and <= PerfStackModes.MaximumFileBytes)
            {
                ManagedCollector.Rebuild(Path.GetFullPath(args[1]), maximum);
                return 0;
            }
            if (args.Length != 7 || !int.TryParse(args[0], out var pid) || pid <= 0 ||
                !long.TryParse(args[1], out var ticks) || !Guid.TryParseExact(args[2], "N", out _) ||
                !PerfStackModes.IsValid(args[4]) || args[4] == PerfStackModes.None ||
                !int.TryParse(args[5], out var duration) || duration is < 1 or > 300 ||
                !int.TryParse(args[6], out var size) || size is < 1 or > 1024)
            {
                throw new ArgumentException("The stack collector requires a private capture registration.");
            }
            using var identity = WindowsIdentity.GetCurrent();
            if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            {
                throw new InvalidOperationException("Stack collection must run without elevation.");
            }
            using var target = Process.GetProcessById(pid);
            var creation = new DateTime(ticks, DateTimeKind.Utc);
            if (target.StartTime.ToUniversalTime() != creation)
            {
                throw new InvalidOperationException("The target PID was reused.");
            }
            var directory = Path.GetFullPath(args[3]);
            Directory.CreateDirectory(directory);
            if (Directory.EnumerateFileSystemEntries(directory).Any())
            {
                throw new IOException("The stack output directory must be empty.");
            }
            var capture = new PerfStackCapture
            {
                CaptureId = args[2], Pid = pid, CreationUtc = creation,
                Frequency = Stopwatch.Frequency, Mode = args[4],
            };
            var store = new CaptureStore(directory, capture, Math.Min(size * 1024L * 1024, PerfStackModes.MaximumFileBytes));
            store.Save();
            using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(duration));
            _ = StopOnInputAsync(Console.In, lifetime);
            await ManagedCollector.RunAsync(target, store, lifetime.Token);
            capture.Finalized = true;
            store.Save();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    internal static Task StopOnInputAsync(TextReader input, CancellationTokenSource lifetime) => Task.Run(async () =>
    {
        try
        {
            await input.ReadLineAsync();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Closing the owning worker's stdin ends collection, including an unexpected worker exit.
        }
        try
        {
            await lifetime.CancelAsync();
        }
        catch (ObjectDisposedException)
        {
            // Collection may already have finished its duration.
        }
    });
}

internal sealed class CaptureStore(string directory, PerfStackCapture capture, long maximumBytes)
{
    private readonly object gate = new();
    public string Directory { get; } = directory;
    public long MaximumBytes { get; } = maximumBytes;

    public void Update(PerfStackSource state)
    {
        lock (gate)
        {
            capture.Managed = state;
            Save();
        }
    }

    public void Save(Action? onRenameRefused = null)
    {
        lock (gate)
        {
            var path = Path.Join(Directory, "capture.json");
            WinApp.Cli.Helpers.AtomicFile.WriteAllText(path,
                JsonSerializer.Serialize(capture, PerfStackJsonContext.Default.PerfStackCapture), onRenameRefused);
        }
    }
}

internal sealed class SampleWriter : IDisposable
{
    private readonly FileStream stream;
    private readonly long maximum;
    public long Count { get; private set; }
    public bool SizeLimited { get; private set; }

    public SampleWriter(string path, long maximum)
    {
        stream = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        this.maximum = maximum;
    }

    public bool Write(PerfStackSample sample)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(sample, PerfStackJsonContext.Default.PerfStackSample);
        if (stream.Length + bytes.Length + 1 > maximum)
        {
            SizeLimited = true;
            return false;
        }
        stream.Write(bytes);
        stream.WriteByte((byte)'\n');
        Count++;
        return true;
    }

    public void Dispose() => stream.Dispose();
}

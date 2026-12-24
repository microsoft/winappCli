// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WinApp.Cli.Services.Performance;

internal sealed record PerfRustFunction(string Name, string? File, int? Line);

/// <summary>One moment the UI thread was busy in the app's own code. <c>Ms</c> is the time since the previous sample.</summary>
internal sealed record PerfRustSample(long Qpc, double Ms, int Function);

internal sealed record PerfRustSamples(string? Problem, PerfRustFunction[] Functions, PerfRustSample[] Samples);

internal sealed record PerfRustFunctionTime(string Name, string? Source, double Ms, int Samples);

internal sealed record PerfRustSummary(string? Problem, List<PerfRustFunctionTime> Functions)
{
    private const int MaxFunctions = 10;

    public static PerfRustSummary? Create(PerfCaptureDocument capture, PerfRange range)
    {
        var file = new FileInfo(Path.Join(capture.Directory, PerfRustSampler.FileName));
        if (!file.Exists)
        {
            return null;
        }
        if (file.Length > 8 * 1024 * 1024)
        {
            throw new InvalidDataException($"{PerfRustSampler.FileName} is too large.");
        }
        var data = JsonSerializer.Deserialize(File.ReadAllText(file.FullName), PerfJsonContext.Default.PerfRustSamples)
            ?? throw new InvalidDataException($"{PerfRustSampler.FileName} is empty.");
        return new(data.Problem, Rank(data, qpc => (qpc - capture.ReadyQpc!.Value) * 1000.0 / capture.Frequency, range));
    }

    internal static List<PerfRustFunctionTime> Rank(PerfRustSamples data, Func<long, double> timeMs, PerfRange range) =>
        [.. data.Samples
            .Where(s => s.Function >= 0 && s.Function < data.Functions.Length && timeMs(s.Qpc) >= range.FromMs && timeMs(s.Qpc) <= range.ToMs)
            .GroupBy(s => s.Function)
            .Select(g =>
            {
                var function = data.Functions[g.Key];
                return new PerfRustFunctionTime(function.Name, function.File is null ? null : $"{function.File}:{function.Line}",
                    Math.Round(g.Sum(s => s.Ms), 1), g.Count());
            })
            .OrderByDescending(f => f.Ms)
            .Take(MaxFunctions)];
}

/// <summary>
/// Names the Rust functions that keep a Rust app's UI thread busy. About 100 times a second it pauses the UI thread for a
/// moment, reads its call stack, and notes the innermost function from the app's own source. Needs no administrator rights.
/// </summary>
internal sealed unsafe partial class PerfRustSampler : IDisposable
{
    public const string FileName = "rust-samples.json";
    private const int IntervalMs = 10;
    private const int MaxSamples = 30_000;
    private const int MaxFrames = 96;
    private const double MaxSampleMs = 100;

    // These can be built from a local copy, so their source path alone doesn't tell them from the app.
    private static readonly HashSet<string> LibraryCrates = ["core", "std", "alloc", "windows", "windows_collections", "windows_core", "windows_future",
        "windows_numerics", "windows_reactor", "windows_reactor_setup", "windows_result", "windows_strings", "windows_threading", "windows_time"];

    private readonly Process process;
    private readonly string executable;
    private readonly string outputPath;
    private readonly Thread thread;
    private volatile bool stopping;
    private bool sawAppSource;

    private readonly Dictionary<ulong, (int Function, bool IsMain)> resolved = [];
    private readonly Dictionary<(string Name, string? File), int> functionIds = [];
    private readonly List<PerfRustFunction> functions = [];
    private readonly List<Dictionary<int, int>> functionLines = [];
    private readonly List<PerfRustSample> samples = [];

    private PerfRustSampler(Process process, string executable, string outputPath)
    {
        this.process = process;
        this.executable = executable;
        this.outputPath = outputPath;
        thread = new Thread(Run) { IsBackground = true, Name = "Rust sampler" };
        thread.Start();
    }

    /// <summary>Starts sampling when <paramref name="process"/> is a Rust app; returns null for every other app.</summary>
    public static PerfRustSampler? TryStart(Process process, string captureDirectory)
    {
        try
        {
            var executable = process.MainModule?.FileName;
            return executable is not null && IsRustWinUI(executable)
                ? new(process, executable, Path.Join(captureDirectory, FileName))
                : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The Rust standard library's panic messages carry its build path, which starts with <c>/rustc/</c>, and a Rust app
    /// names the WinUI types it creates. Other programs with some Rust inside (Node.js, for example) are left alone.
    /// </summary>
    internal static bool IsRustWinUI(string executable)
    {
        using var stream = new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var rust = false;
        var winui = false;
        var buffer = new byte[1024 * 1024];
        var kept = 0;
        int read;
        while ((read = stream.Read(buffer, kept, buffer.Length - kept)) > 0)
        {
            var length = kept + read;
            rust |= buffer.AsSpan(0, length).IndexOf("/rustc/"u8) >= 0;
            winui |= buffer.AsSpan(0, length).IndexOf("Microsoft.UI.Xaml"u8) >= 0;
            if (rust && winui)
            {
                return true;
            }
            kept = Math.Min("Microsoft.UI.Xaml".Length - 1, length);
            buffer.AsSpan(length - kept, kept).CopyTo(buffer);
        }
        return false;
    }

    public void Dispose()
    {
        stopping = true;
        thread.Join(TimeSpan.FromSeconds(10));
    }

    private void Run()
    {
        string? problem;
        try
        {
            problem = Sample();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or DllNotFoundException)
        {
            problem = process.HasExited ? null : $"The app's functions could not be sampled: {ex.Message}";
        }
        for (var i = 0; i < functions.Count; i++)
        {
            functions[i] = functions[i] with { Line = functionLines[i].Count == 0 ? null : functionLines[i].MaxBy(l => l.Value).Key };
        }
        try
        {
            File.WriteAllText(outputPath, JsonSerializer.Serialize(new PerfRustSamples(problem, [.. functions], [.. samples]), PerfJsonContext.Default.PerfRustSamples));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The rest of the recording is still useful without this list.
        }
    }

    private string? Sample()
    {
        var architecture = PeHelper.DetectPeArchitecture(executable);
        var own = RuntimeInformation.ProcessArchitecture.ToString();
        if (!string.Equals(architecture, own, StringComparison.OrdinalIgnoreCase))
        {
            return $"This is an {architecture} app and winapp is {own.ToLowerInvariant()}. Use the {architecture} winapp to see its Rust functions.";
        }

        // Until there is a window to ask, assume the UI runs on the thread that called main, as windows-reactor's does by default.
        using var uiThread = process.Threads.Cast<ProcessThread>().MinBy(t => t.StartTime)
            ?? throw new InvalidOperationException("The app has no threads.");
        var processHandle = process.Handle;
        var threadHandle = OpenThread(ThreadSuspendResume | ThreadGetContext | ThreadQueryInformation, false, (uint)uiThread.Id);
        var threadId = (uint)uiThread.Id;
        var foundWindow = false;
        if (threadHandle == 0)
        {
            throw new System.ComponentModel.Win32Exception();
        }
        var module = process.MainModule!;
        var (moduleStart, moduleEnd) = ((ulong)module.BaseAddress, (ulong)module.BaseAddress + (ulong)module.ModuleMemorySize);

        _ = SymSetOptions(SymoptUndname | SymoptDeferredLoads | SymoptLoadLines | SymoptFailCriticalErrors | SymoptNoPrompts);
        // An explicit search path keeps _NT_SYMBOL_PATH symbol servers out of the recording.
        if (!SymInitializeW(processHandle, Path.GetDirectoryName(executable), true))
        {
            CloseHandle(threadHandle);
            throw new System.ComponentModel.Win32Exception();
        }
        var context = (byte*)NativeMemory.AlignedAlloc(4096, 16);
        try
        {
            var dbghelp = NativeLibrary.Load("dbghelp.dll", typeof(PerfRustSampler).Assembly, DllImportSearchPath.System32);
            var functionTable = NativeLibrary.GetExport(dbghelp, "SymFunctionTableAccess64");
            var moduleBase = NativeLibrary.GetExport(dbghelp, "SymGetModuleBase64");

            var frames = stackalloc ulong[MaxFrames];
            var last = Stopwatch.GetTimestamp();
            var lastRefresh = last;
            while (!stopping && samples.Count < MaxSamples && !process.HasExited)
            {
                Thread.Sleep(IntervalMs);
                if (SuspendThread(threadHandle) == uint.MaxValue)
                {
                    break;
                }
                int count;
                try
                {
                    count = Walk(processHandle, threadHandle, context, frames, functionTable, moduleBase);
                }
                finally
                {
                    _ = ResumeThread(threadHandle);
                }
                var now = Stopwatch.GetTimestamp();
                var elapsed = Math.Min(MaxSampleMs, Stopwatch.GetElapsedTime(last, now).TotalMilliseconds);
                last = now;

                for (var i = 0; i < count; i++)
                {
                    if (frames[i] < moduleStart || frames[i] >= moduleEnd)
                    {
                        continue;
                    }
                    // A return address points after the call, which may already be the next line.
                    var (function, isMain) = Resolve(processHandle, i == 0 ? frames[i] : frames[i] - 1);
                    if (function >= 0)
                    {
                        // Only main on the stack means the message loop is waiting for input or drawing.
                        if (!isMain)
                        {
                            samples.Add(new(now, Math.Round(elapsed, 2), function));
                        }
                        break;
                    }
                }

                // WinUI loads its DLLs after this starts; walking through them needs to know where they are.
                if (Stopwatch.GetElapsedTime(lastRefresh, now) > TimeSpan.FromSeconds(1))
                {
                    lastRefresh = now;
                    SymRefreshModuleList(processHandle);
                    if (!foundWindow && WindowThreadId() is var windowThread and not 0)
                    {
                        foundWindow = true;
                        if (windowThread != threadId &&
                            OpenThread(ThreadSuspendResume | ThreadGetContext | ThreadQueryInformation, false, windowThread) is var windowThreadHandle and not 0)
                        {
                            CloseHandle(threadHandle);
                            (threadHandle, threadId) = (windowThreadHandle, windowThread);
                        }
                    }
                }
            }
            return sawAppSource || resolved.Count == 0
                ? null
                : "This build has no Rust function names or its .pdb file is missing. Record a Debug build, or use 'winapp run -c Release --profile <dir>', which adds them.";
        }
        finally
        {
            NativeMemory.AlignedFree(context);
            SymCleanup(processHandle);
            CloseHandle(threadHandle);
        }
    }

    private uint WindowThreadId()
    {
        try
        {
            using var current = Process.GetProcessById(process.Id);
            return current.MainWindowHandle is var window and not 0 ? GetWindowThreadProcessId(window, 0) : 0;
        }
        catch (ArgumentException)
        {
            return 0;
        }
    }

    private static int Walk(nint processHandle, nint threadHandle, byte* context, ulong* frames, nint functionTable, nint moduleBase)
    {
        NativeMemory.Clear(context, 4096);
        var arm64 = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
        *(uint*)(context + (arm64 ? 0 : 0x30)) = arm64 ? 0x00400007u : 0x0010000Bu;
        if (!GetThreadContext(threadHandle, context))
        {
            return 0;
        }
        // STACKFRAME64 is 264 bytes; AddrPC.Offset is first. dbghelp fills the rest from the thread context.
        var frame = stackalloc byte[512];
        NativeMemory.Clear(frame, 512);
        var count = 0;
        while (count < MaxFrames &&
            StackWalk64(arm64 ? 0xAA64u : 0x8664u, processHandle, threadHandle, frame, context, 0, functionTable, moduleBase, 0))
        {
            var address = *(ulong*)frame;
            if (address == 0)
            {
                break;
            }
            frames[count++] = address;
        }
        return count;
    }

    /// <summary>The innermost function from the app's own source at an address, or -1 when there is none.</summary>
    private (int Function, bool IsMain) Resolve(nint processHandle, ulong address)
    {
        if (!resolved.TryGetValue(address, out var result))
        {
            resolved[address] = result = Find();
        }
        return result;

        (int, bool) Find()
        {
            // Optimised builds inline small functions; the PDB still lists them, innermost first.
            var inlined = SymAddrIncludeInlineTrace(processHandle, address);
            uint first = 0;
            if (inlined > 0 && !SymQueryInlineTrace(processHandle, address, 0, address, address, out first, out _))
            {
                inlined = 0;
            }
            for (uint i = 0; i <= inlined; i++)
            {
                var inlineContext = i < inlined ? first + i : 0;
                if (ReadName(processHandle, address, inlineContext) is not { } symbol)
                {
                    continue;
                }
                var (file, line) = ReadLine(processHandle, address, inlineContext);
                sawAppSource |= File.Exists(file);
                if (AppFunction(symbol, file, File.Exists) is not { } name)
                {
                    continue;
                }
                if (!functionIds.TryGetValue((name, file), out var id))
                {
                    functionIds[(name, file)] = id = functions.Count;
                    functions.Add(new(DisplayName(name), file, null));
                    functionLines.Add([]);
                }
                functionLines[id][line] = functionLines[id].GetValueOrDefault(line) + 1;
                return (id, MainFunction().IsMatch(name));
            }
            return (-1, false);
        }
    }

    /// <summary>
    /// The function to report for a symbol, or null when it isn't the app's own code (the standard library, crates from
    /// crates.io, windows-reactor). Closures count as the function they are written in.
    /// </summary>
    internal static string? AppFunction(string symbol, string? file, Func<string, bool> fileExists)
    {
        var name = symbol;
        var closure = name.IndexOf("::closure$", StringComparison.Ordinal);
        var generic = name.IndexOf('<');
        var end = Math.Min(closure < 0 ? name.Length : closure, generic < 0 ? name.Length : generic);
        name = name[..end];
        var crate = name.Split("::")[0];
        if (!name.Contains("::") || LibraryCrates.Contains(crate))
        {
            return null;
        }
        // Standard library and registry sources keep their build path, so they don't exist here or sit in cargo's cache.
        return file is not null && fileExists(file) &&
            !file.Contains(@"\registry\src\", StringComparison.OrdinalIgnoreCase) &&
            !file.Contains(@"\git\checkouts\", StringComparison.OrdinalIgnoreCase)
            ? name
            : null;
    }

    /// <summary><c>app::impl$0::view</c> is how the PDB writes a method; people know it as <c>app::view</c>.</summary>
    internal static string DisplayName(string name) => ImplSegment().Replace(name, "");

    private static string? ReadName(nint processHandle, ulong address, uint inlineContext)
    {
        const int maxName = 1024;
        var info = stackalloc byte[88 + maxName * 2];
        NativeMemory.Clear(info, 88);
        *(uint*)info = 88;
        *(uint*)(info + 80) = maxName;
        var found = inlineContext != 0
            ? SymFromInlineContextW(processHandle, address, inlineContext, out _, info)
            : SymFromAddrW(processHandle, address, out _, info);
        return found ? new string((char*)(info + 84)) : null;
    }

    private static (string? File, int Line) ReadLine(nint processHandle, ulong address, uint inlineContext)
    {
        var line = stackalloc byte[40];
        NativeMemory.Clear(line, 40);
        *(uint*)line = 40;
        var found = inlineContext != 0
            ? SymGetLineFromInlineContextW(processHandle, address, inlineContext, 0, out _, line)
            : SymGetLineFromAddrW64(processHandle, address, out _, line);
        return found ? (new string(*(char**)(line + 24)), (int)*(uint*)(line + 16)) : (null, 0);
    }

    [GeneratedRegex(@"^[^:]+::main$")]
    private static partial Regex MainFunction();

    [GeneratedRegex(@"::impl\$\d+")]
    private static partial Regex ImplSegment();

    private const uint ThreadSuspendResume = 0x2, ThreadGetContext = 0x8, ThreadQueryInformation = 0x40;
    private const uint SymoptUndname = 0x2, SymoptDeferredLoads = 0x4, SymoptLoadLines = 0x10, SymoptFailCriticalErrors = 0x200, SymoptNoPrompts = 0x80000;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenThread(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint threadId);
    [LibraryImport("kernel32.dll")]
    private static partial uint SuspendThread(nint thread);
    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, nint processId);
    [LibraryImport("kernel32.dll")]
    private static partial uint ResumeThread(nint thread);
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetThreadContext(nint thread, byte* context);
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("dbghelp.dll")]
    private static partial uint SymSetOptions(uint options);
    [LibraryImport("dbghelp.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SymInitializeW(nint process, string? searchPath, [MarshalAs(UnmanagedType.Bool)] bool invade);
    [LibraryImport("dbghelp.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SymCleanup(nint process);
    [LibraryImport("dbghelp.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SymRefreshModuleList(nint process);
    [LibraryImport("dbghelp.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool StackWalk64(uint machine, nint process, nint thread, byte* frame, byte* context, nint readMemory, nint functionTable, nint moduleBase, nint translate);
    [LibraryImport("dbghelp.dll")]
    private static partial uint SymAddrIncludeInlineTrace(nint process, ulong address);
    [LibraryImport("dbghelp.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SymQueryInlineTrace(nint process, ulong startAddress, uint startContext, ulong startReturnAddress, ulong address, out uint context, out uint frameIndex);
    [LibraryImport("dbghelp.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SymFromAddrW(nint process, ulong address, out ulong displacement, byte* symbol);
    [LibraryImport("dbghelp.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SymFromInlineContextW(nint process, ulong address, uint context, out ulong displacement, byte* symbol);
    [LibraryImport("dbghelp.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SymGetLineFromAddrW64(nint process, ulong address, out uint displacement, byte* line);
    [LibraryImport("dbghelp.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SymGetLineFromInlineContextW(nint process, ulong address, uint context, ulong moduleBase, out uint displacement, byte* line);
}

using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Symbols;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;

internal static class Program
{
    private static int Main(string[] args)
    {
        Console.WriteLine($"dynamicCode={RuntimeFeature.IsDynamicCodeSupported}, arch={System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}, TraceEvent={typeof(TraceLog).Assembly.GetName().Version}");
        try
        {
            if (args.Length >= 3 && args[0] is "convert" or "kernel" && File.Exists(args[2]))
            {
                Console.Error.WriteLine("Choose a new index path, or open the existing index with read or kernel-read.");
                return 1;
            }

            switch (args)
            {
#if !AOTPUBLISH
                case ["capture", var output, var duration] when int.TryParse(duration, out int ms) && ms > 0:
                    Capture(output, ms);
                    return 0;
#endif
                case ["convert", var input, var index]:
                    return Read(TraceLog.CreateFromEventPipeDataFile(input, index), 0);
                case ["read", var index]:
                    return Read(index, 0);
                case ["kernel", var input, var index, var id] when int.TryParse(id, out int pid) && pid > 0:
                    var options = new TraceLogOptions { LocalSymbolsOnly = true, AlwaysResolveSymbols = false };
                    return Read(TraceLog.CreateFromEventTraceLogFile(input, index, options), pid);
                case ["kernel-read", var index, var id] when int.TryParse(id, out int pid) && pid > 0:
                    return Read(index, pid);
                default:
                    Console.Error.WriteLine("""
                        Probe convert <input.nettrace> <index.etlx>
                        Probe read <index.etlx>
                        Probe kernel <input.etl> <index.etlx> <pid>
                        Probe kernel-read <index.etlx> <pid>
                        """);
#if !AOTPUBLISH
                    Console.Error.WriteLine("Probe capture <output.nettrace> <duration-ms>");
#endif
                    return 1;
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

#if !AOTPUBLISH
    private static void Capture(string path, int duration)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var settings = Process.GetProcessesByName("PowerToys.Settings").SingleOrDefault();
        if (settings is null)
        {
            var runner = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerToys", "PowerToys.exe");
            Process.Start(new ProcessStartInfo(runner, "--open-settings") { UseShellExecute = true });
            do
            {
                Thread.Sleep(10);
                token.ThrowIfCancellationRequested();
                settings = Process.GetProcessesByName("PowerToys.Settings").SingleOrDefault();
            } while (settings is null);
        }
        using var process = settings;
        Console.WriteLine($"PowerToys.Settings pid={process.Id}");
        while (!DiagnosticsClient.GetPublishedProcesses().Contains(process.Id))
        {
            token.ThrowIfCancellationRequested();
            Thread.Sleep(10);
        }
        var client = new DiagnosticsClient(process.Id);
        var providers = new EventPipeProvider[]
        {
            new("Microsoft-DotNETCore-SampleProfiler", EventLevel.Informational, 0xf000),
            new("Microsoft-Windows-DotNETRuntime", EventLevel.Informational, 0x100003801D)
        };
        using var session = client.StartEventPipeSessionAsync(providers, true, 64, token).GetAwaiter().GetResult();
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(duration) + TimeSpan.FromSeconds(30));
        var copying = session.EventStream.CopyToAsync(stream, token);
        Console.WriteLine($"Collecting {duration}ms, process age={(DateTime.Now - process.StartTime).TotalMilliseconds:F1}ms");
        Thread.Sleep(duration);
        session.Stop();
        copying.GetAwaiter().GetResult();
        Console.WriteLine($"Saved {stream.Length} bytes");
    }
#endif

    private static int Read(string file, int kernelPid)
    {
        Console.WriteLine("Opening " + file);
        using var log = new TraceLog(file);
        int total = 0, stacked = 0, named = 0, app = 0, dashboard = 0, appAndNative = 0;
        int nativeNamed = 0, mixedNamed = 0, mixedXaml = 0, nativeLeaf = 0, interopSeen = 0;
        var leafNames = new Dictionary<string, int>();
        var clrNames = new Dictionary<string, int>();
        var xamlNames = new Dictionary<string, int>();
        var nativeModules = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Microsoft.UI.Xaml", "coreclr", "PowerToys.Interop" };
        var symbolMode = Environment.GetEnvironmentVariable("LOCAL_PDB");
        using var dbg = kernelPid != 0 && symbolMode == "dbghelp" ? new LocalSymbols() : null;
        var interop = new HashSet<ulong>();
        if (kernelPid != 0 && symbolMode == "1")
        {
            var symbols = Path.GetFullPath("symbols");
            using var sr = new SymbolReader(Console.Out, "srv*" + symbols) { Options = SymbolReaderOptions.CacheOnly };
            var modulesToLoad = new HashSet<TraceModuleFile>();
            foreach (var e in log.Events)
            {
                if (e.ProcessID != kernelPid || e is not SampledProfileTraceData)
                {
                    continue;
                }
                for (var f = e.CallStack(); f != null; f = f.Caller)
                {
                    var a = f.CodeAddress;
                    if (nativeModules.Contains(a.ModuleName) && a.ModuleFile != null)
                    {
                        modulesToLoad.Add(a.ModuleFile);
                    }
                }
            }
            foreach (var mod in modulesToLoad)
            {
                Console.WriteLine($"Target PDB: {Path.GetFileName(mod.PdbName)} {mod.PdbSignature:N}{mod.PdbAge:x}");
                if (!string.IsNullOrEmpty(mod.PdbName) && Directory.Exists(Path.Combine(symbols, Path.GetFileName(mod.PdbName))))
                {
                    log.CodeAddresses.LookupSymbolsForModule(sr, mod);
                }
            }
        }
        var byName = new Dictionary<string, int>();
        var byModule = new Dictionary<string, int>();
        var addresses = new Dictionary<CodeAddressIndex, TraceCodeAddress>();
        string? example = null;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var ev in log.Events)
        {
            bool isSample = kernelPid == 0
                ? ev.ProviderName == "Microsoft-DotNETCore-SampleProfiler" && (int)ev.ID == 0
                : ev.ProcessID == kernelPid && ev is SampledProfileTraceData;
            if (!isSample)
            {
                continue;
            }

            total++;
            var stack = ev.CallStack();
            if (stack != null)
            {
                stacked++;
            }

            var names = new HashSet<string>();
            var modules = new HashSet<string>();
            var frames = new List<string>();
            bool hasApp = false, hasNative = false, hasDashboard = false, hasNativeName = false, hasXaml = false;
            var mixedFrames = new List<string>();
            var nativeFrames = new HashSet<string>();
            for (var f = stack; f != null; f = f.Caller)
            {
                var a = f.CodeAddress;
                addresses.TryAdd(a.CodeAddressIndex, a);
                string method = a.FullMethodName;
                string mod = a.ModuleName;
                if (dbg != null && (mod.Equals("coreclr", StringComparison.OrdinalIgnoreCase) || mod.Equals("microsoft.ui.xaml", StringComparison.OrdinalIgnoreCase)))
                {
                    method = dbg.Lookup(a);
                }
                if (method.Length > 0)
                {
                    names.Add(method);
                }
                if (mod.Length > 0)
                {
                    modules.Add(mod);
                }
                hasDashboard |= method.Contains("DashboardViewModel");
                if (method.StartsWith("Microsoft.PowerToys.Settings.", StringComparison.Ordinal))
                {
                    hasApp = true;
                    mixedFrames.Add($"{frames.Count}:{mod}!{method.Split('(')[0]}");
                }
                if (mod.Equals("PowerToys.Interop", StringComparison.OrdinalIgnoreCase) && a.ModuleFile != null)
                {
                    interopSeen++;
                    interop.Add(a.Address - a.ModuleFile.ImageBase);
                }
                if (nativeModules.Contains(mod) && method.Length > 0 && !method.StartsWith("??", StringComparison.Ordinal))
                {
                    var key = $"{mod}!{method}";
                    hasNativeName = true;
                    hasXaml |= mod.Equals("Microsoft.UI.Xaml", StringComparison.OrdinalIgnoreCase);
                    mixedFrames.Add($"{frames.Count}:{key}");
                    nativeFrames.Add(key);
                    if (frames.Count == 0 && ev is SampledProfileTraceData sample && sample.InstructionPointer == a.Address)
                    {
                        nativeLeaf++;
                        leafNames[key] = leafNames.GetValueOrDefault(key) + 1;
                    }
                }
                hasNative |= mod.Equals("Microsoft.UI.Xaml", StringComparison.OrdinalIgnoreCase) || mod.Equals("coreclr", StringComparison.OrdinalIgnoreCase);
                frames.Add(mod + "!" + (method.Length == 0 ? "0x" + a.Address.ToString("x") : method));
            }
            if (hasApp)
            {
                app++;
                if (hasNative)
                {
                    appAndNative++;
                }
                if (hasNativeName)
                {
                    mixedNamed++;
                }
                if (hasXaml)
                {
                    mixedXaml++;
                }
            }
            if (hasDashboard)
            {
                dashboard++;
            }
            if (hasNativeName)
            {
                nativeNamed++;
            }
            if (hasNativeName && hasApp && (mixedNamed <= 2 || hasXaml && mixedXaml <= 2))
            {
                var i = mixedFrames.FindIndex(f => f.Contains("!Microsoft.PowerToys.Settings."));
                Console.WriteLine($"Mixed stack tid={ev.ThreadID} at {ev.TimeStampRelativeMSec:F3}ms leaf-first: " +
                    string.Join(" <- ", mixedFrames.Skip(Math.Max(0, i - 3)).Take(15)));
            }
            foreach (var n in nativeFrames)
            {
                if (n.StartsWith("coreclr!", StringComparison.OrdinalIgnoreCase))
                {
                    clrNames[n] = clrNames.GetValueOrDefault(n) + 1;
                }
                else if (n.StartsWith("Microsoft.UI.Xaml!", StringComparison.OrdinalIgnoreCase))
                {
                    xamlNames[n] = xamlNames.GetValueOrDefault(n) + 1;
                }
            }
            if (names.Count != 0)
            {
                named++;
            }
            if (example is null && (kernelPid == 0 ? hasDashboard : hasApp && hasNative))
            {
                example = string.Join(" <- ", frames.Where(f => f.Contains("DashboardViewModel") || f.Contains("PowerToys") || f.StartsWith("coreclr!") || f.StartsWith("Microsoft.UI.Xaml!")).Take(7));
            }
            foreach (var n in names)
            {
                byName[n] = byName.GetValueOrDefault(n) + 1;
            }
            foreach (var m in modules)
            {
                byModule[m] = byModule.GetValueOrDefault(m) + 1;
            }
            hash.AppendData(Encoding.UTF8.GetBytes($"{ev.TimeStampRelativeMSec:R}:{ev.ProcessID}:{ev.ThreadID}:{string.Join(';', frames)}\n"));
        }
        Console.WriteLine($"samples={total} stacked={stacked} named={named} PowerToys={app} DashboardViewModel={dashboard} app+nativeModule={appAndNative} lost={log.EventsLost}");
        Console.WriteLine("StackDigest=" + Convert.ToHexString(hash.GetHashAndReset()));
        Console.WriteLine("Example: " + example);
        foreach (var x in byName.Where(p => p.Key.Contains("PowerToys")).OrderByDescending(p => p.Value).Take(5))
        {
            Console.WriteLine($"{x.Value} {x.Key}");
        }
        if (kernelPid != 0)
        {
            Console.WriteLine("Modules: " + string.Join(", ", byModule.OrderByDescending(p => p.Value).Take(16)));
            Console.WriteLine($"NativeNamed={nativeNamed} PowerToysManagedAndNativeNamed={mixedNamed} PowerToysManagedAndXamlNamed={mixedXaml} nativeConfirmedLeaf={nativeLeaf} interopFrames={interopSeen}");
            Console.WriteLine("Interop RVAs: " + string.Join(", ", interop.Order().Select(x => x.ToString("X"))));
            foreach (var table in new[] { leafNames, clrNames, xamlNames })
            {
                foreach (var p in table.OrderByDescending(x => x.Value).Take(4))
                {
                    Console.WriteLine($"{(table == leafNames ? "IP" : "through")} {p.Value} {p.Key}");
                }
            }
        }
        int mapped = addresses.Values.Count(a => a.ILOffset >= 0);
        Console.WriteLine($"IL-mapped distinct addresses={mapped}/{addresses.Count}");
        return total > 0 && stacked > 0 && app > 0 ? 0 : 2;
    }
}

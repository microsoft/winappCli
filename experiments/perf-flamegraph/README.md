# PowerToys Settings sampling experiments

These two Windows prototypes run independently of `winapp perf`. Use PowerShell
in this directory with the .NET 10 SDK and Node.js. Keep traces, symbols and
reports local: even the HTML contains method names. Use fresh output paths.

## Render a startup flame graph

Start with `settings.nettrace`, a .NET EventPipe trace of PowerToys Settings
startup with SampleProfiler stacks and managed method names.

```powershell
dotnet run --project .\flame-demo\Export.csproj -- settings.nettrace launch.etlx stacks.json
node .\flame-demo\render.cjs stacks.json launch.html
Start-Process .\launch.html
```

The graph combines samples from all threads whose stack contains
`Microsoft.PowerToys.Settings.UI.App.OnLaunched`. If none match, check that the
trace includes startup, not an already open Settings window. Click a method to
zoom, search by name, or select **Include framework** to see the intervening calls.

Width counts samples through a path, not calls, elapsed time or CPU usage.
EventPipe can sample waiting threads. Stackless samples are excluded; lost
events are reported for the whole trace.

## Inspect stacks offline

`Probe` converts a trace to a TraceEvent index (`.etlx`) and prints stack counts,
method names and a digest. Use `read` to reopen the index without converting it
again. It also accepts `launch.etlx` from the exporter.

```powershell
dotnet run --project .\perf-poc\Probe.csproj -- convert settings.nettrace managed.etlx
dotnet run --project .\perf-poc\Probe.csproj -- read managed.etlx
```

For a Windows kernel ETW trace with sampled CPU stacks and .NET method metadata
(see `perf-poc\Kernel.wprp`), use the process ID **in the trace**. These samples
represent execution on a CPU, not waiting threads. The graph above uses only
EventPipe, not kernel samples.

```powershell
$settingsPid = Read-Host 'PowerToys.Settings process ID in the trace'
dotnet run --project .\perf-poc\Probe.csproj -- kernel settings.etl kernel.etlx $settingsPid
dotnet run --project .\perf-poc\Probe.csproj -- kernel-read kernel.etlx $settingsPid
```

For native names, put matching PDBs (debug symbols) in
`symbols\<pdb-name>\<guid-and-age>\<pdb-name>`. Set `$env:LOCAL_PDB = '1'` for
TraceEvent's local cache or `'dbghelp'` for Windows DbgHelp before `kernel-read`.
DbgHelp expects matching `coreclr.dll` and `Microsoft.UI.Xaml.dll` under
`%LOCALAPPDATA%\PowerToys\WinUI3Apps`. Exit code 2 means no named Settings
stack was found.

To compare the same index under NativeAOT, install the Visual Studio C++ build
tools and use the target matching your machine (`win-arm64` or `win-x64`):

```powershell
dotnet publish .\perf-poc\Probe.csproj -c Release -r win-arm64 -p:PublishAot=true -o .\out
.\out\Probe.exe read managed.etlx
```

`Keep.xml` preserves constructors TraceEvent uses to reopen indexes. NativeAOT
is experimental: TraceEvent still reports trimming and AOT warnings. Only the
regular build has `capture <output.nettrace> <duration-ms>`, which attaches to
PowerToys Settings or opens it from the per-user install.

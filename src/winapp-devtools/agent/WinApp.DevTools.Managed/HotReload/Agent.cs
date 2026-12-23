// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.IO.Pipes;
using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using WinApp.HotReload.Protocol;

[assembly: MetadataUpdateHandler(typeof(WinApp.DevTools.Managed.HotReload.UpdateLanded))]

namespace WinApp.DevTools.Managed.HotReload;

/// <summary>
/// The app's end of 'winapp run --watch' hot reload: serves the helper's pipe (named by the launch environment) and
/// hands C# updates to <see cref="DeltaApplier"/>. The XAML layer adds its requests here.
/// </summary>
internal static class Agent
{
    public static void Start()
    {
        var pipeName = Environment.GetEnvironmentVariable(HotReloadFrames.PipeVariable);
        var token = Environment.GetEnvironmentVariable(HotReloadFrames.TokenVariable);
        if (string.IsNullOrEmpty(pipeName) || string.IsNullOrEmpty(token))
        {
            return;
        }
        // A package or project added while the app runs is copied next to it, but isn't in its startup dependency
        // list, so .NET wouldn't find it when updated code first uses it.
        AssemblyLoadContext.Default.Resolving += (context, name) =>
            Path.Combine(AppContext.BaseDirectory, name.Name + ".dll") is var path && File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        // Before the app's first component loads, so the UI thread is known without calling WinUI from another thread.
        XamlService.AdviseComponentLoaded(Rebuild.ComponentLoaded);
        _ = Task.Run(() => ServeAsync(pipeName, token));
    }

    private static async Task ServeAsync(string pipeName, string token)
    {
        while (true)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync().ConfigureAwait(false);
                while (await HotReloadFrames.ReadAsync<HotReloadRequest>(pipe, CancellationToken.None).ConfigureAwait(false) is { } request)
                {
                    var response = request.Token == token ? await HandleAsync(request).ConfigureAwait(false) : new HotReloadResponse { Error = "invalid hot reload token" };
                    await HotReloadFrames.WriteAsync(pipe, response, CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError("Hot reload connection failed: {0}", ex);
                await Task.Delay(200).ConfigureAwait(false);
            }
        }
    }

    private static async Task<HotReloadResponse> HandleAsync(HotReloadRequest request)
    {
        try
        {
            if (request.Op == "hello")
            {
                // XAML hot reload starts following the app now, so what the user changes before the first save counts.
                _ = XamlService.Acquire();
            }
            return request.Op switch
            {
                "hello" => new HotReloadResponse
                {
                    Ok = true,
                    Capabilities = DeltaApplier.Capabilities,
                    BaseDirectory = AppContext.BaseDirectory,
                    ProcessId = Environment.ProcessId,
                },
                "apply" => await ApplyAsync(request).ConfigureAwait(false),
                "reload" => await ReloadAsync(request.Markup).ConfigureAwait(false),
                _ => new HotReloadResponse { Error = $"unknown operation '{request.Op}'" },
            };
        }
        catch (Exception ex)
        {
            return new HotReloadResponse { Error = ex.GetBaseException().Message };
        }
    }

    internal static TimeSpan UiThreadWait { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Applies the C# updates, then runs the initializers they added, on the UI thread when there is one.</summary>
    private static async Task<HotReloadResponse> ApplyAsync(HotReloadRequest request)
    {
        // An update for an assembly the app hasn't loaded is held until it loads (DeltaApplier). Its classes then set up
        // their new fields themselves when they first load, so their hidden initializers aren't called.
        var held = request.Deltas.Any(d => !AppDomain.CurrentDomain.GetAssemblies().Any(a => !a.IsDynamic && a.ManifestModule.ModuleVersionId == d.ModuleId));
        // On the UI thread, with the new statics set up and the old pages' x:Bind code stopped in the same step: nothing in
        // the app runs between them (a queued callback that sets a new toolkit property would read its cached args as null).
        // A UI thread that doesn't take it in time gets none of it, and the save says so (it's tried again with the next).
        var started = 0;
        var apply = OnUiThreadAsync(Rebuild.Dispatcher, () =>
        {
            if (Interlocked.Exchange(ref started, 1) != 0)
            {
                return Task.FromResult<IReadOnlyList<Type>?>(null);
            }
            var applied = DeltaApplier.Apply(request.Deltas, handlers: false);
            foreach (var name in request.Initializers)
            {
                var dot = name.LastIndexOf('.');
                var type = AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic).Select(a => a.GetType(name[..dot])).FirstOrDefault(t => t is not null);
                if (type is null && held)
                {
                    continue;
                }
                (type?.GetMethod(name[(dot + 1)..], BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                    ?? throw new InvalidOperationException($"the update has no {name}")).Invoke(null, null);
            }
            try
            {
                Rebuild.StopBindings(applied);
            }
            catch (Exception ex) when (ex is ObjectDisposedException or System.Runtime.InteropServices.COMException)
            {
                // The update applied: a page it couldn't stop must not make the save say it didn't.
                Console.Error.WriteLine(ex);
            }
            return Task.FromResult<IReadOnlyList<Type>?>(applied);
        });
        if (await Task.WhenAny(apply, Task.Delay(UiThreadWait)).ConfigureAwait(false) != apply && Interlocked.Exchange(ref started, 1) == 0)
        {
            return new HotReloadResponse { Ok = false, Error = HotReloadResponse.UiThreadBusy };
        }
        var types = (await apply.ConfigureAwait(false))!;
        DeltaApplier.RunHandlers(types);
        return new HotReloadResponse { Ok = true, UpdatedTypes = [.. types.Select(t => t.FullName ?? t.Name)] };
    }

    /// <summary>Hands WinUI the compiled markup, then rebuilds what the save changed, on the app's UI thread.</summary>
    private static async Task<HotReloadResponse> ReloadAsync(List<MarkupPayload> markup)
    {
        var service = XamlService.Acquire();
        if (service is null)
        {
            return new HotReloadResponse { Ok = true, Restart = "this app's WinUI can't load XAML while it runs" };
        }
        var dispatcher = Rebuild.Dispatcher ?? throw new InvalidOperationException("the app has no WinUI window yet");
        return await OnUiThreadAsync(dispatcher, () => Rebuild.RunAsync(service, markup)).ConfigureAwait(false);
    }

    /// <summary>Runs <paramref name="action"/> on <paramref name="dispatcher"/>'s thread (here, when there's none).</summary>
    private static async Task<T> OnUiThreadAsync<T>(Microsoft.UI.Dispatching.DispatcherQueue? dispatcher, Func<Task<T>> action)
    {
        if (dispatcher is null)
        {
            return await action().ConfigureAwait(false);
        }
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!dispatcher.TryEnqueue(async () =>
        {
            try
            {
                done.SetResult(await action());
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        }))
        {
            throw new InvalidOperationException("the app's UI thread is shutting down");
        }
        return await done.Task.ConfigureAwait(false);
    }
}

/// <summary>
/// The "update landed" signal: .NET calls this handler after any engine applies a C# update, <c>dotnet watch</c>'s
/// agent as well as <see cref="DeltaApplier"/>. The next reload rebuilds what the changed types own.
/// </summary>
internal static class UpdateLanded
{
    public static void UpdateApplication(Type[]? types) => Rebuild.Landed(types ?? []);
}

/// <summary>
/// WinUI's support for markup that changes while the app runs: a save's .xbf goes next to the original under a new name
/// (<see cref="UpdateFiles"/>), and the code the XAML compiler generates with EnableXamlUpdatableCodegen loads the
/// component from that URI. A WinUI without it has no XamlNotifyTypesChanged export.
/// </summary>
internal sealed class XamlService
{
    /// <summary>The AppContext key the generated InitializeComponent reads for a component's URI (as the generated code writes it).</summary>
    private const string UriKey = "Microsoft.UI.Xaml.Markup.ComponentUri:";
    private static XamlService? s_service;

    /// <summary>WinUI's XamlNotifyTypesChanged: zero while WinUI isn't loaded yet; null on a WinUI without it.</summary>
    internal static Func<IntPtr?> FindNotifyTypesChanged = () =>
        GetModuleHandleW("Microsoft.ui.xaml.dll") is var xaml && xaml != IntPtr.Zero
            ? NativeLibrary.TryGetExport(xaml, "XamlNotifyTypesChanged", out var notify) ? notify : null
            : IntPtr.Zero;

    /// <summary>Started once, from the first call after WinUI loaded.</summary>
    internal static Func<XamlService, Task> Started = Rebuild.StartAsync;

    private readonly IntPtr _notifyTypesChanged;
    private int _save;
    /// <summary>The update file each URI loads from now.</summary>
    private readonly Dictionary<string, string> _current = [];
    /// <summary>The update files this save replaces: unused once its markup has loaded.</summary>
    private readonly List<string> _replaced = [];
    /// <summary>Update files nothing loads any more, still to delete.</summary>
    private readonly List<string> _unused = [];

    /// <summary>The folder the app loads its files from.</summary>
    internal string Root { get; set; } = AppContext.BaseDirectory;

    internal XamlService(IntPtr notifyTypesChanged) => _notifyTypesChanged = notifyTypesChanged;

    /// <summary>
    /// The service, or null on a WinUI without it. Also null while WinUI hasn't loaded (a slow start): nothing is kept, so
    /// the next call (the next save) looks again.
    /// </summary>
    public static XamlService? Acquire()
    {
        if (s_service is { } service)
        {
            return service;
        }
        if (FindNotifyTypesChanged() is not { } notify || notify == IntPtr.Zero)
        {
            return null;
        }
        var created = new XamlService(notify);
        if (Interlocked.CompareExchange(ref s_service, created, null) is null)
        {
            UpdateFiles.Remove(AppContext.BaseDirectory);
            _ = Started(created);
        }
        return s_service;
    }
    /// <summary>The URIs whose markup changed this session (each loads from its update file now).</summary>
    public IEnumerable<string> Updated => _current.Keys;

    /// <summary>The URI the app loads <paramref name="uri"/>'s markup from now.</summary>
    public static string Resolve(string uri) => AppContext.GetData(UriKey + uri) as string ?? uri;

    /// <summary>
    /// The app loads <paramref name="payload"/>'s markup for its URI from now on, the next time it creates the component.
    /// Returns how to go back to the markup it had.
    /// </summary>
    public Action Write(MarkupPayload payload)
    {
        var relative = UpdateFiles.Original(new Uri(payload.Uri).AbsolutePath.TrimStart('/'));
        var name = $"{Path.ChangeExtension(relative, null)}.u{++_save}";
        var file = Path.Combine(Root, name + ".xbf");
        // A packaged layout keeps the built .xbf files in its resources.pri, so the folder may not exist. An app installed
        // from an .msix has a read-only folder: the write fails and the save restarts the app.
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, payload.Xbf);
        // A dictionary the app's build didn't have (a file created since): App.xaml merges it by its own URI, which has no
        // file, so its first markup goes there too. Later saves reach it through the update file, as for a built one.
        var own = Path.Combine(Root, Path.ChangeExtension(relative, ".xbf"));
        var wroteOwn = payload.Kind == "dictionary" && !File.Exists(own);
        if (wroteOwn)
        {
            File.WriteAllBytes(own, payload.Xbf);
        }
        var key = UriKey + payload.Uri;
        var previous = AppContext.GetData(key);
        AppContext.SetData(key, $"ms-appx:///{name.Replace('\\', '/')}.xaml");
        var replaced = _current.GetValueOrDefault(payload.Uri);
        _current[payload.Uri] = file;
        if (replaced is not null)
        {
            _replaced.Add(replaced);
        }
        return () =>
        {
            AppContext.SetData(key, previous);
            if (wroteOwn)
            {
                _unused.Add(own);
            }
            if (replaced is null)
            {
                _current.Remove(payload.Uri);
            }
            else
            {
                _current[payload.Uri] = replaced;
            }
            _replaced.Clear();
            _unused.Add(file);
        };
    }

    /// <summary>
    /// After a save: deletes the update files nothing loads any more, so each component keeps one. A file the app still
    /// holds is tried again after the next save; the session's end deletes what's left.
    /// </summary>
    public void RemoveUnused()
    {
        _unused.AddRange(_replaced);
        _replaced.Clear();
        _unused.RemoveAll(file =>
        {
            try
            {
                File.Delete(file);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        });
    }

    /// <summary>The app's types changed: the runtime reads them again the next time markup uses them, so new members are found.</summary>
    public unsafe int NotifyTypesChanged() => ((delegate* unmanaged[Stdcall]<int>)_notifyTypesChanged)();

    /// <summary>Calls <paramref name="loaded"/> on the UI thread with every component (page, UserControl, window) as its markup loads.</summary>
    public static void AdviseComponentLoaded(Action<object> loaded) => AppContext.SetData("Microsoft.UI.Xaml.Markup.ComponentLoaded", loaded);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string name);
}

// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using WinApp.HotReload.Protocol;

namespace WinApp.HotReload;

/// <summary>What compiling a save's XAML gave: the generated C# (by path in obj) and the markup for the app, or the error.</summary>
internal sealed record XamlResult(string? Error, IReadOnlyDictionary<string, string> Generated, IReadOnlyList<MarkupPayload> Markup, bool Restart = false)
{
    public static XamlResult Failed(string error) => new(error, new Dictionary<string, string>(), []);
}

/// <summary>
/// WinUI's own XAML compiler, kept warm in its own process (XamlCompiler.exe --serve, in WinUI packages with hot
/// reload support): the compiler the build runs, compiling only the files a save changed. It reads the inputs the
/// app's build gave it (input.json, next to XamlTypeInfo.g.cs) and what that build recorded so each save's code fits
/// the running app (stable connection IDs, kept members), and returns its output without writing the build's folders.
/// Its errors point at the XAML line, and C# errors in its generated code are mapped back to the XAML line that caused
/// them. The app's build turns this code on with EnableXamlUpdatableCodegen=true.
/// </summary>
internal sealed class XamlCompiler : IDisposable
{
    private const string XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";
    private readonly string _exe;
    private string _inputs;
    private readonly string _projectDirectory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _process;
    private Task _warm = Task.CompletedTask;

    /// <summary>Whether the service is up and has compiled once: a compile now takes well under a second.</summary>
    public bool Warm => _warm.IsCompletedSuccessfully;
    private int _nextId;

    private XamlCompiler(string exe, string inputs, string intermediate, string projectDirectory, Dictionary<string, string> links, string prefix, string appDirectory)
    {
        _exe = exe;
        _inputs = _buildInputs = inputs;
        Intermediate = intermediate;
        _projectDirectory = projectDirectory;
        _files = links;
        _prefix = prefix;
        _appDirectory = appDirectory;
    }

    /// <summary>"Controls/" for a class library's XAML (ms-appx:///Controls/Badge.xaml); empty for the app's.</summary>
    private readonly string _prefix;

    /// <summary>The app's folder, which messages give paths relative to.</summary>
    private readonly string _appDirectory;

    /// <summary>The project's folder, which its XAML files' paths are relative to.</summary>
    public string ProjectDirectory => _projectDirectory;

    /// <summary>The URI the app loads a XAML file of this project from.</summary>
    public string Uri(string file) => "ms-appx:///" + _prefix + Files[file];

    /// <summary>The build's inputs, which <see cref="UseReferences"/> starts from.</summary>
    private readonly string _buildInputs;

    private readonly Dictionary<string, string> _files;

    /// <summary>The app's XAML files, by full path, with the path the app loads them by (relative, '/').</summary>
    public IReadOnlyDictionary<string, string> Files => _files;

    /// <summary>The latest generated C# per path, which errors in generated code refer to.</summary>
    private readonly Dictionary<string, string> _generated = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The app took the compiles' output: the service keeps what they learned (new pages, connection IDs, XamlTypeInfo).</summary>
    public void Applied()
    {
        if (_pending)
        {
            SendAsync(new ServeRequest { Accept = true }, CancellationToken.None).GetAwaiter().GetResult();
            _pending = false;
        }
    }

    /// <summary>
    /// A compile's output the app hasn't taken yet: the service is told whether the app took it. A service restarted
    /// meanwhile hears it too (the retry compiled there; to a new service with nothing pending, it changes nothing).
    /// </summary>
    private bool _pending;

    /// <summary>A XAML file the build didn't compile (new since): the service compiles it like the others.</summary>
    public void Add(string file) => _files.TryAdd(file, Path.GetRelativePath(_projectDirectory, file).Replace('\\', '/'));

    /// <summary>
    /// After a project file save brought new references (a package, a project): the service starts again on the
    /// build's inputs with these references, so markup can use their types.
    /// </summary>
    public void UseReferences(IReadOnlyList<string> references)
    {
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(_buildInputs))!.AsObject();
        var built = (json["ReferenceAssemblies"]?.AsArray() ?? []).OfType<System.Text.Json.Nodes.JsonObject>().ToList();
        if (references.Count == 0 || built.Count == 0)
        {
            return;
        }
        var items = new System.Text.Json.Nodes.JsonArray();
        foreach (var path in references.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var item = (built.FirstOrDefault(b => string.Equals((string?)b["FullPath"], path, StringComparison.OrdinalIgnoreCase)) ?? built[0]).DeepClone().AsObject();
            // A library's image stays (the project file save didn't change its code): one start, not a second one at the next save.
            var image = Path.Combine(Intermediate, "WinAppHotReloadImages", Path.GetFileNameWithoutExtension(path) + ".dll");
            var use = _images.ContainsKey(Path.GetFileNameWithoutExtension(path)) && File.Exists(image) ? image : path;
            item["ItemSpec"] = use;
            item["FullPath"] = use;
            items.Add(item);
        }
        json["ReferenceAssemblies"] = items;
        _inputs = Path.Combine(Intermediate, "input.hotreload.json");
        File.WriteAllText(_inputs, json.ToJsonString());
        Stop();
        _warm = WarmUpAsync();
    }

    /// <summary>A hash of each library image the service loads in place of the library's built assembly, by assembly name.</summary>
    private readonly Dictionary<string, string> _images = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// After a class library's code changed: the service loads the library's types as they are now (metadata-only
    /// images) in place of its built assembly, so the app's markup can use a type just added. The service starts again
    /// (a few seconds) only when an image differs from the one it has.
    /// </summary>
    public void UseLibraryImages(IEnumerable<byte[]> images)
    {
        var changed = images.Select(bytes => (Name: AssemblyName(bytes), Bytes: bytes, Hash: Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))))
            .Where(i => !_images.TryGetValue(i.Name, out var hash) || hash != i.Hash).ToList();
        if (changed.Count == 0)
        {
            return;
        }
        // The service holds the assemblies it loaded: it stops before an image is written.
        Stop();
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(_inputs))!.AsObject();
        var folder = Directory.CreateDirectory(Path.Combine(Intermediate, "WinAppHotReloadImages")).FullName;
        foreach (var (name, bytes, hash) in changed)
        {
            var path = Path.Combine(folder, name + ".dll");
            File.WriteAllBytes(path, bytes);
            foreach (var item in (json["ReferenceAssemblies"]?.AsArray() ?? []).OfType<System.Text.Json.Nodes.JsonObject>()
                .Where(r => string.Equals(Path.GetFileNameWithoutExtension((string?)r["ItemSpec"]), name, StringComparison.OrdinalIgnoreCase)))
            {
                item["ItemSpec"] = path;
                item["FullPath"] = path;
            }
            _images[name] = hash;
        }
        _inputs = Path.Combine(Intermediate, "input.hotreload.json");
        File.WriteAllText(_inputs, json.ToJsonString());
        _warm = WarmUpAsync();

        static string AssemblyName(byte[] image)
        {
            using var reader = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(image));
            var metadata = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(reader);
            return metadata.GetString(metadata.GetAssemblyDefinition().Name);
        }
    }

    /// <summary>The obj folder the compiler writes to (where XamlTypeInfo.g.cs is).</summary>
    public string Intermediate { get; }

    /// <summary>
    /// The compiler of the app's WinUI package, started and warming up, when the app's build made code for it to
    /// update (EnableXamlUpdatableCodegen, which only a WinUI with hot reload support honors: it leaves its state in
    /// obj\...\XamlCompileHistory); null otherwise, with the reason when it should have worked.
    /// </summary>
    public static XamlCompiler? Start(string[] compilerArguments, string projectDirectory, string inputsAsBuilt, string buildAsBuilt, out string? unavailable)
    {
        unavailable = null;
        // A source file argument, not an option naming it (/embed:...\XamlTypeInfo.g.cs).
        var typeInfo = compilerArguments.Select(a => a.Trim('"')).FirstOrDefault(a => !a.StartsWith('/') && !a.StartsWith('-') &&
            a.EndsWith("XamlTypeInfo.g.cs", StringComparison.OrdinalIgnoreCase));
        var intermediate = typeInfo is null ? null : Path.GetDirectoryName(Path.GetFullPath(Path.Combine(projectDirectory, typeInfo)))!;
        if (intermediate is null || !File.Exists(Path.Combine(intermediate, StateFolder, "typeinfo.txt")))
        {
            // The app's build made hot reload state, and another build removed it before this session started.
            unavailable = File.Exists(buildAsBuilt) ? StateRemoved : null;
            return null;
        }
        // The build's own copy: an editor's design-time build (VS Code, Visual Studio) rewrites obj's input.json
        // for its first pass only, and the compiler fails on that.
        var inputs = File.Exists(inputsAsBuilt) ? inputsAsBuilt : Path.Combine(intermediate, "input.json");
        if (FindCompiler(compilerArguments) is not { } exe || !File.Exists(inputs))
        {
            unavailable = "the XAML compiler or its inputs from the app's build (input.json next to XamlTypeInfo.g.cs) weren't found; press Ctrl+R to rebuild";
            return null;
        }
        return Open(exe, inputs, intermediate, projectDirectory, projectDirectory, buildAsBuilt, out unavailable);
    }

    /// <summary>
    /// The compiler for a class library the app references, on the inputs its build recorded in <paramref name="capture"/>
    /// (projects\&lt;Library&gt;\ in the watch's folder); null with why, when the library has no XAML hot reload state.
    /// </summary>
    public XamlCompiler? ForLibrary(string libraryProject, string capture, out string? unavailable)
    {
        var name = Path.GetFileNameWithoutExtension(libraryProject);
        var inputs = Path.Combine(capture, "xaml-input.json");
        if (!File.Exists(inputs))
        {
            unavailable = $"{name} didn't record its XAML compiler inputs in the app's build; press Ctrl+R to rebuild";
            return null;
        }
        var directory = Path.GetDirectoryName(libraryProject)!;
        using var json = JsonDocument.Parse(File.ReadAllText(inputs));
        var intermediate = Path.GetFullPath(Path.Combine(directory, json.RootElement.GetProperty("OutputPath").GetString()!));
        if (!File.Exists(Path.Combine(intermediate, StateFolder, "typeinfo.txt")))
        {
            unavailable = StateRemoved;
            return null;
        }
        return Open(_exe, inputs, intermediate, directory, _appDirectory, Path.Combine(capture, "xaml-build.txt"), out unavailable);
    }

    private static XamlCompiler? Open(string exe, string inputs, string intermediate, string projectDirectory, string appDirectory, string buildAsBuilt, out string? unavailable)
    {
        unavailable = null;
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var prefix = "";
        using (var json = JsonDocument.Parse(File.ReadAllText(inputs)))
        {
            if (!json.RootElement.TryGetProperty("CompileMode", out var mode) || mode.GetString() != "RealBuildPass2")
            {
                unavailable = "the build's XAML compiler inputs were overwritten by another build (an editor's, for example); press Ctrl+R to rebuild";
                return null;
            }
            if (json.RootElement.TryGetProperty("PriIndexName", out var index) && index.GetString() is { Length: > 0 } library)
            {
                prefix = library + "/";
            }
            foreach (var list in new[] { "XamlApplications", "XamlPages" })
            {
                if (json.RootElement.TryGetProperty(list, out var items) && items.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in items.EnumerateArray().Where(i => i.TryGetProperty("ItemSpec", out _)))
                    {
                        var spec = item.GetProperty("ItemSpec").GetString()!;
                        var link = item.TryGetProperty("Link", out var l) && l.GetString() is { Length: > 0 } linked ? linked : spec;
                        files[Path.GetFullPath(Path.Combine(projectDirectory, spec))] = link.Replace('\\', '/');
                    }
                }
            }
        }
        var compiler = new XamlCompiler(exe, inputs, intermediate, projectDirectory, files, prefix, appDirectory)
        {
            // The build the running app came from; an older package writes no ID, and its state ties to "".
            _buildId = ReadBuildId(File.Exists(buildAsBuilt) ? buildAsBuilt : Path.Combine(intermediate, StateFolder, "build.txt")),
        };
        if (compiler.StateReplaced() is { } replaced)
        {
            unavailable = replaced;
            return null;
        }
        compiler._warm = compiler.WarmUpAsync();
        return compiler;
    }

    /// <summary>The compiler's state for a build with EnableXamlUpdatableCodegen, in the obj folder.</summary>
    private const string StateFolder = "XamlCompileHistory";

    private const string StateRemoved =
        "a build without XAML hot reload (dotnet build, for example) removed the hot reload state the running app was built with; press Ctrl+R to rebuild and restart";

    private string _buildId = "";

    private static string ReadBuildId(string path) => File.Exists(path) ? File.ReadAllText(path).Trim() : "";

    /// <summary>
    /// Why the compiler can't continue this session: another build replaced (or removed) the hot reload state in obj
    /// that the running app was built with, and the compiler would continue from that build instead. Null if it's the same.
    /// </summary>
    public string? StateReplaced()
    {
        var state = Path.Combine(Intermediate, StateFolder);
        if (!File.Exists(Path.Combine(state, "typeinfo.txt")))
        {
            return StateRemoved;
        }
        return ReadBuildId(Path.Combine(state, "build.txt")) == _buildId ? null : StateReplacedByBuild;
    }

    public const string StateReplacedByBuild =
        "another build replaced the XAML hot reload state the running app was built with (a build with EnableXamlUpdatableCodegen, or a second winapp); press Ctrl+R to restart from it";

    /// <summary>From the app's compiler references: the package with Microsoft.WinUI.dll ships its XAML compiler in tools\net472.</summary>
    private static string? FindCompiler(IEnumerable<string> compilerArguments) =>
        compilerArguments.Where(a => a.StartsWith("/reference:", StringComparison.OrdinalIgnoreCase) && a.Trim('"').EndsWith("Microsoft.WinUI.dll", StringComparison.OrdinalIgnoreCase))
            .Select(reference =>
            {
                for (var directory = Path.GetDirectoryName(reference["/reference:".Length..].Trim('"')); directory is not null; directory = Path.GetDirectoryName(directory))
                {
                    if (Path.Combine(directory, "tools", "net472", "XamlCompiler.exe") is var exe && File.Exists(exe))
                    {
                        return exe;
                    }
                }
                return null;
            })
            .FirstOrDefault(exe => exe is not null);
    /// <summary>
    /// The service's first pass 2 compiles every page, as a build does (it loads the references, and records the types
    /// XamlTypeInfo has): done while nobody waits, on the first page, its output unused.
    /// </summary>
    private Task WarmUpAsync() => Task.Run(async () =>
    {
        try
        {
            var first = _files.Keys.Take(1).ToList();
            await SendAsync(new ServeRequest { Pass = 1, Files = first }, CancellationToken.None).ConfigureAwait(false);
            await SendAsync(new ServeRequest { Pass = 2, Files = first }, CancellationToken.None).ConfigureAwait(false);
            // The app never gets the warm-up's output: the service forgets it, so the next compile returns XamlTypeInfo
            // when a page uses a type the app doesn't have yet (a project reference just added).
            await SendAsync(new ServeRequest { Discard = true }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            // The first save starts the compiler again and reports what went wrong.
            Console.Error.WriteLine($"XAML compiler warm-up failed: {ex.Message}");
        }
    });

    /// <summary>
    /// Compiles <paramref name="xaml"/> (full paths) as a build would: pass 1 (the fields and InitializeComponent the
    /// app's code compiles against), then pass 2 (.g.cs and .xbf) against <paramref name="appImage"/>, the app's types
    /// now (built while pass 1 runs); pass 2 also returns XamlTypeInfo.g.cs when the pages use a type or member it didn't describe.
    /// Pass 2 doesn't need pass 1, so a page whose pass 1 code can't have changed (<see cref="Pass1Shape"/>) and that
    /// <paramref name="has"/> (the C# engine) still has from its last pass 1 skips it.
    /// </summary>
    public async Task<XamlResult> CompileAsync(IReadOnlyList<string> xaml, Task<byte[]?> appImage, Func<string, string, bool> has, CancellationToken cancellationToken)
    {
        await _warm.ConfigureAwait(false);
        if (_pending)
        {
            // The app didn't take the last compile's output: the service goes back to what it had.
            await SendAsync(new ServeRequest { Discard = true }, cancellationToken).ConfigureAwait(false);
            _pending = false;
        }
        _pending = true;
        var files = xaml.ToList();
        var shapes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            shapes[file] = Pass1Shape(await RoslynEngine.ReadSharedAsync(file, cancellationToken).ConfigureAwait(false));
        }
        var reused = files.Where(f => shapes[f] is { } shape && _pass1.TryGetValue(f, out var last) && last.Shape == shape && has(last.Path, last.Code))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pass1Files = files.Where(f => !reused.Contains(f)).ToList();
        var pass1 = pass1Files.Count == 0 ? new ServeResponse { Success = true }
            : await SendAsync(new ServeRequest { Pass = 1, Files = pass1Files }, cancellationToken).ConfigureAwait(false);
        if (Failed(pass1) is { } error1)
        {
            _ = appImage.ContinueWith(static t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            return CompilerFailed(pass1, files, error1);
        }
        var bytes = await appImage.ConfigureAwait(false);
        var image = bytes is null ? null : Convert.ToBase64String(bytes);
        var pass2 = await SendAsync(new ServeRequest { Pass = 2, Files = files, LocalAssemblyImage = image }, cancellationToken).ConfigureAwait(false);
        if (Failed(pass2) is { } error2)
        {
            return CompilerFailed(pass2, files, error2);
        }
        var stems = files.ToDictionary(StemOf, f => f, StringComparer.OrdinalIgnoreCase);
        var generated = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pass1Code = new Dictionary<string, (string Path, string Code)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, text, isPass1) in (pass1.Files ?? []).Select(p => (p.Key, p.Value, true)).Concat((pass2.Files ?? []).Select(p => (p.Key, p.Value, false))))
        {
            var relative = Path.GetRelativePath(Intermediate, path);
            var isTypeInfo = Path.GetFileName(relative).Equals("XamlTypeInfo.g.cs", StringComparison.OrdinalIgnoreCase);
            // The service may return every page's code; the other pages' is what the app already runs.
            if (isTypeInfo || (relative.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) && stems.ContainsKey(Stem(relative))))
            {
                generated[path] = _generated[Path.GetFullPath(path)] = text.TrimStart('\uFEFF');
                if (isPass1 && !isTypeInfo)
                {
                    pass1Code[stems[Stem(relative)]] = (path, generated[path]);
                }
            }
        }
        foreach (var file in reused)
        {
            // What pass 1 would return: its last code, with the checksum of the file as saved (the same line pass 2 wrote).
            var (path, code) = (_pass1[file].Path, _pass1[file].Code);
            var pass2Code = generated.FirstOrDefault(g => !g.Key.EndsWith(".i.g.cs", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Stem(Path.GetRelativePath(Intermediate, g.Key)), StemOf(file), StringComparison.OrdinalIgnoreCase)).Value;
            if (ChecksumLine(pass2Code) is { } checksum && ChecksumLine(code) is { } old)
            {
                generated[path] = _generated[Path.GetFullPath(path)] = code.Replace(old, checksum, StringComparison.Ordinal);
                pass1Code[file] = (path, generated[path]);
            }
        }
        var markup = new List<MarkupPayload>();
        foreach (var file in files)
        {
            var xbfPath = Path.ChangeExtension(Path.Combine(Intermediate, Path.GetRelativePath(_projectDirectory, file)), ".xbf");
            var xbf = (pass2.Xbf ?? []).FirstOrDefault(p => string.Equals(p.Key, xbfPath, StringComparison.OrdinalIgnoreCase)).Value;
            if (xbf is null)
            {
                // Wrong output: the next save starts a fresh service.
                Stop();
                return XamlResult.Failed($"{Relative(file)}: the XAML compiler produced no .xbf for it; save again to retry, or press Ctrl+R to restart");
            }
            var text = await RoslynEngine.ReadSharedAsync(file, cancellationToken).ConfigureAwait(false);
            // Kept for the next save only when the file didn't change while it compiled.
            if (pass1Code.TryGetValue(file, out var p1) && shapes[file] is { } shape && Pass1Shape(text) == shape)
            {
                _pass1[file] = (shape, p1.Path, p1.Code);
            }
            else
            {
                _pass1.Remove(file);
            }
            var root = XDocument.Parse(text).Root!;
            var className = root.Attribute(XName.Get("Class", XamlNamespace))?.Value;
            var uri = Uri(file);
            markup.Add(new MarkupPayload
            {
                Uri = uri,
                Kind = root.Name.LocalName == "Application" ? "application"
                    : className is not null ? "component"
                    : Files[file].EndsWith("Themes/Generic.xaml", StringComparison.OrdinalIgnoreCase) ? "generic"
                    : "dictionary",
                ClassName = className,
                Xbf = Convert.FromBase64String(xbf),
            });
        }
        return new XamlResult(null, generated, markup);
    }

    /// <summary>Each page's shape (<see cref="Pass1Shape"/>) and code at its last pass 1, by XAML file.</summary>
    private readonly Dictionary<string, (string Shape, string Path, string Code)> _pass1 = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// What pass 1's code (.i.g.cs) is made from: the root element and its attributes (the class, its base type), every
    /// element with a name or an x: attribute (the fields, x:Load), and every x:Bind (the Bindings members). Text,
    /// layout, styles and event handlers only change pass 2's code. Null for XML that doesn't parse.
    /// </summary>
    internal static string? Pass1Shape(string xaml)
    {
        XDocument document;
        try
        {
            document = XDocument.Parse(xaml);
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
        var shape = new StringBuilder();
        foreach (var element in document.Root!.DescendantsAndSelf())
        {
            var kept = element.Attributes().Where(a => element == document.Root || a.Name.NamespaceName == XamlNamespace || a.Name.LocalName == "Name" ||
                a.Value.Contains("x:Bind", StringComparison.Ordinal)).ToList();
            var bound = element.Nodes().OfType<XText>().Where(t => t.Value.Contains("x:Bind", StringComparison.Ordinal)).ToList();
            if (kept.Count > 0 || bound.Count > 0 || element.Name.NamespaceName == XamlNamespace)
            {
                shape.Append(element.Name).Append(string.Concat(kept.Select(a => $" {a.Name}={a.Value}"))).Append(string.Concat(bound.Select(t => " " + t.Value))).Append('\n');
            }
        }
        return shape.ToString();
    }

    private static string? ChecksumLine(string? code) =>
        code?.Split('\n').FirstOrDefault(l => l.StartsWith("#pragma checksum", StringComparison.Ordinal))?.TrimEnd('\r');

    private string StemOf(string xamlFile) => Path.ChangeExtension(Path.GetRelativePath(_projectDirectory, xamlFile), null);

    /// <summary>"Views\ContactsPage" for Views\ContactsPage.g.cs and Views\ContactsPage.i.g.cs.</summary>
    private static string Stem(string relative) =>
        relative.EndsWith(".i.g.cs", StringComparison.OrdinalIgnoreCase) ? relative[..^".i.g.cs".Length]
            : relative.EndsWith(".g.i.cs", StringComparison.OrdinalIgnoreCase) ? relative[..^".g.i.cs".Length]
            : relative[..^".g.cs".Length];

    /// <summary>
    /// The names a XAML file gives elements (x:Name, Name) outside templates: those the generated code has fields for.
    /// The compiler keeps a field whose name was removed (the running app can't lose a field); code that still uses it
    /// would fail to build, so it fails here too.
    /// </summary>
    public static HashSet<string> Names(XDocument document) =>
        document.Descendants()
            .Where(e => !e.Ancestors().Any(a => a.Name.LocalName.EndsWith("Template", StringComparison.Ordinal)))
            .Select(e => e.Attribute(XName.Get("Name", XamlNamespace))?.Value ?? e.Attribute("Name")?.Value)
            .OfType<string>().ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// For an error in the compiler's generated C# (a handler or x:Bind path the code doesn't have yet), the XAML line
    /// that caused it: the generated code marks each element's code with "// Page.xaml line N".
    /// </summary>
    public string? XamlLocation(string generatedPath, int line)
    {
        // The code the C# compiler saw: this session's latest, else the build's (a page not compiled since launch).
        var text = _generated.GetValueOrDefault(Path.GetFullPath(generatedPath)) ?? (File.Exists(generatedPath) ? File.ReadAllText(generatedPath) : null);
        if (text is null || XamlLine(text, line) is not { } xamlLine || XamlFileOf(generatedPath) is not { } xaml)
        {
            return null;
        }
        return $"{xaml}({xamlLine})";
    }

    /// <summary>The XAML file (relative) the compiler generated <paramref name="generatedPath"/> from, if it's one of the app's.</summary>
    public string? XamlFileOf(string generatedPath)
    {
        var stem = Stem(Path.GetRelativePath(Intermediate, Path.GetFullPath(generatedPath)));
        var xaml = Files.Keys.FirstOrDefault(f => Path.ChangeExtension(Path.GetRelativePath(_projectDirectory, f), null).Equals(stem, StringComparison.OrdinalIgnoreCase));
        return xaml is null ? null : Relative(xaml);
    }

    /// <summary>The XAML line the generated code at <paramref name="line"/> (1-based) was made from.</summary>
    internal static int? XamlLine(string generated, int line)
    {
        var lines = generated.Split('\n');
        // x:Bind code walks a path through methods that carry no line ("this.Update_Vm_Goal(obj.Goal, phase)"): the
        // line is the one in the method it calls, not that of the binding written above it.
        var start = Math.Min(line, lines.Length) - 1;
        if (start >= 0 && Regex.Match(lines[start], @"\bUpdate_(\w+)\(") is { Success: true } call &&
            Array.FindIndex(lines, l => l.Contains($" void Update_{call.Groups[1].Value}(", StringComparison.Ordinal)) is >= 0 and var method)
        {
            return lines.Skip(method).Select(l => Regex.Match(l, @"//\s*[^\s/]+\.xaml line (?<line>\d+)")).FirstOrDefault(m => m.Success) is { } below
                ? int.Parse(below.Groups["line"].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
        }
        for (var i = start; i >= 0; i--)
        {
            if (Regex.Match(lines[i], @"//\s*[^\s/]+\.xaml line (?<line>\d+)") is { Success: true } match)
            {
                return int.Parse(match.Groups["line"].Value, System.Globalization.CultureInfo.InvariantCulture);
            }
        }
        return null;
    }

    /// <summary>
    /// Stops the service: a build must not run while it holds the compiler's state in obj. The next compile starts it
    /// again. A service that already stopped by itself (a crash) is reported.
    /// </summary>
    public void Stop()
    {
        _gate.Wait();
        try
        {
            if (_process is { HasExited: true } exited)
            {
                Unhealthy($"stopped (exit code {exited.ExitCode})");
            }
            StopProcess();
        }
        finally
        {
            _gate.Release();
        }
    }

    private string? Failed(ServeResponse response) =>
        response.Success && !(response.Diagnostics ?? []).Any(IsError) ? null
            : (response.Diagnostics ?? []).Any(IsError)
                ? string.Join(Environment.NewLine + "  ", response.Diagnostics!.Where(IsError).Take(3).Select(Format))
                : "the XAML compiler failed without saying why";

    /// <summary>
    /// A markup error as the compiler reports it; the compiler's own failure (an internal error, or none reported) is
    /// said as that, and the next save starts a fresh compiler.
    /// </summary>
    private XamlResult CompilerFailed(ServeResponse response, IReadOnlyList<string> files, string error)
    {
        var diagnostics = (response.Diagnostics ?? []).Where(IsError).ToList();
        if (diagnostics.FirstOrDefault(d => d.ErrorCode == "WMC1015") is { } renamed)
        {
            // A type or member the running app uses was renamed or removed: only a restart applies it. The service is fine.
            return XamlResult.Failed($"{string.Join(", ", files.Select(Relative))}: {renamed.Message}") with { Restart = true };
        }
        if (diagnostics.Count > 0 && !diagnostics.Any(d => d.ErrorCode is "WMC9999" or null))
        {
            return XamlResult.Failed(error);
        }
        Stop();
        var detail = diagnostics.FirstOrDefault() is { } d ? (d.ErrorCode is null ? d.Message : $"{d.ErrorCode}: {d.Message}") : "it reported no error";
        return XamlResult.Failed($"{string.Join(", ", files.Select(Relative))}: the XAML compiler failed ({detail}); save again to retry, or press Ctrl+R to restart");
    }

    private static bool IsError(ServeDiagnostic d) => string.Equals(d.Type, "Error", StringComparison.OrdinalIgnoreCase);

    private string Format(ServeDiagnostic d) =>
        $"{(d.File is { Length: > 0 } file ? Relative(Path.GetFullPath(Path.Combine(_projectDirectory, file))) : "XAML")}" +
        $"{(d.LineNumber > 0 ? $"({d.LineNumber},{d.ColumnNumber})" : "")}: {d.ErrorCode}: {d.Message}";

    private string Relative(string path) => Path.GetRelativePath(_appDirectory, path);

    /// <summary>The longest wait for one answer before the service counts as hung.</summary>
    internal static TimeSpan AnswerTimeout { get; set; } = TimeSpan.FromSeconds(120);

    /// <summary>Private memory above which the service starts again after it answers.</summary>
    internal static long MemoryLimit { get; set; } = 2L << 30;

    private readonly List<string> _health = [];

    /// <summary>What happened to the service since the last call (it stopped, hung, or grew too large, and started again).</summary>
    public List<string> TakeHealthNotes()
    {
        var notes = _health.ToList();
        _health.Clear();
        return notes;
    }

    /// <summary>
    /// One request. A service that stopped, doesn't answer in time or answers what isn't JSON starts again, and the
    /// request is sent once more; a second failure is a compiler failure (<see cref="CompilerFailed"/>).
    /// </summary>
    private async Task<ServeResponse> SendAsync(ServeRequest request, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                if (_process is { HasExited: true } exited)
                {
                    Unhealthy($"stopped (exit code {exited.ExitCode})");
                }
                var process = _process ?? StartProcess();
                try
                {
                    var response = await ExchangeAsync(process, request, cancellationToken).ConfigureAwait(false);
                    process.Refresh();
                    if (process.PrivateMemorySize64 > MemoryLimit)
                    {
                        Unhealthy($"used {process.PrivateMemorySize64 >> 20} MB of memory");
                    }
                    return response;
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or JsonException or TimeoutException && !cancellationToken.IsCancellationRequested)
                {
                    Unhealthy(ex is JsonException ? "gave an answer winapp can't read" : ex.Message);
                    if (attempt == 2)
                    {
                        return new ServeResponse { Diagnostics = [new ServeDiagnostic { Type = "Error", Message = $"the service {ex.Message} twice" }] };
                    }
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private void Unhealthy(string what)
    {
        StopProcess();
        _health.Add($"the XAML compiler service {what}; winapp started it again");
    }

    private async Task<ServeResponse> ExchangeAsync(Process process, ServeRequest request, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(AnswerTimeout);
        request.Id = ++_nextId;
        try
        {
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request)).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(timeout.Token).ConfigureAwait(false);
            while (true)
            {
                var line = await process.StandardOutput.ReadLineAsync(timeout.Token).ConfigureAwait(false)
                    ?? throw new InvalidOperationException($"stopped (exit code {(process.WaitForExit(2000) ? process.ExitCode : 0)})");
                // The compiler may print other lines; responses are the JSON objects with this request's ID.
                if (line.StartsWith('{') && JsonSerializer.Deserialize<ServeResponse>(line) is { } response && response.Id == request.Id)
                {
                    return response;
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"didn't answer in {AnswerTimeout.TotalSeconds:0} s");
        }
    }

    private Process StartProcess()
    {
        StopProcess();
        var start = new ProcessStartInfo(_exe)
        {
            WorkingDirectory = _projectDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false),
        };
        start.ArgumentList.Add("--serve");
        start.ArgumentList.Add(_inputs);
        _process = Process.Start(start) ?? throw new InvalidOperationException($"could not start {_exe}");
        _process.ErrorDataReceived += (_, e) => { if (e.Data is { } line) { Console.Error.WriteLine($"XamlCompiler: {line}"); } };
        _process.BeginErrorReadLine();
        return _process;
    }

    private void StopProcess()
    {
        if (_process is not { } process)
        {
            return;
        }
        _process = null;
        try
        {
            if (!process.HasExited)
            {
                // The service exits at the end of its input.
                process.StandardInput.Close();
                if (!process.WaitForExit(2000))
                {
                    process.Kill();
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
        }
        process.Dispose();
    }

    public void Dispose()
    {
        StopProcess();
        _gate.Dispose();
    }

    private sealed class ServeRequest
    {
        public int Id { get; set; }
        public int Pass { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? Files { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? LocalAssemblyImage { get; set; }
        /// <summary>Instead of a compile: the app has (Accept) or doesn't have (Discard) the output since the last of these.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool Accept { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool Discard { get; set; }
    }

    private sealed class ServeDiagnostic
    {
        /// <summary>"Error" or "Warning".</summary>
        public string? Type { get; set; }
        public string? ErrorCode { get; set; }
        public string? File { get; set; }
        public int LineNumber { get; set; }
        public int ColumnNumber { get; set; }
        public string? Message { get; set; }
    }

    private sealed class ServeResponse
    {
        public int Id { get; set; }
        public bool Success { get; set; }
        /// <summary>The generated files, by the path a build writes them to.</summary>
        public Dictionary<string, string>? Files { get; set; }
        /// <summary>The .xbf files (base64), by the path a build writes them to.</summary>
        public Dictionary<string, string>? Xbf { get; set; }
        public List<ServeDiagnostic>? Diagnostics { get; set; }
    }
}

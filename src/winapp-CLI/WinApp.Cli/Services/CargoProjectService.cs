// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinApp.Cli.ConsoleTasks;
using WinApp.Cli.Helpers;
using WinApp.Cli.Models;

namespace WinApp.Cli.Services;

/// <summary>The one app a Cargo.toml builds, as reported by <c>cargo metadata</c>.</summary>
internal sealed record CargoProject(
    FileInfo Manifest,
    string PackageName,
    string Version,
    string BinName,
    DirectoryInfo TargetDirectory,
    bool UsesReactor,
    bool UsesReactorSetup);

/// <summary>A folder holding only the files a Cargo app needs at run time, plus a completed manifest.</summary>
internal sealed record StagedCargoApp(DirectoryInfo Folder, FileInfo Manifest, string Executable, bool GeneratedManifest, IReadOnlyList<string> Included,
    IReadOnlyList<string> LeftOut);

/// <summary>
/// Builds Rust apps with cargo for <c>winapp run</c> and <c>winapp package</c>. Everything it writes goes under the
/// project's cargo target folder, so the project itself is never edited.
/// </summary>
internal partial class CargoProjectService(
    IProcessRunner processRunner,
    INugetService nugetService,
    IMsixService msixService,
    IWindowsAppRuntimeService windowsAppRuntimeService,
    IManifestTemplateService manifestTemplateService)
{
    internal const string ExperimentalNotice = "Rust support is experimental and may change.";

    // The runtime windows-reactor 0.101 is built for. Any later 2.x runtime also satisfies it.
    private const string RuntimeVersion = "2.6.4";
    private const string RuntimeFrameworkName = "Microsoft.WindowsAppRuntime.2";
    private const string RuntimePublisher = "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";

    private const string AssetsFolder = "Assets";

    private static readonly string[] TauriConfigurations = ["tauri.conf.json", "tauri.conf.json5", "Tauri.toml"];

    private static readonly string[] BuildOnlyFolders = ["deps", "build", "incremental", ".fingerprint", "examples"];
    private const string ReleaseDebugVariable = "CARGO_PROFILE_RELEASE_DEBUG";
    private static readonly string[] BuildOnlyExtensions = [".d", ".rlib", ".rmeta", ".pdb", ".lib", ".exp"];

    public static bool IsCargoManifest(FileInfo file) => string.Equals(file.Name, "Cargo.toml", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The folder's Cargo.toml, or null when it has none or already holds a package manifest and the exe it names: that is
    /// a finished app layout, whatever else is beside it.
    /// </summary>
    public static FileInfo? FindCargoManifest(DirectoryInfo directory)
    {
        var file = new FileInfo(Path.Join(directory.FullName, "Cargo.toml"));
        return file.Exists && !HoldsBuiltApp(directory) ? file : null;
    }

    private static bool HoldsBuiltApp(DirectoryInfo directory)
    {
        if (ManifestHelper.FindManifest(directory.FullName) is not { Exists: true } manifest)
        {
            return false;
        }
        try
        {
            var executable = AppxManifestDocument.Load(manifest.FullName).GetFirstApplicationElement()?.Attribute("Executable")?.Value;
            return !string.IsNullOrEmpty(executable) && File.Exists(Path.Join(directory.FullName, executable));
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Whether the app uses windows-reactor, directly or through another crate such as the workspace's own UI library.</summary>
    public async Task<bool> UsesReactorAsync(FileInfo cargoManifest, CancellationToken cancellationToken) =>
        MentionsReactor(cargoManifest) || (await ReadCratesAsync(cargoManifest, cancellationToken)).Contains("windows-reactor");

    // Empty when cargo can't resolve the dependencies: the build that follows fails for the same reason and says why.
    private async Task<HashSet<string>> ReadCratesAsync(FileInfo cargoManifest, CancellationToken cancellationToken)
    {
        var result = await RunCargoAsync(cargoManifest,
            ["tree", "--prefix", "none", "--format", "{p}", "--edges", "normal,build", "--manifest-path", cargoManifest.FullName], null, null, cancellationToken);
        return result.ExitCode == 0 ? ParseCrates(result.StandardOutput) : [];
    }

    internal static HashSet<string> ParseCrates(string tree) =>
        [.. tree.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split(' ')[0])];

    private static bool MentionsReactor(FileInfo cargoManifest)
    {
        try
        {
            return ReactorDependency().IsMatch(File.ReadAllText(cargoManifest.FullName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// The Cargo.toml of the app to build: <paramref name="cargoManifest"/> itself, or for a workspace root the member
    /// cargo picks by default, or the only member that is a Reactor app.
    /// </summary>
    public async Task<FileInfo> ResolveAppManifestAsync(FileInfo cargoManifest, string command, CancellationToken cancellationToken)
    {
        var app = WorkspaceTable().IsMatch(await File.ReadAllTextAsync(cargoManifest.FullName, cancellationToken))
            ? SelectWorkspaceApp(await ReadMetadataAsync(cargoManifest, cancellationToken), cargoManifest, command, Environment.CurrentDirectory)
            : cargoManifest;
        // Built by cargo alone, a Tauri app looks for its web page on the development server and opens to an error.
        return TauriConfigurations.Any(name => File.Exists(Path.Join(app.DirectoryName, name)))
            ? throw new ProjectRunException($"'{app.DirectoryName}' is a Tauri app, which cargo can't build on its own. " +
                $"Build it with Tauri (for example 'npm run tauri -- build'), copy the .exe from target\\release to its own folder, then use 'winapp {command} <that folder>'.")
            : app;
    }

    public async Task<CargoProject> ReadAsync(FileInfo cargoManifest, CancellationToken cancellationToken)
    {
        var project = ParseMetadata(await ReadMetadataAsync(cargoManifest, cancellationToken), cargoManifest);
        if (project.UsesReactor)
        {
            return project;
        }
        var crates = await ReadCratesAsync(cargoManifest, cancellationToken);
        return project with
        {
            UsesReactor = crates.Contains("windows-reactor"),
            UsesReactorSetup = project.UsesReactorSetup || crates.Contains("windows-reactor-setup"),
        };
    }

    private async Task<string> ReadMetadataAsync(FileInfo cargoManifest, CancellationToken cancellationToken)
    {
        var result = await RunCargoAsync(cargoManifest,
            ["metadata", "--no-deps", "--format-version", "1", "--manifest-path", cargoManifest.FullName], null, null, cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new ProjectRunException($"cargo could not read '{cargoManifest.FullName}': {result.StandardError.Trim()}");
        }
        return result.StandardOutput;
    }

    /// <summary>Builds the app and returns its exe, or null after cargo has printed why it failed.</summary>
    public async Task<FileInfo?> BuildAsync(CargoProject project, bool release, bool noBuild, bool quiet, CancellationToken cancellationToken, bool forProfiling = false)
    {
        if (noBuild)
        {
            var existing = new FileInfo(Path.Join(project.TargetDirectory.FullName, release ? "release" : "debug", project.BinName + ".exe"));
            return existing.Exists
                ? existing
                : throw new ProjectRunException($"'{existing.FullName}' does not exist. Remove --no-build so cargo builds it first.");
        }

        List<string> arguments = ["build", "--message-format=json-render-diagnostics", "--manifest-path", project.Manifest.FullName, "--bin", project.BinName];
        if (release)
        {
            arguments.Add("--release");
        }
        if (quiet)
        {
            arguments.Add("--quiet");
        }

        // cargo leaves function names out of release builds, so a recording couldn't say which function was slow.
        Dictionary<string, string>? environment = release && forProfiling && Environment.GetEnvironmentVariable(ReleaseDebugVariable) is null
            ? new() { [ReleaseDebugVariable] = "line-tables-only" }
            : null;

        string? executable = null;
        // cargo's own progress and errors go to stderr, as when it is run directly, so --json output stays clean.
        var result = await RunCargoAsync(project.Manifest, arguments,
            line => executable = ReadExecutable(line, project.BinName) ?? executable,
            Console.Error.WriteLine, cancellationToken, environment);
        if (result.ExitCode != 0)
        {
            return null;
        }
        return executable is not null
            ? new FileInfo(executable)
            : throw new ProjectRunException($"cargo built '{project.PackageName}' but did not report an .exe for '{project.BinName}'.");
    }

    /// <summary>Whether the build carries its own Windows App Runtime (<c>windows-reactor-setup</c>).</summary>
    public static bool IsSelfContained(CargoProject project, FileInfo executable) =>
        project.UsesReactorSetup && File.Exists(Path.Join(executable.DirectoryName, "Microsoft.WindowsAppRuntime.dll"));

    /// <summary>Installs the shared Windows App Runtime a Reactor app needs, unless a new enough one is already there.</summary>
    public async Task EnsureRuntimeAsync(string architecture, TaskContext taskContext, CancellationToken cancellationToken)
    {
        if (windowsAppRuntimeService.IsWindowsAppRuntimeRegistered(architecture, [(RuntimeFrameworkName, RuntimeVersion + ".0")]))
        {
            return;
        }
        const string package = "Microsoft.WindowsAppSDK.Runtime";
        await nugetService.InstallPackageAsync(package, RuntimeVersion, taskContext, cancellationToken);
        if (!await msixService.EnsureWindowsAppRuntimeInstalledAsync(null, architecture, null, noRestore: true, taskContext,
            windowsAppSdkPackageDirectory: nugetService.GetNuGetPackageDir(package, RuntimeVersion), cancellationToken: cancellationToken))
        {
            throw new InvalidOperationException($"Windows App Runtime {RuntimeVersion} could not be installed.");
        }
    }

    /// <summary>
    /// Copies what the app needs out of cargo's output folder, which also holds build intermediates, and completes a copy
    /// of the manifest. With no <paramref name="manifest"/> one is generated beside the copied files.
    /// </summary>
    public async Task<StagedCargoApp> StageAsync(CargoProject project, FileInfo executable, string purpose, FileInfo? manifest, TaskContext taskContext, CancellationToken cancellationToken)
    {
        var output = executable.Directory!;
        var folder = new DirectoryInfo(Path.Join(project.TargetDirectory.FullName, "winapp", purpose, output.Name, project.BinName));
        folder.Create();
        // AppX is the layout 'winapp run' registers here; a copy of the app may still be running from it.
        foreach (var stale in folder.EnumerateFileSystemInfos().Where(e => e.Name != "AppX"))
        {
            if (stale is DirectoryInfo staleFolder)
            {
                staleFolder.Delete(recursive: true);
            }
            else
            {
                stale.Delete();
            }
        }

        // Assets come from the project: a copy beside the exe is from an earlier unpackaged run.
        var assets = FindAssets(project);
        var folders = output.EnumerateDirectories().Where(d => !BuildOnlyFolders.Contains(d.Name, StringComparer.OrdinalIgnoreCase) &&
            (assets is null || !d.Name.Equals(AssetsFolder, StringComparison.OrdinalIgnoreCase))).ToList();
        var files = output.EnumerateFiles().Where(f => IsRuntimeFile(f.Name, executable.Name)).ToList();
        List<string> leftOut = [];
        // A workspace's apps, or every project with CARGO_TARGET_DIR set, build into one folder. Nothing says which of them made
        // a file there, so take only what can be a library or the Windows App Runtime.
        if (!IsSamePath(project.TargetDirectory.FullName, Path.Join(project.Manifest.DirectoryName, "target")))
        {
            leftOut = [.. files.Where(f => !IsLibraryFile(f.Name)).Select(f => f.Name), .. folders.Where(d => !IsLibraryFolder(d)).Select(d => $"{d.Name}\\")];
            files.RemoveAll(f => !IsLibraryFile(f.Name));
            folders.RemoveAll(d => !IsLibraryFolder(d));
        }
        foreach (var file in files)
        {
            file.CopyTo(Path.Join(folder.FullName, file.Name));
        }
        // A recording of the running app needs the .pdb for function names, and the exe only knows its file name.
        var symbols = new FileInfo(Path.Join(output.FullName, project.BinName.Replace('-', '_') + ".pdb"));
        if (purpose == "run" && symbols.Exists)
        {
            symbols.CopyTo(Path.Join(folder.FullName, symbols.Name));
        }
        foreach (var directory in folders)
        {
            CopyFolder(directory, Path.Join(folder.FullName, directory.Name));
        }
        var extraFiles = folder.EnumerateFiles().Select(f => f.Name).Where(n => n != executable.Name).ToList();
        List<string> included = [executable.Name,
            .. extraFiles.Count > 5 ? [$"{extraFiles.Count} other files from {output.FullName}"] : extraFiles,
            .. (assets is null ? folders : [.. folders, assets]).Select(Describe)];

        FileInfo staged;
        if (manifest is null)
        {
            staged = new FileInfo(Path.Join(folder.FullName, "Package.appxmanifest"));
            await manifestTemplateService.GenerateCompleteManifestAsync(folder, PackageIdentityName(project.PackageName),
                SystemDefaultsHelper.GetDefaultPublisherCN(), PackageVersion(project.Version), ManifestTemplates.Packaged,
                project.PackageName, taskContext, staged.Name, executable.Name, project.PackageName, cancellationToken: cancellationToken);
        }
        else
        {
            staged = manifest.CopyTo(Path.Join(folder.FullName, manifest.Name), overwrite: true);
            CopyManifestImages(manifest, folder);
        }
        CopyAssets(project, folder);

        var document = AppxManifestDocument.Load(staged.FullName);
        document.GetFirstApplicationElement()?.SetAttributeValue("Executable", executable.Name);
        if (project.UsesReactor && !IsSelfContained(project, executable) &&
            (document.HasPackageDependency(RuntimeFrameworkName) || !document.HasPackageDependency("Microsoft.WindowsAppRuntime.")))
        {
            document.EnsurePackageDependency(RuntimeFrameworkName, RuntimeVersion + ".0", RuntimePublisher);
        }
        // windows-reactor links to this Windows 11 DLL, so Windows 10 would install the package and then fail to start the app.
        if (ReadImports(executable.FullName).Contains("api-ms-win-appmodel-runtime-l1-1-5.dll", StringComparer.OrdinalIgnoreCase))
        {
            if (document.EnsureMinimumWindowsVersion("10.0.22000.0") && manifest is not null)
            {
                taskContext.AddStatusMessage($"{UiSymbols.Note} {manifest.Name} allows Windows 10, but the app needs Windows 11, so the copy used here asks for Windows 11 (10.0.22000.0).");
            }
        }
        document.Save(staged.FullName);
        return new StagedCargoApp(folder, staged, executable.Name, manifest is null, included, leftOut);

        static string Describe(DirectoryInfo directory)
        {
            var files = directory.EnumerateFiles("*", SearchOption.AllDirectories).ToList();
            return $"{directory.Name}\\ ({files.Count} {(files.Count == 1 ? "file" : "files")}, {files.Sum(f => f.Length) / 1048576.0:0.#} MB)";
        }
    }

    /// <summary>
    /// Copies the project's <c>Assets</c> folder beside the exe. Cargo has no notion of content files, so an app that
    /// loads its own images or data can keep them there and find them next to its exe wherever it runs.
    /// </summary>
    public static void CopyAssets(CargoProject project, DirectoryInfo folder)
    {
        if (FindAssets(project) is { } assets)
        {
            CopyFolder(assets, Path.Join(folder.FullName, AssetsFolder));
        }
    }

    public static DirectoryInfo? FindAssets(CargoProject project)
    {
        var folder = new DirectoryInfo(Path.Join(project.Manifest.DirectoryName, AssetsFolder));
        return folder.Exists ? folder : null;
    }

    /// <summary>
    /// Whether the exe holds the path of its own source folder, as <c>env!("CARGO_MANIFEST_DIR")</c> leaves it. Files loaded
    /// from there are missing on any other PC. The path of the .pdb, in the target folder, doesn't count.
    /// </summary>
    internal static bool HoldsSourcePath(CargoProject project, FileInfo executable)
    {
        var source = Encoding.UTF8.GetBytes(project.Manifest.DirectoryName!);
        var target = Encoding.UTF8.GetBytes(project.TargetDirectory.FullName);
        var rest = File.ReadAllBytes(executable.FullName).AsSpan();
        for (int found; (found = rest.IndexOf(source)) >= 0; rest = rest[(found + source.Length)..])
        {
            if (!rest[found..].StartsWith(target))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Copies the Visual C++ runtime DLLs the app's exe and DLLs need beside them, since a PC without developer tools may not have them.
    /// Returns the names it copied, and the ones Visual Studio doesn't have for <paramref name="architecture"/>.
    /// </summary>
    public async Task<(List<string> Copied, List<string> Missing)> AddVcRuntimeAsync(DirectoryInfo folder, string architecture, CancellationToken cancellationToken)
    {
        List<string> copied = [], missing = [];
        var needed = new Queue<string>(folder.EnumerateFiles()
            .Where(f => f.Extension.ToLowerInvariant() is ".exe" or ".dll").SelectMany(f => ReadImports(f.FullName)).Where(IsVcRuntime));
        string? source = null;
        while (needed.TryDequeue(out var name))
        {
            var destination = Path.Join(folder.FullName, name);
            if (File.Exists(destination) || missing.Contains(name))
            {
                continue;
            }
            source ??= await FindVcRuntimeAsync(architecture, cancellationToken) ?? "";
            if (source.Length == 0 || !File.Exists(Path.Join(source, name)))
            {
                missing.Add(name);
                continue;
            }
            File.Copy(Path.Join(source, name), destination);
            copied.Add(name);
            foreach (var next in ReadImports(destination).Where(IsVcRuntime))
            {
                needed.Enqueue(next);
            }
        }
        return (copied, missing);

        static bool IsVcRuntime(string name) => name.StartsWith("vcruntime140", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("msvcp140", StringComparison.OrdinalIgnoreCase) || name.StartsWith("concrt140", StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> ReadImports(string file)
    {
        try
        {
            return PeHelper.ReadImports(file);
        }
        catch (BadImageFormatException)
        {
            return [];
        }
    }

    // Rust's MSVC toolchain already needs Visual Studio or its Build Tools, which carry the DLLs meant for shipping with an app.
    private async Task<string?> FindVcRuntimeAsync(string architecture, CancellationToken cancellationToken)
    {
        var vswhere = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer", "vswhere.exe");
        if (!File.Exists(vswhere))
        {
            return null;
        }
        var result = await processRunner.RunAsync(new ProcessRunRequest(vswhere,
            ["-products", "*", "-prerelease", "-utf8", "-find", $@"VC\Redist\MSVC\**\{architecture}\Microsoft.VC*.CRT\vcruntime140.dll"]),
            cancellationToken: cancellationToken);
        return Path.GetDirectoryName(result.StandardOutput.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(File.Exists).MaxBy(f => new Version(FileVersionInfo.GetVersionInfo(f).FileVersion ?? "0.0")));
    }

    /// <summary>The architecture cargo built for, which must match <paramref name="requested"/> when that is set.</summary>
    public static string ReadArchitecture(FileInfo executable, string? requested)
    {
        var built = PeHelper.DetectPeArchitecture(executable.FullName)
            ?? throw new ProjectRunException($"Could not read the architecture of '{executable.FullName}'.");
        return requested is null || string.Equals(requested, built, StringComparison.OrdinalIgnoreCase)
            ? built
            : throw new ProjectRunException($"cargo built for {built}, not {requested}. Building Rust projects for another architecture is not supported yet.");
    }

    public static bool TryReadConfiguration(string configuration, out bool release)
    {
        release = string.Equals(configuration, "Release", StringComparison.OrdinalIgnoreCase);
        return release || string.Equals(configuration, "Debug", StringComparison.OrdinalIgnoreCase);
    }

    internal static FileInfo SelectWorkspaceApp(string json, FileInfo cargoManifest, string command, string currentDirectory)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var apps = root.GetProperty("packages").EnumerateArray().Where(p => p.GetProperty("targets").EnumerateArray().Any(IsBin)).ToList();
        // Without default-members, cargo reports the root package as the default, or every member when the root has no package.
        if (root.TryGetProperty("workspace_default_members", out var members))
        {
            var defaults = members.EnumerateArray().Select(m => m.GetString()).ToHashSet();
            var defaultApps = apps.Where(p => defaults.Contains(p.GetProperty("id").GetString())).ToList();
            apps = defaultApps.Count > 0 ? defaultApps : apps;
        }
        if (apps.Any(p => IsManifestOf(p, cargoManifest)))
        {
            return cargoManifest;
        }
        if (apps.Count > 1 && apps.Where(UsesReactor).ToList() is { Count: > 0 } reactorApps)
        {
            apps = reactorApps;
        }
        if (apps.Count == 1)
        {
            return new FileInfo(apps[0].GetProperty("manifest_path").GetString()!);
        }
        if (apps.Count == 0)
        {
            throw new ProjectRunException($"No package in the workspace '{cargoManifest.FullName}' builds an app.");
        }

        var commands = apps.Select(p => Path.GetRelativePath(currentDirectory, Path.GetDirectoryName(p.GetProperty("manifest_path").GetString()!)!))
            .Select(folder => $"  winapp {command} {(folder.Contains(' ') ? $"\"{folder}\"" : folder)}");
        throw new ProjectRunException($"This workspace has {apps.Count} apps. Choose one:{Environment.NewLine}{string.Join(Environment.NewLine, commands)}");

        static bool UsesReactor(JsonElement package) =>
            package.GetProperty("dependencies").EnumerateArray().Any(d => d.GetProperty("name").GetString() == "windows-reactor");
    }

    private static bool IsManifestOf(JsonElement package, FileInfo cargoManifest) =>
        string.Equals(Path.GetFullPath(package.GetProperty("manifest_path").GetString()!), cargoManifest.FullName, StringComparison.OrdinalIgnoreCase);

    internal static CargoProject ParseMetadata(string json, FileInfo cargoManifest)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var package = root.GetProperty("packages").EnumerateArray().First(p => IsManifestOf(p, cargoManifest));
        var name = package.GetProperty("name").GetString()!;
        var bins = package.GetProperty("targets").EnumerateArray().Where(IsBin).Select(t => t.GetProperty("name").GetString()!).ToList();
        var defaultRun = package.TryGetProperty("default_run", out var value) ? value.GetString() : null;
        var bin = bins.Count switch
        {
            0 => throw new ProjectRunException($"'{name}' is a library, so there is no app to run or package. Add src\\main.rs, or use another package."),
            1 => bins[0],
            _ => defaultRun ?? throw new ProjectRunException($"'{name}' builds several programs ({string.Join(", ", bins)}). Set default-run in its Cargo.toml to choose one."),
        };

        var dependencies = package.GetProperty("dependencies").EnumerateArray().Select(d => d.GetProperty("name").GetString()).ToList();
        return new CargoProject(cargoManifest, name, package.GetProperty("version").GetString() ?? "1.0.0", bin,
            new DirectoryInfo(root.GetProperty("target_directory").GetString()!),
            UsesReactor: dependencies.Contains("windows-reactor"), UsesReactorSetup: dependencies.Contains("windows-reactor-setup"));
    }

    /// <summary>The exe path in one line of cargo's JSON build output, when that line is about <paramref name="binName"/>.</summary>
    internal static string? ReadExecutable(string line, string binName)
    {
        if (!line.StartsWith('{'))
        {
            return null;
        }
        using var document = JsonDocument.Parse(line);
        var message = document.RootElement;
        return message.TryGetProperty("reason", out var reason) && reason.GetString() == "compiler-artifact" &&
            message.TryGetProperty("target", out var target) && IsBin(target) && target.GetProperty("name").GetString() == binName &&
            message.TryGetProperty("executable", out var executable)
                ? executable.GetString()
                : null;
    }

    internal static bool IsRuntimeFile(string name, string executableName) =>
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? string.Equals(name, executableName, StringComparison.OrdinalIgnoreCase) || MsixService.IsRuntimeToolExecutable(name)
            : !name.StartsWith('.') && !BuildOnlyExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    private static bool IsLibraryFile(string name) => Path.GetExtension(name).ToLowerInvariant() is ".exe" or ".dll" or ".pri" or ".winmd";

    // A self-contained Windows App Runtime has a folder of .mui files for each language, and Microsoft.UI.Xaml.
    private static bool IsLibraryFolder(DirectoryInfo folder) => folder.Name.Equals("Microsoft.UI.Xaml", StringComparison.OrdinalIgnoreCase) ||
        folder.EnumerateFiles().Any(f => f.Extension.Equals(".mui", StringComparison.OrdinalIgnoreCase));

    private static bool IsSamePath(string left, string right) =>
        string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);

    private static bool IsBin(JsonElement target) => target.GetProperty("kind").EnumerateArray().Any(k => k.GetString() == "bin");

    /// <summary>Cargo names may hold underscores, and may be too short, for a package identity.</summary>
    internal static string PackageIdentityName(string cargoName) => $"Rust.{cargoName.Replace('_', '-')}";

    internal static string PackageVersion(string cargoVersion) =>
        Version.TryParse(cargoVersion.Split('-', '+')[0], out var version) ? $"{version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}.0" : "1.0.0.0";

    // The images a manifest names stay relative to it, so bring their folders along with the copy.
    private static void CopyManifestImages(FileInfo manifest, DirectoryInfo folder)
    {
        var document = AppxManifestDocument.Load(manifest.FullName).Document;
        var images = document.Descendants().SelectMany(e => e.Attributes().Select(a => a.Value).Append(e.HasElements ? "" : e.Value.Trim()))
            .Where(v => Path.GetExtension(v).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".ico" && !Path.IsPathRooted(v))
            .Select(v => Path.GetDirectoryName(v) ?? "").Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var relative in images)
        {
            var source = new DirectoryInfo(Path.Join(manifest.DirectoryName, relative));
            if (!source.Exists)
            {
                continue;
            }
            var destination = Directory.CreateDirectory(Path.Join(folder.FullName, relative));
            foreach (var image in source.EnumerateFiles().Where(f => f.Extension.ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".ico"))
            {
                image.CopyTo(Path.Join(destination.FullName, image.Name), overwrite: true);
            }
        }
    }

    private static void CopyFolder(DirectoryInfo source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in source.EnumerateFiles())
        {
            file.CopyTo(Path.Join(destination, file.Name), overwrite: true);
        }
        foreach (var directory in source.EnumerateDirectories())
        {
            CopyFolder(directory, Path.Join(destination, directory.Name));
        }
    }

    private async Task<ProcessRunResult> RunCargoAsync(FileInfo cargoManifest, IReadOnlyList<string> arguments, Action<string>? onOutput, Action<string>? onError, CancellationToken cancellationToken, Dictionary<string, string>? environment = null)
    {
        try
        {
            // cargo reads .cargo\config.toml and rust-toolchain.toml from its working directory, not from --manifest-path.
            return await processRunner.RunAsync(new ProcessRunRequest("cargo", arguments, Environment: environment) { WorkingDirectory = cargoManifest.DirectoryName },
                onOutput, onError, cancellationToken);
        }
        catch (Win32Exception)
        {
            throw new ProjectRunException("cargo was not found. Install Rust from https://rustup.rs, open a new terminal, and try again.");
        }
    }

    [GeneratedRegex(@"(?m)^[^#\r\n]*\bwindows-reactor(?!-)\b")]
    private static partial Regex ReactorDependency();

    [GeneratedRegex(@"(?m)^\s*\[workspace\]")]
    private static partial Regex WorkspaceTable();
}
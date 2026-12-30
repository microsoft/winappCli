// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using WinApp.Cli.Helpers;
using WinApp.Cli.Models;

namespace WinApp.Cli.Services.ApiSearch;

/// <summary>
/// Discovers the <c>.winmd</c> metadata and XML documentation a project
/// references — from NuGet (<c>project.assets.json</c> / <c>packages.config</c>),
/// project references, the Windows SDK UnionMetadata, and the WinAppSDK runtime.
/// </summary>
internal static partial class NuGetResolver
{
    /// <param name="globalPackagesDir">
    /// The NuGet global packages folder configured for <paramref name="projectDir"/>
    /// (see <see cref="Services.INugetService.GetNuGetGlobalPackagesDir(string)"/>).
    /// </param>
    /// <param name="evaluateAssetsFile">
    /// Where MSBuild says a project's <c>project.assets.json</c> is, or null when unknown
    /// (see <see cref="Services.ProjectAssetsLocator.Evaluate"/>).
    /// </param>
    public static List<PackageWithWinMd> FindPackagesWithWinMd(string projectDir, string projectFile, string globalPackagesDir, IReadOnlyList<string> winAppSdkRuntimePaths, Action<string>? warn = null, Func<string, string?>? evaluateAssetsFile = null)
    {
        var packages = new List<PackageWithWinMd>();

        string? assetsPath = FindProjectAssetsJson(projectDir, projectFile, evaluateAssetsFile);
        string? targetPlatformVersion = null;

        if (assetsPath != null)
        {
            packages.AddRange(FindPackagesFromAssets(assetsPath, warn, projectDir));
            targetPlatformVersion = ReadTargetPlatformVersion(assetsPath);
        }

        // A C++ project has no project.assets.json, so its target comes from the project
        // file itself. Without this it reads as "no target declared" and SDK selection
        // falls back to the newest installed Windows Kit — which confirms APIs that do
        // not exist at the version the project actually compiles against.
        targetPlatformVersion ??= ReadTargetPlatformVersionFromProjectFile(projectFile);
        if (packages.Count == 0)
        {
            string configPath = Path.Combine(projectDir, "packages.config");
            if (File.Exists(configPath))
            {
                packages.AddRange(FindPackagesFromConfig(configPath, projectDir, globalPackagesDir));
            }
        }

        // A project with no MSBuild project file — an Electron or other non-.NET app
        // driven by winapp.yaml — has no project.assets.json to read. `winapp restore`
        // records the same information for it in .winapp/winmds.lock.json, so read that
        // instead. Without this the project indexes to nothing and every query typed in
        // it reports the API surface as absent.
        if (packages.Count == 0)
        {
            packages.AddRange(FindPackagesFromWinmdsLockfile(projectDir, warn));
        }

        // A project that declares PackageReferences but has no restore output on disk
        // would otherwise be indexed from Windows SDK metadata alone: refresh reports
        // success, then a query answers from the wrong surface (a WinAppSDK app is told
        // to use the UWP `Windows.UI.Xaml` namespace it does not compile against). Skip
        // it and ask the caller to restore, rather than writing a misleading index.
        if (packages.Count == 0
            && FindRestoreOutput(projectDir, projectFile, evaluateAssetsFile) is null
            && !File.Exists(Path.Combine(projectDir, "packages.config"))
            && ProjectDeclaresPackageReferences(projectFile))
        {
            warn?.Invoke(
                $"'{Path.GetFileName(projectFile)}' has PackageReferences but no restore output. "
                + "Run 'winapp restore' (or 'dotnet restore') first; it was skipped rather than "
                + "indexed from an incomplete API surface.");
            return new List<PackageWithWinMd>();
        }

        packages.AddRange(FindWinMdFromProjectReferences(projectFile, evaluateAssetsFile));

        // The machine's installed WinAppSDK runtime metadata is part of a project's
        // compile surface only when the project actually references WinAppSDK. Adding it
        // unconditionally answers a plain .NET or Win32 project from WinAppSDK metadata
        // it does not build against, and pins it to whatever runtime happens to be
        // installed rather than anything the project declares.
        string? referencedWinAppSdkVersion = ReferencedWinAppSdkVersion(packages);
        packages.AddRange(CollectSdkPackages(
            globalPackagesDir,
            winAppSdkRuntimePaths,
            targetPlatformVersion,
            referencedWinAppSdkVersion is not null,
            warn,
            referencedWinAppSdkVersion));

        return Deduplicate(packages);
    }

    /// <summary>
    /// The Windows platform version a project targets, read from the target framework
    /// moniker in <c>project.assets.json</c> (<c>net8.0-windows10.0.26100.0</c> yields
    /// <c>10.0.26100.0</c>). Null when the project targets no Windows platform version.
    /// </summary>
    internal static string? ReadTargetPlatformVersion(string assetsPath)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(assetsPath));
            JsonElement root = doc.RootElement;

            var monikers = new List<string>();
            if (root.TryGetProperty("targets", out var targetsEl) && targetsEl.ValueKind == JsonValueKind.Object)
            {
                monikers.AddRange(targetsEl.EnumerateObject().Select(p => p.Name));
            }
            if (root.TryGetProperty("project", out var projectEl)
                && projectEl.TryGetProperty("frameworks", out var frameworksEl)
                && frameworksEl.ValueKind == JsonValueKind.Object)
            {
                monikers.AddRange(frameworksEl.EnumerateObject().Select(p => p.Name));
            }

            // The highest version wins, matching the target whose compile assets are
            // read (see SelectWindowsTarget). Taking the first moniker instead would let
            // a multi-targeted project read 26100 package assets against 19041 SDK
            // metadata and report a 26100 API as missing.
            return monikers
                .Select(moniker => WindowsPlatformMoniker.Match(moniker))
                .Where(match => match.Success)
                .Select(match => match.Groups[1].Value)
                .Where(platform => Version.TryParse(platform, out _))
                .OrderByDescending(Version.Parse)
                .FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // An unreadable assets file just means the target version is unknown, and
            // SDK selection falls back to the newest installed.
        }
        return null;
    }

    /// <summary>
    /// The Windows platform version an MSBuild project declares directly, from
    /// <c>&lt;WindowsTargetPlatformVersion&gt;</c> (a C++ project) or
    /// <c>&lt;TargetFramework(s)&gt;</c> (a .NET project whose restore output is absent).
    /// Read from the project file because a C++ project has no
    /// <c>project.assets.json</c> to carry it.
    /// </summary>
    /// <remarks>
    /// The highest declared version wins, matching <see cref="ReadTargetPlatformVersion"/>.
    /// A property with a <c>Condition</c> is read like any other: this needs the version
    /// the project targets, not a full MSBuild evaluation, and every configuration of a
    /// real project targets the same Windows SDK.
    /// </remarks>
    internal static string? ReadTargetPlatformVersionFromProjectFile(string projectFile)
    {
        try
        {
            XDocument doc = XDocument.Load(projectFile);
            XNamespace ns = doc.Root?.Name.Namespace ?? XNamespace.None;

            var declared = doc.Descendants(ns + "WindowsTargetPlatformVersion")
                .Select(e => e.Value.Trim())
                .Where(v => v.Length > 0)
                .ToList();

            // A .NET project reached here only when restore has not run yet, but the
            // moniker it declares is still the right answer.
            declared.AddRange(doc.Descendants()
                .Where(e => e.Name.LocalName is "TargetFramework" or "TargetFrameworks")
                .SelectMany(e => e.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Select(moniker => WindowsPlatformMoniker.Match(moniker))
                .Where(match => match.Success)
                .Select(match => match.Groups[1].Value));

            return declared
                .Where(v => Version.TryParse(v, out _))
                .OrderByDescending(Version.Parse)
                .FirstOrDefault();
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            // An unreadable project file just means the target version is unknown, and
            // SDK selection falls back to the newest installed.
        }
        return null;
    }

    private static readonly Regex WindowsPlatformMoniker = WindowsPlatformMonikerRegex();

    [GeneratedRegex(@"-windows(\d+\.\d+\.\d+(?:\.\d+)?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WindowsPlatformMonikerRegex();

    private static readonly Regex WindowsTargetMoniker = WindowsTargetMonikerRegex();

    /// <summary>
    /// Any Windows target framework moniker, including the two-component forms
    /// (<c>net8.0-windows7.0</c>, <c>net8.0-windows10.0</c>) that name no Windows SDK
    /// version. Those are not usable for SDK metadata selection — hence the separate,
    /// stricter <see cref="WindowsPlatformMoniker"/> — but they are still the target a
    /// Windows build compiles against, so package assets must be read from them.
    /// </summary>
    [GeneratedRegex(@"-windows(\d+(?:\.\d+){1,3})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WindowsTargetMonikerRegex();

    /// <summary>
    /// The machine-wide metadata that needs no project at all: the Windows SDK
    /// UnionMetadata and the installed WinAppSDK runtime, plus their XML docs from
    /// the NuGet global cache. This is what backs <c>find-api</c>'s SDK scope when
    /// a query runs outside any project, so it must not consult
    /// <c>project.assets.json</c>, <c>packages.config</c>, or project references.
    /// </summary>
    public static List<PackageWithWinMd> FindSdkPackages(string globalPackagesDir, IReadOnlyList<string> winAppSdkRuntimePaths) =>
        Deduplicate(CollectSdkPackages(globalPackagesDir, winAppSdkRuntimePaths));

    private static List<PackageWithWinMd> CollectSdkPackages(
        string globalPackagesDir,
        IReadOnlyList<string> winAppSdkRuntimePaths,
        string? preferredSdkVersion = null,
        bool includeWinAppSdkRuntime = true,
        Action<string>? warn = null,
        string? requiredRuntimeRelease = null)
    {
        var packages = new List<PackageWithWinMd>();

        (List<string> Files, string Version) sdk = FindWindowsSdkWinMd(preferredSdkVersion, warn);
        if (sdk.Files.Count > 0)
        {
            packages.Add(new PackageWithWinMd("WindowsSDK", sdk.Version, sdk.Files, new List<string>()));
        }

        if (includeWinAppSdkRuntime)
        {
            string? runtimePath = SelectWinAppSdkRuntime(winAppSdkRuntimePaths, requiredRuntimeRelease);
            (List<string> Files, string Version) runtime = FindWinAppSdkRuntimeWinMd(runtimePath);
            // A project compiles against the release it references. When no installed
            // runtime belongs to that release, indexing another one (2.4 for a project on
            // 1.8) makes the index confirm types the project cannot use, and an agent then
            // writes code that will not build. The NuGet packages still answer for it.
            if (runtime.Files.Count > 0 && !RuntimeMatchesRelease(runtime.Version, requiredRuntimeRelease))
            {
                warn?.Invoke(
                    "Using API data from the project's NuGet packages; installed Windows App Runtime " +
                    $"{runtime.Version} was skipped because the project uses Windows App SDK " +
                    $"{MajorMinor(requiredRuntimeRelease!) ?? requiredRuntimeRelease}.");
            }
            else if (runtime.Files.Count > 0)
            {
                packages.Add(new PackageWithWinMd("WinAppSdkRuntime", runtime.Version, runtime.Files, new List<string>()));
            }
        }

        DiscoverSdkXmlDocs(packages, globalPackagesDir);
        return packages;
    }

    /// <summary>
    /// Picks which installed Windows App Runtime folder to index, or null when none is installed.
    /// </summary>
    /// <remarks>
    /// <para>For a project (<paramref name="referencedSdkVersion"/> set), the runtime from the
    /// same <c>major.minor</c> release wins, so a machine with both 2.7 and 3.0-experimental
    /// installed answers a 2.7 project from 2.7. If no installed runtime matches, the general
    /// order below applies and the caller reports the mismatch.</para>
    /// <para>Otherwise stable beats experimental, then the newer release, then the newer
    /// package. Experimental is used only when it is all that is installed, so the
    /// machine-wide scope does not confirm APIs that exist only in a preview.</para>
    /// <para>The release comes from the folder name via <see cref="RuntimeReleaseLabel"/>, not
    /// the raw package version: <c>Microsoft.WindowsAppRuntime.1.8</c> is versioned
    /// <c>8000.946.1701.0</c> while the newer <c>Microsoft.WindowsAppRuntime.2</c> is
    /// <c>2.4.0.0</c>, so a version sort would rank 1.8 far above 2.4.</para>
    /// </remarks>
    internal static string? SelectWinAppSdkRuntime(IEnumerable<string> runtimePaths, string? referencedSdkVersion)
    {
        string? referenced = referencedSdkVersion is null ? null : MajorMinor(referencedSdkVersion);
        return runtimePaths
            .Select(path =>
            {
                string folder = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                string label = RuntimeReleaseLabel(folder);
                string? release = MajorMinor(label);
                string[] parts = folder.Split('_');
                return new
                {
                    Path = path,
                    Matches = referenced is not null && string.Equals(release, referenced, StringComparison.Ordinal),
                    Stable = !label.Contains('-', StringComparison.Ordinal),
                    Release = Version.TryParse(release, out Version? r) ? r : new Version(0, 0),
                    PackageVersion = parts.Length > 1 && Version.TryParse(parts[1], out Version? v) ? v : new Version(0, 0),
                };
            })
            .OrderByDescending(r => r.Matches)
            .ThenByDescending(r => r.Stable)
            .ThenByDescending(r => r.Release)
            .ThenByDescending(r => r.PackageVersion)
            .Select(r => r.Path)
            .FirstOrDefault();
    }

    /// <summary>
    /// Whether an installed runtime's release label (<c>2.4</c>, <c>1.8</c>) belongs to the
    /// same <c>major.minor</c> release as the Windows App SDK version a project references
    /// (<c>1.8.260222000</c>). A null requirement means the caller is building the
    /// machine-wide SDK scope, which is not tied to any project and takes the runtime as-is.
    /// An unrecognizable label on either side is accepted rather than silently dropping
    /// metadata a project may well need.
    /// </summary>
    internal static bool RuntimeMatchesRelease(string runtimeRelease, string? referencedSdkVersion)
    {
        if (referencedSdkVersion is null)
        {
            return true;
        }
        string? runtime = MajorMinor(runtimeRelease);
        string? referenced = MajorMinor(referencedSdkVersion);
        if (runtime is null || referenced is null)
        {
            return true;
        }
        return string.Equals(runtime, referenced, StringComparison.Ordinal);
    }

    /// <summary>The leading <c>major.minor</c> of a version-like string, or null.</summary>
    private static string? MajorMinor(string value)
    {
        // Both sides can carry a prerelease suffix — the runtime folder for an
        // experimental release is labelled `2.0-experimental3` — and the digits before
        // it are still the release. Without this, the minor fails to parse, the label
        // reads as unrecognizable, and the mismatch is waved through.
        string[] parts = value.Split('-')[0].Split('.');
        if (parts.Length < 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int major)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minor))
        {
            return null;
        }
        return major.ToString(CultureInfo.InvariantCulture) + "." + minor.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Whether a package id is WinAppSDK itself or one of its sub-packages
    /// (<c>Microsoft.WindowsAppSDK.Foundation</c>, <c>.WinUI</c>, and friends).
    /// </summary>
    private static bool IsWinAppSdkPackage(string id) =>
        id.Equals("Microsoft.WindowsAppSDK", StringComparison.OrdinalIgnoreCase)
        || id.StartsWith("Microsoft.WindowsAppSDK.", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The WinAppSDK version a project builds against, or <see langword="null"/> when it
    /// references none.
    /// </summary>
    /// <remarks>
    /// The umbrella <c>Microsoft.WindowsAppSDK</c> package carries no <c>.winmd</c>, so it
    /// never reaches this list and cannot be read for the release. The sub-packages that do
    /// carry metadata drift apart within one release — 2.2.0 resolves Foundation 2.1.0,
    /// InteractiveExperiences 2.0.15, and WinUI 2.2.1 — so taking whichever happens to come
    /// first would compare an installed 2.2 runtime against "2.0" and drop the very runtime
    /// the project builds against. The newest of them is the release.
    /// </remarks>
    internal static string? ReferencedWinAppSdkVersion(IEnumerable<PackageWithWinMd> packages) =>
        packages
            .Where(package => IsWinAppSdkPackage(package.Id))
            .Select(package => package.Version)
            .OrderByDescending(ReleaseSortKey)
            .FirstOrDefault();

    /// <summary>Orders versions by release; an unrecognizable one sorts last.</summary>
    private static (int Major, int Minor) ReleaseSortKey(string version)
    {
        string[] parts = (MajorMinor(version) ?? string.Empty).Split('.');
        return parts.Length == 2
            ? (int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture))
            : (-1, -1);
    }

    private static List<PackageWithWinMd> Deduplicate(List<PackageWithWinMd> packages) =>
        packages
            .GroupBy(p => (p.Id.ToLowerInvariant(), p.Version.ToLowerInvariant()))
            .Select(g =>
            {
                var winMdFiles = g.SelectMany(p => p.WinMdFiles).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var xmlDocFiles = g.SelectMany(p => p.XmlDocFiles).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var first = g.First();
                return new PackageWithWinMd(first.Id, first.Version, winMdFiles, xmlDocFiles);
            })
            .ToList();

    /// <summary>
    /// Finds XML documentation files in a NuGet package folder that contains a
    /// <c>metadata</c> directory (WinUI pattern) or <c>lib</c> directory.
    /// </summary>
    internal static List<string> FindXmlDocsInPackageFolder(string packageFolder)
    {
        var xmlFiles = new List<string>();
        try
        {
            string metadataDir = Path.Combine(packageFolder, "metadata");
            // `metadata` and `lib` are named beneath a repo-controlled package folder, so a
            // junction planted as either child would send this doc probe onto whatever host
            // it points at — File.Exists/Directory.Exists authenticate before returning.
            // Reject a redirected child before touching it (the package folder itself may be a
            // legitimately relocated cache), and enumerate without following reparse points
            // among the files inside.
            if (!PathSafety.IsReparsePoint(metadataDir) && Directory.Exists(metadataDir))
            {
                xmlFiles.AddRange(GetFilesNoReparse(metadataDir, "*.xml"));
            }

            string libDir = Path.Combine(packageFolder, "lib");
            if (!PathSafety.IsReparsePoint(libDir) && Directory.Exists(libDir))
            {
                foreach (var xml in GetFilesNoReparse(libDir, "*.xml"))
                {
                    try
                    {
                        // Skip trivial (< 1KB) XML files that carry no real docs.
                        if (new FileInfo(xml).Length > 1024)
                        {
                            xmlFiles.Add(xml);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // A file that vanished or is not readable simply contributes no docs.
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Doc discovery is best-effort: an unreadable package folder yields no docs
            // rather than failing the whole index.
        }
        return xmlFiles;
    }

    /// <summary>
    /// Orders NuGet version folder names semantically rather than lexically, so
    /// <c>1.10.x</c> sorts above <c>1.9.x</c>. Ties are broken toward the stable
    /// release, because <see cref="NugetService.CompareVersions"/> ignores the
    /// prerelease suffix and would otherwise leave <c>2.3.3</c> and
    /// <c>2.3.3-experimental</c> in arbitrary directory order.
    /// </summary>
    private static readonly IComparer<string?> VersionOrder = Comparer<string?>.Create((a, b) =>
    {
        if (a is null || b is null)
        {
            return a is null ? (b is null ? 0 : -1) : 1;
        }
        int cmp = NugetService.CompareVersions(a, b);
        if (cmp != 0)
        {
            return cmp;
        }
        bool aPre = a.Contains('-', StringComparison.Ordinal);
        bool bPre = b.Contains('-', StringComparison.Ordinal);
        return aPre == bPre ? 0 : (aPre ? -1 : 1);
    });

    /// <summary>
    /// Discovers XML documentation from well-known SDK NuGet packages
    /// (<c>microsoft.windows.sdk.net.ref</c>, <c>microsoft.windowsappsdk.winui</c>)
    /// that provide WinRT API docs, and attaches them to the matching package.
    /// </summary>
    private static void DiscoverSdkXmlDocs(List<PackageWithWinMd> packages, string nugetPackagesDir)
    {
        string sdkRefDir = Path.Combine(nugetPackagesDir, "microsoft.windows.sdk.net.ref");
        if (Directory.Exists(sdkRefDir))
        {
            try
            {
                var latest = Directory.GetDirectories(sdkRefDir)
                    .OrderByDescending(Path.GetFileName, VersionOrder)
                    .FirstOrDefault();
                if (latest != null)
                {
                    var xmlDocs = FindXmlDocsInPackageFolder(latest);
                    if (xmlDocs.Count > 0)
                    {
                        var sdkPkg = packages.FirstOrDefault(p => p.Id.Equals("WindowsSDK", StringComparison.OrdinalIgnoreCase));
                        sdkPkg?.XmlDocFiles.AddRange(xmlDocs);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // An unreadable SDK ref folder simply contributes no XML docs.
            }
        }

        string winuiDir = Path.Combine(nugetPackagesDir, "microsoft.windowsappsdk.winui");
        if (Directory.Exists(winuiDir))
        {
            try
            {
                var latest = Directory.GetDirectories(winuiDir)
                    .OrderByDescending(Path.GetFileName, VersionOrder)
                    .FirstOrDefault();
                if (latest != null)
                {
                    var xmlDocs = FindXmlDocsInPackageFolder(latest);
                    if (xmlDocs.Count > 0)
                    {
                        var runtimePkg = packages.FirstOrDefault(p => p.Id.Equals("WinAppSdkRuntime", StringComparison.OrdinalIgnoreCase))
                            ?? packages.FirstOrDefault(p =>
                                p.Id.Contains("WinUI", StringComparison.OrdinalIgnoreCase) ||
                                p.Id.Contains("WindowsAppSDK", StringComparison.OrdinalIgnoreCase));
                        runtimePkg?.XmlDocFiles.AddRange(xmlDocs);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // An unreadable WinUI package folder simply contributes no XML docs.
            }
        }
    }

    internal static List<PackageWithWinMd> FindWinMdFromProjectReferences(string projectFile, Func<string, string?>? evaluateAssetsFile = null)
    {
        var packages = new List<PackageWithWinMd>();
        try
        {
            XDocument doc = XDocument.Load(projectFile);
            XNamespace ns = doc.Root?.Name.Namespace ?? XNamespace.None;
            string projectDir = Path.GetDirectoryName(projectFile)!;
            // When restore output exists it lists the project references active for the
            // restored configuration, so raw conditional references are dropped in favor
            // of it in the loop below.
            bool hasRestoreOutput = FindProjectAssetsJson(projectDir, projectFile, evaluateAssetsFile) is not null;

            // Resolved paths, so the two sources below agree on identity: the same project
            // is spelled `..\Lib\Lib.csproj` in a project file and `../Lib/Lib.csproj` in
            // restore output.
            var buildOnly = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var references = new List<string>();

            foreach (XElement element in doc.Descendants(ns + "ProjectReference"))
            {
                string? include = element.Attribute("Include")?.Value;
                if (include is null)
                {
                    continue;
                }
                // An analyzer or source-generator reference builds a .dll into the referenced
                // project's bin like any other, but the referencing project cannot call into
                // it — indexing it answers "yes, that API exists" for code that will not
                // compile. MSBuild marks these with OutputItemType="Analyzer" or
                // ReferenceOutputAssembly="false".
                bool isBuildOnly = ProjectReferenceMetadata.IsBuildOnly(element);
                // A conditional reference is active only in some configurations, which needs
                // the MSBuild engine to evaluate. With restore output present its reference
                // list is authoritative, so the conditional raw reference is not added for a
                // configuration it may not belong to — but its build-only status is still
                // recorded below so the transitive closure cannot reinstate it.
                bool deferToRestore = hasRestoreOutput && HasBuildCondition(element);
                // One Include may name several projects, semicolon-separated. Treating the
                // whole value as a single path finds no file, so every project it names goes
                // unindexed and their types all answer "does not exist".
                foreach (string part in include.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (!TryResolveProjectReference(projectDir, part, out string resolved))
                    {
                        continue;
                    }
                    if (isBuildOnly)
                    {
                        // Recorded even when conditional, so the transitive closure below
                        // cannot reinstate an analyzer/source-generator as callable API.
                        buildOnly.Add(resolved);
                    }
                    else if (!deferToRestore && seen.Add(resolved))
                    {
                        references.Add(resolved);
                    }
                }
            }

            // A project file names only what this project references directly, but C#
            // exposes a transitively referenced project's public types to the compiler too:
            // App -> Middle -> Leaf lets App call Leaf. Indexing only the direct references
            // answers "does not exist" for every type in Leaf. Restore output already holds
            // the full closure, so it costs one file read rather than a graph walk.
            foreach (string relative in ReadTransitiveProjectReferences(projectDir, projectFile, evaluateAssetsFile))
            {
                if (TryResolveProjectReference(projectDir, relative, out string resolved)
                    && !buildOnly.Contains(resolved)
                    && seen.Add(resolved))
                {
                    references.Add(resolved);
                }
            }

            if (references.Count == 0)
            {
                return packages;
            }

            List<string> referencingFrameworks = ReadTargetFrameworks(projectFile);
            foreach (string fullPath in references)
            {
                string refDir = Path.GetDirectoryName(fullPath)!;
                string refName = Path.GetFileNameWithoutExtension(fullPath);
                string binDir = Path.Combine(refDir, "bin");
                // The referenced project's own directory is the boundary here: its `bin` is
                // as repo-controlled as the `.csproj` guarded above, and a junction there
                // would send the recursive scan below onto a share.
                if (PathSafety.CrossesReparsePoint(binDir, refDir) || !Directory.Exists(binDir))
                {
                    continue;
                }
                var winmds = GetFilesNoReparse(binDir, "*.winmd")
                    .Where(f => !Path.GetFileName(f).Equals("Windows.winmd", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                // A referenced C# class library builds to a .dll, not a .winmd, so a
                // winmd-only scan indexes nothing for it and every query about its types
                // answers "does not exist" — for code in the caller's own solution.
                // Only the referenced project's own output is taken: bin also holds every
                // dependency copied next to it, and indexing those would answer from
                // assemblies the project does not reference directly. That output is named
                // by <AssemblyName> when the project sets one, and only defaults to the
                // file name otherwise.
                string outputName = ReadAssemblyName(fullPath) ?? refName;
                winmds.AddRange(GetFilesNoReparse(binDir, outputName + ".dll"));

                // Newest wins per file name, but only among outputs built for the same target
                // framework the referencing project compiles against. `bin` accumulates every
                // configuration and every TFM ever built, and a multi-targeted library builds
                // them all in one command — so timestamps alone pick an arbitrary TFM, and a
                // `net8.0` build can answer a question asked by a `net8.0-windows` app about
                // an API that only exists under Windows.
                winmds = winmds
                    // An output built for a target framework the referencing project cannot
                    // compile against (a negative score) is dropped outright. Selecting the
                    // "least incompatible" of a group would still report Windows-only types
                    // to a plain .NET app that can never call them.
                    .Where(file => ScoreTargetFramework(file, referencingFrameworks) >= 0)
                    .GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                    .Select(group => group
                        .OrderByDescending(file => ScoreTargetFramework(file, referencingFrameworks))
                        .ThenByDescending(LastWriteOrMin)
                        .First())
                    .ToList();
                if (winmds.Count > 0)
                {
                    // The referenced project's full path is hashed into the package id
                    // (as project manifests do) because the cache is keyed by that id:
                    // two projects that each reference a different Lib.csproj would
                    // otherwise share "ProjectRef.Lib/local", overwrite one another's
                    // export, and answer from the wrong library.
                    string packageId = "ProjectRef." + refName + "_" + ApiCachePaths.ShortHash(fullPath);
                    packages.Add(new PackageWithWinMd(packageId, "local", winmds, new List<string>()));
                }
            }
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            // An unreadable or malformed project file yields no project references
            // rather than failing the whole resolve.
        }
        return packages;
    }

    /// <summary>
    /// The assembly name a referenced project builds to, or <see langword="null"/> to use
    /// the project file name. Values containing an unexpanded MSBuild property are treated
    /// as absent: evaluating them needs the whole MSBuild engine, and guessing produces a
    /// file name that matches nothing.
    /// </summary>
    /// <remarks>
    /// The result becomes a search pattern, and a search pattern is not confined to the
    /// directory it is rooted at: <c>Directory.GetFiles(bin, @"..\redirect\Poison.dll")</c>
    /// returns that file, and <c>..\..\*.dll</c> climbs further still. Since the value comes
    /// from a <c>.csproj</c> in the cloned tree, cloning a repository would otherwise be
    /// enough to point metadata reading at a file outside the referenced project's output.
    /// A wildcard is refused for the same reason the caller takes only the project's own
    /// output: <c>*</c> would pull in every dependency copied next to it.
    /// </remarks>
    internal static string? ReadAssemblyName(string projectFile)
    {
        try
        {
            // Last one wins, as in MSBuild evaluation. LocalName ignores the namespace so
            // SDK-style and legacy projects read the same way.
            string? value = XDocument.Load(projectFile)
                .Descendants()
                .Where(e => e.Name.LocalName == "AssemblyName")
                .Select(e => e.Value.Trim())
                .LastOrDefault(v => v.Length > 0 && !v.Contains("$("));
            return IsLiteralFileName(value) ? value : null;
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether a value is a plain file name — no directory part, no wildcard, and nothing
    /// the file system would reject — so it can be used as a search pattern without
    /// reaching outside the directory being searched.
    /// </summary>
    private static bool IsLiteralFileName([NotNullWhen(true)] string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }
        // GetFileName strips any directory part, so a value that survives it unchanged has
        // none. It leaves `..` alone, which is the escape that matters here, so that is
        // rejected by name.
        if (!string.Equals(Path.GetFileName(value), value, StringComparison.Ordinal) || value == ".." || value == ".")
        {
            return false;
        }
        return value.IndexOfAny(WildcardOrInvalidFileNameChars) < 0;
    }

    private static readonly char[] WildcardOrInvalidFileNameChars = [.. Path.GetInvalidFileNameChars(), '*', '?'];

    /// <summary>
    /// Last write time, or <see cref="DateTime.MinValue"/> for a file that cannot be read —
    /// which just loses the newest-wins comparison rather than failing the resolve.
    /// </summary>
    private static DateTime LastWriteOrMin(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }

    /// <summary>
    /// The file whose modification time says when a project was last restored, and
    /// therefore when its index went stale: <c>project.assets.json</c> for an MSBuild
    /// project, or <c>.winapp/winmds.lock.json</c> for a project driven by
    /// <c>winapp.yaml</c> alone. Null when the project has never been restored, which
    /// is what tells callers there is nothing to index yet.
    /// </summary>
    /// <summary>
    /// Resolves a project reference path against the referencing project's directory,
    /// rejecting anything that leaves repo-controlled disk.
    /// </summary>
    /// <remarks>
    /// A rooted path discards the project directory and could name any location, including
    /// a share; a relative one may still be redirected onto a share by a checked-in
    /// symlink. Both are settled before <see cref="File.Exists(string)"/>, which would
    /// authenticate to whatever host answers.
    /// </remarks>
    private static bool TryResolveProjectReference(string projectDir, string reference, out string fullPath)
    {
        fullPath = string.Empty;
        if (Path.IsPathRooted(reference))
        {
            return false;
        }
        string candidate = Path.GetFullPath(Path.Combine(projectDir, reference.Replace('/', Path.DirectorySeparatorChar)));
        if (PathSafety.CrossesReparsePoint(candidate, projectDir) || !File.Exists(candidate))
        {
            return false;
        }
        fullPath = candidate;
        return true;
    }

    /// <summary>
    /// Every project in the referencing project's restore graph — direct and transitive —
    /// as paths relative to its directory, from the <c>"type": "project"</c> entries in
    /// <c>project.assets.json</c>. Empty when restore has not run, leaving the project
    /// file's direct references as the only source.
    /// </summary>
    private static List<string> ReadTransitiveProjectReferences(string projectDir, string projectFile, Func<string, string?>? evaluateAssetsFile)
    {
        var results = new List<string>();
        if (FindProjectAssetsJson(projectDir, projectFile, evaluateAssetsFile) is not string assetsPath)
        {
            return results;
        }
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(assetsPath));
            if (!doc.RootElement.TryGetProperty("libraries", out var librariesEl)
                || librariesEl.ValueKind != JsonValueKind.Object)
            {
                return results;
            }
            foreach (JsonProperty library in librariesEl.EnumerateObject())
            {
                if (library.Value.ValueKind != JsonValueKind.Object
                    || !library.Value.TryGetProperty("type", out var typeEl)
                    || !string.Equals(typeEl.GetString(), "project", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                // msbuildProject names the project file; path can name a directory for
                // some project styles, so it is only the fallback.
                string? relative = library.Value.TryGetProperty("msbuildProject", out var msbuildEl)
                    ? msbuildEl.GetString()
                    : library.Value.TryGetProperty("path", out var pathEl) ? pathEl.GetString() : null;
                if (!string.IsNullOrEmpty(relative))
                {
                    results.Add(relative);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or JsonException or InvalidOperationException)
        {
            // Unreadable restore output falls back to the project file's direct references.
        }
        return results;
    }

    internal static string? FindRestoreOutput(string projectDir, string? projectFile = null, Func<string, string?>? evaluateAssetsFile = null)
    {
        string? assetsPath = FindProjectAssetsJson(projectDir, projectFile, evaluateAssetsFile);
        if (assetsPath is not null)
        {
            return assetsPath;
        }
        string lockfilePath = Path.Combine(projectDir, ".winapp", WinmdsLockfileService.LockfileName);
        // Same reason the lockfile is guarded where it is read: `.winapp` is a directory
        // the repository supplies, so a junction there redirects this probe onto whatever
        // host it names, and File.Exists authenticates before returning.
        if (PathSafety.CrossesReparsePoint(lockfilePath, projectDir))
        {
            return null;
        }
        return File.Exists(lockfilePath) ? lockfilePath : null;
    }

    /// <summary>
    /// Whether a <c>project.assets.json</c> records that it was restored for
    /// <paramref name="projectFile"/>. An assets file that names no project answers
    /// <see langword="false"/>, so it is never mistaken for a specific project's own
    /// restore output.
    /// </summary>
    private static bool OwnsAssetsFile(string assetsFile, string projectFile) =>
        string.Equals(ReadRestoreProjectPath(assetsFile), Path.GetFullPath(projectFile), StringComparison.OrdinalIgnoreCase);

    internal static string? FindProjectAssetsJson(string projectDir, string? projectFile = null, Func<string, string?>? evaluateAssetsFile = null)
    {
        // The evaluated path is the only right answer when there is one. A file left in `obj`
        // from before the project moved its output describes packages it no longer uses, so
        // nothing below may answer instead when the evaluated file is missing or refused.
        // The default location is searched below: a project restored with -p:Platform=x64 can keep
        // its file in a subfolder of `obj`, and the evaluation doesn't know that platform.
        string defaultPath = Path.GetFullPath(Path.Join(projectDir, "obj", "project.assets.json"));
        if (projectFile is not null
            && evaluateAssetsFile?.Invoke(projectFile) is { } evaluated
            && !string.Equals(evaluated, defaultPath, StringComparison.OrdinalIgnoreCase))
        {
            return ProjectAssetsLocator.IsSafeToRead(evaluated, Path.GetFullPath(projectDir))
                && File.Exists(evaluated)
                && OwnsAssetsFile(evaluated, projectFile)
                    ? evaluated
                    : null;
        }

        string objDir = Path.Combine(projectDir, "obj");
        // `obj` is regenerated by every build, so it reads like machine state — but it is a
        // path inside a cloned working tree, and a junction committed in its place sends
        // both the probe below and the recursive scan to wherever it points. Checked before
        // any probe, because File.Exists on a redirected path has already reached the host.
        if (PathSafety.CrossesReparsePoint(objDir, projectDir))
        {
            return null;
        }
        string direct = Path.Combine(objDir, "project.assets.json");
        // Ownership still has to be checked: colocated projects share this directory, so
        // the default location can hold a sibling's restore output while the project being
        // asked about keeps its own under a nested BaseIntermediateOutputPath. Returning
        // the sibling's file reports that project's restore time, and a query then answers
        // from an index that its own restore already invalidated.
        //
        // The file is checked as well as the directory holding it. Guarding `obj` alone
        // leaves the last segment unguarded, and `project.assets.json` committed as a
        // symlink is enough to make the read follow it elsewhere — File.Exists on a
        // redirected path has already reached whatever it names.
        if (!PathSafety.CrossesReparsePoint(direct, projectDir)
            && File.Exists(direct)
            && (projectFile is null || OwnsAssetsFile(direct, projectFile)))
        {
            return direct;
        }
        if (!Directory.Exists(objDir))
        {
            return null;
        }
        string[] files = GetFilesNoReparse(objDir, "project.assets.json");
        if (files.Length == 0)
        {
            return null;
        }

        // Every assets file records the project it was restored for. When several turn up
        // under one obj tree — colocated projects, or a nested BaseIntermediateOutputPath —
        // the one that names this project is the right answer, and picking by write time
        // instead makes the whole index depend on which project was built last.
        if (projectFile is not null)
        {
            // Every candidate must name this project. Filtering only when more than one
            // file existed let a lone assets file that belongs to a colocated sibling slip
            // through, answering this project from the sibling's package graph.
            string[] owned = files
                .Where(file => OwnsAssetsFile(file, projectFile))
                .ToArray();
            if (owned.Length == 0)
            {
                return null;
            }
            files = owned;
        }

        string? newest = null;
        DateTime newestTime = DateTime.MinValue;
        foreach (string file in files)
        {
            try
            {
                DateTime writeTime = File.GetLastWriteTimeUtc(file);
                if (writeTime > newestTime)
                {
                    newestTime = writeTime;
                    newest = file;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A file that vanished mid-scan just loses the "newest" contest.
            }
        }
        return newest;
    }

    /// <summary>
    /// The full path of the project an assets file was restored for, from
    /// <c>project.restore.projectPath</c>. Null when it cannot be read, which just means
    /// the file cannot be attributed and is judged by write time like any other.
    /// </summary>
    private static string? ReadRestoreProjectPath(string assetsPath)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(assetsPath));
            if (doc.RootElement.TryGetProperty("project", out var projectEl)
                && projectEl.TryGetProperty("restore", out var restoreEl)
                && restoreEl.TryGetProperty("projectPath", out var pathEl)
                && pathEl.GetString() is { Length: > 0 } path)
            {
                return Path.GetFullPath(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or JsonException or ArgumentException or NotSupportedException)
        {
            // Unreadable or malformed: fall back to the write-time contest.
        }
        return null;
    }

    /// <summary>
    /// Picks the restore target whose compile assets a Windows build actually uses.
    /// A multi-targeted project lists several targets in <c>project.assets.json</c>, and
    /// the first one is whichever the project file happened to name first — taking it
    /// blindly reads <c>net8.0</c> assets for a <c>net8.0-windows10.0.19041.0</c> build and
    /// reports Windows-only types as missing. Prefers the highest Windows platform version,
    /// then falls back to the first target so non-Windows projects behave as before.
    /// </summary>
    /// <remarks>
    /// When a project declares more than one Windows target the answer is only true of the
    /// one chosen, so the caller is told which that was. It is a warning rather than a
    /// failure because multi-targeting is a legitimate configuration, and refusing to
    /// index it would leave those projects with no answers at all.
    /// </remarks>
    private static JsonElement? SelectWindowsTarget(JsonElement targetsEl, Action<string>? warn = null)
    {
        JsonElement? first = null;
        JsonElement? best = null;
        Version? bestVersion = null;
        string? bestName = null;
        // Restore records a RID-specific entry ("net8.0-windows10.0.26100.0/win-x64")
        // alongside the framework it belongs to. They are one target framework, so
        // counting both reports ordinary single-TFM projects as multi-targeted and
        // fires the ambiguity warning at everyone.
        var windowsFrameworks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (JsonProperty target in targetsEl.EnumerateObject())
        {
            first ??= target.Value;
            Match match = WindowsTargetMoniker.Match(target.Name);
            if (!match.Success || !Version.TryParse(match.Groups[1].Value, out Version? platform))
            {
                continue;
            }
            int slash = target.Name.IndexOf('/');
            windowsFrameworks.Add(slash < 0 ? target.Name : target.Name.Substring(0, slash));
            if (bestVersion == null || platform > bestVersion)
            {
                bestVersion = platform;
                bestName = target.Name;
                best = target.Value;
            }
        }

        if (windowsFrameworks.Count > 1)
        {
            warn?.Invoke(
                $"This project targets {windowsFrameworks.Count} Windows frameworks ({string.Join(", ", windowsFrameworks.Order(StringComparer.OrdinalIgnoreCase))}). "
                + $"Answers come from '{bestName}'; an API reported as available may not exist for the others.");
        }

        return best ?? first;
    }

    internal static List<PackageWithWinMd> FindPackagesFromAssets(string assetsPath, Action<string>? warn = null, string? projectDir = null)
    {
        var packages = new List<PackageWithWinMd>();
        // The tree the repository controls. `project.assets.json` normally sits in
        // `<projectDir>\obj`, so its grandparent is the project when the caller did not
        // say; a custom BaseIntermediateOutputPath only makes this deeper, which narrows
        // what counts as repo-controlled rather than trusting more of the disk.
        string probeRoot = projectDir ?? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(assetsPath) ?? ".", ".."));
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(assetsPath));
            JsonElement root = doc.RootElement;

            var packageFolders = new List<string>();
            if (root.TryGetProperty("packageFolders", out var packageFoldersEl))
            {
                packageFolders.AddRange(packageFoldersEl.EnumerateObject()
                    .Where(folder => IsProbeablePath(folder.Name, probeRoot))
                    .Select(folder => folder.Name));
            }

            if (!root.TryGetProperty("libraries", out var librariesEl))
            {
                return packages;
            }

            // Map "id/version" -> compile-time .dll/.winmd relative paths from the target
            // the project actually builds for Windows.
            var compileByLibrary = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            // Every library that target builds, including ones with no compile group.
            // Null when restore named no Windows target at all, in which case nothing can
            // be judged out-of-target and every library stays eligible for the scan below.
            HashSet<string>? librariesInSelectedTarget = null;
            if (root.TryGetProperty("targets", out var targetsEl) && targetsEl.ValueKind == JsonValueKind.Object
                && SelectWindowsTarget(targetsEl, warn) is JsonElement selectedTarget)
            {
                librariesInSelectedTarget = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (JsonProperty library in selectedTarget.EnumerateObject())
                {
                    librariesInSelectedTarget.Add(library.Name);
                    if (!library.Value.TryGetProperty("compile", out var compileEl))
                    {
                        continue;
                    }
                    // A compile group that exists is authoritative even when every entry is
                    // NuGet's "_._" placeholder: that means the package deliberately exposes
                    // no compile-time assets for this target. Recording the empty list — rather
                    // than leaving the library out of the map — keeps the scan fallback below
                    // from indexing some other target's .winmd and confirming an API the
                    // project cannot compile against.
                    compileByLibrary[library.Name] = compileEl.EnumerateObject()
                        .Select(entry => entry.Name)
                        .Where(entryName => (entryName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                                || entryName.EndsWith(".winmd", StringComparison.OrdinalIgnoreCase))
                            && !entryName.EndsWith("/_._", StringComparison.Ordinal))
                        .ToList();
                }
            }

            var missingAssets = new List<string>();
            foreach (JsonProperty library in librariesEl.EnumerateObject())
            {
                if (!library.Value.TryGetProperty("type", out var typeEl) || !string.Equals(typeEl.GetString(), "package", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // "libraries" lists every package restore resolved across all target
                // frameworks. One the selected Windows target does not build is not on this
                // project's compile surface: without this it reaches the scan fallback
                // below and contributes .winmd for a TFM the project never compiles
                // against, so a query confirms an API that is not actually available.
                if (librariesInSelectedTarget is not null && !librariesInSelectedTarget.Contains(library.Name))
                {
                    continue;
                }
                int slash = library.Name.IndexOf('/');
                if (slash < 0)
                {
                    continue;
                }
                string id = library.Name.Substring(0, slash);
                string version = library.Name.Substring(slash + 1);
                // PackageReference compile assets flow transitively, and the
                // librariesInSelectedTarget/compileByLibrary filtering above already limits
                // entries to what the selected target actually builds. Gating further on
                // whether the id looks like a framework package would exclude a transitive
                // dependency (e.g. System.Transitive) that the project can genuinely compile
                // against, so no additional id-based filtering happens here.
                if (!library.Value.TryGetProperty("path", out var pathEl))
                {
                    continue;
                }
                string? relativePath = pathEl.GetString();
                if (relativePath == null)
                {
                    continue;
                }

                var files = new List<string>();
                bool hasSelectedAssets = compileByLibrary.TryGetValue(library.Name, out var selectedAssets);
                var packageDirs = packageFolders
                    .Select(packageFolder =>
                        TryResolveUnderRoot(packageFolder, relativePath, out string dir)
                        // Containment settles the *name*; this settles the *route*. The
                        // id/version segments beneath the package folder are named by the
                        // same repo-controlled file, so each is checked for a junction —
                        // regardless of whether the package folder is inside the project
                        // tree, because a solution-level `packages` folder is repo-controlled
                        // too. The package folder itself is excluded: a developer may relocate
                        // the global NuGet cache with a junction, which is legitimate.
                        && !RepoNamedSegmentIsRedirected(packageFolder, dir)
                            ? dir : null)
                    .Where(dir => dir != null && IsProbeablePath(dir, probeRoot) && Directory.Exists(dir))
                    .Select(dir => dir!)
                    .ToList();
                if (hasSelectedAssets)
                {
                    foreach (string asset in selectedAssets!)
                    {
                        string relative = asset.Replace('/', Path.DirectorySeparatorChar);
                        bool found = false;
                        foreach (string packageDir in packageDirs)
                        {
                            if (TryResolveUnderRoot(packageDir, relative, out string assetPath)
                                && !PathSafety.CrossesReparsePoint(assetPath, packageDir)
                                && IsProbeablePath(assetPath, probeRoot)
                                && File.Exists(assetPath))
                            {
                                files.Add(assetPath);
                                found = true;
                            }
                        }
                        // Restore chose this file for the target being built, so its
                        // absence is a gap in coverage — not proof the APIs inside it do
                        // not exist. Dropping it silently is what turns a broken restore
                        // into a confident "not found".
                        if (!found)
                        {
                            missingAssets.Add(Path.GetFileName(relative));
                        }
                    }
                }

                // Fall back to scanning the package only when restore named no compile
                // assets for it. Scanning unconditionally pulls in .winmd files for
                // TFMs and RIDs NuGet did not select, so the project gets a confident
                // positive for an API it cannot actually compile against.
                if (!hasSelectedAssets)
                {
                    foreach (string packageDir in packageDirs)
                    {
                        files.AddRange(GetFilesNoReparse(packageDir, "*.winmd"));
                    }
                }
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                files = files.Where(f => seen.Add(Path.GetFileName(f))).ToList();
                if (files.Count == 0)
                {
                    continue;
                }

                var xmlDocs = packageDirs.SelectMany(FindXmlDocsInPackageFolder).ToList();
                packages.Add(new PackageWithWinMd(id, version, files, xmlDocs));
            }

            if (missingAssets.Count > 0)
            {
                warn?.Invoke(
                    $"Coverage is incomplete: restore selected metadata that is no longer on disk ({DescribeMissingMetadata(missingAssets)}), " +
                    "so this index cannot answer for it. Run 'dotnet restore' to put it back, then 'winapp find-api refresh'.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            // The caller only gets here when project.assets.json exists, so a failure
            // means restore output is present but unreadable. Staying silent indexes
            // whatever was collected before the throw and answers "does not exist" for
            // every package after it — a false negative with nothing to attribute it to.
            warn?.Invoke(
                $"Could not fully read '{assetsPath}' ({ex.Message}). Indexed {packages.Count} package(s) from it; " +
                "APIs from the rest will report as not found. Re-run 'dotnet restore' and then 'winapp find-api refresh'.");
        }
        return packages;
    }

    internal static bool IsFrameworkPackage(string packageId)
    {
        if (packageId.Equals("NETStandard.Library", StringComparison.OrdinalIgnoreCase) || packageId.Equals("Microsoft.NETCore.App", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        string[] prefixes = { "System.", "Microsoft.NETCore.", "Microsoft.NET.", "runtime.", "Microsoft.Build.", "Microsoft.CodeAnalysis.", "Microsoft.DiaSymReader." };
        return prefixes.Any(prefix => packageId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The metadata packages recorded in <c>.winapp/winmds.lock.json</c>, which
    /// <c>winapp restore</c> writes for projects that have no MSBuild project file
    /// (Electron and other non-.NET apps driven by <c>winapp.yaml</c>). The lockfile
    /// already stores exactly what the indexer needs: a package id, its resolved
    /// version, and the absolute paths of its <c>.winmd</c> files.
    /// </summary>
    /// <remarks>
    /// Unlike <c>project.assets.json</c>, the lockfile names no target framework, so
    /// there is nothing to judge a package out-of-target against — every entry it
    /// lists is on the compile surface by construction. A stale lockfile pointing at
    /// files that no longer exist still resolves rather than failing, but reports the
    /// gap through <paramref name="warn"/> so later answers are not read as complete.
    /// </remarks>
    internal static List<PackageWithWinMd> FindPackagesFromWinmdsLockfile(string projectDir, Action<string>? warn = null)
    {
        var packages = new List<PackageWithWinMd>();
        string winappDir = Path.Combine(projectDir, ".winapp");
        string lockfilePath = Path.Combine(winappDir, WinmdsLockfileService.LockfileName);
        // Reparse check first: `||` short-circuits, so probing before the guard would
        // follow a `.winapp` symlink onto a share and defeat it. The project directory
        // itself is the caller's choice and may legitimately be a network location.
        if (PathSafety.CrossesReparsePoint(lockfilePath, projectDir) || !File.Exists(lockfilePath))
        {
            return packages;
        }

        try
        {
            WinmdsLockfile? lockfile = JsonSerializer.Deserialize(
                File.ReadAllText(lockfilePath),
                WinmdsLockfileJsonContext.Default.WinmdsLockfile);

            // A lockfile from a different schema describes a shape this code has not
            // agreed to read. Ignoring it leaves the project unindexed, which reports
            // honestly, rather than half-reading it and answering from a partial surface.
            if (lockfile is null || lockfile.Schema != WinmdsLockfile.CurrentSchema)
            {
                return packages;
            }

            var missing = new List<string>();
            foreach (WinmdsLockfilePackage package in lockfile.Packages)
            {
                if (string.IsNullOrEmpty(package.Name) || string.IsNullOrEmpty(package.Version)
                    || IsFrameworkPackage(package.Name))
                {
                    continue;
                }

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var probeable = package.Winmds.Where(winmd => IsProbeablePath(winmd, projectDir)).ToList();
                // A file the inventory names but restore no longer has on disk is the
                // difference between "this API does not exist" and "the metadata that
                // would prove it was never read". Record it so every later answer says so.
                missing.AddRange(probeable
                    .Where(winmd => !File.Exists(winmd))
                    .Select(Path.GetFileName)
                    .OfType<string>());
                var files = probeable
                    .Where(File.Exists)
                    .Where(winmd => seen.Add(Path.GetFileName(winmd)))
                    .ToList();
                if (files.Count == 0)
                {
                    continue;
                }

                var xmlDocs = files
                    .Select(winmd => FindPackageRootForWinMd(winmd, package.Version))
                    .Where(root => root is not null)
                    .Select(root => root!)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .SelectMany(FindXmlDocsInPackageFolder)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                packages.Add(new PackageWithWinMd(package.Name, package.Version, files, xmlDocs));
            }

            if (missing.Count > 0)
            {
                warn?.Invoke(
                    $"Coverage is incomplete: the restore inventory names metadata that is no longer on disk ({DescribeMissingMetadata(missing)}), " +
                    "so this index cannot answer for it. Run 'winapp restore' to put it back, then 'winapp find-api refresh'.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // An unreadable or malformed lockfile yields no packages rather than
            // failing the whole resolve, matching the packages.config path above.
        }

        return packages;
    }

    /// <summary>
    /// Names the metadata files a restore inventory promised but that are not on disk.
    /// A wholly unrestored project can name hundreds, so the list is capped — the point
    /// is to show what kind of coverage is missing, not to enumerate it.
    /// </summary>
    private static string DescribeMissingMetadata(List<string> names)
    {
        const int Shown = 5;
        List<string> distinct = names
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        string listed = string.Join(", ", distinct.Take(Shown));
        return distinct.Count > Shown ? $"{listed} and {distinct.Count - Shown} more" : listed;
    }

    /// <summary>
    /// The NuGet package root directory containing a <c>.winmd</c>, found by walking up
    /// until a directory named for the package version — the <c>{id}/{version}/…</c>
    /// cache layout. Null when the file does not sit under that layout, in which case
    /// there is no package folder to look for XML docs in.
    /// </summary>
    private static string? FindPackageRootForWinMd(string winmdPath, string version)
    {
        DirectoryInfo? dir = Directory.GetParent(winmdPath);
        for (int depth = 0; dir is not null && depth < 8; depth++)
        {
            if (dir.Name.Equals(version, StringComparison.OrdinalIgnoreCase))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        return null;
    }

    internal static List<PackageWithWinMd> FindPackagesFromConfig(string configPath, string projectDir, string globalPackages)
    {
        var packages = new List<PackageWithWinMd>();
        try
        {
            IEnumerable<XElement>? entries = XDocument.Load(configPath).Root?.Elements("package");
            if (entries == null)
            {
                return packages;
            }
            string? solutionPackages = FindSolutionPackagesFolder(projectDir);
            // The tree that owns the `packages` folder, so the check below walks the
            // id.version directory beneath it rather than the folder itself: a global
            // NuGet cache a developer junctioned onto another volume must keep working.
            string? packagesRoot = solutionPackages is null ? null : Path.GetDirectoryName(solutionPackages);
            foreach (XElement entry in entries)
            {
                string? id = entry.Attribute("id")?.Value;
                string? version = entry.Attribute("version")?.Value;
                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(version))
                {
                    continue;
                }
                var files = new List<string>();
                if (solutionPackages != null
                    && TryResolveUnderRoot(solutionPackages, id + "." + version, out string solutionDir)
                    && IsProbeablePath(solutionDir, packagesRoot ?? projectDir)
                    && Directory.Exists(solutionDir))
                {
                    files.AddRange(GetFilesNoReparse(solutionDir, "*.winmd"));
                }
                if (files.Count == 0 && Directory.Exists(globalPackages)
                    && TryResolveUnderRoot(globalPackages, Path.Combine(id.ToLowerInvariant(), version), out string globalDir)
                    && IsProbeablePath(globalDir, projectDir)
                    && Directory.Exists(globalDir))
                {
                    files.AddRange(GetFilesNoReparse(globalDir, "*.winmd"));
                }
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                files = files.Where(f => seen.Add(Path.GetFileName(f))).ToList();
                if (files.Count > 0)
                {
                    packages.Add(new PackageWithWinMd(id, version, files, new List<string>()));
                }
            }
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            // An unreadable or malformed packages.config yields no packages rather
            // than failing the whole resolve.
        }
        return packages;
    }

    internal static string? FindSolutionPackagesFolder(string startDir)
    {
        string current = startDir;
        for (int i = 0; i < 5; i++)
        {
            string candidate = Path.Combine(current, "packages");
            // Walking up from the project stays inside the clone, so a junction named
            // `packages` at any level would be followed by the scan in the caller. Guard
            // before Directory.Exists: `&&` short-circuits, and probing first has already
            // reached whatever host the junction names.
            if (!PathSafety.CrossesReparsePoint(candidate, current) && Directory.Exists(candidate))
            {
                return candidate;
            }
            DirectoryInfo? parent = Directory.GetParent(current);
            if (parent == null)
            {
                break;
            }
            current = parent.FullName;
        }
        return null;
    }

    /// <param name="kitsRoot">
    /// The Windows Kits 10 root to search; defaults to <see cref="WindowsKitsRoot.Resolve"/>.
    /// </param>
    internal static (List<string> Files, string Version) FindWindowsSdkWinMd(string? preferredVersion = null, Action<string>? warn = null, string? kitsRoot = null)
    {
        string unionMetadata = Path.Combine(kitsRoot ?? WindowsKitsRoot.Resolve(), "UnionMetadata");
        if (!Directory.Exists(unionMetadata))
        {
            return (new List<string>(), "unknown");
        }

        var versioned = Directory.GetDirectories(unionMetadata)
            .Select(d => (Dir: d, Name: Path.GetFileName(d)))
            .Where(x => !string.IsNullOrEmpty(x.Name) && char.IsDigit(x.Name[0]))
            .Select(x => Version.TryParse(x.Name, out var v) ? (x.Dir, Version: v) : (x.Dir, Version: null))
            .Where(x => x.Version != null)
            .OrderByDescending(x => x.Version)
            .ToList();

        string? selected = SelectWindowsSdkDir(
            versioned,
            preferredVersion,
            dir => File.Exists(Path.Combine(dir, "Windows.winmd")),
            warn);
        if (selected is null)
        {
            return (new List<string>(), "unknown");
        }
        return (new List<string> { Path.Combine(selected, "Windows.winmd") }, Path.GetFileName(selected));
    }

    /// <summary>
    /// Chooses which installed Windows SDK answers a query, given the installs found on
    /// disk (ordered newest first) and the platform version the project targets. Split
    /// from <see cref="FindWindowsSdkWinMd"/> so the selection rule can be tested without
    /// a real Windows Kits install; <paramref name="hasWindowsWinmd"/> stands in for the
    /// on-disk check. Returns null when no candidate carries Windows.winmd.
    /// </summary>
    internal static string? SelectWindowsSdkDir(
        IReadOnlyList<(string Dir, Version? Version)> versionedDescending,
        string? preferredVersion,
        Func<string, bool> hasWindowsWinmd,
        Action<string>? warn = null)
    {
        // Prefer the SDK the project actually targets. Indexing whatever is newest on
        // the machine reports types the project cannot compile against: a project on
        // 10.0.26100.0 was answered from an installed 10.0.28000.0 and confidently
        // returned an API that fails to build with CS0234. Matching is tried on the
        // full version first, then on the build number, because a target moniker and
        // the UnionMetadata folder can disagree in the trailing revision.
        if (!string.IsNullOrEmpty(preferredVersion) && Version.TryParse(preferredVersion, out Version? wanted))
        {
            string? exact = versionedDescending
                .Where(x => x.Version!.Equals(wanted))
                .Concat(versionedDescending.Where(x => x.Version!.Build == wanted.Build && !x.Version.Equals(wanted)))
                .Select(x => x.Dir)
                .FirstOrDefault(hasWindowsWinmd);
            if (exact is not null)
            {
                return exact;
            }

            // Never answer a project from an SDK newer than the one it targets.
            // UnionMetadata is cumulative, so an older SDK can only omit APIs the project
            // might use — a false "not found" the user can sanity-check — while a newer
            // one adds APIs that do not exist at the target, which find-api then confirms
            // and the build rejects with CS0234. Take the highest install at or below the
            // target; only when there is none fall back to the closest one above, which
            // keeps the overshoot as small as possible. Say so in both cases.
            string? capped = versionedDescending
                .Where(x => x.Version! <= wanted)
                .Select(x => x.Dir)
                .FirstOrDefault(hasWindowsWinmd);
            if (capped is not null)
            {
                warn?.Invoke($"Windows SDK {preferredVersion} is not installed; answering from {Path.GetFileName(capped)}. APIs introduced after that version will report as not found.");
                return capped;
            }

            string? closestNewer = versionedDescending
                .Where(x => x.Version! > wanted)
                .Reverse()
                .Select(x => x.Dir)
                .FirstOrDefault(hasWindowsWinmd);
            if (closestNewer is not null)
            {
                warn?.Invoke($"No Windows SDK at or below the targeted {preferredVersion} is installed; answering from {Path.GetFileName(closestNewer)}. Results may include APIs that do not exist at your target.");
            }
            return closestNewer;
        }

        return versionedDescending.Select(x => x.Dir).FirstOrDefault(hasWindowsWinmd);
    }

    internal static (List<string> Files, string Version) FindWinAppSdkRuntimeWinMd(string? runtimePath)
    {
        if (string.IsNullOrEmpty(runtimePath) || !Directory.Exists(runtimePath))
        {
            return (new List<string>(), "unknown");
        }
        try
        {
            var files = Directory.EnumerateFiles(runtimePath, "*.winmd", SearchOption.TopDirectoryOnly).ToList();
            if (files.Count > 0)
            {
                return (files, RuntimeReleaseLabel(Path.GetFileName(runtimePath)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unreadable runtime folder reports no winmds and an unknown version.
        }
        return (new List<string>(), "unknown");
    }

    /// <summary>
    /// A recognizable release label for a Windows App Runtime package folder such as
    /// <c>Microsoft.WindowsAppRuntime.2_2.4.0.0_arm64__8wekyb3d8bbwe</c>.
    /// </summary>
    /// <remarks>
    /// The two release lines encode the release differently. The 1.x packages carry it
    /// in the name (<c>...Runtime.1.8</c>) and use an unrelated package version
    /// (<c>8000.946.1701.0</c>), so the name is the useful label. The 2.x packages carry
    /// only the major in the name (<c>...Runtime.2</c>) and the real release in the
    /// version (<c>2.4.0.0</c>), so the two are combined into "2.4" rather than
    /// reporting a bare "2".
    /// </remarks>
    internal static string RuntimeReleaseLabel(string folderName)
    {
        const string prefix = "Microsoft.WindowsAppRuntime.";
        string[] parts = folderName.Split('_');
        string head = parts[0];
        if (head.Length <= prefix.Length || !head.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return folderName;
        }

        string suffix = head.Substring(prefix.Length);
        string core = suffix.Split('-')[0];
        if (core.Contains('.', StringComparison.Ordinal))
        {
            return suffix;
        }
        if (parts.Length > 1 && Version.TryParse(parts[1], out Version? packageVersion))
        {
            return core + "." + packageVersion.Minor + (suffix.Length > core.Length ? suffix.Substring(core.Length) : string.Empty);
        }
        return suffix;
    }

    /// <summary>
    /// The target framework monikers a project declares, from <c>&lt;TargetFramework&gt;</c>
    /// or <c>&lt;TargetFrameworks&gt;</c>. Empty for a project that declares none — a C++
    /// project, or one whose monikers come from a props file — which simply means no
    /// output can be preferred over another on framework grounds.
    /// </summary>
    private static List<string> ReadTargetFrameworks(string projectFile)
    {
        try
        {
            XDocument doc = XDocument.Load(projectFile);
            return doc.Descendants()
                .Where(e => e.Name.LocalName is "TargetFramework" or "TargetFrameworks")
                .SelectMany(e => e.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return new List<string>();
        }
    }

    /// <summary>
    /// How well a built output's target framework folder suits a project that compiles
    /// against <paramref name="frameworks"/>. Higher is better; <c>-1</c> means the output
    /// targets a platform the referencing project does not, so it cannot be consumed at all.
    /// </summary>
    /// <remarks>
    /// A deliberately small subset of NuGet's compatibility rules, covering what actually
    /// separates the outputs sitting side by side in one <c>bin</c> tree: an exact moniker,
    /// a platform-neutral build (usable by anything on the same base framework), the same
    /// platform at a different platform version, and a foreign platform. Anything this
    /// cannot identify scores 0 and is left to the timestamp, which is the behavior a
    /// single-target project has always had.
    /// </remarks>
    private static int ScoreTargetFramework(string filePath, List<string> frameworks)
    {
        if (frameworks.Count == 0 || FindTargetFrameworkFolder(filePath) is not string candidate)
        {
            return 0;
        }
        if (frameworks.Contains(candidate, StringComparer.OrdinalIgnoreCase))
        {
            return 3;
        }

        (string candidateBase, string candidatePlatform) = SplitMoniker(candidate);
        bool baseMatches = false;
        foreach (string framework in frameworks)
        {
            (string frameworkBase, string frameworkPlatform) = SplitMoniker(framework);
            if (!string.Equals(candidateBase, frameworkBase, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            baseMatches = true;
            if (candidatePlatform.Length == 0)
            {
                return 2;
            }
            if (string.Equals(candidatePlatform, frameworkPlatform, StringComparison.OrdinalIgnoreCase))
            {
                return 1;
            }
        }
        // A platform-specific output the referencing project cannot compile against: a
        // net8.0 app referencing a library's net8.0-windows build would be told that
        // every Windows-only type on it exists.
        return candidatePlatform.Length > 0 && baseMatches ? -1 : 0;
    }

    /// <summary>
    /// The innermost directory of a path that names a target framework, or null when none
    /// does. MSBuild writes each target framework to its own
    /// <c>bin\&lt;configuration&gt;\&lt;tfm&gt;</c> folder.
    /// </summary>
    private static string? FindTargetFrameworkFolder(string filePath)
    {
        for (DirectoryInfo? dir = Directory.GetParent(filePath); dir is not null; dir = dir.Parent)
        {
            if (TargetFrameworkFolder.IsMatch(dir.Name))
            {
                return dir.Name;
            }
        }
        return null;
    }

    /// <summary>
    /// Splits a target framework moniker into its base framework and platform name,
    /// discarding the platform version: <c>net8.0-windows10.0.19041.0</c> becomes
    /// <c>("net8.0", "windows")</c>, <c>net8.0</c> becomes <c>("net8.0", "")</c>.
    /// </summary>
    private static (string Base, string Platform) SplitMoniker(string moniker)
    {
        int dash = moniker.IndexOf('-');
        if (dash < 0)
        {
            return (moniker, string.Empty);
        }
        string platform = moniker[(dash + 1)..];
        int digit = platform.AsSpan().IndexOfAnyInRange('0', '9');
        return (moniker[..dash], digit < 0 ? platform : platform[..digit]);
    }

    private static readonly Regex TargetFrameworkFolder = TargetFrameworkFolderRegex();

    [GeneratedRegex(@"^net(standard|coreapp)?\d", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TargetFrameworkFolderRegex();

    /// <summary>
    /// Recursively enumerates files without descending through a reparse point (a junction
    /// or symbolic link).
    /// </summary>
    /// <remarks>
    /// Callers already refuse to start a scan at a directory reached by crossing a reparse
    /// point, but that only guards the entry. <c>SearchOption.AllDirectories</c> follows a
    /// junction found part-way down, so a repository that commits one inside <c>bin</c> or
    /// <c>obj</c> still redirects the walk onto whatever it points at — a network share
    /// turns a local, read-only query into an outbound SMB authentication attempt against a
    /// host the repository chose. The options below otherwise match
    /// <c>SearchOption.AllDirectories</c> exactly, so hidden and system files are still
    /// enumerated.
    /// </remarks>
    private static string[] GetFilesNoReparse(string directory, string pattern)
    {
        return Directory.GetFiles(directory, pattern, new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MatchType = MatchType.Win32,
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint,
        });
    }

    /// <summary>
    /// Whether a path named by project metadata may be touched. <c>project.assets.json</c>,
    /// <c>packages.config</c>, and project files all live in the repository, so cloning a
    /// repository is enough to choose these values. A UNC path among them turns a local,
    /// read-only query into an outbound SMB authentication attempt against a host the
    /// repository picked, so network paths are skipped rather than probed.
    /// </summary>
    /// <remarks>
    /// A value that lands inside <paramref name="root"/> is repo-controlled twice over: the
    /// repository names it *and* supplies the directories it passes through, so a junction
    /// committed along the way redirects the probe onto a share without the value ever
    /// looking network-shaped. Such a value must be reachable without crossing a reparse
    /// point. A value outside <paramref name="root"/> — most often a NuGet cache on another
    /// volume — was configured by the user rather than named by the repository, so it may
    /// legitimately be reached through a junction and containment is not required. It still
    /// may not be redirected off the machine: a link resolving to a share reaches the same
    /// host a network-shaped value would, and the lexical check cannot see it.
    /// </remarks>
    private static bool IsProbeablePath(string? path, string root)
    {
        if (string.IsNullOrWhiteSpace(path) || PathSafety.RedirectsToNetwork(path))
        {
            return false;
        }
        // Validate redirects before containment normalization, which can expand
        // short names and therefore touch the filesystem on Windows.
        return !PathSafety.IsUnder(path, root) || !PathSafety.CrossesReparsePoint(path, root);
    }

    /// <summary>
    /// Resolves a relative path named by project metadata against <paramref name="root"/>,
    /// rejecting rooted values and anything that climbs out of the root. A rooted asset
    /// name silently wins over the root it is combined with, which is how a package-relative
    /// value reaches an arbitrary location on disk. The root itself is the caller's
    /// responsibility: a NuGet cache configured outside the repository may legitimately
    /// be a network share.
    /// </summary>
    private static bool TryResolveUnderRoot(string root, string relative, out string resolved)
    {
        resolved = string.Empty;
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
        {
            return false;
        }
        try
        {
            return ApiCachePaths.TryCombineContained(root, new[] { relative }, out resolved);
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException)
        {
            resolved = string.Empty;
            return false;
        }
    }

    /// <summary>
    /// Whether a <c>&lt;ProjectReference&gt;</c> is gated by an MSBuild <c>Condition</c> — on
    /// the element itself or any ancestor (<c>&lt;ItemGroup&gt;</c>, <c>&lt;When&gt;</c>,
    /// <c>&lt;Choose&gt;</c>, <c>&lt;Target&gt;</c>). Such a reference is active only for some
    /// configurations, which cannot be judged without the MSBuild engine.
    /// </summary>
    private static bool HasBuildCondition(XElement element) =>
        element.AncestorsAndSelf().Any(e => e.Attribute("Condition") is not null);

    private static readonly string[] ImportedPackageRefFiles =
        ["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"];

    /// <summary>
    /// Whether a project declares at least one <c>&lt;PackageReference Include=…&gt;</c>, either
    /// directly or through a shared <c>Directory.Build.props</c>/<c>Directory.Build.targets</c>
    /// or central <c>Directory.Packages.props</c> imported from an ancestor directory. A
    /// non-XML or unreadable project file (an Electron app's <c>winapp.yaml</c>) declares none,
    /// so it is never mistaken for an unrestored NuGet project.
    /// </summary>
    private static bool ProjectDeclaresPackageReferences(string projectFile)
    {
        if (FileDeclaresPackageReference(projectFile))
        {
            return true;
        }
        // Evaluating imports needs the MSBuild engine, so scan the well-known shared files up
        // the tree instead — enough to catch the common shapes (Directory.Build.props, CPM).
        try
        {
            for (DirectoryInfo? dir = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(projectFile))!);
                 dir is not null;
                 dir = dir.Parent)
            {
                // Do not follow a junction up the tree onto another host.
                if (dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    break;
                }
                foreach (string name in ImportedPackageRefFiles)
                {
                    string candidate = Path.Combine(dir.FullName, name);
                    if (File.Exists(candidate) && FileDeclaresPackageReference(candidate))
                    {
                        return true;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or System.Security.SecurityException)
        {
        }
        return false;
    }

    private static bool FileDeclaresPackageReference(string file)
    {
        try
        {
            return XDocument.Load(file)
                .Descendants()
                .Any(e => (e.Name.LocalName == "PackageReference" || e.Name.LocalName == "PackageVersion")
                    && e.Attribute("Include") is not null);
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// True when any path segment the repo-controlled metadata names <em>below</em>
    /// <paramref name="packageFolder"/> — down to and including <paramref name="dir"/> — is a
    /// reparse point. The package folder itself is excluded, so a developer who relocated the
    /// global NuGet cache with a junction keeps working, while a junction planted on an
    /// id/version segment (which would redirect the probe onto another host) is rejected.
    /// </summary>
    private static bool RepoNamedSegmentIsRedirected(string packageFolder, string dir)
    {
        try
        {
            string full = Path.GetFullPath(dir);
            string root = Path.GetFullPath(packageFolder);
            if (!PathSafety.IsUnder(full, root)
                || string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            // Start the reparse walk at the first segment below the package folder, so the
            // package folder itself is never the flagged node.
            string relative = full[root.Length..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string firstSegment = relative.Split(
                new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                StringSplitOptions.RemoveEmptyEntries)[0];
            return PathSafety.CrossesReparsePoint(full, Path.Combine(root, firstSegment));
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException)
        {
            return true;
        }
    }
}

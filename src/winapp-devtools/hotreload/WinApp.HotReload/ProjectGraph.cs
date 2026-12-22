// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using Microsoft.CodeAnalysis;

namespace WinApp.HotReload;

/// <summary>
/// The app project as its build compiled it, read from what winapp's capture targets wrote (see
/// <c>HotReloadCapture</c> in the CLI): the compiler arguments, the build's settings, the referenced projects (each
/// with its own compiler arguments and sources as built) and, after a project file save, its references again.
/// </summary>
internal sealed class ProjectGraph
{
    /// <summary>The build settings that change how the app compiles; a project file edit that changes one restarts.</summary>
    public const string SettingsFile = "settings.txt";

    private readonly string _capture;

    public ProjectGraph(string projectFile, string captureDirectory)
    {
        ProjectFile = Path.GetFullPath(projectFile);
        ProjectDirectory = Path.GetDirectoryName(ProjectFile)!;
        _capture = captureDirectory;
        Libraries = ReadLines("projects.txt").Where(p => !string.Equals(p, ProjectFile, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var projects = Path.Combine(_capture, "projects");
        LibraryBuilds = Directory.Exists(projects)
            ? [.. Directory.EnumerateDirectories(projects).Where(d => File.Exists(Path.Combine(d, "project.txt")) && File.Exists(Path.Combine(d, "csc.rsp")))
                .Select(d => new LibraryBuild(File.ReadAllText(Path.Combine(d, "project.txt")).Trim(), d))]
            : [];
        Generators = [.. LibraryBuilds.Select(b => Path.Combine(b.Capture, "generators.txt")).Prepend(Path.Combine(_capture, "generators.txt"))
            .Where(File.Exists).SelectMany(File.ReadAllLines).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];
        _packages = PackageReferences(ProjectFile) ?? [];
    }

    /// <summary>The project file's package references when the app started ("Name Version").</summary>
    private readonly HashSet<string> _packages;

    /// <summary>
    /// The packages the project file adds, removes or changes since the app started, or null. A package can bring
    /// what a running app can't load (native code, XAML resources, build targets), so it waits for a rebuild; read from
    /// the file as saved, without a restore.
    /// </summary>
    public string? PackageChange()
    {
        if (PackageReferences(ProjectFile) is not { } now)
        {
            // Not readable yet (a save still being written): the next save looks again.
            return null;
        }
        var changed = now.Except(_packages).Concat(_packages.Except(now)).Select(p => p.Split(' ')[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return changed.Count == 0 ? null : string.Join(", ", changed);
    }

    private static HashSet<string>? PackageReferences(string projectFile)
    {
        try
        {
            return [.. System.Xml.Linq.XDocument.Load(projectFile).Descendants().Where(e => e.Name.LocalName == "PackageReference")
                .Select(e => $"{(string?)e.Attribute("Include") ?? (string?)e.Attribute("Update")} {(string?)e.Attribute("Version") ?? e.Elements().FirstOrDefault(v => v.Name.LocalName == "Version")?.Value}")];
        }
        catch (Exception ex) when (ex is IOException or System.Xml.XmlException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A referenced project as one build of it compiled it (a multi-targeted project has one per target framework).</summary>
    internal sealed record LibraryBuild(string ProjectFile, string Capture)
    {
        public string ProjectDirectory => Path.GetDirectoryName(ProjectFile)!;
        public string[] CompilerArguments() => ArgumentsFrom(Path.Combine(Capture, "csc.rsp"));
    }

    /// <summary>The recorded builds of the referenced projects.</summary>
    public IReadOnlyList<LibraryBuild> LibraryBuilds { get; }

    public string ProjectFile { get; }
    public string ProjectDirectory { get; }
    public string CompilerArgumentsFile => Path.Combine(_capture, "csc.rsp");
    public string SourcesAsBuilt => Path.Combine(_capture, "src");

    /// <summary>The XAML compiler's inputs as the build used them (an editor's design-time build rewrites obj's).</summary>
    public string XamlInputsAsBuilt => Path.Combine(_capture, "xaml-input.json");

    /// <summary>The ID of the build whose XAML hot reload state the running app has (XamlCompileHistory\build.txt).</summary>
    public string XamlBuildAsBuilt => Path.Combine(_capture, "xaml-build.txt");

    /// <summary>The copy of a source the build compiled (the app's or a library's), or null for other files.</summary>
    public string? AsBuiltCopy(string path) => LibraryOf(path) is { } library
        ? LibraryBuilds.FirstOrDefault(b => string.Equals(b.ProjectFile, library, StringComparison.OrdinalIgnoreCase)) is { } build
            ? Path.Combine(build.Capture, "src", Path.GetRelativePath(build.ProjectDirectory, path)) : null
        : IsUnder(path, ProjectDirectory) ? Path.Combine(SourcesAsBuilt, Path.GetRelativePath(ProjectDirectory, path)) : null;

    /// <summary>What the app's build recorded for a class library (its compiler arguments, its XAML compiler inputs), or null.</summary>
    public string? LibraryCapture(string library) =>
        LibraryBuilds.FirstOrDefault(b => string.Equals(b.ProjectFile, library, StringComparison.OrdinalIgnoreCase))?.Capture;

    /// <summary>Project files of the class libraries the app references, directly or not.</summary>
    public IReadOnlyList<string> Libraries { get; }

    /// <summary>The folders to watch: the app's and each library's.</summary>
    public IEnumerable<string> Roots => Libraries.Concat(Generators).Select(Path.GetDirectoryName).OfType<string>().Prepend(ProjectDirectory).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>Projects that build a source generator or analyzer the app or a library compiles with.</summary>
    public IReadOnlyList<string> Generators { get; }

    /// <summary>The generator project a file belongs to (its folder is the deepest project folder holding the file), or null.</summary>
    public string? GeneratorOf(string path) => Generators.Where(g => IsUnder(path, Path.GetDirectoryName(g)!)).MaxBy(g => g.Length) is { } generator &&
        Path.GetDirectoryName(generator)!.Length > (LibraryOf(path) is { } library ? Path.GetDirectoryName(library)!.Length : IsUnder(path, ProjectDirectory) ? ProjectDirectory.Length : 0)
        ? generator : null;

    /// <summary>The library project a file belongs to (the deepest project folder holding it), or null for the app's own files.</summary>
    public string? LibraryOf(string path) => Libraries
        .Where(library => IsUnder(path, Path.GetDirectoryName(library)!))
        .Where(library => !IsUnder(path, ProjectDirectory) || Path.GetDirectoryName(library)!.Length > ProjectDirectory.Length)
        .MaxBy(library => library.Length);

    /// <summary>An optimized build (-c Release): the runtime refuses updates to it.</summary>
    public bool IsOptimized => CompilerArguments().Any(a => a is "/optimize+" or "-optimize+" or "/optimize" or "-optimize" or "/o+" or "-o+");

    /// <summary>The arguments of the compile that produced the running app.</summary>
    public string[] CompilerArguments() => ArgumentsFrom(CompilerArgumentsFile);

    private static string[] ArgumentsFrom(string file)
    {
        var lines = File.ReadAllLines(file);
        var start = Array.FindLastIndex(lines, line => line == "/noconfig");
        return start > 0 ? lines[start..] : lines;
    }

    /// <summary>A project (the app's by default) as a Roslyn project, from compiler arguments.</summary>
    public ProjectInfo CreateProjectInfo(Workspace workspace, IEnumerable<string> arguments, string? projectFile = null)
    {
        projectFile ??= ProjectFile;
        var directory = Path.GetDirectoryName(projectFile)!;
        var info = CommandLineProject.CreateProjectInfo(Path.GetFileNameWithoutExtension(projectFile), LanguageNames.CSharp,
            arguments.Where(a => !IsExcludedAnalyzer(a)), directory, workspace);
        var output = Path.GetFullPath(Path.Combine(directory, info.OutputFilePath!));
        return info.WithFilePath(projectFile)
            .WithDocuments(info.Documents.DistinctBy(d => d.FilePath, StringComparer.OrdinalIgnoreCase))
            .WithCompilationOutputInfo(info.CompilationOutputInfo.WithAssemblyPath(output));
    }

    // The CsWinRT AOT generator names its helper classes by discovery order, so adding a type renames them (a rude
    // edit). They only matter for trimmed or AOT marshalling; a Debug app falls back to reflection.
    private static bool IsExcludedAnalyzer(string argument) =>
        argument.StartsWith("/analyzer:", StringComparison.Ordinal) && argument.Contains("WinRT.SourceGenerator", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// After the project file is saved: restore, then ask MSBuild for the references again, with the arguments of the
    /// build that produced the app (build.args). Returns the compiler arguments with the new references, the
    /// assemblies the app needs next to it, or why the save can't apply.
    /// </summary>
    public async Task<(string[]? Arguments, IReadOnlyList<(string Source, string SubDirectory)> CopyLocal, string? Restart, string? Error)> RefreshAsync(
        CancellationToken cancellationToken)
    {
        var before = ReadLines(SettingsFile);
        File.Delete(Path.Combine(_capture, SettingsFile));
        // Projects the app references are only built when one has no assembly yet (a new project): building one the
        // session changed would replace the XAML hot reload state the running app was built with.
        var (exitCode, output) = await DotnetAsync([.. ReadLines("build.args"), "-t:WinAppHotReloadReferences", "-p:BuildProjectReferences=false"], cancellationToken).ConfigureAwait(false);
        if (exitCode == 0 && References().Any(r => !File.Exists(r)))
        {
            (exitCode, output) = await DotnetAsync([.. ReadLines("build.args"), "-t:WinAppHotReloadReferences"], cancellationToken).ConfigureAwait(false);
        }
        if (exitCode != 0)
        {
            File.WriteAllLines(Path.Combine(_capture, SettingsFile), before);
            // MSB3027 names who holds a file ("locked by: ".NET Host (5548)""): this helper, when the change rebuilds a
            // source generator or analyzer it loaded. A restart stops the helper, and the rebuild can copy it.
            return output.Contains($" ({Environment.ProcessId})\"", StringComparison.Ordinal)
                ? (null, [], $"{Path.GetFileName(ProjectFile)}: the change rebuilds a source generator or analyzer that hot reload has loaded; it takes effect when the app is rebuilt", null)
                : (null, [], null, MSBuildError(output));
        }
        var after = ReadLines(SettingsFile);
        if (after.Except(before).FirstOrDefault() is { } setting)
        {
            File.WriteAllLines(Path.Combine(_capture, SettingsFile), before);
            return (null, [], $"{Path.GetFileName(ProjectFile)}: a build setting changed ({setting.Split('=')[0]}); it takes effect when the app is rebuilt", null);
        }
        var lines = ReadLines("references.txt");
        var arguments = CompilerArguments().Where(a => !a.StartsWith("/reference:", StringComparison.Ordinal) && !a.StartsWith("/analyzer:", StringComparison.Ordinal))
            .Concat(lines.Where(l => l.StartsWith("/reference:", StringComparison.Ordinal) || l.StartsWith("/analyzer:", StringComparison.Ordinal))
                .Select(l => l[..(l.IndexOf(':') + 1)] + "\"" + l[(l.IndexOf(':') + 1)..] + "\""))
            .ToArray();
        var copyLocal = lines.Where(l => l.StartsWith("/copylocal:", StringComparison.Ordinal))
            .Select(l => l["/copylocal:".Length..].Split('|') is [var source, var sub] ? (source, sub) : (l["/copylocal:".Length..], ""))
            .ToList();
        return (arguments, copyLocal, null, null);
    }

    private string MSBuildError(string output)
    {
        var log = output.Split('\n').Where(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)).Select(l => l.Trim()).Distinct().Take(3);
        return $"{Path.GetFileName(ProjectFile)}: restoring and reading the project failed: {string.Join(" ", log)}";
    }

    private async Task<(int ExitCode, string Output)> DotnetAsync(IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { WorkingDirectory = ProjectDirectory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments.Append("-nologo"))
        {
            start.ArgumentList.Add(argument);
        }
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return (process.ExitCode, await output.ConfigureAwait(false) + await errors.ConfigureAwait(false));
    }

    /// <summary>The assemblies the project references, as its last restore resolved them (after a project file save).</summary>
    public IReadOnlyList<string> References() =>
        [.. ReadLines("references.txt").Where(l => l.StartsWith("/reference:", StringComparison.Ordinal)).Select(l => l["/reference:".Length..])];

    private List<string> ReadLines(string name)
    {
        var path = Path.Combine(_capture, name);
        return File.Exists(path) ? [.. File.ReadAllLines(path).Where(l => l.Length > 0)] : [];
    }

    public static bool IsUnder(string path, string directory) =>
        Path.GetRelativePath(directory, path) is var relative && relative != "." && !relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
}

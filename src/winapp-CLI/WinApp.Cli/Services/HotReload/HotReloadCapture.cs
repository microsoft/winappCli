// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using WinApp.Cli.Helpers;

namespace WinApp.Cli.Services.HotReload;

/// <summary>
/// What 'winapp run --watch' adds to a WinUI XAML app's build so its hot reload helper (engine B) can compile exactly
/// what the build compiled: MSBuild targets that record the compiler arguments and the sources as compiled of the app
/// and of each project it references, and the list of those projects, in a folder that lives as long as the watch.
/// </summary>
internal sealed class HotReloadCapture : IDisposable
{
    // CoreCompile is forced (a missing input) so every build reports the compiler arguments of the app and of each
    // project it builds. A project's compile is deterministic: the same sources give the same assembly.
    internal const string Targets = """
        <Project>
          <PropertyGroup Condition="'$(WinAppHotReloadProject)' != ''">
            <ProvideCommandLineArgs>true</ProvideCommandLineArgs>
          </PropertyGroup>
          <!-- Where a referenced project (a class library) records its build: one folder per project and target framework. -->
          <PropertyGroup Condition="'$(WinAppHotReloadProject)' != '' and '$(WinAppHotReloadProject)' != '$(MSBuildProjectFullPath)'">
            <WinAppHotReloadLibraryOut>$(WinAppHotReloadOut)\projects\$(MSBuildProjectName)-$(TargetFramework)-$([MSBuild]::StableStringHash('$(MSBuildProjectFullPath)').ToString('X8'))</WinAppHotReloadLibraryOut>
          </PropertyGroup>
          <ItemGroup Condition="'$(WinAppHotReloadProject)' != ''">
            <CustomAdditionalCompileInputs Include="$(MSBuildThisFileDirectory)force-compile.missing" />
          </ItemGroup>
          <Target Name="WinAppHotReloadSettings">
            <WriteLinesToFile File="$(WinAppHotReloadOut)\settings.txt" Overwrite="true" Lines="DefineConstants=$(DefineConstants.Replace(';', ','));LangVersion=$(LangVersion);Nullable=$(Nullable);AllowUnsafeBlocks=$(AllowUnsafeBlocks);Optimize=$(Optimize);TargetFramework=$(TargetFramework);AssemblyName=$(AssemblyName);RootNamespace=$(RootNamespace);OutputType=$(OutputType);WindowsPackageType=$(WindowsPackageType)" />
          </Target>
          <Target Name="WinAppHotReloadCapture" AfterTargets="CoreCompile" DependsOnTargets="WinAppHotReloadSettings" Condition="'$(WinAppHotReloadProject)' == '$(MSBuildProjectFullPath)'">
            <WriteLinesToFile File="$(WinAppHotReloadOut)\csc.rsp" Lines="@(CscCommandLineArgs)" Overwrite="true" />
            <WriteLinesToFile File="$(WinAppHotReloadOut)\projects.txt" Lines="@(ReferencePath->WithMetadataValue('ReferenceSourceTarget','ProjectReference')->'%(MSBuildSourceProjectFile)')" Overwrite="true" />
            <!-- Source generators and analyzers built from a project: their saves restart, since the compile must run them again. -->
            <WriteLinesToFile File="$(WinAppHotReloadOut)\generators.txt" Lines="@(ProjectReference->WithMetadataValue('OutputItemType','Analyzer')->'%(FullPath)')" Overwrite="true" />
            <!-- The sources as compiled, so a save made while the app starts is compared with what runs. The XAML compiler's generated files (full paths in obj) too: an editor's design-time build empties them there. -->
            <ItemGroup>
              <_WinAppHotReloadSource Include="@(Compile->'%(FullPath)')" Relative="$([MSBuild]::MakeRelative('$(MSBuildProjectDirectory)\', '%(Compile.FullPath)'))" />
              <_WinAppHotReloadSource Remove="@(_WinAppHotReloadSource)" Condition="$([System.IO.Path]::IsPathRooted('%(Relative)')) or $([System.String]::Copy('%(Relative)').StartsWith('..'))" />
            </ItemGroup>
            <Copy SourceFiles="@(_WinAppHotReloadSource)" DestinationFiles="@(_WinAppHotReloadSource->'$(WinAppHotReloadOut)\src\%(Relative)')" SkipUnchangedFiles="true" />
          </Target>
          <!-- A referenced project: its compiler arguments and sources. -->
          <Target Name="WinAppHotReloadLibrary" AfterTargets="CoreCompile" Condition="'$(WinAppHotReloadLibraryOut)' != '' and '@(CscCommandLineArgs)' != ''">
            <WriteLinesToFile File="$(WinAppHotReloadLibraryOut)\project.txt" Lines="$(MSBuildProjectFullPath)" Overwrite="true" />
            <WriteLinesToFile File="$(WinAppHotReloadLibraryOut)\csc.rsp" Lines="@(CscCommandLineArgs)" Overwrite="true" />
            <WriteLinesToFile File="$(WinAppHotReloadLibraryOut)\generators.txt" Lines="@(ProjectReference->WithMetadataValue('OutputItemType','Analyzer')->'%(FullPath)')" Overwrite="true" />
            <ItemGroup>
              <_WinAppHotReloadLibrarySource Include="@(Compile->'%(FullPath)')" Relative="$([MSBuild]::MakeRelative('$(MSBuildProjectDirectory)\', '%(Compile.FullPath)'))" />
              <_WinAppHotReloadLibrarySource Remove="@(_WinAppHotReloadLibrarySource)" Condition="$([System.IO.Path]::IsPathRooted('%(Relative)')) or $([System.String]::Copy('%(Relative)').StartsWith('..'))" />
            </ItemGroup>
            <Copy SourceFiles="@(_WinAppHotReloadLibrarySource)" DestinationFiles="@(_WinAppHotReloadLibrarySource->'$(WinAppHotReloadLibraryOut)\src\%(Relative)')" SkipUnchangedFiles="true" />
          </Target>
          <!-- The XAML compiler's inputs, right after the pass that wrote them: an editor's design-time build (VS Code,
               Visual Studio) rewrites obj's input.json for IntelliSense at any time. Only a real pass 2's are kept.
               The app's go in the watch's folder, a class library's in its record folder. -->
          <PropertyGroup Condition="'$(WinAppHotReloadProject)' != ''">
            <_WinAppHotReloadXamlOut Condition="'$(WinAppHotReloadProject)' == '$(MSBuildProjectFullPath)'">$(WinAppHotReloadOut)</_WinAppHotReloadXamlOut>
            <_WinAppHotReloadXamlOut Condition="'$(WinAppHotReloadLibraryOut)' != ''">$(WinAppHotReloadLibraryOut)</_WinAppHotReloadXamlOut>
          </PropertyGroup>
          <Target Name="WinAppHotReloadXamlInputs" AfterTargets="MarkupCompilePass2"
                  Condition="'$(_WinAppHotReloadXamlOut)' != '' and '$(XamlGeneratedOutputPath)' != '' and Exists('$(XamlGeneratedOutputPath)input.json') and $([System.IO.File]::ReadAllText('$(XamlGeneratedOutputPath)input.json').Contains('RealBuildPass2'))">
            <Copy SourceFiles="$(XamlGeneratedOutputPath)input.json" DestinationFiles="$(_WinAppHotReloadXamlOut)\xaml-input.json" />
            <!-- Which build's hot reload state the app runs with: another build that replaces it starts a new session. -->
            <Delete Files="$(_WinAppHotReloadXamlOut)\xaml-build.txt" />
            <Copy SourceFiles="$(XamlGeneratedOutputPath)XamlCompileHistory\build.txt" DestinationFiles="$(_WinAppHotReloadXamlOut)\xaml-build.txt" Condition="Exists('$(XamlGeneratedOutputPath)XamlCompileHistory\build.txt')" />
          </Target>
          <!-- The XAML as compiled, like the sources: a XAML save made after the compiler read it is handled once the app starts. -->
          <Target Name="WinAppHotReloadXamlSources" AfterTargets="MarkupCompilePass2" Condition="'$(_WinAppHotReloadXamlOut)' != ''">
            <ItemGroup>
              <_WinAppHotReloadXaml Include="@(Page);@(ApplicationDefinition)" Condition="!$([System.IO.Path]::IsPathRooted('%(Identity)')) and !$([System.String]::Copy('%(Identity)').StartsWith('..'))" />
            </ItemGroup>
            <Copy SourceFiles="@(_WinAppHotReloadXaml)" DestinationFiles="@(_WinAppHotReloadXaml->'$(_WinAppHotReloadXamlOut)\src\%(Identity)')" SkipUnchangedFiles="true" />
          </Target>
          <Target Name="WinAppHotReloadReferences" DependsOnTargets="ResolveReferences;FindReferenceAssembliesForReferences;WinAppHotReloadSettings">
            <WriteLinesToFile File="$(WinAppHotReloadOut)\references.txt" Overwrite="true" Lines="@(ReferencePathWithRefAssemblies->'/reference:%(FullPath)');@(Analyzer->'/analyzer:%(FullPath)');@(ReferenceCopyLocalPaths->'/copylocal:%(FullPath)|%(DestinationSubDirectory)')" />
          </Target>
        </Project>
        """;

    private const string HelperFileName = "WinApp.HotReload.dll";

    private HotReloadCapture(FileInfo project, string directory)
    {
        Project = project;
        Directory = directory;
    }

    public FileInfo Project { get; }

    /// <summary>The watch's folder: the targets, what the build records, and the helper's copy of the app's assembly.</summary>
    public string Directory { get; }

    private string TargetsPath => Path.Combine(Directory, "winapp-hotreload.targets");

    /// <summary>Whether the last build recorded the app's compiler arguments.</summary>
    public bool Captured => File.Exists(Path.Combine(Directory, "csc.rsp"));

    private static readonly string[] RecordedProjectLists = ["projects.txt", "generators.txt"];

    /// <summary>
    /// The folders whose saves count while no app runs (it crashed, or its rebuild failed): the app's, and those of the
    /// projects it references or builds a source generator from, as its last build recorded them.
    /// </summary>
    public IReadOnlyList<string> SourceFolders() =>
    [
        .. RecordedProjectLists.Select(name => Path.Combine(Directory, name)).Where(File.Exists)
            .SelectMany(File.ReadAllLines).Where(line => line.Length > 0).Select(Path.GetDirectoryName).OfType<string>()
            .Prepend(Project.DirectoryName!).Distinct(StringComparer.OrdinalIgnoreCase).Where(System.IO.Directory.Exists),
    ];

    private static readonly string[] SharedBuildFiles = ["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"];

    /// <summary>
    /// WinUI's incremental build keeps XamlTypeInfo.g.cs after a package or project reference is added (tracker #33),
    /// so the rebuilt app would miss the new library's XAML types and crash when it first loads one. A XamlTypeInfo.g.cs
    /// older than the project's build files is deleted before the rebuild, which writes it again.
    /// </summary>
    internal static void ForgetStaleXamlTypeInfo(FileInfo project)
    {
        var obj = Path.Combine(project.DirectoryName!, "obj");
        if (!System.IO.Directory.Exists(obj))
        {
            return;
        }
        var buildFiles = new List<string> { project.FullName };
        for (var folder = project.Directory; folder is not null; folder = folder.Parent)
        {
            buildFiles.AddRange(SharedBuildFiles.Select(name => Path.Combine(folder.FullName, name)));
        }
        var changed = buildFiles.Where(File.Exists).Select(File.GetLastWriteTimeUtc).DefaultIfEmpty(DateTime.MinValue).Max();
        foreach (var typeInfo in System.IO.Directory.EnumerateFiles(obj, "XamlTypeInfo.g.cs", SearchOption.AllDirectories)
            .Where(file => File.GetLastWriteTimeUtc(file) < changed))
        {
            try
            {
                File.Delete(typeInfo);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The rebuild keeps it; the app then misses only the new library's XAML types.
            }
        }
    }

    /// <summary>
    /// The build properties that import the targets for the app project, and turn on the XAML compiler's hot reload
    /// code (a WinUI without it ignores the property; with it, the code each save compiles fits the running app).
    /// </summary>
    public IReadOnlyList<string> BuildProperties =>
    [
        $"CustomAfterMicrosoftCommonTargets={Commands.RunCommand.Handler.EscapeMSBuildProperty(TargetsPath)}",
        $"WinAppHotReloadProject={Commands.RunCommand.Handler.EscapeMSBuildProperty(Project.FullName)}",
        $"WinAppHotReloadOut={Commands.RunCommand.Handler.EscapeMSBuildProperty(Directory)}",
        "EnableXamlUpdatableCodegen=true",
    ];

    public static HotReloadCapture Create(FileInfo project)
    {
        var root = Path.Combine(Path.GetTempPath(), "winapp-hotreload");
        RemoveStale(root);
        // Named after this process, so a later watch can tell when the session that owns it is gone.
        var directory = Path.Combine(root, $"{Environment.ProcessId}-{Guid.NewGuid():N}");
        System.IO.Directory.CreateDirectory(directory);
        var capture = new HotReloadCapture(project, directory);
        File.WriteAllText(capture.TargetsPath, Targets);
        // An old timestamp keeps the import from making the rest of the build (the XAML compiler) out of date.
        File.SetLastWriteTimeUtc(capture.TargetsPath, new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        return capture;
    }

    /// <summary>Whether the project folder has XAML files: only then can the build report XAML items, and engine B run.</summary>
    public static bool MayHaveXaml(FileInfo project) =>
        project.Directory is { } directory && System.IO.Directory.EnumerateFiles(directory.FullName, "*.xaml", SearchOption.AllDirectories)
            .Any(file => !Path.GetRelativePath(directory.FullName, file).Split(Path.DirectorySeparatorChar)
                .Any(part => part.Equals("bin", StringComparison.OrdinalIgnoreCase) || part.Equals("obj", StringComparison.OrdinalIgnoreCase)));

    /// <summary>The arguments of the build that produced the running app, for the helper to restore and read references with.</summary>
    public void WriteBuildArguments(string buildArguments) =>
        File.WriteAllLines(Path.Combine(Directory, "build.args"), WindowsCommandLine.SplitArguments(buildArguments));

    /// <summary>A pipe and token for one app launch, and the environment that lets the app take .NET updates on it.</summary>
    public static (string Pipe, string Token, IReadOnlyDictionary<string, string> Environment) NewSession()
    {
        var pipe = "winapp-hotreload-" + Guid.NewGuid().ToString("N");
        var token = Guid.NewGuid().ToString("N");
        return (pipe, token, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["DOTNET_MODIFIABLE_ASSEMBLIES"] = "debug",
            ["WINAPP_HOT_RELOAD_PIPE"] = pipe,
            ["WINAPP_HOT_RELOAD_TOKEN"] = token,
        });
    }

    public static string HelperPath(string cliDirectory) => Path.Combine(cliDirectory, HelperFileName);

    /// <summary>Why the helper can't start from winapp's folder, or null.</summary>
    public static string? HelperProblem(string cliDirectory)
    {
        if (!File.Exists(HelperPath(cliDirectory)))
        {
            return $"--watch could not find its hot reload helper ({HelperPath(cliDirectory)}). Reinstall winapp.";
        }
        // The helper runs on the newest .NET runtime installed; framework files next to it would replace that runtime's.
        return File.Exists(Path.Combine(cliDirectory, "System.Runtime.dll"))
            ? $"--watch can't start its hot reload helper from {cliDirectory}: that folder has its own .NET framework files (System.Runtime.dll). Run winapp from its published single-file layout."
            : null;
    }

    /// <summary>Deletes the folders of watches whose winapp process is gone (killed before it could delete its own).</summary>
    internal static void RemoveStale(string root)
    {
        var running = System.Diagnostics.Process.GetProcesses().Select(p => p.Id).ToHashSet();
        foreach (var stale in System.IO.Directory.Exists(root) ? System.IO.Directory.EnumerateDirectories(root, "*-*") : [])
        {
            if (int.TryParse(Path.GetFileName(stale).Split('-')[0], out var pid) && !running.Contains(pid))
            {
                Delete(stale);
            }
        }
    }

    public void Dispose() => Delete(Directory);

    private static void Delete(string directory)
    {
        try
        {
            System.IO.Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A temp folder left behind is harmless.
        }
    }
}

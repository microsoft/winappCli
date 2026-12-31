// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using WinApp.Cli.ConsoleTasks;
using WinApp.Cli.Models;
using WinApp.Cli.Services;

namespace WinApp.Cli.Tests;

/// <summary>
/// Which Windows App Runtime dependency a folder gets when it is packaged without a project (issue #1607).
/// The current directory holds an unrelated project that uses Windows App SDK 1.7.
/// </summary>
[TestClass]
public partial class MsixServiceFolderRuntimeDependencyTests : BaseCommandTests
{
    private const string SdkPackage = BuildToolsService.WINAPP_SDK_PACKAGE;

    private readonly List<string> _packedManifests = [];
    private readonly Dictionary<string, DotNetPackageListJson> _projectPackages = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _listedProjects = [];
    private MsixService _msixService = null!;
    private DirectoryInfo _manifestDirectory = null!;

    [GeneratedRegex("/d \"(?:\\\\\\\\\\?\\\\)?(?<path>[^\"]+)\"")]
    private static partial Regex StagingFolderRegex();

    protected override IServiceCollection ConfigureServices(IServiceCollection services) => services
        .AddSingleton<INugetService, FakeNugetService>()
        .AddSingleton<IDotNetService>(new FakeDotNetService { PackageListHandler = ListPackages })
        .AddSingleton<IBuildToolsService>(new FakeBuildToolsService
        {
            Handler = (tool, arguments) =>
            {
                if (tool.ExecutableName.Contains("makeappx", StringComparison.OrdinalIgnoreCase)
                    && arguments.StartsWith("pack ", StringComparison.OrdinalIgnoreCase)
                    && StagingFolderRegex().Match(arguments) is { Success: true } match)
                {
                    _packedManifests.Add(File.ReadAllText(Path.Combine(match.Groups["path"].Value, "AppxManifest.xml")));
                }

                return FakeBuildToolsService.EmulateSdkToolOutput(tool, arguments);
            },
        });

    [TestInitialize]
    public void Setup()
    {
        _msixService = (MsixService)GetRequiredService<IMsixService>();
        _manifestDirectory = _tempDirectory.CreateSubdirectory("App1");
        WriteManifest();
        AddProject(_tempDirectory, "Unrelated.csproj", "1.7.0");
        AddRuntimeToCache("1.7.0", "1.7", "7000.1.0.0");
        AddRuntimeToCache("2.7.2", "2", "2.7.2.0");
    }

    [TestMethod]
    public async Task Package_UsesVersionFromAppNotFromUnrelatedCurrentProject()
    {
        var manifest = await PackageAsync(CreateAppFolder("out", depsVersion: "2.7.2"));

        Assert.Contains("Name=\"Microsoft.WindowsAppRuntime.2\"", manifest);
        Assert.DoesNotContain("Microsoft.WindowsAppRuntime.1.7", manifest);
        Assert.IsNull(RuntimeWarning());
    }

    [TestMethod]
    public async Task Package_AppDoesNotRecordVersion_UsesProjectNextToManifestWithoutRunningIt()
    {
        AddProject(_manifestDirectory, "App1.csproj", "2.7.2");
        AddRestoreOutput(_manifestDirectory, "2.7.2");

        var manifest = await PackageAsync(CreateAppFolder("out"));

        Assert.Contains("Name=\"Microsoft.WindowsAppRuntime.2\"", manifest);
        Assert.IsNull(RuntimeWarning());
        Assert.IsEmpty(_listedProjects, "dotnet runs build steps from the project it lists");
    }

    [TestMethod]
    public async Task Package_RuntimeForAppVersionNotAvailable_WarnsInsteadOfUsingAnotherVersion()
    {
        var manifest = await PackageAsync(CreateAppFolder("out", depsVersion: "2.9.0"));

        Assert.DoesNotContain("Microsoft.WindowsAppRuntime.", manifest);
        Assert.Contains("Windows App SDK 2.9.0", RuntimeWarning()!);
    }

    [TestMethod]
    public async Task Package_VersionUnknown_WarnsOnlyWhenAppNeedsTheRuntimeAndDoesNotListIt()
    {
        _projectPackages.Clear();

        await PackageAsync(CreateAppFolder("no-sdk", bootstrap: false));
        Assert.IsNull(RuntimeWarning(), "An app without the Windows App SDK needs no warning");

        var selfContained = CreateAppFolder("self-contained");
        File.WriteAllBytes(Path.Combine(selfContained.FullName, "Microsoft.WindowsAppRuntime.dll"), []);
        await PackageAsync(selfContained);
        Assert.IsNull(RuntimeWarning(), "A self-contained app needs no warning");

        WriteManifest("""<PackageDependency Name="Microsoft.WindowsAppRuntime.2" MinVersion="2.7.2.0" Publisher="CN=Microsoft" />""");
        await PackageAsync(CreateAppFolder("listed"));
        Assert.IsNull(RuntimeWarning(), "A manifest that lists the runtime needs no warning");

        WriteManifest();
        await PackageAsync(CreateAppFolder("native-aot"));
        Assert.Contains("couldn't tell which version", RuntimeWarning()!);
    }

    [TestMethod]
    public async Task Package_AppVersionIsAPath_IsIgnored()
    {
        _projectPackages.Clear();
        var elsewhere = Path.Combine(_tempDirectory.FullName, "elsewhere");
        AddRuntimeToFolder(new DirectoryInfo(elsewhere), "9", "9.9.9.9");

        var manifest = await PackageAsync(CreateAppFolder("out", depsVersion: elsewhere.Replace(@"\", @"\\")));

        Assert.DoesNotContain("Microsoft.WindowsAppRuntime.", manifest);
        Assert.Contains("couldn't tell which version", RuntimeWarning()!);
    }

    [TestMethod]
    public async Task Package_ProjectInsidePackagedFolder_IsNotRun()
    {
        var appFolder = CreateAppFolder("out", depsVersion: "2.7.2");
        AddProject(appFolder, "Inside.csproj", "1.7.0");
        _manifestDirectory = appFolder;
        WriteManifest();

        var manifest = await PackageAsync(appFolder);

        Assert.DoesNotContain("Inside.csproj", _listedProjects);
        Assert.Contains("Name=\"Microsoft.WindowsAppRuntime.2\"", manifest);
    }

    [TestMethod]
    public async Task Package_DepsJsonIsNotAnObject_IsIgnored()
    {
        var appFolder = CreateAppFolder("out", depsVersion: "2.7.2");
        File.WriteAllText(Path.Combine(appFolder.FullName, "Other.deps.json"), "[]");

        Assert.Contains("Name=\"Microsoft.WindowsAppRuntime.2\"", await PackageAsync(appFolder));
    }

    [TestMethod]
    public async Task Bundle_UsesOneVersionForEverySlice()
    {
        // The arm64 slice is Native AOT, so only the x64 one records a version.
        await _msixService.CreateMsixBundleAsync(
            [CreateAppFolder("x64", depsVersion: "2.7.2"), CreateAppFolder("arm64", machine: 0xAA64)],
            outputPath: null,
            TestTaskContext,
            skipPri: true,
            manifestPath: ManifestFile,
            cancellationToken: TestContext.CancellationToken);

        Assert.HasCount(2, _packedManifests);
        foreach (var manifest in _packedManifests)
        {
            Assert.Contains("Name=\"Microsoft.WindowsAppRuntime.2\"", manifest);
        }
    }

    private FileInfo ManifestFile => new(Path.Combine(_manifestDirectory.FullName, "Package.appxmanifest"));

    private async Task<string> PackageAsync(DirectoryInfo appFolder)
    {
        await _msixService.CreateMsixPackageAsync(
            appFolder, outputPath: null, TestTaskContext, skipPri: true, manifestPath: ManifestFile, cancellationToken: TestContext.CancellationToken);
        return _packedManifests[^1];
    }

    private DotNetPackageListJson? ListPackages(FileInfo project)
    {
        _listedProjects.Add(project.Name);
        return _projectPackages.GetValueOrDefault(project.Name);
    }

    private string? RuntimeWarning() => TestTask.SubTasks.OfType<StatusMessageTask>()
        .Select(message => message.CompletedMessage)
        .FirstOrDefault(message => message?.Contains("the package doesn't list the", StringComparison.Ordinal) == true);

    private void AddProject(DirectoryInfo folder, string name, string sdkVersion)
    {
        File.WriteAllText(Path.Combine(folder.FullName, name), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        _projectPackages[name] = new([new DotNetProject([new DotNetFramework("net10.0", [new DotNetPackage(SdkPackage, sdkVersion, sdkVersion)], [])])]);
    }

    private static void AddRestoreOutput(DirectoryInfo projectFolder, string sdkVersion) =>
        File.WriteAllText(
            Path.Combine(projectFolder.CreateSubdirectory("obj").FullName, "project.assets.json"),
            $$"""
            {
              "targets": { "net10.0": { "{{SdkPackage}}/{{sdkVersion}}": { "type": "package" } } },
              "project": { "frameworks": { "net10.0": { "dependencies": { "{{SdkPackage}}": {} } } } }
            }
            """);

    private void AddRuntimeToCache(string sdkVersion, string runtimeName, string runtimeVersion) =>
        AddRuntimeToFolder(GetRequiredService<INugetService>().GetNuGetPackageDir(SdkPackage, sdkVersion), runtimeName, runtimeVersion);

    private static void AddRuntimeToFolder(DirectoryInfo packageFolder, string runtimeName, string runtimeVersion)
    {
        var arch = WorkspaceSetupService.GetSystemArchitecture();
        var folder = packageFolder
            .CreateSubdirectory(Path.Combine("tools", "MSIX", $"win10-{arch}"));
        File.WriteAllText(
            Path.Combine(folder.FullName, "msix.inventory"),
            $"Microsoft.WindowsAppRuntime.msix=Microsoft.WindowsAppRuntime.{runtimeName}_{runtimeVersion}_{arch}__8wekyb3d8bbwe");
    }

    private DirectoryInfo CreateAppFolder(string name, string? depsVersion = null, bool bootstrap = true, ushort machine = 0x8664)
    {
        var folder = _tempDirectory.CreateSubdirectory(name);
        File.WriteAllBytes(Path.Combine(folder.FullName, "App1.exe"), MinimalPe(machine));
        if (bootstrap)
        {
            File.WriteAllBytes(Path.Combine(folder.FullName, "Microsoft.WindowsAppRuntime.Bootstrap.dll"), []);
        }
        if (depsVersion is not null)
        {
            File.WriteAllText(Path.Combine(folder.FullName, "App1.deps.json"), $$"""{ "libraries": { "App1/1.0.0": {}, "{{SdkPackage}}/{{depsVersion}}": {} } }""");
        }

        return folder;
    }

    private void WriteManifest(string dependency = "")
    {
        File.WriteAllBytes(Path.Combine(_manifestDirectory.FullName, "logo.png"), []);
        File.WriteAllText(ManifestFile.FullName, $"""
            <?xml version="1.0" encoding="utf-8"?>
            <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
                     xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10">
              <Identity Name="App1" Publisher="CN=Test" Version="1.0.0.0" />
              <Dependencies>
                <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.19041.0" MaxVersionTested="10.0.22621.0" />
                {dependency}
              </Dependencies>
              <Applications>
                <Application Id="App" Executable="App1.exe" EntryPoint="Windows.FullTrustApplication">
                  <uap:VisualElements DisplayName="App1" Description="App1" Square150x150Logo="logo.png" Square44x44Logo="logo.png" BackgroundColor="transparent" />
                </Application>
              </Applications>
            </Package>
            """);
    }

    private static byte[] MinimalPe(ushort machine)
    {
        var pe = new byte[0x200];
        pe[0] = 0x4D;
        pe[1] = 0x5A;
        pe[0x3C] = 0x80;
        pe[0x80] = 0x50;
        pe[0x81] = 0x45;
        BitConverter.GetBytes(machine).CopyTo(pe, 0x84);
        BitConverter.GetBytes((ushort)0xF0).CopyTo(pe, 0x94);
        pe[0x96] = 0x02;
        BitConverter.GetBytes((ushort)0x20B).CopyTo(pe, 0x98);
        return pe;
    }
}

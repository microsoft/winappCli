// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using WinApp.Cli.Commands;
using WinApp.Cli.Services;
using WinApp.Cli.Services.ApiSearch;
using WinApp.Cli.Telemetry;
using WinApp.Cli.Telemetry.Events;

namespace WinApp.Cli.Tests;

[DoNotParallelize]
[TestClass]
public sealed class ProjectContextCommandTelemetryTests : BaseCommandTests
{
    private CapturingTelemetry _telemetry = null!;

    protected override IServiceCollection ConfigureServices(IServiceCollection services)
    {
        var buildTools = new FakeBuildToolsService
        {
            BuildToolsResult = _tempDirectory,
        };

        return services
            .AddSingleton<IWorkspaceSetupService>(new FakeWorkspaceSetupService())
            .AddSingleton<IMsixService>(new FakeMsixService())
            .AddSingleton<INugetService>(new FakeNugetService())
            .AddSingleton<IPackageInstallationService>(new FakePackageInstallationService())
            .AddSingleton<IBuildToolsService>(buildTools)
            .AddSingleton<IWindowsAppRuntimeService>(new FakeWindowsAppRuntimeService())
            .AddSingleton<IApiMetadataService>(new FakeApiMetadataService { AnsweringProjectDir = _tempDirectory.FullName });
    }

    [TestInitialize]
    public void StartCapture()
    {
        _telemetry = new CapturingTelemetry();
        TelemetryFactory.SetOverrideForTesting(_telemetry);
    }

    [TestCleanup]
    public void StopCapture()
    {
        TelemetryFactory.SetOverrideForTesting(null);
    }

    [TestMethod]
    public async Task Init_ExplicitDefaults_PreservesExactMarkerContext()
    {
        CreateWpfProject();

        var exitCode = await ParseAndInvokeWithCaptureAsync(
            GetRequiredService<InitCommand>(),
            [_tempDirectory.FullName, "--use-defaults"]);

        Assert.AreEqual(0, exitCode);
        var context = GetProjectContextEvent();
        Assert.AreEqual("init", context.Command);
        Assert.AreEqual("dotnet", context.ProjectFamily);
        Assert.AreEqual("wpf", context.AppFramework);
        Assert.AreEqual("exact-marker", context.DetectionSource);
        Assert.AreEqual("high", context.Confidence);
        Assert.AreEqual("unknown", context.Packaging);
    }

    [TestMethod]
    public async Task Init_InteractiveDetection_EmitsSelectedProjectContext()
    {
        CreateWpfProject();

        var exitCode = await ParseAndInvokeWithCaptureAsync(
            GetRequiredService<InitCommand>(),
            []);

        Assert.AreEqual(0, exitCode);
        var context = GetProjectContextEvent();
        Assert.AreEqual("selected-project", context.DetectionSource);
        Assert.AreEqual("high", context.Confidence);
    }

    [TestMethod]
    public async Task Init_ExplicitNestedDirectory_PreservesAncestorConfidence()
    {
        CreateWpfProject();
        var nestedDirectory = Directory.CreateDirectory(
            Path.Join(_tempDirectory.FullName, "bin", "Debug"));

        var exitCode = await ParseAndInvokeWithCaptureAsync(
            GetRequiredService<InitCommand>(),
            [nestedDirectory.FullName, "--use-defaults"]);

        Assert.AreEqual(0, exitCode);
        var context = GetProjectContextEvent();
        Assert.AreEqual("ancestor-marker", context.DetectionSource);
        Assert.AreEqual("medium", context.Confidence);
    }

    [TestMethod]
    public void EnabledTelemetry_EmitsProjectContextAtCriticalLevel()
    {
        ProjectContextEvent.Log(
            "restore",
            ProjectContext.Unknown(ProjectTargetKind.Workspace));

        Assert.AreEqual("ProjectContext_Event", _telemetry.EventNames.Single());
        Assert.AreEqual(LogLevel.Critical, _telemetry.Levels.Single());
    }

    [TestMethod]
    public async Task Restore_EmitsWorkspaceProjectContext()
    {
        CreateWpfProject();

        var exitCode = await ParseAndInvokeWithCaptureAsync(
            GetRequiredService<RestoreCommand>(),
            [_tempDirectory.FullName]);

        Assert.AreEqual(0, exitCode);
        var context = GetProjectContextEvent();
        Assert.AreEqual("restore", context.Command);
        Assert.AreEqual("wpf", context.AppFramework);
        Assert.AreEqual("exact-marker", context.DetectionSource);
    }

    [TestMethod]
    public async Task Restore_NonObjectPackageMetadata_DoesNotFailCommand()
    {
        File.WriteAllText(Path.Join(_tempDirectory.FullName, "package.json"), "[]");

        var exitCode = await ParseAndInvokeWithCaptureAsync(
            GetRequiredService<RestoreCommand>(),
            [_tempDirectory.FullName]);

        Assert.AreEqual(0, exitCode);
        var context = GetProjectContextEvent();
        Assert.AreEqual("node", context.ProjectFamily);
        Assert.AreEqual("unknown", context.AppFramework);
        Assert.AreEqual("medium", context.Confidence);
    }

    [TestMethod]
    public async Task Update_EmitsCurrentWorkspaceProjectContext()
    {
        CreateWpfProject();

        var exitCode = await ParseAndInvokeWithCaptureAsync(
            GetRequiredService<UpdateCommand>(),
            []);

        Assert.AreEqual(0, exitCode);
        var context = GetProjectContextEvent();
        Assert.AreEqual("update", context.Command);
        Assert.AreEqual("wpf", context.AppFramework);
        Assert.AreEqual("source-project", context.TargetKind);
    }

    [TestMethod]
    public async Task Package_EmitsPackagedProjectContext()
    {
        CreateWpfProject();

        var exitCode = await ParseAndInvokeWithCaptureAsync(
            GetRequiredService<PackageCommand>(),
            [_tempDirectory.FullName]);

        Assert.AreEqual(0, exitCode);
        var context = GetProjectContextEvent();
        Assert.AreEqual("package", context.Command);
        Assert.AreEqual("wpf", context.AppFramework);
        Assert.AreEqual("packaged", context.Packaging);
    }

    [TestMethod]
    public async Task Package_WinUICsproj_EmitsSourceProjectContextEvenWhenValidationFails()
    {
        var project = CreateWinUIProject();

        var exitCode = await ParseAndInvokeWithCaptureAsync(
            GetRequiredService<PackageCommand>(),
            [project, "--no-sign", "--generate-cert"]);

        Assert.AreEqual(1, exitCode, "--no-sign with --generate-cert fails before the build, after context is emitted.");
        var context = GetProjectContextEvent();
        Assert.AreEqual("package", context.Command);
        Assert.AreEqual("dotnet", context.ProjectFamily);
        Assert.AreEqual("winui", context.AppFramework);
        Assert.AreEqual("source-project", context.TargetKind);
        Assert.AreEqual("resolved-project", context.DetectionSource);
        Assert.AreEqual("packaged", context.Packaging);
    }

    [TestMethod]
    public async Task Package_Vcxproj_EmitsCppSourceProjectContext()
    {
        var project = Path.Join(_tempDirectory.FullName, "App.vcxproj");
        File.WriteAllText(
            project,
            """
            <Project DefaultTargets="Build" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <PropertyGroup Label="Globals">
                <UseWinUI>true</UseWinUI>
              </PropertyGroup>
            </Project>
            """);

        var exitCode = await ParseAndInvokeWithCaptureAsync(
            GetRequiredService<PackageCommand>(),
            [project, "--framework", "net8.0"]);

        Assert.AreEqual(1, exitCode, "--framework is rejected for a C++ project before the build, after context is emitted.");
        var context = GetProjectContextEvent();
        Assert.AreEqual("package", context.Command);
        Assert.AreEqual("cpp", context.ProjectFamily);
        Assert.AreEqual("winui", context.AppFramework);
        Assert.AreEqual("source-project", context.TargetKind);
        Assert.AreEqual("packaged", context.Packaging);
    }

    [TestMethod]
    public async Task ManifestGenerate_EmitsTargetDirectoryProjectContext()
    {
        CreateWinUIProject();
        CreateManifest();

        var exitCode = await ParseAndInvokeWithCaptureAsync(
            GetRequiredService<ManifestGenerateCommand>(),
            [_tempDirectory.FullName, "--if-exists", "skip"]);

        Assert.AreEqual(0, exitCode, "An existing manifest with --if-exists skip returns after context is emitted.");
        AssertWinUIContext("manifest generate", "source-project", "packaged");
    }

    [TestMethod]
    public async Task ManifestUpdateAssets_EmitsManifestDirectoryProjectContext()
    {
        CreateWinUIProject();
        var manifest = CreateManifest();
        var image = Path.Join(_tempDirectory.FullName, "logo.png");
        File.WriteAllBytes(image, [1, 2, 3]);

        await ParseAndInvokeWithCaptureAsync(
            GetRequiredService<ManifestUpdateAssetsCommand>(),
            [image, "--manifest", manifest]);

        AssertWinUIContext("manifest update-assets", "source-project");
    }

    [TestMethod]
    public async Task ManifestAddAlias_EmitsManifestDirectoryProjectContext()
    {
        CreateWinUIProject();
        var manifest = CreateManifest();

        var exitCode = await ParseAndInvokeWithCaptureAsync(
            GetRequiredService<ManifestAddAliasCommand>(),
            ["--manifest", manifest]);

        Assert.AreEqual(0, exitCode);
        AssertWinUIContext("manifest add-alias", "source-project");
    }

    [TestMethod]
    public async Task CreateDebugIdentity_EmitsSparseProjectContext()
    {
        CreateWinUIProject();
        var manifest = CreateManifest();
        var exe = Path.Join(_tempDirectory.FullName, "App.exe");
        File.WriteAllBytes(exe, [0]);

        var exitCode = await ParseAndInvokeWithCaptureAsync(
            GetRequiredService<CreateDebugIdentityCommand>(),
            [exe, "--manifest", manifest, "--no-install"]);

        Assert.AreEqual(0, exitCode);
        AssertWinUIContext("create-debug-identity", "source-project", "sparse");
    }

    [TestMethod]
    public async Task Unregister_ProjectInput_EmitsProjectContextEvenWhenNoManifestIsFound()
    {
        var project = CreateWinUIProject();

        var exitCode = await ParseAndInvokeWithCaptureAsync(
            GetRequiredService<UnregisterCommand>(),
            [project]);

        Assert.AreEqual(1, exitCode, "With no manifest beside the project, unregister fails after context is emitted.");
        AssertWinUIContext("unregister", "source-project");
        Assert.AreEqual("resolved-project", GetProjectContextEvent().DetectionSource);
    }

    [TestMethod]
    public async Task FindApi_EmitsContextForTheAnsweringProject()
    {
        CreateWinUIProject();

        var exitCode = await ParseAndInvokeWithCaptureAsync(
            GetRequiredService<FindApiCommand>(),
            ["NavigationView"]);

        Assert.AreEqual(0, exitCode);
        AssertWinUIContext("find-api", "source-project");
    }

    [TestMethod]
    public async Task FindApi_NotFoundInProjectIndex_StillEmitsContext()
    {
        CreateWinUIProject();

        var exitCode = await ParseAndInvokeWithCaptureAsync(
            GetRequiredService<FindApiCommand>(),
            ["members", FakeApiMetadataService.MissingType]);

        Assert.AreEqual(1, exitCode);
        AssertWinUIContext("find-api", "source-project");
    }

    [TestMethod]
    public async Task NuGetRun_UsesCallerFrameworkAndKeepsFolderExecutionSeparate()
    {
        var output = _tempDirectory.CreateSubdirectory("build-output");

        var exitCode = await ParseAndInvokeWithCaptureAsync(
            GetRequiredService<WinAppRootCommand>(),
            ["run", output.FullName, "--caller", "nuget-package", "--project-framework", "winui"]);

        Assert.AreEqual(1, exitCode, "The empty folder has no manifest, so run should fail after emitting context.");
        var context = GetProjectContextEvent();
        Assert.AreEqual("run", context.Command);
        Assert.AreEqual("dotnet", context.ProjectFamily);
        Assert.AreEqual("winui", context.AppFramework);
        Assert.AreEqual("source-project", context.TargetKind);
        Assert.AreEqual("nuget-msbuild", context.DetectionSource);
        Assert.AreEqual("packaged", context.Packaging);
        Assert.AreEqual("folder", context.ExecutionMode);
    }

    [TestMethod]
    public void OptedOutTelemetry_DoesNotInspectProjectMetadata()
    {
        _telemetry.IsTelemetryOn = false;
        var detectorCalled = false;

        ProjectContextEvent.Log("run", () =>
        {
            detectorCalled = true;
            return ProjectContext.Unknown(ProjectTargetKind.BuildOutput);
        });

        Assert.IsFalse(detectorCalled);
        Assert.IsEmpty(_telemetry.Events);
    }

    private ProjectContextEvent GetProjectContextEvent() =>
        _telemetry.Events.OfType<ProjectContextEvent>().Single();

    private void AssertWinUIContext(string command, string targetKind, string? packaging = null)
    {
        var context = GetProjectContextEvent();
        Assert.AreEqual(command, context.Command);
        Assert.AreEqual("dotnet", context.ProjectFamily);
        Assert.AreEqual("winui", context.AppFramework);
        Assert.AreEqual(targetKind, context.TargetKind);
        if (packaging is not null)
        {
            Assert.AreEqual(packaging, context.Packaging);
        }
    }

    private string CreateWinUIProject()
    {
        var project = Path.Join(_tempDirectory.FullName, "App.csproj");
        File.WriteAllText(
            project,
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>WinExe</OutputType>
                <UseWinUI>true</UseWinUI>
              </PropertyGroup>
            </Project>
            """);
        return project;
    }

    private string CreateManifest()
    {
        var manifest = Path.Join(_tempDirectory.FullName, "Package.appxmanifest");
        File.WriteAllText(
            manifest,
            """
            <?xml version="1.0" encoding="utf-8"?>
            <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
                     xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
                     xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities">
              <Identity Name="TestApp" Publisher="CN=Test" Version="1.0.0.0" />
              <Properties>
                <DisplayName>Test App</DisplayName>
                <PublisherDisplayName>Test</PublisherDisplayName>
                <Logo>Assets\StoreLogo.png</Logo>
              </Properties>
              <Dependencies>
                <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.18362.0" MaxVersionTested="10.0.26100.0" />
              </Dependencies>
              <Applications>
                <Application Id="App" Executable="App.exe" EntryPoint="Windows.FullTrustApplication">
                  <uap:VisualElements DisplayName="Test App" Description="Test" BackgroundColor="transparent"
                                      Square150x150Logo="Assets\Logo.png" Square44x44Logo="Assets\Logo.png" />
                </Application>
              </Applications>
              <Capabilities>
                <rescap:Capability Name="runFullTrust" />
              </Capabilities>
            </Package>
            """);
        return manifest;
    }

    private void CreateWpfProject()
    {
        File.WriteAllText(
            Path.Join(_tempDirectory.FullName, "App.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>WinExe</OutputType>
                <UseWPF>true</UseWPF>
              </PropertyGroup>
            </Project>
            """);
    }

    private sealed class CapturingTelemetry : ITelemetry
    {
        public List<EventBase> Events { get; } = [];

        public List<string> EventNames { get; } = [];

        public List<LogLevel> Levels { get; } = [];

        public bool IsTelemetryOn { get; set; } = true;

        public bool IsDiagnosticTelemetryOn { get; set; }

        public void AddSensitiveString(string name, string replaceWith)
        {
        }

        public void LogException(string action, Exception e, Guid? relatedActivityId = null)
        {
        }

        public void LogTimeTaken(string eventName, uint timeTakenMilliseconds, Guid? relatedActivityId = null)
        {
        }

        public void LogCritical(string eventName, bool isError = false, Guid? relatedActivityId = null)
        {
        }

        public void Log<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] T>(
            string eventName,
            LogLevel level,
            T data,
            Guid? relatedActivityId = null)
            where T : EventBase
        {
            Events.Add(data);
            EventNames.Add(eventName);
            Levels.Add(level);
        }

        public void LogError<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] T>(
            string eventName,
            LogLevel level,
            T data,
            Guid? relatedActivityId = null)
            where T : EventBase
        {
            Events.Add(data);
        }
    }
}

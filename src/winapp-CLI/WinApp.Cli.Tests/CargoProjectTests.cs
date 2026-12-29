// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using WinApp.Cli.Commands;
using WinApp.Cli.Models;
using WinApp.Cli.Services;

namespace WinApp.Cli.Tests;

[TestClass]
public class CargoProjectTests : BaseCommandTests
{
    private readonly FakeDotNetService _dotnet = new()
    {
        RunDotnetArgumentListHandler = _ => throw new Win32Exception("dotnet not found"),
    };

    protected override IServiceCollection ConfigureServices(IServiceCollection services) =>
        services.AddSingleton<IDotNetService>(_dotnet);

    private static readonly FileInfo Manifest = new(@"C:\app\Cargo.toml");

    private static string Metadata(string targets, string extra = "", string manifest = @"C:\\app\\Cargo.toml") => $$"""
        {"packages":[{"name":"my_app","version":"1.2.3-beta.1","manifest_path":"{{manifest}}"{{extra}},
          "dependencies":[{"name":"windows-reactor"},{"name":"windows-reactor-setup"}],"targets":[{{targets}}]}],
         "target_directory":"D:\\shared"}
        """;

    private const string OneBin = """{"kind":["bin"],"name":"my-app"},{"kind":["test"],"name":"smoke"}""";
    private const string TwoBins = """{"kind":["bin"],"name":"one"},{"kind":["bin"],"name":"two"}""";

    [TestMethod]
    public void ParseMetadata_OneBin_ReadsNameTargetFolderAndReactor()
    {
        var project = CargoProjectService.ParseMetadata(Metadata(OneBin), Manifest);

        Assert.AreEqual("my-app", project.BinName);
        Assert.AreEqual(@"D:\shared", project.TargetDirectory.FullName);
        Assert.IsTrue(project.UsesReactor && project.UsesReactorSetup);
        Assert.AreEqual("1.2.3.0", CargoProjectService.PackageVersion(project.Version));
        Assert.AreEqual("Rust.my-app", CargoProjectService.PackageIdentityName(project.PackageName));
    }

    [TestMethod]
    public void ParseMetadata_SeveralBins_UsesDefaultRunOrExplains()
    {
        Assert.AreEqual("two", CargoProjectService.ParseMetadata(Metadata(TwoBins, ""","default_run":"two" """), Manifest).BinName);

        var error = Assert.ThrowsExactly<ProjectRunException>(() => CargoProjectService.ParseMetadata(Metadata(TwoBins), Manifest));
        Assert.Contains("one, two", error.Message);
    }

    [TestMethod]
    public void ParseMetadata_Library_Explains()
    {
        var library = Assert.ThrowsExactly<ProjectRunException>(() => CargoProjectService.ParseMetadata(Metadata("""{"kind":["lib"],"name":"x"}"""), Manifest));
        Assert.Contains("library", library.Message);
    }

    private static string Workspace(string defaults, params (string Name, string Kind, string Dependency)[] members)
    {
        var packages = members.Select(m => $$"""
            {"id":"{{m.Name}}","name":"{{m.Name}}","manifest_path":"C:\\app\\{{m.Name}}\\Cargo.toml","dependencies":[{"name":"{{m.Dependency}}"}],"targets":[{"kind":["{{m.Kind}}"],"name":"{{m.Name}}"}]}
            """);
        return $$"""{"packages":[{{string.Join(",", packages)}}],"workspace_default_members":[{{defaults}}]}""";
    }

    [TestMethod]
    [DataRow("\"tool\",\"ui\",\"shared\"", "ui", DisplayName = "the only Reactor app")]
    [DataRow("\"tool\"", "tool", DisplayName = "the app default-members names")]
    [DataRow("\"shared\"", "ui", DisplayName = "defaults with no app fall back to every member")]
    public void SelectWorkspaceApp_OneChoice_UsesIt(string defaults, string expected)
    {
        var json = Workspace(defaults, ("tool", "bin", "serde"), ("ui", "bin", "windows-reactor"), ("shared", "lib", "windows-reactor"));

        Assert.AreEqual($@"C:\app\{expected}\Cargo.toml", CargoProjectService.SelectWorkspaceApp(json, Manifest, "run", @"C:\app").FullName);
    }

    [TestMethod]
    [DataRow("\"other\"", "other", DisplayName = "default-members leaves the root app out")]
    [DataRow("\"root\",\"other\"", "root", DisplayName = "the root app is one of the defaults")]
    public void SelectWorkspaceApp_RootIsAlsoAnApp_FollowsDefaultMembers(string defaults, string expected)
    {
        var json = Workspace(defaults, ("root", "bin", "windows-reactor"), ("other", "bin", "windows-reactor"));

        Assert.AreEqual($@"C:\app\{expected}\Cargo.toml",
            CargoProjectService.SelectWorkspaceApp(json, new FileInfo(@"C:\app\root\Cargo.toml"), "run", @"C:\app").FullName);
    }

    [TestMethod]
    [DataRow("2.0.1.0", "2.6.4.0", DisplayName = "older than the app needs")]
    [DataRow("2.9.0.0", "2.9.0.0", DisplayName = "already newer")]
    public async Task Stage_ProjectManifest_RaisesAnOldRuntimeVersion(string declared, string expected)
    {
        var project = ProjectWithAssets();
        var executable = new FileInfo(Path.Join(project.TargetDirectory.CreateSubdirectory("release").FullName, "app.exe"));
        File.WriteAllText(executable.FullName, "x");
        var manifest = new FileInfo(Path.Join(project.Manifest.DirectoryName, "Package.appxmanifest"));
        File.WriteAllText(manifest.FullName, $"""
            <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"><Dependencies>
            <PackageDependency Name="Microsoft.WindowsAppRuntime.2" MinVersion="{declared}" Publisher="CN=x" /></Dependencies>
            <Applications><Application Id="App" Executable="app.exe" /></Applications></Package>
            """);

        var staged = await GetRequiredService<CargoProjectService>().StageAsync(project, executable, "package", manifest, TestTaskContext, TestContext.CancellationToken);

        Assert.Contains($"MinVersion=\"{expected}\"", File.ReadAllText(staged.Manifest.FullName));
        Assert.Contains(declared, File.ReadAllText(manifest.FullName));
    }

    [TestMethod]
    public void EnsureMinimumWindowsVersion_OnlyRaises()
    {
        var document = AppxManifestDocument.Parse("""
            <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"><Dependencies>
            <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.18362.0" MaxVersionTested="10.0.26200.0" /></Dependencies></Package>
            """);
        Assert.IsTrue(document.EnsureMinimumWindowsVersion("10.0.22000.0"));
        Assert.IsFalse(document.EnsureMinimumWindowsVersion("10.0.19041.0"));
        Assert.Contains("MinVersion=\"10.0.22000.0\" MaxVersionTested=\"10.0.26200.0\"", document.Document.ToString());
    }

    [TestMethod]
    public void SelectWorkspaceApp_SeveralApps_ListsACommandForEach()
    {
        var json = Workspace("\"one\",\"my two\"", ("one", "bin", "windows-reactor"), ("my two", "bin", "windows-reactor"));

        var error = Assert.ThrowsExactly<ProjectRunException>(() => CargoProjectService.SelectWorkspaceApp(json, Manifest, "package", @"C:\app"));
        Assert.Contains("  winapp package one", error.Message);
        Assert.Contains("  winapp package \"my two\"", error.Message);
    }

    [TestMethod]
    public void ReadExecutable_OnlyTheAppsOwnArtifactLine()
    {
        const string build = """{"reason":"compiler-artifact","target":{"kind":["custom-build"],"name":"my-app"},"executable":"C:\\t\\build.exe"}""";
        const string bin = """{"reason":"compiler-artifact","target":{"kind":["bin"],"name":"my-app"},"executable":"C:\\t\\my-app.exe"}""";

        Assert.AreEqual(@"C:\t\my-app.exe", CargoProjectService.ReadExecutable(bin, "my-app"));
        Assert.IsNull(CargoProjectService.ReadExecutable(build, "my-app"));
        Assert.IsNull(CargoProjectService.ReadExecutable(bin, "other"));
        Assert.IsNull(CargoProjectService.ReadExecutable("""{"reason":"build-finished","success":true}""", "my-app"));
        Assert.IsNull(CargoProjectService.ReadExecutable("printed by a build script", "my-app"));
    }

    [TestMethod]
    [DataRow("app.exe", true)]
    [DataRow("other-sample.exe", false)]
    [DataRow("Microsoft.WindowsAppRuntime.dll", true)]
    [DataRow("RestartAgent.exe", true)]
    [DataRow("resources.pri", true)]
    [DataRow("app.pdb", false)]
    [DataRow("app.d", false)]
    [DataRow(".cargo-lock", false)]
    public void IsRuntimeFile_LeavesBuildFilesOut(string name, bool expected) =>
        Assert.AreEqual(expected, CargoProjectService.IsRuntimeFile(name, "app.exe"));

    private CargoProject ProjectWithAssets()
    {
        var root = _tempDirectory.CreateSubdirectory("app");
        File.WriteAllText(Path.Join(root.CreateSubdirectory("assets").FullName, "data.txt"), "new");
        return new CargoProject(new FileInfo(Path.Join(root.FullName, "Cargo.toml")), "app", "1.0.0", "app", root.CreateSubdirectory("target"), UsesReactor: true, UsesReactorSetup: false);
    }

    [TestMethod]
    public void CopyAssets_ReplacesFilesFromAnEarlierRun()
    {
        var output = _tempDirectory.CreateSubdirectory("out");
        var copied = Path.Join(output.CreateSubdirectory("Assets").FullName, "data.txt");
        File.WriteAllText(copied, "old");

        CargoProjectService.CopyAssets(ProjectWithAssets(), output);
        Assert.AreEqual("new", File.ReadAllText(copied));
    }

    [TestMethod]
    [DataRow(false, DisplayName = "the project's own target folder")]
    [DataRow(true, DisplayName = "a target folder other apps build into")]
    public async Task Stage_SharedTargetFolder_LeavesOutWhatOtherAppsMayHavePutThere(bool shared)
    {
        var project = ProjectWithAssets();
        if (shared)
        {
            project = project with { TargetDirectory = _tempDirectory.CreateSubdirectory("shared") };
        }
        var output = project.TargetDirectory.CreateSubdirectory("release");
        output.CreateSubdirectory("Assets").Create();
        foreach (var file in new[] { "app.exe", "other.exe", "helper.dll", "settings.json", @"Assets\other.png", @"data\level.txt", @"de-DE\Microsoft.ui.xaml.dll.mui", @"deps\x.dll" })
        {
            var path = new FileInfo(Path.Join(output.FullName, file));
            path.Directory!.Create();
            File.WriteAllText(path.FullName, "x");
        }

        var staged = await GetRequiredService<CargoProjectService>().StageAsync(
            project, new FileInfo(Path.Join(output.FullName, "app.exe")), "package", null, TestTaskContext, TestContext.CancellationToken);

        bool Has(string file) => File.Exists(Path.Join(staged.Folder.FullName, file));
        Assert.IsTrue(Has("app.exe") && Has("helper.dll") && Has(@"Assets\data.txt") && Has(@"de-DE\Microsoft.ui.xaml.dll.mui"));
        Assert.IsFalse(Has("other.exe") || Has(@"Assets\other.png") || Has(@"deps\x.dll"));
        Assert.AreEqual(!shared, Has("settings.json"));
        Assert.AreEqual(!shared, Has(@"data\level.txt"));
        Assert.AreEqual(shared ? @"settings.json, data\" : "", string.Join(", ", staged.LeftOut));
    }

    [TestMethod]
    public void ParseCrates_FindsReactorBehindAnotherCrate()
    {
        const string tree = "outer-app v0.1.0 (C:\\app\\outer-app)\ninner-ui v0.1.0 (C:\\app\\inner-ui)\r\nwindows-reactor v0.101.0\nwindows-core v0.101.0 (*)\n";
        Assert.Contains("windows-reactor", CargoProjectService.ParseCrates(tree));
        Assert.DoesNotContain("windows-reactor-setup", CargoProjectService.ParseCrates(tree));
    }

    [TestMethod]
    public void FindCargoManifest_FolderThatIsAlreadyAnAppLayout_IsNotAProject()
    {
        File.WriteAllText(Path.Join(_tempDirectory.FullName, "Cargo.toml"), "[package]");
        File.WriteAllText(Path.Join(_tempDirectory.FullName, "Package.appxmanifest"), """
            <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"><Applications><Application Id="App" Executable="app.exe" /></Applications></Package>
            """);
        Assert.IsNotNull(CargoProjectService.FindCargoManifest(_tempDirectory));

        File.WriteAllText(Path.Join(_tempDirectory.FullName, "app.exe"), "x");
        Assert.IsNull(CargoProjectService.FindCargoManifest(_tempDirectory));
    }

    [TestMethod]
    public async Task ResolveAppManifest_TauriApp_PointsToTauriInstead()
    {
        var manifest = new FileInfo(Path.Join(_tempDirectory.FullName, "Cargo.toml"));
        File.WriteAllText(manifest.FullName, "[package]");
        File.WriteAllText(Path.Join(_tempDirectory.FullName, "tauri.conf.json"), "{}");

        var error = await Assert.ThrowsExactlyAsync<ProjectRunException>(() =>
            GetRequiredService<CargoProjectService>().ResolveAppManifestAsync(manifest, "package", TestContext.CancellationToken));
        Assert.Contains("npm run tauri -- build", error.Message);
    }

    [TestMethod]
    [DataRow("", true)]
    [DataRow(@"\target\debug\app.pdb", false)]
    public void HoldsSourcePath_IgnoresTheTargetFolder(string suffix, bool expected)
    {
        var project = ProjectWithAssets();
        var executable = new FileInfo(Path.Join(_tempDirectory.FullName, "app.exe"));
        File.WriteAllText(executable.FullName, "MZ" + project.Manifest.DirectoryName + suffix + "\0");
        Assert.AreEqual(expected, CargoProjectService.HoldsSourcePath(project, executable));
    }

    [TestMethod]
    public void ReadImports_ListsTheDllsAnExeLoads() =>
        Assert.Contains("ntdll.dll", PeHelper.ReadImports(Path.Join(Environment.SystemDirectory, "cmd.exe")));

    [TestMethod]
    public async Task ResolveInput_CargoFolder_IsCargoModeUnlessItHoldsADotNetProject()
    {
        var folder = _tempDirectory.CreateSubdirectory("mixed");
        File.WriteAllText(Path.Join(folder.FullName, "Cargo.toml"), "[package]");
        var service = GetRequiredService<IProjectRunService>();

        var cargo = await service.ResolveInputAsync(folder, TestContext.CancellationToken);
        Assert.AreEqual(WinAppRunMode.Cargo, cargo.Mode);
        Assert.AreEqual("Cargo.toml", cargo.Csproj!.Name);

        File.WriteAllText(Path.Join(folder.FullName, "App.csproj"), """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType></PropertyGroup></Project>""");
        Assert.AreEqual(WinAppRunMode.Project, (await service.ResolveInputAsync(folder, TestContext.CancellationToken)).Mode);
    }

    [TestMethod]
    public async Task New_RustReactor_WorksWithoutDotNetAndKeepsExistingFiles()
    {
        var output = Path.Join(_tempDirectory.FullName, "my-counter");
        string[] args = ["-t", "rust-reactor", "-o", output];

        Assert.AreEqual(NewCommand.ExitSuccess, await ParseAndInvokeWithCaptureAsync(GetRequiredService<NewCommand>(), args));
        Assert.Contains("name = \"my-counter\"", File.ReadAllText(Path.Join(output, "Cargo.toml")));
        Assert.IsTrue(await GetRequiredService<CargoProjectService>().UsesReactorAsync(new FileInfo(Path.Join(output, "Cargo.toml")), TestContext.CancellationToken));

        var main = Path.Join(output, "src", "main.rs");
        File.WriteAllText(main, "// mine");
        Assert.AreEqual(NewCommand.ExitInvalidArgs, await ParseAndInvokeWithCaptureAsync(GetRequiredService<NewCommand>(), args));
        Assert.AreEqual("// mine", File.ReadAllText(main));

        Assert.AreEqual(NewCommand.ExitInvalidArgs, await ParseAndInvokeWithCaptureAsync(GetRequiredService<NewCommand>(), ["-t", "rust-reactor", "-n", "has space"]));
    }

    [TestMethod]
    public async Task New_List_WithoutDotNet_StillListsTheRustTemplate()
    {
        Assert.AreEqual(NewCommand.ExitSuccess, await ParseAndInvokeWithCaptureAsync(GetRequiredService<NewCommand>(), ["--list", "--json"]));
        var list = System.Text.Json.JsonDocument.Parse(TestAnsiConsole.Output).RootElement;
        Assert.IsTrue(list.GetProperty("Listed").GetBoolean());
        Assert.AreEqual("rust-reactor", list.GetProperty("Templates").EnumerateArray().Single().GetProperty("ShortName").GetString());
        Assert.Contains(".NET SDK", list.GetProperty("Error").GetString()!);
    }

    [TestMethod]
    [DataRow("--project", "app", "Pass the app's folder")]
    [DataRow("--no-launch", null, "winapp manifest generate")]
    public async Task Run_OptionThatCannotApply_FailsBeforeBuilding(string option, string? value, string expected)
    {
        File.WriteAllText(Path.Join(_tempDirectory.FullName, "Cargo.toml"), "[package]\nname = \"x\"\n[dependencies]\nwindows-reactor = \"0.101\"\n");
        string[] args = [_tempDirectory.FullName, option, .. value is null ? Array.Empty<string>() : [value], "--json"];

        Assert.AreNotEqual(0, await ParseAndInvokeWithCaptureAsync(GetRequiredService<RunCommand>(), args));
        Assert.Contains(expected, System.Text.Json.JsonDocument.Parse(TestAnsiConsole.Output).RootElement.GetProperty("Error").GetString()!);
    }

    [TestMethod]
    public async Task New_RustReactor_SaysItIsExperimentalOnceAndNotInJson()
    {
        var command = GetRequiredService<NewCommand>();

        Assert.AreEqual(NewCommand.ExitSuccess, await ParseAndInvokeWithCaptureAsync(command, ["-t", "rust-reactor", "-o", Path.Join(_tempDirectory.FullName, "text")]));
        Assert.Contains(CargoProjectService.ExperimentalNotice, TestAnsiConsole.Output);
        Assert.DoesNotContain("experimental template", TestAnsiConsole.Output);

        var textLength = TestAnsiConsole.Output.Length;
        Assert.AreEqual(NewCommand.ExitSuccess, await ParseAndInvokeWithCaptureAsync(command, ["-t", "rust-reactor", "-o", Path.Join(_tempDirectory.FullName, "json"), "--json"]));
        Assert.DoesNotContain(CargoProjectService.ExperimentalNotice, TestAnsiConsole.Output[textLength..] + ConsoleStdErr);
    }
}

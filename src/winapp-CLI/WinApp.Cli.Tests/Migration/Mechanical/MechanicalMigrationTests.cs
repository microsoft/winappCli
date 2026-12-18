// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Xml.Linq;
using UwpMigration.Mechanical;
using WinAppMigration.Cli.Pipelines.Uwp;

namespace UwpMigration.Mechanical.Tests;

[TestClass]
[DoNotParallelize]
public sealed class MechanicalMigrationTests : MigrateCommandTestBase
{
    private readonly MsBuildProjectItemEvaluator evaluator = new(new ProcessRunner());

    [TestMethod]
    public async Task CreateConvertsSourceAndWritesPendingTodosWithoutChangingTheSource()
    {
        var source = _tempDirectory.CreateSubdirectory("App");
        await WriteAsync(source, "App.csproj", ClassicUwpCsproj);
        await WriteAsync(source, "MainPage.xaml", """<Page x:Class="SDKTemplate.MainPage" />""");
        const string original = "using Windows.UI.Xaml.Controls; namespace SDKTemplate; public partial class MainPage { }";
        await WriteAsync(source, "MainPage.xaml.cs", original);
        var target = NewTarget("Output");

        var (exit, output) = await CreateAsync(source, target);

        Assert.AreEqual(0, exit, output);
        Assert.IsTrue(File.Exists(Path.Combine(target.FullName, "AppApp.csproj")));
        Assert.Contains("Microsoft.UI.Xaml.Controls", await ReadAsync(target, "MainPage.xaml.cs"));
        Assert.AreEqual(original, await ReadAsync(source, "MainPage.xaml.cs"));
        Assert.AreEqual(ClassicUwpCsproj, await ReadAsync(source, "App.csproj"));
        using var report = await ReadReportAsync(target);
        Assert.AreEqual("mechanical-migration-complete", report.RootElement.GetProperty("status").GetString());
        var todos = report.RootElement.GetProperty("todos");
        Assert.IsGreaterThan(0, todos.GetArrayLength());
        Assert.IsTrue(todos.EnumerateArray().All(todo => todo.GetProperty("status").GetString() == "pending"));
    }

    [TestMethod]
    public async Task CreateRejectsExistingOutputWithoutOverwritingIt()
    {
        var source = _tempDirectory.CreateSubdirectory("App");
        await WriteAsync(source, "App.csproj", ClassicUwpCsproj);
        var target = _tempDirectory.CreateSubdirectory("Output");
        await WriteAsync(target, "keep.txt", "existing");

        var (exit, output) = await CreateAsync(source, target);

        Assert.AreEqual(1, exit, output);
        Assert.IsEmpty(FakeDotNet.CommandCalls);
        Assert.AreEqual("existing", await ReadAsync(target, "keep.txt"));
        Assert.HasCount(1, target.EnumerateFileSystemInfos().ToList());
    }

    [TestMethod]
    public async Task CreateMigratesReferencedLibraryAndSharedResourcesWithSeparateOwnership()
    {
        var workspace = _tempDirectory.CreateSubdirectory("Workspace");
        workspace.CreateSubdirectory(".git");
        var source = workspace.CreateSubdirectory("App");
        var library = workspace.CreateSubdirectory("Lib");
        var shared = workspace.CreateSubdirectory("Common");
        await WriteAsync(source, "App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>uap10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="..\Lib\Lib.csproj" Condition="'$(SkipLibrary)' != 'true'" />
                <Compile Include="..\Common\Model.cs"><Link>Models\Model.cs</Link></Compile>
                <Content Include="..\Common\data.json"><Link>Data\data.json</Link><CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory></Content>
                <PRIResource Include="..\Common\Strings\en-US\Resources.resw"><Link>Strings\en-US\Resources.resw</Link></PRIResource>
              </ItemGroup>
            </Project>
            """);
        await WriteAsync(library, "Lib.csproj", """
            <Project>
              <PropertyGroup><TargetPlatformIdentifier>UAP</TargetPlatformIdentifier><OutputType>Library</OutputType></PropertyGroup>
              <ItemGroup><Compile Include="..\Common\Model.cs" /></ItemGroup>
            </Project>
            """);
        const string model = "namespace Shared; public class Model { }";
        await WriteAsync(shared, "Model.cs", model);
        await WriteAsync(shared, "data.json", """{"source":true}""");
        await WriteAsync(shared, @"Strings\en-US\Resources.resw", "<root />");
        var target = NewTarget("SharedOutput");

        var (exit, output) = await CreateAsync(source, target);

        Assert.AreEqual(0, exit, output);
        Assert.AreEqual(model, await ReadAsync(shared, "Model.cs"));
        Assert.AreEqual("""{"source":true}""", await ReadAsync(target, @".migration-files\Common\data.json"));
        Assert.AreEqual("<root />", await ReadAsync(target, @".migration-files\Common\Strings\en-US\Resources.resw"));
        var entryProject = new FileInfo(Path.Combine(target.FullName, "AppApp.csproj"));
        var libraryProject = new FileInfo(Path.Combine(target.FullName, @".migration-projects\Lib\Lib.csproj"));
        var entry = await evaluator.EvaluateAsync(entryProject, TestContext.CancellationToken);
        var converted = await evaluator.EvaluateAsync(libraryProject, TestContext.CancellationToken);
        Assert.IsTrue(entry.Succeeded, entry.Error);
        Assert.IsTrue(converted.Succeeded, converted.Error);
        var entryModel = entry.Items.Single(item => item.Kind == "Compile" && item.FullPath.EndsWith("Model.cs", StringComparison.Ordinal));
        var libraryModel = converted.Items.Single(item => item.Kind == "Compile");
        Assert.AreNotEqual(entryModel.FullPath, libraryModel.FullPath);
        Assert.StartsWith(libraryProject.DirectoryName!, libraryModel.FullPath);
        Assert.AreEqual(model, await File.ReadAllTextAsync(libraryModel.FullPath, TestContext.CancellationToken));
        var content = entry.Items.Single(item => item.Kind == "Content" && item.FullPath.EndsWith("data.json", StringComparison.Ordinal));
        Assert.AreEqual(@"Data\data.json", content.Metadata["Link"]);
        Assert.AreEqual("PreserveNewest", content.Metadata["CopyToOutputDirectory"]);
        var reference = XDocument.Load(entryProject.FullName).Descendants("ProjectReference").Single();
        Assert.AreEqual("'$(SkipLibrary)' != 'true'", (string?)reference.Attribute("Condition"));
        using var report = await ReadReportAsync(target);
        Assert.AreEqual("passed", report.RootElement.GetProperty("mechanicalVerification")
            .GetProperty("targetProjectGraph").GetProperty("status").GetString());
    }

    [TestMethod]
    public async Task VerifyDetectsMissingLibraryInputAndAcceptsItsRepair()
    {
        var workspace = _tempDirectory.CreateSubdirectory("Workspace");
        var source = workspace.CreateSubdirectory("App");
        await WriteAsync(source, "App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>uap10.0</TargetFramework></PropertyGroup>
              <ItemGroup Condition="'$(Configuration)' == 'Release'"><ProjectReference Include="..\Lib\Lib.csproj" /></ItemGroup>
            </Project>
            """);
        await WriteAsync(workspace, @"Lib\Lib.csproj", """
            <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>
            """);
        await WriteAsync(workspace, @"Lib\Model.cs", "public class Model { }");
        var target = NewTarget("Output");
        var (exit, output) = await CreateAsync(source, target, "--source-workspace", workspace.FullName);
        Assert.AreEqual(0, exit, output);
        File.Delete(Path.Combine(target.FullName, @".migration-projects\Lib\Model.cs"));

        var (verifyExit, verifyOutput) = await VerifyAsync(target);

        Assert.AreEqual(1, verifyExit, verifyOutput);
        using (var report = await ReadReportAsync(target))
        {
            Assert.AreEqual("incomplete", report.RootElement.GetProperty("mechanicalVerification")
                .GetProperty("targetProjectGraph").GetProperty("status").GetString());
        }
        await WriteAsync(target, @".migration-projects\Lib\Model.cs", "public class Model { }");
        var (repairedExit, repairedOutput) = await VerifyAsync(target);
        Assert.AreEqual(0, repairedExit, repairedOutput);
    }

    private Task<(int ExitCode, string Output)> CreateAsync(
        DirectoryInfo source, DirectoryInfo target, params string[] arguments)
    {
        ArrangeBasicTemplateCreation("AppApp");
        return InvokeCapturingConsoleAsync(new MigrateCommand(new MechanicalMigration.Engine(FakeDotNet, evaluator)),
            [source.FullName, "--output", target.FullName, .. arguments]);
    }

    private Task<(int ExitCode, string Output)> VerifyAsync(DirectoryInfo target) =>
        InvokeCapturingConsoleAsync(new MigrateVerifyCommand(evaluator), [target.FullName]);
}

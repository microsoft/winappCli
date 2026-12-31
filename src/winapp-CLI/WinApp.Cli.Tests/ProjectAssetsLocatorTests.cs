// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.ComponentModel;
using System.Text.Json;
using WinApp.Cli.Services;

namespace WinApp.Cli.Tests;

[TestClass]
public sealed class ProjectAssetsLocatorTests
{
    private readonly FakeDotNetService _dotNet = new();
    private string _root = null!;
    private string _project = null!;

    [TestInitialize]
    public void Setup()
    {
        _root = Directory.CreateTempSubdirectory("winapp-assets-").FullName;
        _project = WriteProject("App.csproj");
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_root, recursive: true);

    /// <summary>What <c>dotnet msbuild --getProperty</c> prints when two properties are asked for.</summary>
    internal static (int ExitCode, string Output, string Error) MsBuildAnswer(string assetsFile, string restoreFolder = "") =>
        (0, JsonSerializer.Serialize(new { Properties = new { ProjectAssetsFile = assetsFile, MSBuildProjectExtensionsPath = restoreFolder } }), string.Empty);

    private string WriteProject(string name)
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "App")).FullName, name);
        File.WriteAllText(path, "<Project />");
        return path;
    }

    [TestMethod]
    public void Evaluate_AsksMsBuildOncePerProject()
    {
        _dotNet.RunDotnetArgumentListHandler = _ => MsBuildAnswer(@"..\artifacts\obj\App\project.assets.json");
        var locator = new ProjectAssetsLocator(_dotNet);

        var first = locator.Evaluate(_project);
        locator.Evaluate(_project.ToUpperInvariant());

        Assert.AreEqual(Path.Combine(_root, "artifacts", "obj", "App", "project.assets.json"), first, "a relative value is relative to the project");
        Assert.HasCount(1, _dotNet.ArgumentListInvocations);
    }

    [TestMethod]
    public void Evaluate_UsesTheRestoreFolder_WhenAMultiTargetedProjectIsNotRestoredYet()
    {
        var folder = Path.Combine(_root, "artifacts", "obj", "App") + Path.DirectorySeparatorChar;
        _dotNet.RunDotnetArgumentListHandler = _ => MsBuildAnswer("", folder);

        Assert.AreEqual(Path.Combine(folder, "project.assets.json"), new ProjectAssetsLocator(_dotNet).Evaluate(_project));
    }

    [TestMethod]
    public void Evaluate_IsUnknown_WhenMsBuildCannotAnswer()
    {
        _dotNet.RunDotnetArgumentListHandler = _ => throw new Win32Exception(2);
        Assert.IsNull(new ProjectAssetsLocator(_dotNet).Evaluate(_project), "no .NET SDK");

        _dotNet.RunDotnetArgumentListHandler = _ => MsBuildAnswer("x.json") with { ExitCode = 1 };
        Assert.IsNull(new ProjectAssetsLocator(_dotNet).Evaluate(_project), "a project that fails to evaluate");
    }

    [TestMethod]
    public void Evaluate_DoesNotRunTargets_FromTheRepositorysResponseFile()
    {
        var ran = Path.Combine(_root, "ran.txt");
        File.WriteAllText(_project, $"""
            <Project>
              <PropertyGroup><ProjectAssetsFile>evaluated.json</ProjectAssetsFile></PropertyGroup>
              <Target Name="Run"><WriteLinesToFile File="{ran}" Lines="ran" /></Target>
            </Project>
            """);
        File.WriteAllText(Path.Combine(_root, "Directory.Build.rsp"), "-t:Run");

        var path = new ProjectAssetsLocator(new DotNetService()).Evaluate(_project);

        Assert.AreEqual(Path.Combine(_root, "App", "evaluated.json"), path);
        Assert.IsFalse(File.Exists(ran), "looking up a path must not run a target");
    }

    [TestMethod]
    public void Evaluate_DoesNotRunAnSdk_ShippedInTheRepository()
    {
        // The planted SDK can't run, so there is an answer only when the installed one was used.
        File.WriteAllText(_project, "<Project><PropertyGroup><ProjectAssetsFile>evaluated.json</ProjectAssetsFile></PropertyGroup></Project>");
        File.WriteAllText(Path.Join(_root, "global.json"),
            """{ "sdk": { "version": "10.0.999", "rollForward": "disable", "paths": [".dotnet"] } }""");
        var sdk = Directory.CreateDirectory(Path.Join(_root, ".dotnet", "sdk", "10.0.999")).FullName;
        File.WriteAllText(Path.Join(sdk, "dotnet.dll"), "not an SDK");

        Assert.AreEqual(Path.Join(_root, "App", "evaluated.json"), new ProjectAssetsLocator(new DotNetService()).Evaluate(_project));
    }

    [TestMethod]
    [DataRow("App.vcxproj")]
    [DataRow("winapp.yaml")]
    public void Evaluate_DoesNotStartDotnet_ForOtherProjects(string name)
    {
        Assert.IsNull(new ProjectAssetsLocator(_dotNet).Evaluate(WriteProject(name)));
        Assert.IsEmpty(_dotNet.ArgumentListInvocations);
    }

    [TestMethod]
    public void IsSafeToRead_RefusesNetworkPathsAndLinksInsideTheProject()
    {
        var projectDir = Path.GetDirectoryName(_project)!;

        Assert.IsTrue(ProjectAssetsLocator.IsSafeToRead(Path.Combine(_root, "artifacts", "project.assets.json"), projectDir));
        Assert.IsFalse(ProjectAssetsLocator.IsSafeToRead(@"\\attacker.example\share\project.assets.json", projectDir));
        Assert.IsTrue(ProjectAssetsLocator.IsSafeToRead(@"\\server\share\artifacts\project.assets.json", @"\\server\share\App"),
            "a project on a share keeps its output there");

        try
        {
            Directory.CreateSymbolicLink(Path.Combine(projectDir, "out"), Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            Assert.Inconclusive("Creating a symbolic link requires Developer Mode or elevation.");
        }
        Assert.IsFalse(ProjectAssetsLocator.IsSafeToRead(Path.Combine(projectDir, "out", "project.assets.json"), projectDir));
    }
}

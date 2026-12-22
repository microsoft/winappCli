// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using WinApp.Cli.Services.HotReload;

namespace WinApp.Cli.Tests;

[TestClass]
public class HotReloadCaptureTests
{
    [TestMethod]
    [DataRow(false, false, "could not find its hot reload helper", DisplayName = "No helper next to winapp")]
    [DataRow(true, true, "has its own .NET framework files", DisplayName = "Loose framework files next to the helper (row 60)")]
    [DataRow(true, false, null, DisplayName = "The published layout")]
    public void HelperProblem_SaysWhyTheHelperCantStart(bool helper, bool looseFramework, string? expected)
    {
        var folder = Directory.CreateTempSubdirectory("winapp-cli-");
        try
        {
            if (helper) { File.WriteAllText(HotReloadCapture.HelperPath(folder.FullName), ""); }
            if (looseFramework) { File.WriteAllText(Path.Combine(folder.FullName, "System.Runtime.dll"), ""); }

            var problem = HotReloadCapture.HelperProblem(folder.FullName);

            if (expected is null) { Assert.IsNull(problem); }
            else { Assert.Contains(expected, problem!); }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [TestMethod]
    public void RemoveStale_DeletesOnlyFoldersWhoseWinappIsGone()
    {
        // RW-020: a watch that was killed left its folder (a full check build) behind for good.
        var root = Directory.CreateTempSubdirectory("winapp-hotreload-");
        try
        {
            using var exited = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true })!;
            exited.WaitForExit();
            var live = root.CreateSubdirectory($"{Environment.ProcessId}-live");
            var stale = root.CreateSubdirectory($"{exited.Id}-stale");
            var unknown = root.CreateSubdirectory("0123456789abcdef");

            HotReloadCapture.RemoveStale(root.FullName);

            Assert.IsTrue(live.Exists, "a running watch keeps its folder");
            Assert.IsFalse(Directory.Exists(stale.FullName), "a gone watch's folder is deleted");
            Assert.IsTrue(unknown.Exists, "a folder with no owner recorded is left alone");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [TestMethod]
    [DataRow(ConsoleKey.R, false, false, "R", DisplayName = "r: rebuild and restart")]
    [DataRow(ConsoleKey.R, true, false, "R", DisplayName = "Shift+R: rebuild and restart")]
    [DataRow(ConsoleKey.R, false, true, "Ctrl+R", DisplayName = "Ctrl+R: rebuild and restart")]
    [DataRow(ConsoleKey.S, false, false, null, DisplayName = "Another key does nothing")]
    public void RestartKey_RAndCtrlRRestartTheApp(ConsoleKey key, bool shift, bool control, string? expected)
    {
        var name = Commands.RunCommand.Handler.RestartKeyName(new ConsoleKeyInfo(key == ConsoleKey.R ? 'r' : 's', key, shift, alt: false, control));

        Assert.AreEqual(expected, name);
    }

    [TestMethod]
    [DataRow(-1073741189, "the app crashed (exit code 0xC000027B)", DisplayName = "A XAML error nobody handled")]
    [DataRow(1, "the app exited (exit code 1)", DisplayName = "The app's own exit code")]
    public void AnAppThatEndsOnAWindowsErrorIsSaidToHaveCrashed(int exitCode, string expected)
    {
        // T1-002: "exited" read like the developer closed it.
        Assert.AreEqual(expected, Commands.RunCommand.Handler.AppEnded(exitCode));
    }

    [TestMethod]
    [DataRow("[watch] error Models.cs(16,29): CS0029: Cannot implicitly convert type 'int' to 'string' (0.4 s)", "Models.cs(16,29)", DisplayName = "C# error")]
    [DataRow("[watch] error Views\\MainWindow.xaml(12,5): WMC0011: Unknown member 'Foo' on element 'TextBlock' (0.3 s)", "Views\\MainWindow.xaml(12,5)", DisplayName = "XAML compiler error")]
    [DataRow("[watch] error ContactsPage.xaml: StaticResource 'Missing' not found (0.3 s)", null, DisplayName = "A markup error the app found: a rebuild may work")]
    [DataRow("[watch] applied Models.cs (0.4 s)", null, DisplayName = "Applied")]
    public void ACompileErrorHoldsTheFirstRestartKeyPress(string line, string? expected)
    {
        // T2-002: R or Ctrl+R right after a compile error would stop the app for a rebuild that fails.
        Assert.AreEqual(expected, Commands.RunCommand.Handler.CompileErrorLocation(line));
    }

    [TestMethod]
    public void ARebuildAfterAProjectChangeWritesXamlTypeInfoAgain()
    {
        // Tracker #33: WinUI's incremental build kept XamlTypeInfo.g.cs after a package was added, so the rebuilt app
        // had no metadata provider for it and crashed when it first loaded the package's control.
        var root = Directory.CreateTempSubdirectory("winapp-typeinfo-");
        try
        {
            var project = new FileInfo(Path.Combine(root.FullName, "App.csproj"));
            File.WriteAllText(project.FullName, "<Project />");
            var typeInfo = Path.Combine(root.FullName, "obj", "Debug", "win-x64", "XamlTypeInfo.g.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(typeInfo)!);
            File.WriteAllText(typeInfo, "// generated");
            File.SetLastWriteTimeUtc(project.FullName, File.GetLastWriteTimeUtc(typeInfo).AddMinutes(-1));

            HotReloadCapture.ForgetStaleXamlTypeInfo(project);
            Assert.IsTrue(File.Exists(typeInfo), "a rebuild without a project change keeps it");

            File.SetLastWriteTimeUtc(project.FullName, File.GetLastWriteTimeUtc(typeInfo).AddMinutes(1));
            HotReloadCapture.ForgetStaleXamlTypeInfo(project);
            Assert.IsFalse(File.Exists(typeInfo), "the project changed after it was written");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task TheCaptureKeepsTheXamlCompilersGeneratedFiles()
    {
        // T2-003: the XAML compiler adds its .g.cs files to Compile as full paths in obj. The capture skipped them, so hot
        // reload read them from obj at startup, where an editor's design-time build had just emptied them.
        var root = Directory.CreateTempSubdirectory("winapp-capture-");
        try
        {
            var project = Path.Combine(root.FullName, "App.csproj");
            File.WriteAllText(project, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <Target Name="Generate" BeforeTargets="CoreCompile">
                    <WriteLinesToFile File="$(IntermediateOutputPath)Page.g.cs" Lines="partial class Page { }" Overwrite="true" />
                    <ItemGroup><Compile Include="$(MSBuildProjectDirectory)\$(IntermediateOutputPath)Page.g.cs" /></ItemGroup>
                  </Target>
                </Project>
                """);
            File.WriteAllText(Path.Combine(root.FullName, "Page.cs"), "partial class Page { }");
            var output = root.CreateSubdirectory("capture").FullName;
            var targets = Path.Combine(output, "winapp-hotreload.targets");
            File.WriteAllText(targets, HotReloadCapture.Targets);
            var start = new System.Diagnostics.ProcessStartInfo("dotnet") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in new[] { "build", project, "-nologo", "-v:q", $"-p:CustomAfterMicrosoftCommonTargets={targets}", $"-p:WinAppHotReloadProject={project}", $"-p:WinAppHotReloadOut={output}" })
            {
                start.ArgumentList.Add(argument);
            }
            using var build = System.Diagnostics.Process.Start(start)!;
            var log = await build.StandardOutput.ReadToEndAsync();
            await build.WaitForExitAsync();
            Assert.AreEqual(0, build.ExitCode, log);

            Assert.IsTrue(File.Exists(Path.Combine(output, "src", "Page.cs")));
            var generated = Directory.GetFiles(Path.Combine(output, "src", "obj"), "Page.g.cs", SearchOption.AllDirectories);
            Assert.AreEqual("partial class Page { }", File.ReadAllText(generated.Single()).Trim(), "the generated file as the build compiled it");
            // An editor's design-time build empties obj's copy afterwards: the captured one keeps what the app runs.
            File.WriteAllText(Directory.GetFiles(Path.Combine(root.FullName, "obj"), "Page.g.cs", SearchOption.AllDirectories).Single(), "");
            Assert.AreEqual("partial class Page { }", File.ReadAllText(generated.Single()).Trim());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task WaitingForASave_CountsSavesInAReferencedLibrary()
    {
        // T1-004: with the app not running (it crashed, or its rebuild failed), a fix saved in a class library the app
        // references must be seen, not only one in the app's folder.
        var root = Directory.CreateTempSubdirectory("winapp-cli-");
        var app = Directory.CreateDirectory(Path.Combine(root.FullName, "App")).FullName;
        var library = Directory.CreateDirectory(Path.Combine(root.FullName, "Controls")).FullName;
        Directory.CreateDirectory(Path.Combine(library, "obj"));
        File.WriteAllText(Path.Combine(app, "App.csproj"), "<Project />");
        File.WriteAllText(Path.Combine(library, "Controls.csproj"), "<Project />");
        using var capture = HotReloadCapture.Create(new FileInfo(Path.Combine(app, "App.csproj")));
        File.WriteAllText(Path.Combine(capture.Directory, "projects.txt"), Path.Combine(library, "Controls.csproj"));
        try
        {
            Assert.AreSequenceEqual(new[] { app, library }, capture.SourceFolders().ToArray());
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var saved = Commands.RunCommand.Handler.WaitForSourceSaveAsync(capture.SourceFolders(), timeout.Token);

            await File.WriteAllTextAsync(Path.Combine(library, "obj", "Badge.g.cs"), "// build output");
            await Task.Delay(500);
            Assert.IsFalse(saved.IsCompleted, "build output isn't a save");
            await File.WriteAllTextAsync(Path.Combine(library, "Badge.cs"), "class Badge { }");

            await saved;
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
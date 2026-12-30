// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using WinApp.Cli.Helpers;
using WinApp.Cli.Services;

namespace WinApp.Cli.Tests;

[TestClass]
public class DotNetHostTests
{
    public TestContext TestContext { get; set; } = null!;

    private static Func<string, string?> Env(Dictionary<string, string> values) =>
        name => values.TryGetValue(name, out var value) ? value : null;

    [TestMethod]
    public void Candidates_AreInPrecedenceOrder()
    {
        var env = Env(new()
        {
            ["DOTNET_HOST_PATH"] = @"C:\host\dotnet.exe",
            ["PATH"] = @"C:\first;C:\second\",
            ["DOTNET_ROOT"] = @"C:\root",
        });

        var candidates = DotNetHost.Candidates(env, @"C:\work", @"C:\Program Files").ToList();

        string[] expected =
        [
            @"C:\host\dotnet.exe",
            @"C:\first\dotnet.exe",
            @"C:\second\dotnet.exe",
            @"C:\root\dotnet.exe",
            @"C:\Program Files\dotnet\dotnet.exe",
        ];
        Assert.AreSequenceEqual(expected, candidates);
    }

    [TestMethod]
    public void Candidates_SkipEmptyRelativeAndCurrentDirectoryPathEntries()
    {
        var env = Env(new()
        {
            ["PATH"] = @";  ;.;.\tools;tools;""C:\quoted"";C:\Work\;c:\work;C:\Work\..\Work;C:\sdk",
            ["DOTNET_HOST_PATH"] = "dotnet.exe",
            ["DOTNET_ROOT"] = ".",
        });

        var candidates = DotNetHost.Candidates(env, @"C:\work", programFiles: null).ToList();

        string[] expected = [@"C:\quoted\dotnet.exe", @"C:\sdk\dotnet.exe"];
        Assert.AreSequenceEqual(expected, candidates);
    }

    [TestMethod]
    public void Resolve_ReturnsFirstExistingCandidate_OrNullWhenNoneExists()
    {
        var env = Env(new() { ["PATH"] = @"C:\missing", ["DOTNET_ROOT"] = @"C:\root" });

        Assert.AreEqual(
            @"C:\root\dotnet.exe",
            DotNetHost.Resolve(env, @"C:\work", @"C:\Program Files", path => path is @"C:\root\dotnet.exe" or @"C:\Program Files\dotnet\dotnet.exe"));
        Assert.IsNull(DotNetHost.Resolve(env, @"C:\work", @"C:\Program Files", _ => false));
    }

    [TestMethod]
    [DoNotParallelize] // Sets a process-wide environment variable, as Program.RunAsync does.
    public void ExcludeCurrentDirectory_AppliesToWinappButNotToProgramsItStarts()
    {
        if (Environment.GetEnvironmentVariable(ExecutableSearch.NoCurrentDirectoryVariable, EnvironmentVariableTarget.User) is not null
            || Environment.GetEnvironmentVariable(ExecutableSearch.NoCurrentDirectoryVariable, EnvironmentVariableTarget.Machine) is not null)
        {
            Assert.Inconclusive("This machine sets NoDefaultCurrentDirectoryInExePath itself, so programs winapp starts keep it.");
        }

        ExecutableSearch.ExcludeCurrentDirectory();
        var child = new System.Diagnostics.ProcessStartInfo(@"C:\Windows\System32\cmd.exe");
        ExecutableSearch.ApplyToChild(child);

        Assert.IsNotNull(Environment.GetEnvironmentVariable(ExecutableSearch.NoCurrentDirectoryVariable));
        Assert.IsFalse(child.Environment.ContainsKey(ExecutableSearch.NoCurrentDirectoryVariable));
    }

    [TestMethod]
    [DoNotParallelize] // Changes the process-wide current directory.
    public async Task RunDotnetCommandAsync_FromFolderHoldingAnotherDotnetExe_RunsTheInstalledSdk()
    {
        // Windows searches the caller's current directory before PATH for a program named without a
        // folder, so this other "dotnet.exe" (a copy of hostname.exe) would run if winapp used a bare name.
        var folder = Directory.CreateDirectory(Path.Join(Path.GetTempPath(), $"winappDotNetHost_{Guid.NewGuid():N}"));
        var original = Environment.CurrentDirectory;
        try
        {
            var other = Path.Join(folder.FullName, DotNetHost.ExecutableName);
            File.Copy(Path.Join(Environment.SystemDirectory, "hostname.exe"), other);
            Environment.CurrentDirectory = folder.FullName;

            var resolved = DotNetHost.GetPath();
            var (exitCode, output, error) = await new DotNetService().RunDotnetCommandAsync(
                folder, ["--version"], cancellationToken: TestContext.CancellationToken);

            Assert.IsFalse(string.Equals(resolved, other, StringComparison.OrdinalIgnoreCase));
            Assert.AreEqual(0, exitCode, $"dotnet --version failed. stdout: {output} stderr: {error}");
            Assert.IsTrue(Version.TryParse(output.Trim().Split('-')[0], out _), $"Expected an SDK version, got '{output.Trim()}'.");
        }
        finally
        {
            Environment.CurrentDirectory = original;
            folder.Delete(recursive: true);
        }
    }
}

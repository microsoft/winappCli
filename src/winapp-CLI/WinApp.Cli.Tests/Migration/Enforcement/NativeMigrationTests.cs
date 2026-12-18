// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Text.Json;
using WinAppMigration.Enforcement;

namespace UwpMigration.Enforcement.Tests;

[TestClass]
public sealed class NativeMigrationTests
{
    [TestMethod]
    public async Task PublishedDevelopmentBuildsAndRunsUsingOnlyTheRenamedHostExecutable()
    {
        var executable = RequirePublishedCli();
        using var fixture = await MigrationTestFixture.CreateAsync();
        var relocated = fixture.Path("integrated-host.exe");
        File.Copy(executable, relocated);
        await File.WriteAllBytesAsync(fixture.Path("winapp.exe"), []);
        await File.WriteAllTextAsync(fixture.Path("Target.csproj"),
            """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup></Project>""");
        await File.WriteAllTextAsync(fixture.Path("Program.cs"), "System.Threading.Thread.Sleep(30000);");
        await TodoExecutionService.RecordImplementationAsync(
            fixture.Root, "UWMIG014", "implemented", "Controlled SDK build fixture, not a migrated application.");
        Process? application = null;
        var ownedApplication = false;
        try
        {
            var run = await InvokeAsync(fixture,
                ["dev", "run", fixture.Root.FullName, "--configuration", "Release"], relocated);
            using var result = JsonDocument.Parse(run.Output);
            if (result.RootElement.TryGetProperty("ProcessId", out var processId))
            {
                application = Process.GetProcessById(processId.GetInt32());
                var expected = Directory.EnumerateFiles(fixture.Path("bin"), "Target.exe", SearchOption.AllDirectories).Single();
                ownedApplication = string.Equals(expected, application.MainModule?.FileName, StringComparison.OrdinalIgnoreCase);
            }
            Assert.AreEqual(0, run.ExitCode, run.Error + run.Output);
            Assert.IsTrue(result.RootElement.GetProperty("Success").GetBoolean());
            Assert.IsTrue(ownedApplication, "The launched process must be the test fixture's built executable.");
            Assert.IsTrue(Directory.EnumerateFiles(fixture.Path("bin"), "Target.dll", SearchOption.AllDirectories).Any());
        }
        finally
        {
            if (application is not null)
            {
                using (application)
                {
                    if (ownedApplication && !application.HasExited)
                    {
                        application.Kill();
                        await application.WaitForExitAsync();
                    }
                }
            }
        }
    }

    [TestMethod]
    public async Task PublishedTodoCommandsPersistImplementationAndDiscovery()
    {
        RequirePublishedCli();
        using var fixture = await MigrationTestFixture.CreateAsync();
        var status = await InvokeAsync(fixture, ["todo", "status", fixture.Root.FullName]);
        Assert.AreEqual(0, status.ExitCode, status.Error + status.Output);
        using (var index = JsonDocument.Parse(status.Output))
        {
            Assert.AreEqual(1, index.RootElement.GetProperty("entries")[0].GetProperty("value")
                .GetProperty("todoProgress").GetProperty("pendingFirstPass").GetInt32());
        }
        const string summary = "Preserved the source selection behavior.";
        var record = await InvokeAsync(fixture,
            ["todo", "record", fixture.Root.FullName, "UWMIG014", "--outcome", "implemented", "--summary", summary]);
        Assert.AreEqual(0, record.ExitCode, record.Error + record.Output);
        var show = await InvokeAsync(fixture, ["todo", "show", fixture.Root.FullName, "UWMIG014"]);
        Assert.AreEqual(0, show.ExitCode, show.Error + show.Output);
        Assert.Contains(summary, show.Output);
        var updated = await InvokeAsync(fixture, ["todo", "status", fixture.Root.FullName]);
        Assert.AreEqual(0, updated.ExitCode, updated.Error + updated.Output);
        using (var index = JsonDocument.Parse(updated.Output))
        {
            Assert.AreEqual(0, index.RootElement.GetProperty("entries")[0].GetProperty("value")
                .GetProperty("todoProgress").GetProperty("pendingFirstPass").GetInt32());
        }
        await File.WriteAllTextAsync(fixture.Path("evidence.txt"), "Discovered a source callback.");
        var discover = await InvokeAsync(fixture,
            ["todo", "discover", fixture.Root.FullName, "DISC1", "--category", "fixture", "--priority", "required",
                "--summary", "Preserve the source callback.", "--reason", "The source callback still needs implementation.",
                "--phase", "implementation", "--signature", "native-fixture", "--evidence", "evidence.txt"]);
        Assert.AreEqual(0, discover.ExitCode, discover.Error + discover.Output);
        using var discovered = JsonDocument.Parse(discover.Output);
        Assert.AreEqual("DISC1", discovered.RootElement.GetProperty("id").GetString());
    }

    private static string RequirePublishedCli()
    {
        var executable = Environment.GetEnvironmentVariable("WINAPP_MIGRATE_TEST_PUBLISHED_CLI");
        if (string.IsNullOrEmpty(executable))
        {
            executable = WinApp.Cli.Tests.WinappTestBinary.Resolve();
            if (string.Equals(Path.GetDirectoryName(executable), Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
                StringComparison.OrdinalIgnoreCase))
            {
                Assert.Inconclusive("Publish the NativeAOT CLI with scripts\\build-cli.ps1 to run the published migration cases.");
            }
        }
        Assert.IsTrue(File.Exists(executable), $"Published executable not found: {executable}");
        return executable;
    }

    private static readonly string[] MigrationCommandPrefix = ["migrate", "uwp"];

    private static async Task<EnforcementProcessResult> InvokeAsync(
        MigrationTestFixture fixture, IReadOnlyList<string> arguments, string? executableOverride = null)
    {
        var start = new ProcessStartInfo(executableOverride ?? RequirePublishedCli())
        {
            WorkingDirectory = fixture.Root.FullName,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.Environment.Remove("WINAPP_MIGRATE_WINAPP_PATH");
        foreach (var argument in MigrationCommandPrefix.Concat(arguments))
        {
            start.ArgumentList.Add(argument);
        }
        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
        return new(process.ExitCode, await output, await error);
    }
}

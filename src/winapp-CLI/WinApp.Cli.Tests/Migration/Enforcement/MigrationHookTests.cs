// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UwpMigration.Enforcement.Tests;

[TestClass]
public sealed class MigrationHookTests
{
    [TestMethod]
    public async Task GuardRequiresTheMigrationGatewayWithoutRestrictingOtherWorkspaces()
    {
        using var fixture = await HookFixture.CreateAsync();
        const string directCommand = "winapp --caller copilot run . --detach --json";
        var outside = await fixture.InvokeAsync(directCommand, fixture.Outside, "outside-session");
        Assert.AreEqual(0, outside.ExitCode, outside.Error);
        Assert.AreEqual("{}", outside.Output.Trim());

        var blocked = await fixture.InvokeAsync(directCommand, fixture.Target, "migration-session");
        Assert.AreEqual(0, blocked.ExitCode, blocked.Error);
        Assert.AreEqual("deny", JsonNode.Parse(blocked.Output)!["permissionDecision"]!.GetValue<string>());

        var gateway = await fixture.InvokeAsync(
            "winapp --caller copilot migrate uwp dev run .", fixture.Target, "migration-session");
        Assert.AreEqual(0, gateway.ExitCode, gateway.Error);
        Assert.AreEqual("{}", gateway.Output.Trim());
    }

    private static string PluginRoot([CallerFilePath] string testFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(testFile)!, "..", "..", "..", "..", "..", "plugins", "winapp"));

    private sealed class HookFixture : IDisposable
    {
        internal DirectoryInfo Target { get; } = TestDirectories.Create("hook-target");
        internal DirectoryInfo Outside { get; } = TestDirectories.Create("hook-outside");
        private DirectoryInfo PluginData { get; } = TestDirectories.Create("hook-plugin-data");

        internal static async Task<HookFixture> CreateAsync()
        {
            var fixture = new HookFixture();
            try
            {
                await File.WriteAllTextAsync(Path.Combine(fixture.Target.FullName, "migration-report.json"), """
                    {
                      "schemaVersion": "2.0",
                      "source": { "root": "C:\\source", "projectFile": "Source.csproj" },
                      "target": { "root": ".", "projectFile": "Target.csproj" }
                    }
                    """);
                return fixture;
            }
            catch
            {
                fixture.Dispose();
                throw;
            }
        }

        internal async Task<HookResult> InvokeAsync(string command, DirectoryInfo workingDirectory, string sessionId)
        {
            var startInfo = new ProcessStartInfo("pwsh")
            {
                WorkingDirectory = workingDirectory.FullName,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var argument in new[]
            {
                "-NoProfile", "-NonInteractive", "-File",
                Path.Combine(PluginRoot(), "com.github.copilot", "hooks", "guard-skill-execution.ps1"),
                "-ContractPath", Path.Combine(PluginRoot(), "skills", "uwp-to-winapp", "skill-execution-contract.json")
            })
            {
                startInfo.ArgumentList.Add(argument);
            }
            startInfo.Environment["COPILOT_PLUGIN_DATA"] = PluginData.FullName;
            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("PowerShell hook process did not start.");
            await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new
            {
                sessionId,
                cwd = workingDirectory.FullName,
                toolName = "powershell",
                toolArgs = new { command }
            }));
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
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

        public void Dispose()
        {
            TestDirectories.Delete(Target);
            TestDirectories.Delete(Outside);
            TestDirectories.Delete(PluginData);
        }
    }

    private sealed record HookResult(int ExitCode, string Output, string Error);
}

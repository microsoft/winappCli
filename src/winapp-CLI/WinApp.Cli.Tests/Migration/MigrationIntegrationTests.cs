// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using UwpMigration.Enforcement.Tests;
using WinApp.Cli.Commands;
using WinAppMigration.Enforcement;

namespace WinApp.Cli.Tests;

[TestClass]
[DoNotParallelize]
public sealed class MigrationIntegrationTests : BaseCommandTests
{
    private readonly UwpMigration.Mechanical.Tests.FakeProcessRunner dotnet = new();
    private readonly DevelopmentProcessRunner host = new(new EnforcementProcessResult(23,
        """{"created":false,"error":"Controlled host template failure."}""", "Controlled host template stderr."));

    protected override IServiceCollection ConfigureServices(IServiceCollection services) => services
        .AddSingleton<UwpMigration.Mechanical.IProcessRunner>(dotnet)
        .AddSingleton<IEnforcementProcessRunner>(host);

    [TestMethod]
    public async Task CreateUsesTheCurrentHostTemplateLifecycleAndPreservesItsFailure()
    {
        var source = _tempDirectory.CreateSubdirectory("LegacyApp");
        await File.WriteAllTextAsync(Path.Combine(source.FullName, "LegacyApp.csproj"),
            """<Project><PropertyGroup><TargetPlatformIdentifier>UAP</TargetPlatformIdentifier><TargetPlatformVersion>10.0.19041.0</TargetPlatformVersion></PropertyGroup></Project>""",
            TestContext.CancellationToken);
        var target = Path.Combine(_tempDirectory.FullName, "TargetApp");
        var original = Console.Out;
        using var output = new StringWriter();
        try
        {
            Console.SetOut(output);
            var exitCode = await ParseAndInvokeWithCaptureAsync(GetRequiredService<MigrationCommand>(),
                ["uwp", "create", source.FullName, "--output", target]);
            Assert.AreEqual(1, exitCode, output.ToString());
            Assert.HasCount(1, host.Calls);
            Assert.AreEqual(Environment.ProcessPath, host.Executables.Single());
            Assert.AreEqual(_tempDirectory.FullName, host.WorkingDirectories.Single().FullName);
            var arguments = host.Calls.Single();
            Assert.AreEqual("new", arguments[0]);
            Assert.Contains("--template", arguments);
            Assert.Contains("winui", arguments);
            Assert.Contains("--use-defaults", arguments);
            Assert.Contains("--json", arguments);
            Assert.Contains("Controlled host template failure.", output.ToString());
            Assert.Contains("Controlled host template stderr.", output.ToString());
            Assert.IsEmpty(dotnet.CommandCalls);
            Assert.IsFalse(Directory.Exists(target));
            Assert.IsFalse(Directory.EnumerateDirectories(_tempDirectory.FullName)
                .Any(path => Path.GetFileName(path).StartsWith(".TargetApp.", StringComparison.Ordinal)));
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    [TestMethod]
    public async Task TodoOutputStaysJsonOnColdStartWithLeadingGlobalOptions()
    {
        using var fixture = await MigrationTestFixture.CreateAsync();
        var originalCaller = Environment.GetEnvironmentVariable("WINAPP_CLI_CALLER");
        try
        {
            var (stdout, stderr, exitCode) = await InvokeProgramAsync(
                ["--caller", "migration-integration", "migrate", "uwp", "todo", "status", fixture.Root.FullName],
                coldCache: true);
            Assert.AreEqual(0, exitCode, stderr + stdout);
            using var document = JsonDocument.Parse(stdout);
            Assert.AreEqual("1.0", document.RootElement.GetProperty("schemaVersion").GetString());
            Assert.IsFalse(document.RootElement.GetProperty("hasMore").GetBoolean());
            Assert.IsEmpty(stderr);
        }
        finally
        {
            Environment.SetEnvironmentVariable("WINAPP_CLI_CALLER", originalCaller);
        }
    }
}

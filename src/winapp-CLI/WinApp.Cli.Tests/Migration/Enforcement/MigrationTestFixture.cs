// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using UwpMigration.Contracts;
using UwpMigration.Mechanical;
using WinAppMigration.Enforcement;

namespace UwpMigration.Enforcement.Tests;

internal sealed class MigrationTestFixture : IDisposable
{
    internal DirectoryInfo Root { get; } = TestDirectories.Create("migration-runtime");
    internal string Path(string relative) => System.IO.Path.Combine(Root.FullName, relative);

    internal static async Task<MigrationTestFixture> CreateAsync()
    {
        var fixture = new MigrationTestFixture();
        try
        {
            await File.WriteAllTextAsync(fixture.Path("Target.csproj"), "<Project />");
            await fixture.SaveReportAsync(new MigrationReport
            {
                Source = new() { Root = fixture.Root.FullName, ProjectFile = "Source.csproj" },
                Target = new() { Root = fixture.Root.FullName, ProjectFile = "Target.csproj" },
                Todos =
                [
                    new()
                    {
                        Id = "UWMIG014", Category = "navigation-view-item-template", Priority = "required",
                        Summary = "Preserve source item presentation.", Reason = "Keep the source selection behavior.",
                        Locations = [new() { Path = "MainPage.xaml" }]
                    }
                ]
            });
            return fixture;
        }
        catch
        {
            fixture.Dispose();
            throw;
        }
    }

    internal async Task SaveReportAsync(MigrationReport report)
    {
        MigrationReportPreparation.Prepare(report);
        await MigrationReportStore.WriteAtomicAsync(Path("migration-report.json"), report, CancellationToken.None);
    }

    public void Dispose() => TestDirectories.Delete(Root);
}

internal sealed class DevelopmentProcessRunner(params EnforcementProcessResult[] results) : IEnforcementProcessRunner
{
    internal List<IReadOnlyList<string>> Calls { get; } = [];
    internal List<string> Executables { get; } = [];
    internal List<DirectoryInfo> WorkingDirectories { get; } = [];

    public Task<EnforcementProcessResult> RunAsync(string executable, DirectoryInfo workingDirectory,
        IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
    {
        Calls.Add(arguments.ToArray());
        Executables.Add(executable);
        WorkingDirectories.Add(workingDirectory);
        if (Calls.Count > results.Length)
        {
            throw new InvalidOperationException("The test did not configure a process result for this invocation.");
        }

        return Task.FromResult(results[Calls.Count - 1]);
    }
}

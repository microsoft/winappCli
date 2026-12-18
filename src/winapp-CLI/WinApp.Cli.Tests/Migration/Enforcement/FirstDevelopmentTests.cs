// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using WinAppMigration.Enforcement;

namespace UwpMigration.Enforcement.Tests;

[TestClass]
public sealed class FirstDevelopmentTests
{
    [TestMethod]
    public async Task BuildRequiresTodoImplementationBeforeTheFirstDevelopment()
    {
        using var fixture = await MigrationTestFixture.CreateAsync();
        var process = new DevelopmentProcessRunner(new EnforcementProcessResult(0, "{}", ""));
        var runner = new UwpDevelopmentRunner(process);
        var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => runner.BuildAsync(fixture.Root, new()));
        Assert.Contains("UWMIG014", error.Message);
        Assert.IsEmpty(process.Calls);

        await TodoExecutionService.RecordImplementationAsync(
            fixture.Root, "UWMIG014", "failed", "The source implementation is still incomplete.");
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => runner.BuildAsync(fixture.Root, new()));
        Assert.IsEmpty(process.Calls);

        await TodoExecutionService.RecordImplementationAsync(
            fixture.Root, "UWMIG014", "implemented", "Preserved the source selection behavior.");
        Assert.IsTrue((await runner.BuildAsync(fixture.Root, new())).Success);
        Assert.HasCount(1, process.Calls);
        var status = await TodoExecutionService.StatusAsync(fixture.Root);
        Assert.AreEqual(0, status.PendingFirstPass);
        Assert.IsNotNull(status.FirstDevelopmentStartedAt);
    }
}

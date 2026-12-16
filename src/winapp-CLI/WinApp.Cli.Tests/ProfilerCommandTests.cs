// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.Extensions.DependencyInjection;
using WinApp.Cli.Commands;
using WinApp.Cli.Services;

namespace WinApp.Cli.Tests;

[TestClass, DoNotParallelize]
public class ProfilerCommandTests : BaseCommandTests
{
    [TestMethod]
    public void OnlyRecognizesTheVerbAtACommandBoundary()
    {
        Assert.AreEqual(5, ProfilerCommand.FindVerb(["--caller", "profiler", "--project-framework=test", "-q", "false", "profiler", "--"]));
        Assert.AreEqual(-1, ProfilerCommand.FindVerb(["--caller", "profiler", "--help"]));
        Assert.AreEqual(-1, ProfilerCommand.FindVerb(["run", "--", "profiler"]));
        Assert.AreEqual(-1, ProfilerCommand.FindVerb(["profiler-extra"]));
        Assert.AreEqual(-1, ProfilerCommand.FindVerb(["--caller-extra=test", "profiler"]));
    }

    [TestMethod]
    public async Task ProfilerHelpReachesOnlyTheBuilderEvenWithHostLookingTail()
    {
        var builds = 0;
        var cache = new ProfilerToolCache(GetRequiredService<IWinappDirectoryService>())
        {
            Build = (_, _, _, _) => { builds++; throw new IOException("simulated offline build"); },
        };
        int result = await Program.RunAsync(["-v", "profiler", "--help", "--cli-schema", "--json"], services =>
        {
            services.AddSingleton(cache);
            services.AddSingleton<IUpdateNotificationService>(_ => throw new AssertFailedException("Unexpected update check"));
            services.AddSingleton<IFirstRunService>(_ => throw new AssertFailedException("Unexpected notice"));
        });
        Assert.AreEqual(1, result);
        Assert.AreEqual(1, builds);
    }

    [TestMethod]
    public async Task DiscoveryNeverResolvesProfilerCache()
    {
        foreach (string[] args in new string[][] { ["--help"], ["--cli-schema"], ["complete"], ["perf", "--help"], ["profiler-extra"], ["--on", "sandbox", "profiler"] })
        {
            var result = await Program.RunAsync(args, services =>
            {
                services.AddSingleton<IWinappDirectoryService>(GetRequiredService<IWinappDirectoryService>());
                services.AddSingleton<IUpdateNotificationService>(new NoUpdate());
                services.AddSingleton<ProfilerToolCache>(_ => throw new AssertFailedException("Unexpected cache lookup"));
            });
            Assert.AreEqual(args[0] is "profiler-extra" or "--on", result != 0);
        }
        Assert.IsFalse(Directory.Exists(Path.Combine(_testCacheDirectory.FullName, "tools", "WinUIProfiler")));
    }

    private sealed class NoUpdate : IUpdateNotificationService { public void CheckAndNotify() { } }
}

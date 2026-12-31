// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using WinApp.Cli.Services;

namespace WinApp.Cli.Tests;

[TestClass]
public class ProfilerToolCacheTests : BaseCommandTests
{
    private ProfilerToolCache Cache(Func<string, string, string, CancellationToken, Task> build) =>
        new(GetRequiredService<IWinappDirectoryService>()) { Build = build };

    private static Task Publish(string stage, string output, string arch, CancellationToken token)
    {
        foreach (var file in ProfilerToolCache.RequiredFiles().Append("runtime-extra.dll"))
        {
            var path = Path.Combine(output, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "fixture");
        }
        return Task.CompletedTask;
    }

    [TestMethod]
    public async Task ConcurrentCallersPublishOnceAndWarmCallNeedsNoBuilder()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        async Task Build(string stage, string output, string arch, CancellationToken token)
        {
            Interlocked.Increment(ref calls);
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            await Publish(stage, output, arch, token);
        }
        var first = Cache(Build).ResolveAsync(timeout.Token);
        await entered.Task.WaitAsync(timeout.Token);
        var second = Cache(Build).ResolveAsync(timeout.Token);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var waiter = Cache(Build).ResolveAsync(canceled.Token);
        canceled.Cancel();
        try { await waiter; Assert.Fail("A canceled waiter resolved an unpublished entry."); }
        catch (OperationCanceledException) { }
        release.SetResult();
        var paths = await Task.WhenAll(first, second).WaitAsync(timeout.Token);
        Assert.AreEqual(1, calls);
        Assert.AreEqual(paths[0], paths[1]);
        Assert.AreEqual(paths[0], await Cache((_, _, _, _) => throw new AssertFailedException("Warm build")).ResolveAsync(timeout.Token));
    }

    [TestMethod]
    public async Task FailedAndIncompleteRepairsLeaveOtherEntriesAlone()
    {
        var token = TestContext.CancellationToken;
        var good = Cache(Publish);
        var exe = await good.ResolveAsync(token);
        var entry = Path.GetDirectoryName(exe)!;
        var sibling = Directory.CreateDirectory(entry + "-other").FullName;
        File.WriteAllText(Path.Combine(sibling, "keep"), "keep");
        File.Delete(Path.Combine(entry, "runtime-extra.dll"));
        foreach (var failBuild in new[] { true, false })
        {
            var broken = Cache((_, output, _, _) =>
            {
                File.WriteAllText(Path.Combine(output, ProfilerToolCache.Executable), "partial");
                if (failBuild) { throw new IOException("build failed"); }
                return Task.CompletedTask;
            });
            try { await broken.ResolveAsync(token); Assert.Fail("Published an incomplete build"); }
            catch (Exception ex) when (ex is IOException or InvalidDataException) { }
            Assert.AreEqual("fixture", File.ReadAllText(exe));
        }
        Assert.AreEqual(exe, await good.ResolveAsync(token));
        Assert.IsTrue(File.Exists(Path.Combine(entry, "runtime-extra.dll")));
        Assert.AreEqual("keep", File.ReadAllText(Path.Combine(sibling, "keep")));
    }
}

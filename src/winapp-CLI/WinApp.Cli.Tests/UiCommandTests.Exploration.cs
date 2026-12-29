// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using WinApp.Cli.Commands;
using System.Diagnostics;
using System.Text.Json;
using WinApp.UIAutomation.Probe;
using WinApp.UIAutomation.Probe.Exploration;

namespace WinApp.Cli.Tests;

public partial class UiCommandTests
{
    [TestMethod]
    public async Task ExploreStart_MissingTarget_FailsBeforeDesktopCoordination()
    {
        var command = GetRequiredService<UiExploreStartCommand>();
        var exit = await ParseAndInvokeWithCaptureAsync(command, ["--output", Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), "--json"]);
        Assert.AreEqual(1, exit);
        AssertJsonErrorCode("missing_app");
    }

    [TestMethod]
    public async Task ExploreNext_MissingSession_FailsWithoutResolvingTarget()
    {
        var command = GetRequiredService<UiExploreNextCommand>();
        var exit = await ParseAndInvokeWithCaptureAsync(command, [Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json"), "--json"]);
        Assert.AreEqual(1, exit);
        AssertJsonErrorCode("invalid_arguments");
    }

    [TestMethod]
    [DataRow("--max-actions", "0")]
    [DataRow("--max-states", "-1")]
    [DataRow("--max-pages", "-1")]
    [DataRow("--timeout", "0")]
    public async Task ExploreStart_InvalidBudgets_FailLocally(string option, string value)
    {
        var command = GetRequiredService<UiExploreStartCommand>();
        var exit = await ParseAndInvokeWithCaptureAsync(command,
            ["-a", "TestApp", "--output", Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), option, value, "--json"]);
        Assert.AreEqual(1, exit);
        AssertJsonErrorCode("invalid_arguments");
    }

    [TestMethod]
    public async Task ExploreNext_PendingState_ReturnsTokenAndPinnedWindowAsJson()
    {
        var path = WriteExplorationSession("awaiting_completion", "pending");
        try
        {
            var exit = await ParseAndInvokeWithCaptureAsync(GetRequiredService<UiExploreNextCommand>(), [path, "--json"]);
            Assert.AreEqual(0, exit);
            using var json = JsonDocument.Parse(TestAnsiConsole.Output);
            Assert.AreEqual("awaiting_completion", json.RootElement.GetProperty("status").GetString());
            Assert.AreEqual("test:0000", json.RootElement.GetProperty("state").GetString());
            Assert.AreEqual(456L, json.RootElement.GetProperty("hwnd").GetInt64());
            Assert.AreEqual(0, json.RootElement.GetProperty("actions").GetInt32());
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); }
    }

    [TestMethod]
    public async Task ExploreComplete_RepeatedConfirmation_DoesNotAdvance()
    {
        var path = WriteExplorationSession("ready", "consumed");
        try
        {
            var exit = await ParseAndInvokeWithCaptureAsync(GetRequiredService<UiExploreCompleteCommand>(), [path, "test:0000", "--json"]);
            Assert.AreEqual(0, exit);
            using var json = JsonDocument.Parse(TestAnsiConsole.Output);
            Assert.AreEqual("ready", json.RootElement.GetProperty("status").GetString());
            Assert.AreEqual(1, json.RootElement.GetProperty("states").GetInt32());
            Assert.AreEqual(0, json.RootElement.GetProperty("actions").GetInt32());
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); }
    }

    [TestMethod]
    public async Task ExploreFinish_UnknownAction_IsNotRestored()
    {
        var path = WriteExplorationSession("stopped", "pending", uncertain: true);
        try
        {
            var exit = await ParseAndInvokeWithCaptureAsync(GetRequiredService<UiExploreFinishCommand>(), [path, "--json"]);
            Assert.AreEqual(1, exit);
            using var json = JsonDocument.Parse(TestAnsiConsole.Output);
            Assert.AreEqual("not_attempted", json.RootElement.GetProperty("restoration").GetProperty("status").GetString());
            Assert.AreEqual("unknown", UiExploreSession.ReadReport(path).Actions.Single().Status);
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); }
    }

    private string WriteExplorationSession(string status, string stateStatus, bool uncertain = false)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"winapp-command-explore-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        using var process = Process.GetCurrentProcess();
        _fakeSystemQuery.ProcessIdForWindowResult = (uint)process.Id;
        _fakeSystemQuery.ForegroundWindowResult = 456;
        var observation = new UiExplorationSnapshot("[1]", "state", [], [], 640, 480, 96, []);
        var report = new UiExploreReport
        {
            Target = new ProbeWindowTarget(process.Id, 456, process.StartTime.ToUniversalTime()),
            Options = new UiExploreOptions(directory), Status = status, ActivePage = "window",
            DeadlineUtc = DateTime.UtcNow.AddMinutes(10), RestorationBaseline = observation, Checkpoint = observation,
            States = [new UiExploreState { Id = "test:0000", Page = "window", Observation = observation, Status = stateStatus }],
        };
        if (uncertain)
        {
            report.StopReason = "phase_timeout";
            report.Actions.Add(new UiExploreAction { Kind = "scroll-down", RuntimeId = "[2]" });
        }
        var path = Path.Combine(directory, "exploration.json");
        File.WriteAllText(path, JsonSerializer.Serialize(report, UiExploreJsonContext.Default.UiExploreReport));
        return path;
    }
}

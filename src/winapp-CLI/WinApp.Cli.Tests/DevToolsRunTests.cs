// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using WinApp.Cli.Commands;
using WinApp.Cli.ExecutionTargets.Abstractions;
using WinApp.Cli.ExecutionTargets.Orchestration;
using WinApp.Cli.Helpers;
using WinApp.Cli.Models;
using WinApp.Cli.Services;
using WinApp.Cli.Services.DevTools;
using WinApp.Cli.Services.DevTools.Comments;

namespace WinApp.Cli.Tests;

[TestClass]
public sealed class DevToolsRunTests() : BaseCommandTests(logLevel: Microsoft.Extensions.Logging.LogLevel.Warning), IDisposable
{
    private FakeMsixService _msix = null!;
    private FakeAppLauncherService _launcher = null!;
    private FakeProjectRunService _projects = null!;
    private FakeDebugOutputService _debug = null!;
    private FakePackageRegistrationService _registration = null!;
    private RecordingAttach _attach = null!;
    private FakeLaunchedProcess _process = null!;
    private ExecutionAliasResolver.AliasTarget _target = null!;
    private readonly UnusedTargetBackend _backend = new();
    private readonly List<(string? Root, bool Managed)> _environments = [];
    private readonly List<string> _order = [];

    protected override IServiceCollection ConfigureServices(IServiceCollection services)
    {
        _msix = new();
        _launcher = new();
        _projects = new();
        _debug = new();
        _registration = new();
        _attach = new(_order);
        return services
            .AddSingleton<IMsixService>(_msix)
            .AddSingleton<IAppLauncherService>(_launcher)
            .AddSingleton<IProjectRunService>(_projects)
            .AddSingleton<IDebugOutputService>(_debug)
            .AddSingleton<IPackageRegistrationService>(_registration)
            .AddSingleton<IDevToolsService>(_attach)
            .AddSingleton<IExecutionTargetBackend>(_backend)
            .AddSingleton<INugetService, FakeNugetService>();
    }

    private (string Input, string Manifest, string Output, string? Source) Prepare(string mode, bool packaged)
    {
        var output = _tempDirectory.CreateSubdirectory("output").FullName;
        var manifest = Path.Combine(output, "AppxManifest.xml");
        File.WriteAllText(manifest, RunCommandTests.TestManifestContent);
        var exe = Path.Combine(output, "TestApp.exe");
        File.WriteAllText(exe, "MZ");
        string input;
        string? source = null;
        if (mode == "folder")
        {
            input = output;
        }
        else
        {
            source = _tempDirectory.CreateSubdirectory("source").FullName;
            input = Path.Combine(source, mode == "project" ? "App.csproj" : "App.cs");
            File.WriteAllText(input, mode == "project" ? "<Project />" : "Console.WriteLine();");
            if (mode == "project")
            {
                _projects.BuildOutcome = new(new ProjectRunResolution(new FileInfo(input), output,
                    packaged ? null : exe, packaged ? ProjectPackaging.Packaged : ProjectPackaging.Unpackaged,
                    true, "x64", RunArguments: "--from-project"), 0);
            }
            else
            {
                _projects.SingleFileBuildOutcome = new(new SingleFileRunResolution(
                    new FileInfo(input), output, "TestApp.exe", "x64", "net10.0-windows10.0.19041.0", true,
                    packaged ? ProjectPackaging.Packaged : ProjectPackaging.Unpackaged, packaged ? null : exe, "--from-project",
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)), 0);
            }
        }

        _target = new("TestPackage_fakefamily", "TestPackage_fakefamily!TestApp", exe);
        _msix.FakeIdentityResult = new("TestPackage", "CN=TestPublisher", "TestApp")
        {
            InspectorAlias = new("winapp-inspector-unit.exe", _target, false),
        };
        ResetOwnedProcess();
        _launcher.LaunchOverride = () => { _order.Add("launch"); return _process; };
        var aliasLauncher = GetRequiredService<InspectorAliasLauncher>();
        aliasLauncher.ProxyExists = _ => true;
        aliasLauncher.ReadTarget = _ => _target;
        GetRequiredService<RunCommand.Handler>().CreateDevToolsEnvironment = (root, managed) =>
        {
            _order.Add("environment");
            _environments.Add((root, managed));
            return DevToolsArtifacts.ComposeLaunchEnvironment(root, managed ? @"C:\owned\WinApp.DevTools.Managed.dll" : null,
                @"C:\source\WinApp.DevTools.Managed.dll", @"C:\developer\diagnostics.dll");
        };
        return (input, manifest, output, source);
    }

    private void ResetOwnedProcess(uint pid = 12345) => _process = new(pid, 0)
    {
        HasExited = false,
        StartTicksUtc = DateTime.UtcNow.Ticks,
        PackageFamilyName = _target.PackageFamilyName,
        ApplicationUserModelId = _target.ApplicationUserModelId,
        ExecutablePath = _target.TargetExecutable,
    };

    private Task<int> Run(string input, params string[] options) =>
        ParseAndInvokeWithCaptureAsync(GetRequiredService<RunCommand>(), [input, .. options]);

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task NativeAot_InspectsWithoutManagedStartupHooks(bool packaged)
    {
        var app = Prepare("project", packaged);
        var recipe = Path.Combine(app.Output, "App.build.appxrecipe");
        _projects.AotOutcome = new(_projects.BuildOutcome!.Resolution! with
        {
            IsAot = true,
            AppxManifestPath = packaged ? app.Manifest : null,
            AppxRecipePath = packaged ? recipe : null,
        }, 0);
        _attach.Result = DevToolsConnection.Ok(3, true);

        Assert.AreEqual(0, await Run(app.Input, "--aot", "--devtools", "on", "--detach"), TestAnsiConsole.Output);
        Assert.AreEqual((app.Source, false), _environments.Single());
        Assert.IsFalse(_launcher.LastEnvironment!.ContainsKey("DOTNET_STARTUP_HOOKS"));
        Assert.AreEqual("1", _launcher.LastEnvironment["ENABLE_XAML_DIAGNOSTICS_SOURCE_INFO"]);
        Assert.HasCount(1, _attach.Calls);
        Assert.IsEmpty(_projects.BuildOptions);
        Assert.HasCount(1, _projects.AotOptions);
        if (packaged)
        {
            Assert.AreEqual(recipe, _msix.AddLooseLayoutRecipeCalls.Single());
            Assert.IsNotNull(_msix.AddLooseLayoutInspectorRequests.Single());
            Assert.IsFalse(_msix.AddLooseLayoutEnsureAliasCalls.Single());
        }
    }

    [TestMethod]
    public async Task Correction_CancelledConnect_CannotDetachSuccessfully()
    {
        var app = Prepare("folder", true);
        using var cancellation = new CancellationTokenSource();
        _attach.OnConnect = cancellation.Cancel;
        var exit = await GetRequiredService<RunCommand.Handler>().InvokeAsync(
            GetRequiredService<RunCommand>().Parse([app.Input, "--devtools", "on", "--detach", "--json"]), cancellation.Token);
        Assert.AreNotEqual(0, exit);
        Assert.IsTrue(_process.Killed);
        Assert.IsTrue(_process.Disposed);
        Assert.IsFalse(TestAnsiConsole.Output.Contains("\"ProcessId\"", StringComparison.Ordinal));
    }

    public static IEnumerable<object[]> OverlayModes
    {
        get
        {
            foreach (var (mode, packaged) in new[] { ("folder", true), ("project", true), ("single", true), ("project", false), ("single", false) })
            {
                foreach (var json in new[] { false, true })
                {
                    foreach (var noOverlay in new[] { false, true })
                    {
                        foreach (var explicitLocal in new[] { false, true })
                        {
                            yield return [mode, packaged, json, noOverlay, explicitLocal];
                        }
                    }
                }
            }
        }
    }

    [TestMethod]
    [DynamicData(nameof(OverlayModes))]
    public async Task ActualMode_AttachesBeforeDetach_WithOwnedEnvironmentAndStdio(string mode, bool packaged, bool json, bool noOverlay, bool explicitLocal)
    {
        var app = Prepare(mode, packaged);
        _attach.Result = DevToolsConnection.Ok(3, !noOverlay);
        string[] manifest = mode == "single" && packaged ? ["--manifest", app.Manifest] : [];
        string[] format = json ? ["--json"] : [];
        var devToolsMode = noOverlay ? "headless" : "on";
        string[] target = explicitLocal ? ["--on", "local"] : [];
        var exit = await ParseAndInvokeWithCaptureAsync(GetRequiredService<WinAppRootCommand>(),
            ["run", app.Input, "--devtools", devToolsMode, "--detach", .. target, .. format, .. manifest, "--", "space value", "tail"]);
        Assert.AreEqual(0, exit, TestAnsiConsole.Output);
        Assert.AreEqual(0, _backend.Calls);
        Assert.AreSequenceEqual(new List<string> { "environment", "launch", "attach" }, _order);
        Assert.AreEqual((app.Source, mode != "folder"), _environments.Single());
        Assert.AreEqual(LaunchStdioMode.Suppress, _launcher.LastLaunchStdioMode);
        Assert.AreEqual("1", _launcher.LastEnvironment!["ENABLE_XAML_DIAGNOSTICS_SOURCE_INFO"]);
        Assert.IsNull(_launcher.LastEnvironment["WINAPP_WATCH_PID"]);
        Assert.IsFalse(_launcher.LastEnvironment.ContainsKey("DOTNET_MODIFIABLE_ASSEMBLIES"));
        var launch = _launcher.LaunchExecutableCalls.Single();
        Assert.Contains("\"space value\"", launch.Arguments!);
        if (!packaged)
        {
            Assert.StartsWith("--from-project ", launch.Arguments!);
        }
        Assert.AreEqual(packaged ? app.Output : _tempDirectory.FullName, launch.WorkingDirectory);
        Assert.AreEqual(0, _launcher.LaunchCalls.Count);
        Assert.AreEqual((12345u, !noOverlay, DevToolsAccess.Mutation), _attach.Calls.Single());
        Assert.IsTrue(_process.Disposed);
        Assert.IsFalse(_process.Killed);
        Assert.AreEqual(packaged ? 1 : 0, _msix.AddLooseLayoutInspectorRequests.Count);
        if (packaged)
        {
            Assert.IsNotNull(_msix.AddLooseLayoutInspectorRequests.Single());
            Assert.IsFalse(_msix.AddLooseLayoutEnsureAliasCalls.Single(), "Only the staged inspector alias is requested.");
        }
        if (json)
        {
            using var document = JsonDocument.Parse(TestAnsiConsole.Output);
            Assert.AreEqual(12345u, document.RootElement.GetProperty("ProcessId").GetUInt32());
            Assert.IsFalse(document.RootElement.TryGetProperty("Error", out _));
            var devTools = document.RootElement.GetProperty("devTools");
            Assert.AreEqual(3, devTools.GetProperty("nodeCount").GetInt32());
            Assert.AreEqual(!noOverlay, devTools.GetProperty("overlayShown").GetBoolean());
            Assert.AreEqual("local", devTools.GetProperty("comments").GetString());
            Assert.IsFalse(devTools.TryGetProperty("sourceSnapshot", out _));
        }
        else
        {
            Assert.Contains("12345", TestAnsiConsole.Output);
            Assert.Contains("Next: winapp devtools inspect -a 12345", TestAnsiConsole.Output);
        }
    }

    [TestMethod]
    [DataRow("folder", true, false)]
    [DataRow("folder", true, true)]
    [DataRow("project", true, false)]
    [DataRow("project", true, true)]
    [DataRow("project", false, false)]
    [DataRow("project", false, true)]
    [DataRow("single", true, false)]
    [DataRow("single", true, true)]
    [DataRow("single", false, false)]
    [DataRow("single", false, true)]
    public async Task RemoteDevTools_DebugOutputFailsBeforeTargetProbeBuildRegistrationOrLaunch(string mode, bool packaged, bool json)
    {
        var app = Prepare(mode, packaged);
        string[] format = json ? ["--json"] : [];
        Assert.AreEqual(1, await ParseAndInvokeWithCaptureAsync(GetRequiredService<WinAppRootCommand>(),
            ["run", app.Input, "--devtools", "on", "--on", "sandbox", "--debug-output", .. format]));
        Assert.AreEqual(0, _backend.Calls);
        Assert.IsEmpty(_projects.BuildAndResolveCalls);
        Assert.IsEmpty(_projects.BuildAndResolveSingleFileCalls);
        Assert.IsEmpty(_msix.AddLooseLayoutCalls);
        Assert.IsEmpty(_launcher.LaunchExecutableCalls);
        Assert.IsEmpty(_launcher.LaunchCalls);
        Assert.IsEmpty(_attach.Calls);
        Assert.IsEmpty(_environments);
        var message = json ? TestAnsiConsole.Output : ConsoleStdErr.ToString();
        if (json)
        {
            using var document = JsonDocument.Parse(message);
            message = document.RootElement.GetProperty("Error").GetString()!;
            Assert.IsFalse(document.RootElement.TryGetProperty("ProcessId", out _));
        }
        Assert.Contains("does not support --with-alias, --debug-output or --unregister-on-exit", message);
    }

    private sealed class UnusedTargetBackend : IExecutionTargetBackend
    {
        public int Calls { get; private set; }
        public ExecutionTargetRef Target => new(ExecutionTargetRef.SandboxKind, ExecutionTargetRef.DefaultId);

        public Task<TargetSupportResult> ProbeSupportAsync(CancellationToken cancellationToken)
        {
            Calls++;
            throw new InvalidOperationException("DevTools must not probe a remote target.");
        }

        public Task<TargetConnection> EnsureConnectedAsync(EnsureTargetOptions options, CancellationToken cancellationToken)
        {
            Calls++;
            throw new InvalidOperationException("DevTools must not provision a remote target.");
        }

        public IReadOnlyDictionary<string, string> DescribeForDiagnostics() => new Dictionary<string, string>();
    }

    [TestMethod]
    [DataRow("folder", false)]
    [DataRow("folder", true)]
    [DataRow("project", false)]
    [DataRow("project", true)]
    [DataRow("single", false)]
    [DataRow("single", true)]
    public async Task BareDevTools_IsAParseErrorBeforeBuildOrRegistration(string mode, bool json)
    {
        var app = Prepare(mode, true);
        string[] format = json ? ["--json"] : [];
        Assert.AreNotEqual(0, await Run(app.Input, [.. format, "--devtools"]));
        Assert.AreEqual(0, _projects.BuildAndResolveCalls.Count);
        Assert.AreEqual(0, _projects.BuildAndResolveSingleFileCalls.Count);
        Assert.AreEqual(0, _msix.AddLooseLayoutCalls.Count);
        Assert.AreEqual(0, _launcher.LaunchExecutableCalls.Count);
        Assert.AreEqual(0, _attach.Calls.Count);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RequestedOverlayFailure_IsNotSuccessfulDetach(bool json)
    {
        var app = Prepare("folder", true);
        _attach.Result = DevToolsConnection.Ok(3, false, "Cannot find AcrylicBackgroundFillColorDefaultBrush.");
        string[] format = json ? ["--json"] : [];
        Assert.AreEqual(1, await Run(app.Input, ["--devtools", "on", "--detach", .. format]));
        Assert.IsTrue(_attach.Calls.Single().Overlay);
        Assert.IsTrue(_process.Disposed);
        Assert.IsFalse(_process.Killed);
        var message = json ? TestAnsiConsole.Output : ConsoleStdErr.ToString();
        if (json)
        {
            using var document = JsonDocument.Parse(message);
            message = document.RootElement.GetProperty("Error").GetString()!;
        }
        Assert.Contains("DevTools attached to process 12345", message);
        Assert.Contains("AcrylicBackgroundFillColorDefaultBrush", message);
        Assert.Contains("winapp devtools inspect -a 12345", message);
        Assert.Contains("--devtools headless", message);
    }
    [TestMethod]
    public async Task Folder_ManagedRuntimeConfig_ArmsBindingHostWithoutInventingSourceRoot()
    {
        var app = Prepare("folder", true);
        File.WriteAllText(Path.Combine(app.Output, "TestApp.runtimeconfig.json"), "{}");
        Assert.AreEqual(0, await Run(app.Input, "--devtools", "on", "--detach", "--json"));
        Assert.AreEqual((null, true), _environments.Single());
        Assert.IsTrue(_launcher.LastEnvironment!.ContainsKey("DOTNET_STARTUP_HOOKS"));
        Assert.IsFalse(_launcher.LastEnvironment.ContainsKey("WINAPP_DEVTOOLS_SOURCE_ROOT"));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Folder_RecipeMappedRuntimeConfig_PreservesManagedDetection(bool hasRuntimeConfig)
    {
        var app = Prepare("folder", true);
        var manifest = AppxManifestDocument.Load(app.Manifest);
        manifest.ApplicationExecutable = @"bin\TestApp.exe";
        manifest.Document.Root!.Add(new System.Xml.Linq.XElement(AppxManifestDocument.BuildNs + "Metadata",
            new System.Xml.Linq.XElement(AppxManifestDocument.BuildNs + "Item",
                new System.Xml.Linq.XAttribute("Name", "makepri.exe"))));
        manifest.Save(app.Manifest);
        var recipe = new System.Xml.Linq.XElement(System.Xml.Linq.XName.Get("Project", "http://schemas.microsoft.com/developer/msbuild/2003"));
        var ns = recipe.Name.Namespace;
        var files = new System.Xml.Linq.XElement(ns + "ItemGroup");
        recipe.Add(files);
        files.Add(new System.Xml.Linq.XElement(ns + "AppxPackagedFile",
            new System.Xml.Linq.XAttribute("Include", Path.Join(app.Output, "TestApp.exe")),
            new System.Xml.Linq.XElement(ns + "PackagePath", @"bin\TestApp.exe")));
        // A stale local file must not enable managed hooks when the recipe omits it.
        File.WriteAllText(Path.Join(app.Output, "TestApp.runtimeconfig.json"), "{}");
        if (hasRuntimeConfig)
        {
            files.Add(new System.Xml.Linq.XElement(ns + "AppxPackagedFile",
                new System.Xml.Linq.XAttribute("Include", Path.Join(app.Output, "TestApp.runtimeconfig.json")),
                new System.Xml.Linq.XElement(ns + "PackagePath", @"bin\TestApp.runtimeconfig.json")));
        }
        recipe.Save(Path.Join(app.Output, "App.build.appxrecipe"));

        Assert.AreEqual(0, await Run(app.Input, "--devtools", "on", "--detach", "--json"), TestAnsiConsole.Output);
        Assert.AreEqual((null, hasRuntimeConfig), _environments.Single());
        Assert.AreEqual(hasRuntimeConfig, _launcher.LastEnvironment!.ContainsKey("DOTNET_STARTUP_HOOKS"));
        Assert.IsFalse(_launcher.LastEnvironment.ContainsKey("WINAPP_DEVTOOLS_SOURCE_ROOT"));
        Assert.AreEqual("environment,launch,attach", string.Join(',', _order));
    }

    [TestMethod]
    [DataRow("--no-launch")]
    [DataRow("--without-alias")]
    public async Task IncompatibleOptions_FailBeforeBuildOrRegistration(string option)
    {
        var app = Prepare("project", true);
        Assert.AreEqual(1, await Run(app.Input, "--devtools", "on", option, "--json"));
        Assert.AreEqual(0, _projects.BuildAndResolveCalls.Count);
        Assert.AreEqual(0, _msix.AddLooseLayoutCalls.Count);
        Assert.AreEqual(0, _launcher.LaunchExecutableCalls.Count);
    }

    [TestMethod]
    public async Task OrdinaryProjectAliasPreference_DoesNotDisablePrivateDevToolsAlias()
    {
        var app = Prepare("project", true);
        _projects.BuildOutcome = _projects.BuildOutcome! with
        {
            Resolution = _projects.BuildOutcome!.Resolution! with { PreferExecutionAlias = false },
        };
        Assert.AreEqual(0, await Run(app.Input, "--devtools", "on", "--detach", "--json"));
        Assert.HasCount(1, _msix.AddLooseLayoutCalls);
        Assert.HasCount(1, _launcher.LaunchExecutableCalls);
        Assert.IsEmpty(_launcher.LaunchCalls);
    }

    [TestMethod]
    [DataRow(null, false)]
    [DataRow(true, false)]
    [DataRow(false, false)]
    [DataRow(false, true)]
    public async Task ProjectAliasPreference_AllowsDefaultEnabledOrExplicitOverride(bool? preference, bool withAlias)
    {
        var app = Prepare("project", true);
        _projects.BuildOutcome = _projects.BuildOutcome! with
        {
            Resolution = _projects.BuildOutcome!.Resolution! with { PreferExecutionAlias = preference },
        };
        string[] launch = withAlias ? ["--with-alias", "--debug-output"] : ["--detach", "--json"];
        _debug.FakeExitCode = 0;
        Assert.AreEqual(0, await Run(app.Input, ["--devtools", "on", .. launch]));
        Assert.HasCount(1, _msix.AddLooseLayoutCalls);
        Assert.HasCount(1, _launcher.LaunchExecutableCalls);
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("owner")]
    [DataRow("wrong")]
    public async Task AliasFailure_IsExplicitWithoutAumidFallbackOrSecondLaunch(string failure)
    {
        var app = Prepare("folder", true);
        var alias = GetRequiredService<InspectorAliasLauncher>();
        alias.ProxyExists = _ => failure != "missing";
        alias.ReadTarget = _ => failure == "owner" ? null :
            failure == "wrong" ? _target with { PackageFamilyName = "other" } : _target;
        Assert.AreEqual(1, await Run(app.Input, "--devtools", "on", "--detach", "--json"));
        Assert.AreEqual(0, _launcher.LaunchCalls.Count);
        Assert.AreEqual(0, _launcher.LaunchExecutableCalls.Count);
        Assert.AreEqual(0, _attach.Calls.Count);
        Assert.Contains("No existing instance was adopted", TestAnsiConsole.Output);
    }

    [TestMethod]
    public async Task EarlyExit_IsNotReportedAsAttachOrAdoptedInstance()
    {
        var app = Prepare("folder", true);
        _process.HasExited = true;
        Assert.AreEqual(1, await Run(app.Input, "--devtools", "on", "--detach", "--json"));
        Assert.AreEqual(1, _launcher.LaunchExecutableCalls.Count);
        Assert.AreEqual(0, _launcher.LaunchCalls.Count);
        Assert.AreEqual(0, _attach.Calls.Count);
        Assert.IsTrue(_process.Disposed);
        Assert.IsFalse(_process.Killed);
        Assert.Contains("Exit code: 0", TestAnsiConsole.Output);
    }

    [TestMethod]
    public async Task Rerun_WhileTheAppIsRunning_NamesItsPidBeforeRegistering()
    {
        var app = Prepare("folder", true);
        GetRequiredService<RunCommand.Handler>().ProcessesRunningFromLayout = _ => [4242];
        GetRequiredService<RunCommand.Handler>().CloseRunningProcess = _ => false;
        Assert.AreEqual(1, await Run(app.Input, "--devtools", "on", "--detach"));
        var output = TestAnsiConsole.Output + ConsoleStdErr + ConsoleStdOut;
        Assert.Contains("The app is already running (PID 4242)", output);
        Assert.Contains("close it, then run again", output);
        Assert.IsEmpty(_msix.AddLooseLayoutCalls);
        Assert.IsEmpty(_launcher.LaunchExecutableCalls);
    }

    [TestMethod]
    public async Task LaunchTakenOverByARunningInstance_NamesThatPid()
    {
        var app = Prepare("folder", true);
        _process.HasExited = true;
        GetRequiredService<RunCommand.Handler>().ProcessesRunningFrom = image =>
            image == _target.TargetExecutable ? [4242] : [];
        Assert.AreEqual(1, await Run(app.Input, "--devtools", "on", "--detach", "--json"));
        Assert.Contains("already running (PID 4242)", TestAnsiConsole.Output);
        Assert.IsFalse(TestAnsiConsole.Output.Contains("exited", StringComparison.Ordinal), TestAnsiConsole.Output);
        using var json = JsonDocument.Parse(TestAnsiConsole.Output);
        Assert.AreEqual(4242u, json.RootElement.GetProperty("ProcessId").GetUInt32());
    }

    [TestMethod]
    public async Task PlainRerun_SaysWhenRegistrationClosedTheRunningInstance()
    {
        var app = Prepare("folder", true);
        var handler = GetRequiredService<RunCommand.Handler>();
        handler.ProcessesRunningFromLayout = _ => [4242];
        handler.CloseRunningProcess = _ => true;
        handler.ProcessHasExited = pid => pid == 4242;
        Assert.AreEqual(0, await Run(app.Input, "--detach"), TestAnsiConsole.Output);
        Assert.Contains("Closed the running instance (PID 4242)", TestAnsiConsole.Output);
    }

    [TestMethod]
    public async Task AttachFailure_ReportsOwnedPidWithoutKillingApp()
    {
        var app = Prepare("project", false);
        _attach.Result = DevToolsConnection.Fail("controlled attach failure");
        Assert.AreEqual(1, await Run(app.Input, "--devtools", "on", "--detach", "--json"));
        Assert.IsFalse(_process.Killed);
        Assert.IsTrue(_process.Disposed);
        Assert.Contains("controlled attach failure", TestAnsiConsole.Output);
        using var json = JsonDocument.Parse(TestAnsiConsole.Output);
        Assert.AreEqual(12345u, json.RootElement.GetProperty("ProcessId").GetUInt32());
    }

    [TestMethod]
    public async Task WithAlias_UsesInspectorTarget_AndPreservesForegroundStdio()
    {
        var app = Prepare("project", true);
        _attach.OnConnect = () => _process.HasExited = false;
        _debug.FakeExitCode = 7;
        Assert.AreEqual(7, await Run(app.Input, "--devtools", "on", "--with-alias", "--debug-output"));
        Assert.AreEqual(LaunchStdioMode.Inherit, _launcher.LastLaunchStdioMode);
        Assert.AreEqual(1, _launcher.LaunchExecutableCalls.Count);
        Assert.AreEqual(0, _launcher.LaunchCalls.Count);
        Assert.IsTrue(_attach.Calls.Single().Overlay);
        Assert.IsTrue(_process.Disposed);
    }

    [TestMethod]
    public async Task NoFlag_DoesNotPrepareOrAttach_AndAllowsFastExit()
    {
        var app = Prepare("project", false);
        _process.HasExited = true;
        Assert.AreEqual(0, await Run(app.Input));
        Assert.AreEqual(0, _environments.Count);
        Assert.AreEqual(0, _attach.Calls.Count);
        Assert.IsNull(_launcher.LastEnvironment);
        Assert.AreEqual(LaunchStdioMode.Inherit, _launcher.LastLaunchStdioMode);
    }

    [TestMethod]
    public async Task RepeatRun_UsesOnlyEachNewOwnedProcess()
    {
        var app = Prepare("folder", true);
        var first = _process;
        Assert.AreEqual(0, await Run(app.Input, "--devtools", "on", "--detach", "--json"));
        ResetOwnedProcess(12346);
        Assert.AreEqual(0, await Run(app.Input, "--devtools", "on", "--detach", "--json"));
        Assert.AreSequenceEqual(new List<uint> { 12345, 12346 }, _attach.Calls.Select(c => c.Pid).ToList());
        Assert.AreEqual(2, _launcher.LaunchExecutableCalls.Count);
        Assert.AreEqual(0, _launcher.LaunchCalls.Count);
        Assert.IsTrue(first.Disposed);
        Assert.IsTrue(_process.Disposed);
        Assert.IsFalse(first.Killed);
        Assert.IsFalse(_process.Killed);
    }

    [TestMethod]
    public async Task WrongLaunchedIdentity_IsNotAttachedOrKilled()
    {
        var app = Prepare("folder", true);
        _process.PackageFamilyName = "another-app";
        Assert.AreEqual(1, await Run(app.Input, "--devtools", "on", "--detach", "--json"));
        Assert.AreEqual(1, _launcher.LaunchExecutableCalls.Count);
        Assert.AreEqual(0, _attach.Calls.Count);
        Assert.IsTrue(_process.Disposed);
        Assert.IsFalse(_process.Killed);
    }

    [TestMethod]
    public async Task EnvironmentFailure_IsNotASecondLaunchOrSuccess()
    {
        var app = Prepare("folder", true);
        GetRequiredService<RunCommand.Handler>().CreateDevToolsEnvironment = (_, _) =>
            throw new IOException("controlled staging failure");
        Assert.AreEqual(1, await Run(app.Input, "--devtools", "on", "--detach", "--json"));
        Assert.AreEqual(0, _launcher.LaunchExecutableCalls.Count);
        Assert.AreEqual(0, _launcher.LaunchCalls.Count);
        Assert.AreEqual(0, _attach.Calls.Count);
        Assert.Contains("controlled staging failure", TestAnsiConsole.Output);
    }

    [TestMethod]
    [DataRow("folder", "on")]
    [DataRow("folder", "headless")]
    [DataRow("project", "on")]
    [DataRow("project", "headless")]
    [DataRow("single", "on")]
    [DataRow("single", "headless")]
    public async Task EnvironmentFailure_LeavesExistingAppUntouchedBeforeRegistration(string inputMode, string devToolsMode)
    {
        var app = Prepare(inputMode, true);
        var handler = GetRequiredService<RunCommand.Handler>();
        handler.ReadCiVariable = () => null;
        handler.ReadDefaultMode = () => null;
        handler.ProcessesRunningFromLayout = _ => [4242];
        var closed = new List<int>();
        handler.CloseRunningProcess = pid => { closed.Add(pid); return true; };
        handler.CreateDevToolsEnvironment = (_, _) => throw new IOException("controlled staging failure");
        string[] mode = ["--devtools", devToolsMode];
        string[] manifest = inputMode == "single" ? ["--manifest", app.Manifest] : [];

        Assert.AreEqual(1, await Run(app.Input, [.. mode, .. manifest, "--detach", "--json"]), TestAnsiConsole.Output);
        Assert.IsEmpty(closed, "Engine failure must not close or kill the running app.");
        Assert.IsEmpty(_msix.AddLooseLayoutCalls, "Registration can replace the app and must not run either.");
        Assert.IsEmpty(_launcher.LaunchExecutableCalls);
        Assert.IsEmpty(_launcher.LaunchCalls);
        Assert.IsEmpty(_attach.Calls);
        using var json = JsonDocument.Parse(TestAnsiConsole.Output);
        Assert.Contains("controlled staging failure", json.RootElement.GetProperty("Error").GetString()!);
        Assert.IsFalse(json.RootElement.TryGetProperty("ProcessId", out _));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UnpackagedEnvironmentFailure_DoesNotLaunchAndReportsTheError(bool json)
    {
        var app = Prepare("project", false);
        GetRequiredService<RunCommand.Handler>().CreateDevToolsEnvironment = (_, _) =>
            throw new IOException("controlled staging failure");
        string[] format = json ? ["--json"] : [];
        Assert.AreEqual(1, await Run(app.Input, ["--devtools", "on", "--detach", .. format]));
        Assert.IsEmpty(_launcher.LaunchExecutableCalls);
        Assert.IsEmpty(_attach.Calls);
        Assert.Contains("controlled staging failure", TestAnsiConsole.Output + ConsoleStdErr);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Default_EnvironmentFailureWithoutExistingApp_RunsPlainly(bool packaged)
    {
        var app = WinUIProject(packaged);
        var handler = GetRequiredService<RunCommand.Handler>();
        handler.ProcessesRunningFromLayout = _ => [];
        handler.CreateDevToolsEnvironment = (_, _) => throw new IOException("controlled staging failure");
        Assert.AreEqual(0, await Run(app.Input, "--detach", "--json"), TestAnsiConsole.Output);
        Assert.IsEmpty(_attach.Calls);
        Assert.AreEqual(1, _launcher.LaunchCalls.Count + _launcher.LaunchExecutableCalls.Count);
        Assert.Contains("controlled staging failure", DevToolsJson(TestAnsiConsole.Output)!.Value.GetProperty("unavailable").GetString()!);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow(DevToolsMode.On)]
    [DataRow(DevToolsMode.Headless)]
    public async Task Default_EnvironmentFailure_WithRunningApp_ClosesAndRunsPlainly(DevToolsMode? setting)
    {
        var app = WinUIProject(true, setting: setting);
        var handler = GetRequiredService<RunCommand.Handler>();
        handler.ProcessesRunningFromLayout = _ => [4242];
        var closed = new List<int>();
        handler.CloseRunningProcess = pid => { closed.Add(pid); return true; };
        handler.CreateDevToolsEnvironment = (_, _) =>
        {
            Assert.IsEmpty(closed, "Engine preparation must still precede shutdown.");
            throw new IOException("controlled staging failure");
        };

        Assert.AreEqual(0, await Run(app.Input, "--detach", "--json"), TestAnsiConsole.Output);
        Assert.AreSequenceEqual(new List<int> { 4242 }, closed);
        Assert.HasCount(1, _msix.AddLooseLayoutCalls);
        Assert.HasCount(1, _launcher.LaunchCalls);
        Assert.IsEmpty(_launcher.LaunchExecutableCalls);
        Assert.IsEmpty(_attach.Calls);
        Assert.Contains("controlled staging failure", DevToolsJson(TestAnsiConsole.Output)!.Value.GetProperty("unavailable").GetString()!);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Default_EnvironmentFailure_WithPreviouslyRegisteredLayout_RunsPlainly(bool uniqueIdentity)
    {
        var app = WinUIProject(true);
        var previousLayout = _tempDirectory.CreateSubdirectory("layout-a");
        var nextLayout = Path.Combine(_tempDirectory.FullName, "layout-b");
        var sourceManifest = AppxManifestDocument.Load(Path.Combine(app.Output, "AppxManifest.xml"));
        var identityName = uniqueIdentity
            ? DevelopmentIdentityHelper.Create(sourceManifest, app.Input).PackageName
            : sourceManifest.IdentityName!;
        _registration.FakeDevPackages =
        [
            new("previous-package", identityName, "1.0.0.0", previousLayout.FullName, true,
                sourceManifest.IdentityPublisher),
        ];
        var handler = GetRequiredService<RunCommand.Handler>();
        var probed = new List<string>();
        handler.ProcessesRunningFromLayout = layout =>
        {
            probed.Add(layout.FullName);
            return layout.FullName == previousLayout.FullName ? [4242] : [];
        };
        var closed = new List<int>();
        handler.CloseRunningProcess = pid => { closed.Add(pid); return true; };
        handler.CreateDevToolsEnvironment = (_, _) => throw new IOException("controlled staging failure");
        string[] identity = uniqueIdentity ? ["--unique-identity"] : [];
        Assert.AreEqual(0,
            await Run(app.Input, ["--detach", "--json", "--output-appx-directory", nextLayout, .. identity]),
            TestAnsiConsole.Output);
        Assert.IsEmpty(_registration.FindDevPackagesCalls, "Default fallback must not depend on registered app state.");
        Assert.IsEmpty(closed);
        Assert.IsEmpty(_launcher.LaunchExecutableCalls);
        Assert.IsEmpty(_attach.Calls);
        Assert.HasCount(1, _msix.AddLooseLayoutCalls);
        Assert.HasCount(1, _launcher.LaunchCalls);
        Assert.IsFalse(probed.Contains(previousLayout.FullName));
        using var json = JsonDocument.Parse(TestAnsiConsole.Output);
        Assert.IsFalse(json.RootElement.TryGetProperty("Error", out _));
        Assert.Contains("controlled staging failure", DevToolsJson(TestAnsiConsole.Output)!.Value.GetProperty("unavailable").GetString()!);
    }

    [TestMethod]
    [DataRow("on", true)]
    [DataRow("headless", true)]
    [DataRow("on", false)]
    [DataRow("headless", false)]
    [DataRow("off", false)]
    [DataRow("default", false)]
    public async Task Run_DoesNotCloseSecondaryApplication(string mode, bool preparationFails)
    {
        var app = WinUIProject(true);
        var previousLayout = _tempDirectory.CreateSubdirectory("secondary-layout");
        var manifest = AppxManifestDocument.Load(Path.Join(app.Output, "AppxManifest.xml"));
        manifest.ApplicationExecutable = "NotRunning.exe";
        manifest.Document.Root!.Element(AppxManifestDocument.DefaultNs + "Applications")!.Add(
            new System.Xml.Linq.XElement(AppxManifestDocument.DefaultNs + "Application",
                new System.Xml.Linq.XAttribute("Id", "Secondary"),
                new System.Xml.Linq.XAttribute("Executable", "Secondary.exe")));
        manifest.Save(Path.Join(previousLayout.FullName, "AppxManifest.xml"));
        var handler = GetRequiredService<RunCommand.Handler>();
        handler.ProcessesRunningFromLayout = RunFailure.ProcessesRunningFromLayout;
        var closed = new List<int>();
        handler.CloseRunningProcess = pid => { closed.Add(pid); return true; };
        if (preparationFails)
        {
            handler.CreateDevToolsEnvironment = (_, _) => throw new IOException("controlled staging failure");
        }
        var executable = Path.Join(previousLayout.FullName, "Secondary.exe");
        File.Copy(Path.Join(Environment.SystemDirectory, "PING.EXE"), executable);
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            executable, "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        try
        {
            string[] devTools = mode == "default" ? [] : ["--devtools", mode];
            Assert.AreEqual(preparationFails ? 1 : 0, await Run(app.Input, [.. devTools, "--detach", "--json",
                "--output-appx-directory", previousLayout.FullName]), TestAnsiConsole.Output);
            Assert.IsFalse(process.HasExited);
            Assert.IsEmpty(closed, "The helper must not be closed even when registration keeps the package unchanged.");
            Assert.AreEqual(preparationFails ? 0 : 1, _msix.AddLooseLayoutCalls.Count);
            Assert.AreEqual(preparationFails ? 0 : 1, _launcher.LaunchCalls.Count + _launcher.LaunchExecutableCalls.Count);
            if (preparationFails)
            {
                Assert.Contains("controlled staging failure", TestAnsiConsole.Output);
            }
        }
        finally
        {
            process.Kill();
            process.WaitForExit();
        }
    }

    [TestMethod]
    [DataRow(true, "on", false)]
    [DataRow(true, "headless", true)]
    [DataRow(false, "on", true)]
    [DataRow(false, "headless", false)]
    public async Task Explicit_KnownUnsupportedProject_FailsBeforeEngineRegistrationOrLaunch(bool packaged, string mode, bool json)
    {
        var app = Prepare("project", packaged);
        // The build's evaluated framework is authoritative even when the source file looks like WinUI.
        File.WriteAllText(app.Input, "<Project><PropertyGroup><UseWinUI>true</UseWinUI></PropertyGroup></Project>");
        _projects.BuildOutcome = _projects.BuildOutcome! with
        {
            Resolution = _projects.BuildOutcome.Resolution! with { DevToolsUnsupportedFramework = ProjectAppFramework.Wpf },
        };
        var closed = new List<int>();
        var handler = GetRequiredService<RunCommand.Handler>();
        handler.ProcessesRunningFromLayout = _ => [4242];
        handler.CloseRunningProcess = pid => { closed.Add(pid); return true; };
        string[] format = json ? ["--json"] : [];

        Assert.AreEqual(1, await Run(app.Input, ["--devtools", mode, "--detach", .. format]));
        var output = TestAnsiConsole.Output + ConsoleStdErr;
        Assert.Contains("DevTools requires WinUI 3", output);
        Assert.Contains("WPF-only", output);
        Assert.Contains("--devtools off", output);
        Assert.IsEmpty(_environments);
        Assert.IsEmpty(closed);
        Assert.IsEmpty(_msix.AddLooseLayoutCalls);
        Assert.IsEmpty(_launcher.LaunchExecutableCalls);
        Assert.IsEmpty(_launcher.LaunchCalls);
        Assert.IsEmpty(_attach.Calls);
        if (json)
        {
            using var document = JsonDocument.Parse(TestAnsiConsole.Output);
            Assert.IsFalse(document.RootElement.TryGetProperty("ProcessId", out _));
        }
    }

    [TestMethod]
    [DataRow(true, "off")]
    [DataRow(false, "off")]
    [DataRow(true, "default")]
    [DataRow(false, "default")]
    public async Task KnownUnsupportedProject_OffAndNonWinUIDefaultStillLaunch(bool packaged, string mode)
    {
        var app = Prepare("project", packaged);
        File.WriteAllText(app.Input, "<Project><PropertyGroup><UseWPF>true</UseWPF></PropertyGroup></Project>");
        _projects.BuildOutcome = _projects.BuildOutcome! with
        {
            Resolution = _projects.BuildOutcome.Resolution! with { DevToolsUnsupportedFramework = ProjectAppFramework.Wpf },
        };
        var handler = GetRequiredService<RunCommand.Handler>();
        handler.ReadCiVariable = () => null;
        handler.ReadDefaultMode = () => DevToolsMode.On;
        string[] requested = mode == "default" ? [] : ["--devtools", mode];

        Assert.AreEqual(0, await Run(app.Input, [.. requested, "--detach"]), TestAnsiConsole.Output);
        Assert.IsEmpty(_environments);
        Assert.IsEmpty(_attach.Calls);
        Assert.AreEqual(1, _launcher.LaunchCalls.Count + _launcher.LaunchExecutableCalls.Count);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Explicit_WpfWithPossibleWinUIHostOrUnknownMetadata_StillLaunches(bool packaged)
    {
        var app = Prepare("project", packaged);
        File.WriteAllText(app.Input, """
            <Project>
              <PropertyGroup><UseWPF>true</UseWPF></PropertyGroup>
              <ItemGroup><ProjectReference Include="WinUIHost.csproj" /></ItemGroup>
            </Project>
            """);

        Assert.AreEqual(0, await Run(app.Input, "--devtools", "on", "--detach"), TestAnsiConsole.Output);
        Assert.HasCount(1, _environments);
        Assert.HasCount(1, _launcher.LaunchExecutableCalls);
        Assert.HasCount(1, _attach.Calls);
    }

    [TestMethod]
    public async Task OrdinarySingleFileAliasPreference_DoesNotDisablePrivateDevToolsAlias()
    {
        var app = Prepare("single", true);
        _projects.SingleFileBuildOutcome = _projects.SingleFileBuildOutcome! with
        {
            Resolution = _projects.SingleFileBuildOutcome!.Resolution! with
            {
                Properties = new Dictionary<string, string> { [RunCommand.Handler.UseExecutionAliasProperty] = "false" },
            },
        };
        Assert.AreEqual(0, await Run(app.Input, "--devtools", "on", "--detach", "--json", "--manifest", app.Manifest));
        Assert.HasCount(1, _msix.AddLooseLayoutCalls);
        Assert.HasCount(1, _launcher.LaunchExecutableCalls);
        Assert.IsEmpty(_launcher.LaunchCalls);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ForegroundCancellation_PreservesOwnedCleanup(bool debug)
    {
        var app = Prepare("folder", true);
        using var cancellation = new CancellationTokenSource();
        if (debug)
        {
            _debug.CancelTokenDuringLoop = cancellation;
        }
        else
        {
            _attach.OnConnect = cancellation.Cancel;
        }
        string[] options = debug ? ["--debug-output"] : ["--json"];
        await GetRequiredService<RunCommand.Handler>().InvokeAsync(
            GetRequiredService<RunCommand>().Parse([app.Input, "--devtools", "on", .. options]), cancellation.Token);
        Assert.IsTrue(_process.Killed);
        Assert.IsTrue(_process.Disposed);
        Assert.AreEqual(0, _launcher.TerminateCalls.Count, "Only the verified owned process should be killed.");
    }

    [TestMethod]
    public async Task ForegroundExitOne_IsAppExitAndStillUnregisters()
    {
        var app = Prepare("folder", true);
        using var process = new ExitOneProcess(_target);
        _launcher.LaunchOverride = () => process;
        _attach.OnConnect = () => process.AllowExit = true;
        Assert.AreEqual(1, await Run(app.Input, "--devtools", "on", "--unregister-on-exit", "--json"));
        Assert.IsTrue(process.HasExited);
        Assert.AreEqual(1, _registration.UnregisterByFullNameCalls.Count);
        using var json = JsonDocument.Parse(TestAnsiConsole.Output);
        Assert.IsFalse(json.RootElement.TryGetProperty("Error", out _), "Exit code 1 is not an attachment failure.");
    }

    private sealed class ExitOneProcess(ExecutionAliasResolver.AliasTarget target) : ILaunchedProcess
    {
        public uint ProcessId => 12345;
        public bool AllowExit { get; set; }
        public bool HasExited { get; private set; }
        public int ExitCode => 1;
        public string? PackageFamilyName => target.PackageFamilyName;
        public string? ApplicationUserModelId => target.ApplicationUserModelId;
        public string? ExecutablePath => target.TargetExecutable;
        public Task WaitForExitAsync(CancellationToken cancellationToken)
        {
            if (!AllowExit)
            {
                return Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            HasExited = true;
            return Task.CompletedTask;
        }
        public void Kill() => Assert.Fail("Normal app exit must not kill another process.");
        public void Dispose() { }
    }

    [TestCleanup]
    public void Dispose()
    {
        _process?.Dispose();
        GC.SuppressFinalize(this);
    }

    [TestMethod]
    public async Task Watch_Unpackaged_RunsDotnetWatch_AndAttachesEveryAppItStarts()
    {
        var app = Prepare("project", false);
        // An unpackaged app starts without the ComputeRunArguments hook, so it keeps working on the .NET 8 SDK.
        _projects.PackagedWatchSdkError = "The .NET SDK 8.0.428 can't relaunch a packaged app under --watch.";
        var handler = GetRequiredService<RunCommand.Handler>();
        var polls = 0;
        handler.ProcessDescendants = _ =>
        {
            // First poll: the first launch. Second: dotnet watch restarted the app after an edit, then exits.
            polls++;
            if (polls >= 2)
            {
                _process.HasExited = true;
            }
            return polls == 1 ? [(4242, "dotnet.exe"), (4243, "TestApp.exe")] : [(4243, "TestApp.exe"), (5151, "testapp.EXE")];
        };
        handler.ProcessHasExited = _ => false;

        var exit = await Run(app.Input, "--devtools", "headless", "--watch", "--", "--preview", "Counter");

        Assert.AreEqual(0, exit, TestAnsiConsole.Output);
        var launch = _launcher.LaunchExecutableCalls.Single();
        Assert.AreEqual("dotnet", launch.ExePath);
        Assert.StartsWith("watch --project ", launch.Arguments!);
        Assert.Contains("--non-interactive", launch.Arguments!);
        Assert.Contains("--no-launch-profile", launch.Arguments!);
        Assert.EndsWith(" -- --preview Counter", launch.Arguments!);
        Assert.AreEqual(LaunchStdioMode.Inherit, _launcher.LastLaunchStdioMode);
        Assert.AreEqual("1", _launcher.LastEnvironment!["ENABLE_XAML_DIAGNOSTICS_SOURCE_INFO"]);
        Assert.AreEqual("1", _launcher.LastEnvironment["REACTOR_SOURCEMAP"]);
        Assert.IsNull(_launcher.LastEnvironment["DOTNET_STARTUP_HOOKS"], "dotnet watch and dotnet run must not load the agent");
        Assert.AreSequenceEqual(new uint[] { 4243, 5151 }, _attach.Calls.Select(call => call.Pid).ToArray());
        Assert.IsTrue(_attach.Calls.All(call => !call.Overlay && call.Access == DevToolsAccess.Mutation));
        Assert.Contains("DevTools attached again", TestAnsiConsole.Output);
    }

    /// <summary>
    /// Decision P1: a project with XAML pages runs under engine B, whose build records the app's compiler arguments for
    /// the hot reload helper. A project without XAML keeps dotnet watch, with its build unchanged.
    /// </summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Watch_PicksEngineB_OnlyForAProjectWithXamlPages(bool xamlPages)
    {
        var app = Prepare("project", false);
        if (xamlPages)
        {
            File.WriteAllText(Path.Combine(app.Source!, "MainPage.xaml"), "<Page />");
            _projects.BuildOutcome = new(_projects.BuildOutcome!.Resolution! with { DevToolsXamlSources = ["MainPage.xaml"] }, 0);
        }
        _launcher.LaunchOverride = () => { _process.HasExited = true; return _process; };

        var exit = await Run(app.Input, "--devtools", "headless", "--watch");

        var captured = _projects.BuildOptions.Single().Properties.Any(p => p.StartsWith("WinAppHotReloadProject=", StringComparison.Ordinal));
        Assert.AreEqual(xamlPages, captured, "only engine B's build records the compiler arguments");
        if (xamlPages)
        {
            // This test host ships no hot reload helper, so engine B stops before launching anything.
            Assert.AreNotEqual(0, exit);
            Assert.Contains("could not find its hot reload helper", TestAnsiConsole.Output + ConsoleStdErr);
            Assert.IsEmpty(_launcher.LaunchExecutableCalls, "engine B doesn't start dotnet watch");
        }
        else
        {
            Assert.AreEqual(0, exit, TestAnsiConsole.Output + ConsoleStdErr);
            Assert.AreEqual("dotnet", _launcher.LaunchExecutableCalls.Single().ExePath);
            Assert.DoesNotContain("WinAppHotReload", _launcher.LaunchExecutableCalls.Single().Arguments!);
        }
    }

    [TestMethod]
    public async Task Watch_Packaged_RunsDotnetWatch_ThatRelaunchesThroughWinapp()
    {
        var app = Prepare("project", true);
        GetRequiredService<RunCommand.Handler>().WinappExecutable = () => @"C:\tools\win;app,x\winapp.exe";
        _launcher.LaunchOverride = () => { _process.HasExited = true; return _process; };

        var exit = await Run(app.Input, "--devtools", "headless", "--watch", "--configuration", "Release", "-p", "Foo=Bar",
            "--", "--preview", "Counter");

        Assert.AreEqual(0, exit, TestAnsiConsole.Output + ConsoleStdErr);
        var launch = _launcher.LaunchExecutableCalls.Single();
        Assert.AreEqual("dotnet", launch.ExePath);
        Assert.StartsWith("watch --project ", launch.Arguments!);
        Assert.Contains("--non-interactive", launch.Arguments!);
        Assert.Contains(@"--property:WinAppDevToolsWatchRunCommand=C:\tools\win%3Bapp%2Cx\winapp.exe", launch.Arguments!);
        Assert.Contains("\"--property:WinAppDevToolsWatchRunArguments=run --devtools-watch-launch\"", launch.Arguments!);
        var targets = WindowsCommandLine.SplitArguments(launch.Arguments!)
            .Single(token => token.StartsWith("--property:CustomAfterMicrosoftCommonTargets=", StringComparison.Ordinal))
            ["--property:CustomAfterMicrosoftCommonTargets=".Length..];
        Assert.Contains("AfterTargets=\"ComputeRunArguments\"", File.ReadAllText(targets));
        _ = System.Xml.Linq.XDocument.Load(targets);
        Assert.IsFalse(launch.Arguments!.Contains(" -- ", StringComparison.Ordinal), "App arguments go to the launch step, not to dotnet watch.");
        Assert.AreSequenceEqual(
            new[] { app.Input, "--no-build", "--devtools", "headless", "--configuration", "Release", "--property", "Foo=Bar", "--", "--preview", "Counter" },
            WindowsCommandLine.SplitArguments(_launcher.LastEnvironment![RunCommand.Handler.WatchLaunchVariable]!).ToArray());
        Assert.IsFalse(_launcher.LastEnvironment.ContainsKey("DOTNET_STARTUP_HOOKS"), "The launch step composes the hooks itself.");
        Assert.IsEmpty(_attach.Calls, "The launch step attaches DevTools.");
        Assert.IsEmpty(_msix.AddLooseLayoutInspectorRequests, "The launch step registers the package.");
    }

    /// <summary>
    /// With <c>-r</c>, dotnet watch can't map class libraries to their projects, so every library edit restarts the
    /// app. It gets <c>-r</c> only when the project doesn't select the same RID on its own.
    /// </summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Watch_PassesTheRuntimeIdentifier_OnlyWhenTheProjectDoesNotSelectIt(bool projectSelectsIt)
    {
        var app = Prepare("project", true);
        GetRequiredService<RunCommand.Handler>().WinappExecutable = () => @"C:\tools\winapp.exe";
        _launcher.LaunchOverride = () => { _process.HasExited = true; return _process; };
        _projects.SelectsOwnRuntimeIdentifier = projectSelectsIt;

        Assert.AreEqual(0, await Run(app.Input, "--devtools", "headless", "--watch"), TestAnsiConsole.Output + ConsoleStdErr);

        var tokens = WindowsCommandLine.SplitArguments(_launcher.LaunchExecutableCalls.Single().Arguments!);
        Assert.AreEqual(!projectSelectsIt, tokens.Contains("-r"));
    }

    /// <summary>
    /// dotnet watch ends on its own only when it fails, such as .NET's hot reload crash after some edits. winapp says
    /// so and relaunches it, but stops when it keeps failing right away.
    /// </summary>
    [TestMethod]
    [DataRow(new[] { 1, 0 }, 0)]
    [DataRow(new[] { 1, 1, 1, 0 }, 1)]
    public async Task Watch_RelaunchesDotnetWatch_WhenItStopsUnexpectedly(int[] exitCodes, int expectedExit)
    {
        var app = Prepare("project", false);
        var handler = GetRequiredService<RunCommand.Handler>();
        handler.ProcessDescendants = _ => [];
        handler.ProcessesRunningFrom = _ => [4243];
        var closed = new List<int>();
        handler.CloseRunningProcess = pid => { closed.Add(pid); return true; };
        var launches = 0;
        _launcher.LaunchOverride = () => new FakeLaunchedProcess(100, exitCodes[launches++]);

        var exit = await Run(app.Input, "--devtools", "headless", "--watch");

        Assert.AreEqual(expectedExit, exit, TestAnsiConsole.Output + ConsoleStdErr);
        Assert.AreEqual(Math.Min(exitCodes.Length, 3), _launcher.LaunchExecutableCalls.Count);
        Assert.Contains("[watch] restart dotnet watch stopped unexpectedly (exit code 1;", TestAnsiConsole.Output);
        Assert.AreEqual(expectedExit == 0, !(TestAnsiConsole.Output + ConsoleStdErr).Contains("3 times within 2 minutes", StringComparison.Ordinal));
        // The app the crashed dotnet watch left running goes before each relaunch, so the rebuild can replace its files.
        Assert.AreSequenceEqual(Enumerable.Repeat(4243, _launcher.LaunchExecutableCalls.Count - 1).ToArray(), closed.ToArray());
    }

    /// <summary>
    /// A two-framework app: <c>winapp run . --watch</c> built the first framework, so <c>dotnet watch</c> must build
    /// that one too, with the same publish profile and CsWinRT metadata, instead of stopping at "Specify which
    /// framework to run using '--framework'".
    /// </summary>
    [TestMethod]
    public async Task Watch_BuildsWithTheOptionsTheFirstBuildResolved()
    {
        var app = Prepare("project", true);
        GetRequiredService<RunCommand.Handler>().WinappExecutable = () => @"C:\tools\winapp.exe";
        _launcher.LaunchOverride = () => { _process.HasExited = true; return _process; };
        _projects.BuildOutcome = _projects.BuildOutcome! with
        {
            Resolution = _projects.BuildOutcome!.Resolution! with
            {
                BuildOptions = new ProjectRunOptions("Debug", "x64", "net10.0-windows10.0.19041.0", false, false, [],
                    PublishProfile: "win-x64.pubxml"),
                CsWinRTMetadata = @"C:\cache\winmd",
            },
        };

        Assert.AreEqual(0, await Run(app.Input, "--devtools", "headless", "--watch"), TestAnsiConsole.Output + ConsoleStdErr);

        var arguments = _launcher.LaunchExecutableCalls.Single().Arguments!;
        Assert.Contains("-f net10.0-windows10.0.19041.0", arguments);
        Assert.Contains("--property:PublishProfile=win-x64.pubxml", arguments);
        Assert.Contains(@"--property:CsWinRTWindowsMetadata=C:\cache\winmd", arguments);
    }

    /// <summary>
    /// A packaged watch relaunches the app after the SDK's <c>ComputeRunArguments</c> target, which the .NET 8 SDK
    /// lacks. It is refused before the build when the project already evaluates as packaged, otherwise after the
    /// build, and in both cases before <c>dotnet watch</c> starts.
    /// </summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Watch_Packaged_OnSdkWithoutComputeRunArguments_IsRefused(bool packagedBeforeBuild)
    {
        var app = Prepare("project", true);
        _projects.PackagedWatchSdkError = "The .NET SDK 8.0.428 can't relaunch a packaged app under --watch.";
        _projects.PackagedBeforeBuild = packagedBeforeBuild;

        var exit = await Run(app.Input, "--devtools", "headless", "--watch");

        Assert.AreNotEqual(0, exit);
        Assert.Contains("can't relaunch a packaged app under --watch", ConsoleStdErr.ToString());
        Assert.HasCount(packagedBeforeBuild ? 0 : 1, _projects.BuildOptions);
        Assert.IsEmpty(_launcher.LaunchExecutableCalls);
    }

    [TestMethod]
    public async Task Watch_CppProject_FailsBeforeBuilding()
    {
        var source = _tempDirectory.CreateSubdirectory("cpp");
        var vcxproj = new FileInfo(Path.Combine(source.FullName, "CppConsole.vcxproj"));
        File.WriteAllText(vcxproj.FullName, "<Project />");
        _projects.InputResolutionOverride = new RunInputResolution(WinAppRunMode.Project, vcxproj, source);

        var exit = await Run(vcxproj.FullName, "--devtools", "on", "--watch");

        Assert.AreNotEqual(0, exit);
        Assert.Contains("--watch needs a .NET project (.csproj)", ConsoleStdErr.ToString());
        Assert.IsEmpty(_projects.BuildOptions, "a C++ project must be rejected before it builds");
        Assert.IsEmpty(_launcher.LaunchExecutableCalls);
    }

    [TestMethod]
    public async Task Watch_Packaged_ForwardsEveryLaunchOption_OrRejectsIt()
    {
        // Every run option must be forwarded to the launch step, rejected by --watch, or listed here with the reason
        // it can't change the launch. A new option fails this test until it is classified.
        // Options the launch step sets itself: it always names the resolved project and runs without building.
        string[] decidedByTheLaunchStep = ["--devtools", "--no-build", "--args", "--watch", "--devtools-watch-launch", "--project",
            "--verbose", "--quiet"]; // --verbose and --quiet travel on the launch step's own command line
        string[] inert =
        [
            "--no-restore", // the launch step doesn't build
            "--symbols", // only used with --debug-output, which --watch rejects
            "--profile-mode", "--profile-duration-sec", "--profile-max-size-mib", // only used with --profile, which --watch rejects
            "--devtools-sources", // only for a build output folder from 'dotnet run'; --watch needs a project
        ];
        var app = Prepare("project", true);
        var rejected = new Dictionary<string, string[]>
        {
            ["--detach"] = [],
            ["--json"] = [],
            ["--debug-output"] = [],
            ["--aot"] = [],
            ["--clean"] = [],
            ["--unregister-on-exit"] = [],
            ["--no-launch"] = [],
            ["--without-alias"] = [],
            ["--profile"] = [Path.Combine(_tempDirectory.FullName, "trace")],
            ["--guest-inspector-application"] = ["App"],
        };
        var command = GetRequiredService<RunCommand>();
        var csproj = new FileInfo(app.Input);
        var dropped = new List<string>();

        foreach (var option in command.Options)
        {
            if (decidedByTheLaunchStep.Contains(option.Name) || inert.Contains(option.Name))
            {
                continue;
            }
            if (rejected.TryGetValue(option.Name, out var rejectedValue))
            {
                var launches = _launcher.LaunchExecutableCalls.Count;
                Assert.AreNotEqual(0, await Run(app.Input, ["--devtools", "on", "--watch", option.Name, .. rejectedValue]), option.Name);
                Assert.AreEqual(launches, _launcher.LaunchExecutableCalls.Count, $"--watch must reject {option.Name} before starting dotnet watch.");
                continue;
            }
            string[] value = option.ValueType == typeof(bool) ? []
                : option.ValueType == typeof(FileInfo) || option.ValueType == typeof(DirectoryInfo) ? [Path.Combine(_tempDirectory.FullName, "value")]
                : option.ValueType == typeof(string[]) ? ["Foo=Bar"]
                : ["Release"];
            var parse = command.Parse([app.Input, "--devtools", "on", "--watch", option.Name, .. value]);
            Assert.IsEmpty(parse.Errors, $"{option.Name}: {string.Join("; ", parse.Errors.Select(error => error.Message))}");

            var tokens = RunCommand.Handler.WatchLaunchTokens(parse, csproj, null, null, showToolbar: true);

            var at = tokens.ToList().IndexOf(option.Name);
            if (at < 0)
            {
                dropped.Add(option.Name);
            }
            else if (value.Length > 0)
            {
                Assert.AreEqual(value[0], tokens[at + 1], option.Name);
            }
        }
        Assert.IsEmpty(dropped, $"--watch drops {string.Join(", ", dropped)}: forward each in WatchLaunchTokens, or reject it in WatchConflict.");
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task WatchLaunch_StoppedByDotnetWatchForARestart_ExitsCleanly()
    {
        var app = Prepare("project", true);
        GetRequiredService<RunCommand.Handler>().ContainProcess = _ => null;
        using var process = new RunningProcess(_target);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        _launcher.LaunchOverride = () => process;
        _attach.OnConnect = () => stop.CancelAfter(TimeSpan.FromMilliseconds(50));
        using var environment = new EnvironmentScope(
            (RunCommand.Handler.WatchLaunchVariable, WindowsCommandLine.JoinArguments([app.Input, "--no-build", "--devtools", "on"])),
            ("DOTNET_WATCH_ITERATION", "1"));

        var exit = await ParseAndInvokeWithCaptureAsync(GetRequiredService<RunCommand>(), ["--devtools-watch-launch"], stop.Token);

        Assert.AreEqual(0, exit, "dotnet watch stopping the step to restart the app is not an error. " + ConsoleStdErr);
        Assert.IsTrue(process.Killed, "the app goes with the step, so dotnet watch can start the new build");
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task WatchLaunch_Unpackaged_TiesTheAppToWinapp()
    {
        // Ctrl+C can end winapp before it stops the app; the kill-on-close job closes the app anyway (T1-004).
        var app = Prepare("project", false);
        var contained = new List<uint>();
        GetRequiredService<RunCommand.Handler>().ContainProcess = pid => { contained.Add(pid); return null; };
        using var process = new RunningProcess(_target);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        _launcher.LaunchOverride = () => process;
        _attach.OnConnect = () => stop.CancelAfter(TimeSpan.FromMilliseconds(50));
        using var environment = new EnvironmentScope(
            (RunCommand.Handler.WatchLaunchVariable, WindowsCommandLine.JoinArguments([app.Input, "--no-build", "--devtools", "on"])),
            ("DOTNET_WATCH_ITERATION", "1"));

        await ParseAndInvokeWithCaptureAsync(GetRequiredService<RunCommand>(), ["--devtools-watch-launch"], stop.Token);

        Assert.AreEqual(12345u, contained.Single(), TestAnsiConsole.Output + ConsoleStdErr);
    }

    // An app that runs until it is killed.
    private sealed class RunningProcess(ExecutionAliasResolver.AliasTarget target) : ILaunchedProcess
    {
        public uint ProcessId => 12345;
        public bool Killed { get; private set; }
        public bool HasExited => Killed;
        public int ExitCode => Killed ? -1 : 0;
        public string? PackageFamilyName => target.PackageFamilyName;
        public string? ApplicationUserModelId => target.ApplicationUserModelId;
        public string? ExecutablePath => target.TargetExecutable;
        public Task WaitForExitAsync(CancellationToken cancellationToken) =>
            Killed ? Task.CompletedTask : Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        public void Kill() => Killed = true;
        public void Dispose() { }
    }

    [TestMethod]
    [DoNotParallelize]
    [DataRow("1", false)]
    [DataRow("3", true)]
    public async Task WatchLaunch_RegistersTheBuild_LaunchesThroughTheStagedAlias_AndTiesTheAppToItself(string iteration, bool restart)
    {
        var app = Prepare("project", true);
        var handler = GetRequiredService<RunCommand.Handler>();
        var contained = new List<uint>();
        handler.ContainProcess = pid => { contained.Add(pid); return null; };
        using var process = new ExitOneProcess(_target);
        _launcher.LaunchOverride = () => { _order.Add("launch"); return process; };
        _attach.OnConnect = () => process.AllowExit = true;
        using var environment = new EnvironmentScope(
            (RunCommand.Handler.WatchLaunchVariable, WindowsCommandLine.JoinArguments([app.Input, "--no-build", "--devtools", "headless", "--", "--preview", "Counter"])),
            ("DOTNET_WATCH_ITERATION", iteration),
            ("DOTNET_STARTUP_HOOKS", @"C:\sdk\DotNetDeltaApplier.dll"),
            ("DOTNET_MODIFIABLE_ASSEMBLIES", "debug"),
            ("DOTNET_WATCH_HOTRELOAD_NAMEDPIPE_NAME", "hot-reload-pipe"));

        var exit = await ParseAndInvokeWithCaptureAsync(GetRequiredService<RunCommand>(), ["--devtools-watch-launch"]);

        Assert.AreEqual(1, exit, "The launch step exits with the app's exit code. " + ConsoleStdErr);
        Assert.IsNull(Environment.GetEnvironmentVariable("DOTNET_WATCH_HOTRELOAD_NAMEDPIPE_NAME"),
            "Processes the launch step starts besides the app (MSBuild) must not take dotnet watch's pipe.");
        Assert.IsNull(Environment.GetEnvironmentVariable("DOTNET_STARTUP_HOOKS"));
        Assert.AreEqual("hot-reload-pipe", _launcher.LastEnvironment!["DOTNET_WATCH_HOTRELOAD_NAMEDPIPE_NAME"]);
        Assert.AreEqual("debug", _launcher.LastEnvironment["DOTNET_MODIFIABLE_ASSEMBLIES"]);
        Assert.StartsWith(@"C:\sdk\DotNetDeltaApplier.dll;", _launcher.LastEnvironment["DOTNET_STARTUP_HOOKS"]!);
        Assert.EndsWith(@"C:\owned\WinApp.DevTools.Managed.dll", _launcher.LastEnvironment["DOTNET_STARTUP_HOOKS"]!);
        Assert.IsTrue(_projects.BuildOptions.Single().NoBuild);
        Assert.IsNotNull(_msix.AddLooseLayoutInspectorRequests.Single());
        Assert.AreSequenceEqual(new List<string> { "environment", "launch", "attach" }, _order);
        Assert.IsNull(_launcher.LastEnvironment![RunCommand.Handler.WatchLaunchVariable], "The app must not see the launch step's run.");
        Assert.EndsWith("--preview Counter", _launcher.LaunchExecutableCalls.Single().Arguments!);
        Assert.AreEqual(12345u, contained.Single());
        Assert.IsFalse(_attach.Calls.Single().Overlay);
        Assert.Contains(restart ? "DevTools attached again" : "DevTools attached to the app", TestAnsiConsole.Output);
    }

    [TestMethod]
    [DoNotParallelize]
    [DataRow(true)]
    [DataRow(false)]
    public async Task WatchLaunch_WaitsForThePreviousLaunchToClose(bool closes)
    {
        var app = Prepare("project", true);
        var handler = GetRequiredService<RunCommand.Handler>();
        handler.ContainProcess = _ => null;
        handler.WatchDelay = (_, _) => Task.CompletedTask;
        handler.LayoutCloseTimeout = closes ? TimeSpan.FromMinutes(1) : TimeSpan.Zero;
        var polls = 0;
        handler.ProcessesRunningFromLayout = _ => closes && ++polls >= 3 ? [] : [777];
        using var process = new ExitOneProcess(_target);
        _launcher.LaunchOverride = () => process;
        _attach.OnConnect = () => process.AllowExit = true;
        using var environment = new EnvironmentScope(
            (RunCommand.Handler.WatchLaunchVariable, WindowsCommandLine.JoinArguments([app.Input, "--no-build", "--devtools", "on"])),
            ("DOTNET_WATCH_ITERATION", "2"));

        var exit = await ParseAndInvokeWithCaptureAsync(GetRequiredService<RunCommand>(), ["--devtools-watch-launch"]);

        // A previous launch that outlives the wait is closed, as for any explicit DevTools run, and the build relaunches.
        Assert.AreEqual(1, exit, ConsoleStdErr.ToString());
        Assert.HasCount(1, _attach.Calls);
        if (!closes)
        {
            Assert.Contains("Closed 1 running instance(s) of this app (PID 777)", TestAnsiConsole.Output);
        }
    }

    [TestMethod]
    [DoNotParallelize]
    [DataRow(null)]
    [DataRow("C:\\App\\App.csproj --devtools on")]
    [DataRow("C:\\App\\App.csproj --no-build --devtools on --watch")]
    public async Task WatchLaunch_RefusesToRunOutsideAPackagedWatch(string? run)
    {
        using var environment = new EnvironmentScope((RunCommand.Handler.WatchLaunchVariable, run), ("DOTNET_WATCH_ITERATION", null));

        Assert.AreEqual(1, await ParseAndInvokeWithCaptureAsync(GetRequiredService<RunCommand>(), ["--devtools-watch-launch"]));

        Assert.Contains("winapp run --watch", ConsoleStdErr.ToString());
        Assert.IsEmpty(_projects.BuildAndResolveCalls);
        Assert.IsEmpty(_launcher.LaunchExecutableCalls);
    }

    [TestMethod]
    public void EscapeMSBuildProperty_KeepsSeparatorsInsideTheValue()
    {
        Assert.AreEqual(@"C:\a%253Bb%3Bc%2Cd\winapp.exe", RunCommand.Handler.EscapeMSBuildProperty(@"C:\a%3Bb;c,d\winapp.exe"));
    }

    private sealed class EnvironmentScope : IDisposable
    {
        private readonly List<(string Name, string? Value)> _previous = [];

        public EnvironmentScope(params (string Name, string? Value)[] variables)
        {
            foreach (var (name, value) in variables)
            {
                _previous.Add((name, Environment.GetEnvironmentVariable(name)));
                Environment.SetEnvironmentVariable(name, value);
            }
        }

        public void Dispose()
        {
            foreach (var (name, value) in _previous)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
    }

    [TestMethod]
    [DataRow("folder", new string[] { "--devtools", "on", "--watch" }, ".csproj")]
    [DataRow("single", new string[] { "--devtools", "on", "--watch" }, ".csproj")]
    [DataRow("project", new string[] { "--devtools", "off", "--watch" }, "can't be combined with --devtools off")]
    [DataRow("project", new string[] { "--watch", "--no-launch" }, "can't be combined with --no-launch")]
    [DataRow("project", new string[] { "--watch", "--without-alias" }, "can't be combined with --without-alias")]
    [DataRow("project", new string[] { "--devtools", "on", "--watch", "--detach" }, "--detach")]
    [DataRow("project", new string[] { "--devtools", "on", "--watch", "--no-build" }, "--no-build")]
    [DataRow("project", new string[] { "--devtools", "on", "--watch", "--clean", "--unregister-on-exit" }, "--clean, --unregister-on-exit")]
    public async Task Watch_RefusesWhatItCannotRun_BeforeBuilding(string mode, string[] options, string expected)
    {
        var app = Prepare(mode, false);

        Assert.AreEqual(1, await Run(app.Input, options));

        Assert.Contains(expected, ConsoleStdErr.ToString());
        Assert.IsEmpty(_projects.BuildAndResolveCalls);
        Assert.IsEmpty(_launcher.LaunchExecutableCalls);
    }

    [TestMethod]
    public void WatchEnvironment_KeepsTheDevelopersOwnStartupHooksOnly()
    {
        var launch = DevToolsArtifacts.ComposeLaunchEnvironment(@"C:\src\App", @"C:\owned\WinApp.DevTools.Managed.dll",
            @"C:\source\WinApp.DevTools.Managed.dll", @"C:\developer\diagnostics.dll");

        Assert.AreEqual(@"C:\developer\diagnostics.dll",
            RunCommand.Handler.WatchEnvironment(launch, @"C:\developer\diagnostics.dll")["DOTNET_STARTUP_HOOKS"]);
        Assert.IsNull(RunCommand.Handler.WatchEnvironment(launch, null)["DOTNET_STARTUP_HOOKS"]);
        Assert.AreEqual("1", RunCommand.Handler.WatchEnvironment(launch, null)["REACTOR_SOURCEMAP"]);
    }

    private sealed class RecordingAttach(List<string> order) : IDevToolsService
    {
        public List<(uint Pid, bool Overlay, DevToolsAccess Access)> Calls { get; } = [];
        public DevToolsConnection Result { get; set; } = DevToolsConnection.Ok(3, true);
        public Action? OnConnect { get; set; }

        public Task<DevToolsConnection> ConnectAsync(uint targetPid, bool showOverlay, DevToolsAccess requestedAccess, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            order.Add("attach");
            Calls.Add((targetPid, showOverlay, requestedAccess));
            OnConnect?.Invoke();
            return Task.FromResult(Result);
        }
    }

    // ---- DevTools on by default ----

    private (string Input, string Output) WinUIProject(bool packaged, string? ci = null, DevToolsMode? setting = null)
    {
        var app = Prepare("project", packaged);
        File.WriteAllText(app.Input, "<Project><PropertyGroup><UseWinUI>true</UseWinUI></PropertyGroup></Project>");
        var handler = GetRequiredService<RunCommand.Handler>();
        handler.ReadCiVariable = () => ci;
        handler.ReadDefaultMode = () => setting;
        DevToolsRunTelemetryScope.Begin();
        return (app.Input, app.Output);
    }

    private static JsonElement? DevToolsJson(string output)
    {
        using var document = JsonDocument.Parse(output);
        return document.RootElement.TryGetProperty("devTools", out var devTools) ? devTools.Clone() : null;
    }

    private static void AssertTelemetry(DevToolsMode mode, DevToolsModeSource source, DevToolsOutcome? outcome)
    {
        Assert.AreEqual(new DevToolsRunTelemetryScope.Summary(mode, source, outcome), DevToolsRunTelemetryScope.Current);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Default_WinUIProject_AttachesWithTheToolbar(bool packaged)
    {
        var app = WinUIProject(packaged);
        Assert.AreEqual(0, await Run(app.Input, "--detach", "--json"), TestAnsiConsole.Output);
        Assert.IsTrue(_attach.Calls.Single().Overlay);
        Assert.IsTrue(_projects.BuildOptions.Single().CaptureDevToolsSources, "a default DevTools run builds with source capture");
        var devTools = DevToolsJson(TestAnsiConsole.Output)!.Value;
        Assert.AreEqual("on", devTools.GetProperty("mode").GetString());
        Assert.AreEqual("default", devTools.GetProperty("source").GetString());
        Assert.AreEqual(3, devTools.GetProperty("nodeCount").GetInt32());
        AssertTelemetry(DevToolsMode.On, DevToolsModeSource.Default, DevToolsOutcome.Attached);
    }

    [TestMethod]
    public void Default_AnnouncesHowToFlipIt_OnlyWhenItWasNotAskedFor()
    {
        Assert.AreEqual("DevTools on (default) · turn off for one run: --devtools off · by default: winapp config set run.devtools off",
            RunCommand.Handler.DefaultDevToolsLine(new(DevToolsMode.On, DevToolsModeSource.Default)));
        Assert.AreEqual("DevTools headless (your default) · turn off for one run: --devtools off · by default: winapp config set run.devtools off",
            RunCommand.Handler.DefaultDevToolsLine(new(DevToolsMode.Headless, DevToolsModeSource.Setting)));
        Assert.AreEqual("DevTools off (your default) · turn on for one run: --devtools on · by default: winapp config set run.devtools on",
            RunCommand.Handler.DefaultDevToolsLine(new(DevToolsMode.Off, DevToolsModeSource.Setting)));
        Assert.IsNull(RunCommand.Handler.DefaultDevToolsLine(new(DevToolsMode.On, DevToolsModeSource.Explicit)));
        Assert.IsNull(RunCommand.Handler.DefaultDevToolsLine(new(DevToolsMode.Off, DevToolsModeSource.Explicit)));
        Assert.IsNull(RunCommand.Handler.DefaultDevToolsLine(new(DevToolsMode.Off, DevToolsModeSource.NotWinUI)));
        Assert.IsNull(RunCommand.Handler.DefaultDevToolsLine(new(DevToolsMode.Off, DevToolsModeSource.Ci)));
    }

    [TestMethod]
    public void StepAside_KeepsCommandsInTheReasonBelowTheOneLineSummary()
    {
        Assert.AreEqual(
            "DevTools unavailable: The alias starts a launcher · the app runs without DevTools\nAttach instead:\n    app-launcher.exe",
            RunCommand.Handler.StepAsideLine("The alias starts a launcher.\nAttach instead:\n    app-launcher.exe"));
    }

    [TestMethod]
    public void StepAside_DoesNotSayTheAppRunsWhenItExited()
    {
        Assert.AreEqual(
            "DevTools unavailable: the app exited right after launch (exit code 1)",
            RunCommand.Handler.StepAsideLine("the app exited right after launch (exit code 1).", runsWithoutDevTools: false));
    }

    [TestMethod]
    public async Task Setting_Headless_AttachesWithoutTheToolbar()
    {
        var app = WinUIProject(true, setting: DevToolsMode.Headless);
        _attach.Result = DevToolsConnection.Ok(3, false);
        Assert.AreEqual(0, await Run(app.Input, "--detach", "--json"), TestAnsiConsole.Output);
        Assert.IsFalse(_attach.Calls.Single().Overlay);
        var devTools = DevToolsJson(TestAnsiConsole.Output)!.Value;
        Assert.AreEqual("headless", devTools.GetProperty("mode").GetString());
        Assert.AreEqual("setting", devTools.GetProperty("source").GetString());
        AssertTelemetry(DevToolsMode.Headless, DevToolsModeSource.Setting, DevToolsOutcome.Attached);
    }

    [TestMethod]
    public async Task Setting_Off_RunsPlainly()
    {
        var app = WinUIProject(true, setting: DevToolsMode.Off);
        Assert.AreEqual(0, await Run(app.Input, "--detach", "--json"), TestAnsiConsole.Output);
        Assert.IsEmpty(_attach.Calls);
        Assert.IsFalse(_projects.BuildOptions.Single().CaptureDevToolsSources);
        Assert.AreEqual("setting", DevToolsJson(TestAnsiConsole.Output)!.Value.GetProperty("source").GetString());
        AssertTelemetry(DevToolsMode.Off, DevToolsModeSource.Setting, null);
    }

    [TestMethod]
    public async Task Ci_TurnsTheDefaultOff()
    {
        var app = WinUIProject(true, ci: "true", setting: DevToolsMode.On);
        Assert.AreEqual(0, await Run(app.Input, "--detach", "--json"), TestAnsiConsole.Output);
        Assert.IsEmpty(_attach.Calls);
        Assert.IsEmpty(_environments);
        var devTools = DevToolsJson(TestAnsiConsole.Output)!.Value;
        Assert.AreEqual("off", devTools.GetProperty("mode").GetString());
        Assert.AreEqual("ci", devTools.GetProperty("source").GetString());
        AssertTelemetry(DevToolsMode.Off, DevToolsModeSource.Ci, null);
    }

    [TestMethod]
    public async Task Explicit_WinsOverCi()
    {
        var app = WinUIProject(true, ci: "true");
        Assert.AreEqual(0, await Run(app.Input, "--devtools", "on", "--detach", "--json"), TestAnsiConsole.Output);
        Assert.HasCount(1, _attach.Calls);
        Assert.AreEqual("explicit", DevToolsJson(TestAnsiConsole.Output)!.Value.GetProperty("source").GetString());
        AssertTelemetry(DevToolsMode.On, DevToolsModeSource.Explicit, DevToolsOutcome.Attached);
    }

    [TestMethod]
    [DataRow("--no-launch")]
    [DataRow("--without-alias")]
    public async Task OptionDevToolsCannotWorkWith_TurnsTheDefaultOffWithoutAnError(string option)
    {
        var app = WinUIProject(true);
        Assert.AreEqual(0, await Run(app.Input, option, "--json"), TestAnsiConsole.Output);
        Assert.IsEmpty(_attach.Calls);
        Assert.AreEqual("option", DevToolsJson(TestAnsiConsole.Output)!.Value.GetProperty("source").GetString());
        AssertTelemetry(DevToolsMode.Off, DevToolsModeSource.IncompatibleOption, null);
    }

    // A performance trace measures the app, so DevTools stays out of it. Elevated mode with no registered package fails
    // before anything is recorded, so this test never starts a capture or asks for elevation.
    [TestMethod]
    public async Task Profile_TurnsTheDefaultOff()
    {
        var app = WinUIProject(true);
        _launcher.FakePackageFullName = null;
        var trace = Path.Join(app.Output, "trace");
        Assert.AreEqual(1, await Run(app.Input, "--profile", trace, "--profile-mode", "elevated", "--detach", "--json"));
        Assert.Contains("--profile-mode attach", TestAnsiConsole.Output);
        Assert.IsFalse(Directory.Exists(trace));
        Assert.IsEmpty(_attach.Calls);
        Assert.IsEmpty(_environments);
        Assert.AreEqual("option", DevToolsJson(TestAnsiConsole.Output)!.Value.GetProperty("source").GetString());
        AssertTelemetry(DevToolsMode.Off, DevToolsModeSource.IncompatibleOption, null);
    }

    [TestMethod]
    [DataRow("on", false)]
    [DataRow("headless", true)]
    public async Task ExplicitDevToolsWithProfile_FailsBeforeBuilding(string mode, bool json)
    {
        var app = WinUIProject(true);
        string[] options = ["--devtools", mode, "--profile", Path.Join(app.Output, "trace"), "--detach"];
        Assert.AreEqual(1, await Run(app.Input, json ? [.. options, "--json"] : options));
        Assert.AreEqual(0, _projects.BuildAndResolveCalls.Count);
        var message = json
            ? JsonDocument.Parse(TestAnsiConsole.Output).RootElement.GetProperty("Error").GetString()!
            : ConsoleStdErr.ToString() + TestAnsiConsole.Output;
        Assert.Contains("--profile measures the app without DevTools; remove --devtools or --profile.", message);
    }

    [TestMethod]
    [DataRow("project")]
    [DataRow("folder")]
    [DataRow("single")]
    public async Task NotAWinUIProject_IsOffAndItsJsonAndOutputAreUnchanged(string mode)
    {
        var app = Prepare(mode, true);
        var handler = GetRequiredService<RunCommand.Handler>();
        handler.ReadCiVariable = () => null;
        handler.ReadDefaultMode = () => DevToolsMode.On;
        DevToolsRunTelemetryScope.Begin();
        Assert.AreEqual(0, await Run(app.Input, "--detach", "--json"), TestAnsiConsole.Output);
        Assert.IsEmpty(_attach.Calls);
        Assert.IsNull(DevToolsJson(TestAnsiConsole.Output));
        AssertTelemetry(DevToolsMode.Off, DevToolsModeSource.NotWinUI, null);
    }

    [TestMethod]
    public async Task NotAWinUIProject_HumanOutputHasNoDevToolsLine()
    {
        var app = Prepare("project", true);
        GetRequiredService<RunCommand.Handler>().ReadCiVariable = () => null;
        Assert.AreEqual(0, await Run(app.Input, "--detach"), TestAnsiConsole.Output);
        Assert.IsFalse(TestAnsiConsole.Output.Contains("DevTools", StringComparison.Ordinal), TestAnsiConsole.Output);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Default_ConnectFailureAfterLaunch_KeepsTheSameProcessAndSucceeds(bool packaged)
    {
        var app = WinUIProject(packaged);
        _attach.Result = DevToolsConnection.Fail("The agent did not answer.");
        Assert.AreEqual(0, await Run(app.Input, "--detach", "--json"), TestAnsiConsole.Output);
        Assert.HasCount(1, _launcher.LaunchExecutableCalls, "one process, never relaunched");
        Assert.IsEmpty(_launcher.LaunchCalls);
        Assert.IsFalse(_process.Killed);
        using var document = JsonDocument.Parse(TestAnsiConsole.Output);
        Assert.IsFalse(document.RootElement.TryGetProperty("Error", out _), TestAnsiConsole.Output);
        Assert.AreEqual(12345u, document.RootElement.GetProperty("ProcessId").GetUInt32());
        Assert.Contains("The agent did not answer.", DevToolsJson(TestAnsiConsole.Output)!.Value.GetProperty("unavailable").GetString()!);
        AssertTelemetry(DevToolsMode.On, DevToolsModeSource.Default, DevToolsOutcome.FellBack);
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task Default_ConnectFailure_HumanOutputIsOnePlainLine()
    {
        var app = WinUIProject(true);
        _attach.Result = DevToolsConnection.Fail("Could not locate the target's Windows App Runtime: missing.");
        var (exit, ambient) = await InvokeWithAmbientConsoleCaptureAsync(GetRequiredService<RunCommand>(), [app.Input, "--detach"]);
        Assert.AreEqual(0, exit, TestAnsiConsole.Output);
        var output = System.Text.RegularExpressions.Regex.Replace($"{ambient}{ConsoleStdOut}{ConsoleStdErr}{TestAnsiConsole.Output}", @"\s+", " ");
        Assert.AreEqual(1, System.Text.RegularExpressions.Regex.Count(output, "DevTools unavailable"), output);
        Assert.Contains("DevTools unavailable: Could not locate the target's Windows App Runtime: missing · the app runs without DevTools",
            output);
        Assert.DoesNotContain("attach --pid", output);
    }

    [TestMethod]
    public async Task ServiceFailure_IsReturnedNotLoggedAsAnError()
    {
        // The run prints the returned reason once; an error log here added "[ERROR]" and a stack trace to it.
        var logger = new LevelLogger<DevToolsService>(LogLevel.Information);
        var service = new DevToolsService(logger, GetRequiredService<ICommentPusher>());
        var result = await service.ConnectAsync((uint)Environment.ProcessId, false, DevToolsAccess.Mutation, CancellationToken.None);
        Assert.IsFalse(result.Connected);
        Assert.IsEmpty(logger.Entries.Where(entry => entry.Level >= LogLevel.Warning).ToArray(), result.Error);
    }

    [TestMethod]
    public async Task Default_ConnectFailure_WaitsForTheAppAndReturnsItsExitCode()
    {
        var app = WinUIProject(false);
        _attach.Result = DevToolsConnection.Fail("The agent did not answer.");
        _process = new(12345, 7) { HasExited = false };
        _attach.OnConnect = () => { };
        var run = Run(app.Input, "--json");
        await Task.Delay(200);
        Assert.IsFalse(run.IsCompleted, "a plain run waits for the app");
        _process.HasExited = true;
        Assert.AreEqual(7, await run, TestAnsiConsole.Output);
        Assert.HasCount(1, _launcher.LaunchExecutableCalls);
    }

    [TestMethod]
    public async Task Explicit_ConnectFailure_StillFails()
    {
        var app = WinUIProject(true);
        _attach.Result = DevToolsConnection.Fail("The agent did not answer.");
        Assert.AreEqual(1, await Run(app.Input, "--devtools", "on", "--detach", "--json"), TestAnsiConsole.Output);
        AssertTelemetry(DevToolsMode.On, DevToolsModeSource.Explicit, DevToolsOutcome.Failed);
    }

    [TestMethod]
    public async Task Default_FailureBeforeLaunch_RunsPlainly()
    {
        var app = WinUIProject(true);
        _msix.FakeIdentityResult = _msix.FakeIdentityResult! with
        {
            InspectorAlias = new("winapp-inspector-unit.exe", null, false, "App execution aliases are turned off."),
        };
        Assert.AreEqual(0, await Run(app.Input, "--detach", "--json"), TestAnsiConsole.Output);
        Assert.IsEmpty(_attach.Calls);
        Assert.IsEmpty(_launcher.LaunchExecutableCalls);
        Assert.HasCount(1, _launcher.LaunchCalls, "launched by AUMID, as a plain run");
        using var document = JsonDocument.Parse(TestAnsiConsole.Output);
        Assert.IsFalse(document.RootElement.TryGetProperty("Error", out _), TestAnsiConsole.Output);
        Assert.Contains("aliases are turned off", DevToolsJson(TestAnsiConsole.Output)!.Value.GetProperty("unavailable").GetString()!);
        AssertTelemetry(DevToolsMode.On, DevToolsModeSource.Default, DevToolsOutcome.FellBack);
    }

    [TestMethod]
    public async Task Default_AppAlreadyRunning_IsClosedSoDevToolsStartsCold()
    {
        var app = WinUIProject(true);
        var handler = GetRequiredService<RunCommand.Handler>();
        var closed = new List<int>();
        handler.ProcessesRunningFromLayout = _ => closed.Count == 0 ? [4242] : [];
        handler.CloseRunningProcess = pid => { closed.Add(pid); return true; };
        Assert.AreEqual(0, await Run(app.Input, "--detach"), TestAnsiConsole.Output);
        Assert.AreEqual(4242, closed.Single());
        Assert.HasCount(1, _attach.Calls);
        Assert.Contains("Closed 1 running instance(s) of this app (PID 4242) so DevTools starts cold.", TestAnsiConsole.Output);
    }

    [TestMethod]
    public async Task Default_AppAlreadyRunningAndCannotBeClosed_RunsPlainly()
    {
        var app = WinUIProject(true);
        var handler = GetRequiredService<RunCommand.Handler>();
        handler.ProcessesRunningFromLayout = _ => [4242];
        handler.CloseRunningProcess = _ => false;
        Assert.AreEqual(0, await Run(app.Input, "--detach", "--json"), TestAnsiConsole.Output);
        Assert.IsEmpty(_attach.Calls);
        Assert.HasCount(1, _launcher.LaunchCalls);
        Assert.Contains("4242", DevToolsJson(TestAnsiConsole.Output)!.Value.GetProperty("unavailable").GetString()!);
    }

    [TestMethod]
    [DataRow("on")]
    [DataRow("headless")]
    public async Task Explicit_AppAlreadyRunning_IsClosedLikeTheDefault(string mode)
    {
        var app = WinUIProject(true);
        var handler = GetRequiredService<RunCommand.Handler>();
        var closed = new List<int>();
        handler.ProcessesRunningFromLayout = _ => closed.Count == 0 ? [4242] : [];
        handler.CloseRunningProcess = pid => { _order.Add("close"); closed.Add(pid); return true; };
        _attach.Result = DevToolsConnection.Ok(3, mode == "on");
        Assert.AreEqual(0, await Run(app.Input, "--devtools", mode, "--detach"), TestAnsiConsole.Output);
        Assert.AreEqual(4242, closed.Single());
        Assert.HasCount(1, _attach.Calls);
        Assert.AreSequenceEqual(new List<string> { "environment", "close", "launch", "attach" }, _order);
        Assert.HasCount(1, _environments, "Launch must reuse the prepared engine environment.");
        Assert.Contains("Closed 1 running instance(s) of this app (PID 4242) so DevTools starts cold.", TestAnsiConsole.Output);
    }

    [TestMethod]
    public async Task Off_AppAlreadyRunning_IsClosedSoItsFilesCanBeReplaced()
    {
        var app = WinUIProject(true);
        var handler = GetRequiredService<RunCommand.Handler>();
        var closed = new List<int>();
        handler.ProcessesRunningFromLayout = _ => [4242];
        handler.CloseRunningProcess = pid => { closed.Add(pid); return true; };
        handler.ProcessHasExited = pid => closed.Contains(pid);
        Assert.AreEqual(0, await Run(app.Input, "--devtools", "off", "--detach"), TestAnsiConsole.Output);
        Assert.AreEqual(4242, closed.Single());
        Assert.IsEmpty(_attach.Calls);
        Assert.Contains("Closed the running instance (PID 4242)", TestAnsiConsole.Output);
    }

    [TestMethod]
    public async Task Explicit_AppAlreadyRunningAndCannotBeClosed_Fails()
    {
        var app = WinUIProject(true);
        var handler = GetRequiredService<RunCommand.Handler>();
        handler.ProcessesRunningFromLayout = _ => [4242];
        handler.CloseRunningProcess = _ => false;
        Assert.AreEqual(1, await Run(app.Input, "--devtools", "on", "--detach", "--json"), TestAnsiConsole.Output);
        Assert.IsEmpty(_attach.Calls);
        Assert.Contains("already running (PID 4242) and could not be closed", TestAnsiConsole.Output);
    }

    // A running instance is asked to close normally, so it can save its work, and is terminated only if it doesn't.
    [TestMethod]
    [DataRow(true, true, "close,wait 2s")]
    [DataRow(true, false, "close,wait 2s,kill,wait 5s")]
    [DataRow(false, false, "close,kill,wait 5s")]
    public void CloseRunningProcess_AsksNormallyBeforeTerminating(bool hasWindow, bool exitsOnClose, string expected)
    {
        var steps = new List<string>();
        var killed = false;
        var closed = RunCommand.Handler.CloseThenKill(
            () => { steps.Add("close"); return hasWindow; },
            timeout => { steps.Add($"wait {timeout.TotalSeconds}s"); return killed || exitsOnClose; },
            () => { steps.Add("kill"); killed = true; });
        Assert.AreEqual(expected, string.Join(",", steps));
        Assert.IsTrue(closed);
    }
    [TestMethod]
    public void DevToolsFlag_IsRecordedByValueNotRedacted()
    {
        var parsed = GetRequiredService<WinAppRootCommand>().Parse(["run", ".", "--devtools", "headless"], WinAppParserConfiguration.Default);
        var context = new WinApp.Cli.Telemetry.Events.CommandInvokedEvent(parsed.CommandResult, DateTime.UnixEpoch).Context;
        Assert.Contains("Headless", context);
        Assert.IsFalse(context.Contains("[string]", StringComparison.Ordinal), context);
    }

    [TestMethod]
    public async Task CompletedEvent_CarriesTheResolvedModeSourceAndOutcome()
    {
        var app = WinUIProject(true);
        Assert.AreEqual(0, await Run(app.Input, "--detach", "--json"), TestAnsiConsole.Output);
        var parsed = GetRequiredService<WinAppRootCommand>().Parse(["run", app.Input], WinAppParserConfiguration.Default);
        var completed = new WinApp.Cli.Telemetry.Events.CommandCompletedEvent(parsed.CommandResult, DateTime.UnixEpoch, 0);
        Assert.AreEqual("On", completed.DevToolsMode);
        Assert.AreEqual("Default", completed.DevToolsSource);
        Assert.AreEqual("Attached", completed.DevToolsOutcome);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task CppProject_DevToolsIsOnByDefaultOnlyForWinUI(bool winUI)
    {
        var app = Prepare("project", true);
        var vcxproj = Path.Combine(app.Source!, "App.vcxproj");
        File.WriteAllText(vcxproj, winUI
            ? """<Project><PropertyGroup><UseWinUI>true</UseWinUI></PropertyGroup><ItemGroup><ApplicationDefinition Include="App.xaml" /></ItemGroup></Project>"""
            : """<Project><PropertyGroup><ConfigurationType>Application</ConfigurationType></PropertyGroup><ItemGroup><ClCompile Include="main.cpp" /></ItemGroup></Project>""");
        _projects.InputResolutionOverride = new RunInputResolution(WinAppRunMode.Project, new FileInfo(vcxproj), new DirectoryInfo(app.Source!));
        _projects.BuildOutcome = _projects.BuildOutcome! with
        {
            Resolution = _projects.BuildOutcome.Resolution! with { Csproj = new FileInfo(vcxproj) },
        };
        var handler = GetRequiredService<RunCommand.Handler>();
        handler.ReadCiVariable = () => null;
        handler.ReadDefaultMode = () => null;
        DevToolsRunTelemetryScope.Begin();

        Assert.AreEqual(0, await Run(vcxproj, "--detach", "--json"), TestAnsiConsole.Output);

        Assert.AreEqual(winUI ? 1 : 0, _attach.Calls.Count);
        if (winUI)
        {
            Assert.IsFalse(_environments.Single().Item2, "a C++ app has no .NET runtime to load the managed binding host");
        }
        AssertTelemetry(winUI ? DevToolsMode.On : DevToolsMode.Off,
            winUI ? DevToolsModeSource.Default : DevToolsModeSource.NotWinUI, winUI ? DevToolsOutcome.Attached : null);
    }

    // ---- 'dotnet run' through the NuGet package ----

    private (string Output, string Project, string SourcesFile) NuGetWinUIRun(string? ci = null)
    {
        var app = Prepare("folder", true);
        var project = _tempDirectory.CreateSubdirectory("nuget-project").FullName;
        File.WriteAllText(Path.Combine(project, "App.csproj"), "<Project />");
        File.WriteAllText(Path.Combine(project, "MainWindow.xaml"), "<Window />");
        var sources = Path.Combine(project, "winapp-devtools-sources.txt");
        File.WriteAllLines(sources, [$"project|{Path.Combine(project, "App.csproj")}", "savedState|", "source|MainWindow.xaml"]);
        var handler = GetRequiredService<RunCommand.Handler>();
        handler.ReadCiVariable = () => ci;
        handler.ReadDefaultMode = () => null;
        DevToolsRunTelemetryScope.Begin();
        return (app.Output, project, sources);
    }

    private Task<int> DotnetRun(string output, string framework, string sources, params string[] options) =>
        ParseAndInvokeWithCaptureAsync(GetRequiredService<WinAppRootCommand>(),
            ["run", output, .. options, "--devtools-sources", sources, "--project-framework", framework, "--caller", "nuget-package"]);

    [TestMethod]
    public async Task NuGetWinUIRun_IsOnByDefault_AndInspectsTheProjectSources()
    {
        var run = NuGetWinUIRun();
        Assert.AreEqual(0, await DotnetRun(run.Output, "winui", run.SourcesFile, "--detach", "--json"), TestAnsiConsole.Output);
        Assert.HasCount(1, _attach.Calls);
        Assert.AreEqual((run.Project, true), _environments.Single(), "comments and source lines belong to the project, not the build output");
        Assert.IsNotNull(_launcher.LastEnvironment!["WINAPP_DEVTOOLS_SOURCE_INVENTORY"], "the project's XAML sources are inventoried");
        Assert.AreEqual("default", DevToolsJson(TestAnsiConsole.Output)!.Value.GetProperty("source").GetString());
        AssertTelemetry(DevToolsMode.On, DevToolsModeSource.Default, DevToolsOutcome.Attached);
    }

    [TestMethod]
    [DataRow("wpf")]
    [DataRow("other-dotnet")]
    public async Task NuGetRun_OfAnotherFramework_IsOffAndUnchanged(string framework)
    {
        var run = NuGetWinUIRun();
        Assert.AreEqual(0, await DotnetRun(run.Output, framework, run.SourcesFile, "--detach", "--json"), TestAnsiConsole.Output);
        Assert.IsEmpty(_attach.Calls);
        Assert.IsNull(DevToolsJson(TestAnsiConsole.Output));
        AssertTelemetry(DevToolsMode.Off, DevToolsModeSource.NotWinUI, null);
    }

    [TestMethod]
    public async Task NuGetWinUIRun_InCi_IsOff()
    {
        var run = NuGetWinUIRun(ci: "1");
        Assert.AreEqual(0, await DotnetRun(run.Output, "winui", run.SourcesFile, "--detach", "--json"), TestAnsiConsole.Output);
        Assert.IsEmpty(_attach.Calls);
        AssertTelemetry(DevToolsMode.Off, DevToolsModeSource.Ci, null);
    }

    [TestMethod]
    [DataRow("--no-launch")]
    [DataRow("--without-alias")]
    public async Task NuGetWinUIRun_WithAnOptionDevToolsCannotUse_IsOffWithoutAnError(string option)
    {
        var run = NuGetWinUIRun();
        Assert.AreEqual(0, await DotnetRun(run.Output, "winui", run.SourcesFile, option, "--json"), TestAnsiConsole.Output);
        Assert.IsEmpty(_attach.Calls);
        AssertTelemetry(DevToolsMode.Off, DevToolsModeSource.IncompatibleOption, null);
    }

    [TestMethod]
    public void NuGetDefaultLine_NamesTheMSBuildProperty()
    {
        Assert.AreEqual("DevTools on (default) · turn off for one run: -p:WinAppRunDevTools=off · by default: winapp config set run.devtools off",
            RunCommand.Handler.DefaultDevToolsLine(new(DevToolsMode.On, DevToolsModeSource.Default), dotnetRun: true));
        Assert.AreEqual("DevTools off (your default) · turn on for one run: -p:WinAppRunDevTools=on · by default: winapp config set run.devtools on",
            RunCommand.Handler.DefaultDevToolsLine(new(DevToolsMode.Off, DevToolsModeSource.Setting), dotnetRun: true));
    }

    /// <summary>
    /// A Reactor project with C# but no XAML launches in Sandbox with comments on, because its C# files anchor them,
    /// so it must not be told comments are off. Only a project with neither gets that warning.
    /// </summary>
    [TestMethod]
    public void SandboxCommentsOff_OnlyWhenAReactorProjectHasNoCSharpEither()
    {
        var reactor = new ReactorBuildFacts(true, null, false, false, null);
        var empty = _tempDirectory.CreateSubdirectory("empty");
        var emptyProject = new FileInfo(Path.Combine(empty.FullName, "App.csproj"));
        File.WriteAllText(emptyProject.FullName, "<Project />");
        var withCode = _tempDirectory.CreateSubdirectory("with-code");
        var codeProject = new FileInfo(Path.Combine(withCode.FullName, "App.csproj"));
        File.WriteAllText(codeProject.FullName, "<Project />");
        File.WriteAllText(Path.Combine(withCode.FullName, "App.cs"), "class App { }");

        Assert.IsTrue(RunCommand.Handler.SandboxCommentsOff(emptyProject, [], reactor), "no XAML and no C#: comments are off");
        Assert.IsFalse(RunCommand.Handler.SandboxCommentsOff(codeProject, [], reactor), "the project's C# anchors comments");
        Assert.IsFalse(RunCommand.Handler.SandboxCommentsOff(emptyProject, ["MainPage.xaml"], reactor), "XAML anchors comments");

        var handler = GetRequiredService<RunCommand.Handler>();
        Assert.IsNull(handler.SandboxDevToolsSourceGate(codeProject, [], reactor), "a Reactor project starts without XAML");
        Assert.IsNotNull(handler.SandboxDevToolsSourceGate(codeProject, [], reactor: null), "a XAML app still needs XAML sources");
    }
}

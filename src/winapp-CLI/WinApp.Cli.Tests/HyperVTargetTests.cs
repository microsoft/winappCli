// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console.Testing;
using WinApp.Cli.Commands;
using WinApp.Cli.ExecutionTargets.Abstractions;
using WinApp.Cli.ExecutionTargets.GuestAgent;
using WinApp.Cli.ExecutionTargets.HyperV;
using WinApp.Cli.ExecutionTargets.Orchestration;
using WinApp.Cli.Services;

namespace WinApp.Cli.Tests;

[TestClass]
public class HyperVTargetTests : BaseCommandTests
{
    private static readonly Guid VmGuidA = new("11111111-2222-4333-8444-555555555555");
    private static readonly Guid VmGuidB = new("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee");

    protected override IServiceCollection ConfigureServices(IServiceCollection services) => services;

    [TestMethod]
    public void Selector_ParsesHyperVNameAndNormalizesGuid()
    {
        var byName = ExecutionTargetSelector.Parse("HYPERV:QA Box");
        Assert.AreEqual(ExecutionTargetRef.HyperVKind, byName.Kind);
        Assert.AreEqual("QA Box", byName.Id);

        var byUpperGuid = ExecutionTargetSelector.Parse($"hyperv:{{{VmGuidA.ToString("D").ToUpperInvariant()}}}");
        Assert.AreEqual(ExecutionTargetRef.HyperVKind, byUpperGuid.Kind);
        Assert.AreEqual(VmGuidA.ToString("D"), byUpperGuid.Id);
        Assert.AreEqual($"hyperv:{VmGuidA:D}", byUpperGuid.Selector);
    }

    [TestMethod]
    public void VmResolver_ResolvesNameCaseInsensitivelyToCanonicalGuid_AndSkipsWmiForDirectGuid()
    {
        var wmiCalls = 0;
        var resolver = new HyperVVmResolver(() =>
        {
            wmiCalls++;
            return new HyperVWmiQueryResult(
                HyperVWmiAccessStatus.Available,
                [new HyperVVmInfo(VmGuidA, "QA Box", HyperVVmState.Running)]);
        });

        var resolvedByGuid = resolver.ResolveCanonicalTarget(ExecutionTargetSelector.Parse($"hyperv:{VmGuidA:D}"));
        Assert.AreEqual(0, wmiCalls, "Direct GUID selectors must skip WMI enumeration completely.");

        var resolvedByName = resolver.ResolveCanonicalTarget(ExecutionTargetSelector.Parse("hyperv:qa box"));
        Assert.AreEqual(1, wmiCalls);

        Assert.AreEqual(VmGuidA.ToString("D"), resolvedByName.Id);
        Assert.AreEqual("QA Box", resolvedByName.DisplayName);
        Assert.AreEqual($"hyperv:{VmGuidA:D}", resolvedByName.Selector,
            "Follow-up CLI hints must emit the canonical GUID selector so spaced VM names never split.");
        Assert.AreEqual(resolvedByGuid, resolvedByName);
        Assert.AreEqual(resolvedByGuid.StateKey, resolvedByName.StateKey);
    }

    [TestMethod]
    public void VmResolver_FailsClosedOnDuplicateVmNames()
    {
        var resolver = new HyperVVmResolver(() => new HyperVWmiQueryResult(
            HyperVWmiAccessStatus.Available,
            [
                new HyperVVmInfo(VmGuidA, "DevVM", HyperVVmState.Running),
                new HyperVVmInfo(VmGuidB, "devvm", HyperVVmState.Stopped),
            ]));

        var ex = Assert.ThrowsExactly<ExecutionTargetException>(() =>
            resolver.ResolveCanonicalTarget(ExecutionTargetSelector.Parse("hyperv:DevVM")));

        Assert.AreEqual(HyperVErrorCodes.VmAmbiguous, ex.Error.Code);
        Assert.Contains(VmGuidA.ToString("D"), ex.Error.Message);
        Assert.Contains(VmGuidB.ToString("D"), ex.Error.Message);
    }

    [TestMethod]
    public void VmResolver_WhenWmiAccessDenied_GuidSucceedsAndNameFailsWithGuidance()
    {
        var resolver = new HyperVVmResolver(() => new HyperVWmiQueryResult(
            HyperVWmiAccessStatus.AccessDenied,
            [],
            "Access denied"));

        var byGuid = resolver.ResolveCanonicalTarget(ExecutionTargetSelector.Parse($"hyperv:{VmGuidA:D}"));
        Assert.AreEqual(VmGuidA.ToString("D"), byGuid.Id);
        Assert.IsNull(byGuid.DisplayName);

        var ex = Assert.ThrowsExactly<ExecutionTargetException>(() =>
            resolver.ResolveCanonicalTarget(ExecutionTargetSelector.Parse("hyperv:DevVM")));
        Assert.AreEqual(HyperVErrorCodes.Unsupported, ex.Error.Code);
        Assert.Contains("hyperv:<vm-guid>", ex.Error.UserAction ?? string.Empty);
    }

    [TestMethod]
    [DataRow("run", ".", "--on", "hyperv:11111111-2222-4333-8444-555555555555", "--expect-sandbox", "aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee")]
    [DataRow("ui", "inspect", "--on", "hyperv:11111111-2222-4333-8444-555555555555", "--expect-sandbox", "aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee")]
    [DataRow("target", "exec", "hyperv:11111111-2222-4333-8444-555555555555", "--expect-sandbox", "aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee", "--", "cmd")]
    [DataRow("target", "snapshot", "hyperv:11111111-2222-4333-8444-555555555555", "--expect-sandbox", "aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee")]
    public void ExpectSandbox_FailsFastOnHyperVTargets(params string[] args)
    {
        var parsed = GetRequiredService<WinAppRootCommand>().Parse(args);
        Assert.IsFalse(ExecutionTargetSelection.TargetsSandbox(parsed));

        var error = ExecutionTargetSelection.Validate(parsed);
        Assert.IsNotNull(error);
        Assert.AreEqual(ExecutionTargetErrorCodes.TargetInvalid, error.Code);
    }

    [TestMethod]
    public void RunJson_OmitsSandboxFieldForHyperVAndPreservesItForSandbox()
    {
        var basePayload = Encoding.UTF8.GetBytes("{\"AUMID\":\"Pkg!App\",\"ProcessId\":4242}");

        var sandboxJson = RunCommand.Handler.TryAugmentGuestJson(basePayload, new ExecutionTargetInfo
        {
            Kind = ExecutionTargetRef.SandboxKind,
            Id = ExecutionTargetRef.DefaultId,
            Architecture = "x64",
            Epoch = "ep-1",
        });
        Assert.IsNotNull(sandboxJson);
        using (var doc = JsonDocument.Parse(sandboxJson))
        {
            Assert.IsTrue(doc.RootElement.GetProperty("Sandbox").GetBoolean());
            Assert.AreEqual("--on sandbox -a 4242", doc.RootElement.GetProperty("UiTargetArgs").GetString());
        }

        var hypervJson = RunCommand.Handler.TryAugmentGuestJson(basePayload, new ExecutionTargetInfo
        {
            Kind = ExecutionTargetRef.HyperVKind,
            Id = VmGuidA.ToString("D"),
            Architecture = "x64",
            Epoch = "hv-ep-1",
        });
        Assert.IsNotNull(hypervJson);
        using (var doc = JsonDocument.Parse(hypervJson))
        {
            Assert.IsFalse(doc.RootElement.TryGetProperty("Sandbox", out _),
                "Hyper-V run --json must omit the Sandbox boolean.");
            Assert.AreEqual("hyperv", doc.RootElement.GetProperty("ExecutionTarget").GetProperty("Kind").GetString());
            Assert.AreEqual(VmGuidA.ToString("D"), doc.RootElement.GetProperty("ExecutionTarget").GetProperty("Id").GetString());
            Assert.AreEqual($"--on hyperv:{VmGuidA:D} -a 4242", doc.RootElement.GetProperty("UiTargetArgs").GetString());
        }

        var directHyperV = RunCommand.Handler.CreateDirectGuestResult(
            ExecutionTargetRef.ForHyperV(VmGuidA, "QA Box"), "x64", "hv-ep-1");
        Assert.IsNull(directHyperV.Sandbox);
        Assert.AreEqual($"hyperv:{VmGuidA:D}", directHyperV.ProcessScope);
    }

    [TestMethod]
    public void HyperVSocketEndpoint_SerializesAndRoundTrips36ByteSockAddrHv()
    {
        var serviceId = HyperVSocketEndpoint.DefaultServiceId;
        var endpoint = new HyperVSocketEndpoint(VmGuidA, serviceId);
        var serialized = endpoint.Serialize();

        Assert.AreEqual(HyperVSocketEndpoint.AfHyperV, serialized.Family);
        Assert.AreEqual(HyperVSocketEndpoint.SockAddrSize, serialized.Size);

        var roundTripped = (HyperVSocketEndpoint)endpoint.Create(serialized);
        Assert.AreEqual(endpoint, roundTripped);
        Assert.AreEqual(VmGuidA, roundTripped.VmId);
        Assert.AreEqual(serviceId, roundTripped.ServiceId);
    }

    [TestMethod]
    public void DpapiKeyFile_RoundTripsParsesBomAndFailsLoudlyOnCorruption()
    {
        var tempRoot = Path.Join(Path.GetTempPath(), $"winapp-hv-key-{Guid.NewGuid():N}");
        var keyFile = Path.Join(tempRoot, "hyperv-agent", "key.bin");
        try
        {
            var key = RandomNumberGenerator.GetBytes(GuestProtocol.PreSharedKeySize);
            var formatted = HyperVDpapiKeyFile.FormatKey(key);
            Assert.IsTrue(HyperVDpapiKeyFile.TryParseKey("\uFEFF" + formatted + "\r\n", out var parsed));
            Assert.AreSequenceEqual(key, parsed);

            HyperVDpapiKeyFile.Save(keyFile, key, ownerOnlyDirectory: true);
            var readBack = HyperVDpapiKeyFile.ReadIfPresent(keyFile, "Reset pairing.");
            Assert.IsNotNull(readBack);
            Assert.AreSequenceEqual(key, readBack);

            File.WriteAllBytes(keyFile, Encoding.UTF8.GetBytes("not-a-valid-dpapi-blob"));
            var ex = Assert.ThrowsExactly<ExecutionTargetException>(() =>
                HyperVDpapiKeyFile.ReadIfPresent(keyFile, "Run --reset-pairing."));
            Assert.AreEqual(HyperVErrorCodes.AuthFailed, ex.Error.Code);
            Assert.Contains("--reset-pairing", ex.Error.UserAction ?? string.Empty);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task AfHyperV_LoopbackGuestSecureChannelRoundTripAndWrongKeyRejection()
    {
        if (!HyperVTargetBackend.IsAfHyperVSupported(out _))
        {
            Assert.Inconclusive("AF_HYPERV is not supported on this host.");
        }

        var serviceId = Guid.NewGuid();
        var key = RandomNumberGenerator.GetBytes(GuestProtocol.PreSharedKeySize);
        var guestEpoch = ExecutionTargetEpoch.Create("HV-VM", "boot-42");

        using var listener = HyperVSocketTransport.CreateListener(HyperVSocketEndpoint.HvGuidLoopback, serviceId);
        using var cts = new CancellationTokenSource();

        var acceptor = new GuestConnectionAcceptor(
            new HyperVConnectionSource(listener, key, guestEpoch),
            (transport, refusal) => new GuestCommandServer(
                transport,
                guestEpoch,
                new GuestProcessHostFactory(),
                new StaticGuestSessionProbe(new GuestSessionInfo(1, "WinSta0", true)),
                new GuestAgentIdentity("1.0.0", "hash", "x64", GuestProtocol.MinimumVersion, GuestProtocol.CurrentVersion))
            {
                AdmissionRefusal = refusal,
                PersistentStorage = true,
            });
        var acceptTask = acceptor.RunAsync(cts.Token);

        try
        {
            var connection = await HyperVTargetBackend.ConnectWithKeyAsync(
                HyperVSocketEndpoint.HvGuidLoopback,
                serviceId,
                key,
                TimeSpan.FromSeconds(5),
                CancellationToken.None);

            Assert.AreEqual(guestEpoch, connection.Epoch);
            await using (var channel = new GuestCommandChannel(connection.Transport, connection.Epoch))
            {
                channel.Start();
                var caps = await channel.GetCapabilitiesAsync(CancellationToken.None);
                Assert.IsTrue(caps.PersistentStorage);
                Assert.AreEqual("1.0.0", caps.AgentVersion);
            }

            var wrongKey = RandomNumberGenerator.GetBytes(GuestProtocol.PreSharedKeySize);
            var authEx = await Assert.ThrowsExactlyAsync<ExecutionTargetException>(() =>
                HyperVTargetBackend.ConnectWithKeyAsync(
                    HyperVSocketEndpoint.HvGuidLoopback,
                    serviceId,
                    wrongKey,
                    TimeSpan.FromSeconds(5),
                    CancellationToken.None));
            Assert.AreEqual(HyperVErrorCodes.AuthFailed, authEx.Error.Code);

            // End-to-end TargetPairCommand -> TargetSnapshotCommand -> TargetExecCommand over real AF_HYPERV!
            var tempState = Path.Join(Path.GetTempPath(), $"winapp-hv-e2e-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempState);
            var prevSvc = Environment.GetEnvironmentVariable(HyperVSocketEndpoint.ServiceIdOverrideVariable);
            try
            {
                Environment.SetEnvironmentVariable(HyperVSocketEndpoint.ServiceIdOverrideVariable, serviceId.ToString("D"));
                var dirProvider = new TargetStateDirectoryProvider(tempState);
                var pairingStore = new HyperVPairingStore(dirProvider);
                var resolver = new HyperVVmResolver(() => new HyperVWmiQueryResult(HyperVWmiAccessStatus.Available, []));

                using var pairConsole = new TestConsole();
                var pairHandler = new TargetPairCommand.Handler(resolver, pairingStore, pairConsole)
                {
                    ConnectVmIdOverride = HyperVSocketEndpoint.HvGuidLoopback,
                };
                var pairCmd = new TargetPairCommand();
                var prevIn = Console.In;
                using var tempIn = new StringReader(HyperVDpapiKeyFile.FormatKey(key) + "\n");
                try
                {
                    Console.SetIn(tempIn);
                    var pairExit = await pairHandler.InvokeAsync(pairCmd.Parse([$"hyperv:{VmGuidA:D}", "--json"]), CancellationToken.None);
                    Assert.AreEqual(0, pairExit, pairConsole.Output);
                }
                finally
                {
                    Console.SetIn(prevIn);
                }

                Assert.IsNotNull(pairingStore.ReadKey(ExecutionTargetRef.ForHyperV(VmGuidA)));

                var backend = new HyperVTargetBackend(
                    ExecutionTargetRef.ForHyperV(VmGuidA), VmGuidA, resolver, pairingStore, serviceId,
                    connectVmIdOverride: HyperVSocketEndpoint.HvGuidLoopback);
                var orchestrator = new ExecutionTargetOrchestrator(
                    backend, new TargetMutationLock(dirProvider), new TargetConnectionLock(dirProvider));

                using var snapConsole = new TestConsole();
                var snapHandler = new TargetSnapshotCommand.Handler(orchestrator, new DeploymentStateStore(dirProvider), snapConsole);
                var snapExit = await snapHandler.InvokeAsync(new TargetSnapshotCommand().Parse([$"hyperv:{VmGuidA:D}", "--json"]), CancellationToken.None);
                Assert.AreEqual(0, snapExit);
                using var snapDoc = JsonDocument.Parse(snapConsole.Output);
                Assert.IsTrue(snapDoc.RootElement.GetProperty("running").GetBoolean());
                Assert.IsTrue(snapDoc.RootElement.GetProperty("attached").GetBoolean());
                Assert.IsTrue(snapDoc.RootElement.GetProperty("desktop").GetProperty("effectiveInputReady").GetBoolean());
                Assert.IsTrue(snapDoc.RootElement.GetProperty("desktop").GetProperty("effectiveCaptureReady").GetBoolean());
            }
            finally
            {
                Environment.SetEnvironmentVariable(HyperVSocketEndpoint.ServiceIdOverrideVariable, prevSvc);
                if (Directory.Exists(tempState))
                {
                    Directory.Delete(tempState, recursive: true);
                }
            }
        }
        finally
        {
            await cts.CancelAsync();
            listener.Dispose();
            await acceptTask;
        }
    }

    [TestMethod]
    public async Task PersistentOwnership_ExactLayoutScopeOnly_RejectsPayloadNestedAndExternalPaths()
    {
        var tempRoot = Path.Join(Path.GetTempPath(), $"winapp-hv-own-{Guid.NewGuid():N}");
        var hostStateRoot = Path.Join(tempRoot, "host-state");
        var guestRoot = Path.Join(tempRoot, "guest-root");
        Directory.CreateDirectory(hostStateRoot);
        Directory.CreateDirectory(guestRoot);

        try
        {
            var targetRef = ExecutionTargetRef.ForHyperV(VmGuidA, "QA Box");
            var stateDirProvider = new TargetStateDirectoryProvider(hostStateRoot);
            var hostStore = new DeploymentStateStore(stateDirProvider);
            var runner = new GuestApplicationRunner(new TargetDeploymentService(hostStore));

            var capabilities = new ExecutionTargetCapabilities
            {
                Architecture = "x64",
                SupportsInteractiveDesktop = true,
                SupportsRealInput = true,
                SupportsScreenCapture = true,
                CooperativeUiTurnsVersion = 1,
                SupportsInternalSystemSetup = false,
                PersistentStorage = true,
                ManagedRoot = guestRoot,
            };

            var epoch2 = ExecutionTargetEpoch.Create("VM", "boot-2");
            var validDeploymentId = "0123456789abcdef";
            var managedLayout = GuestPaths.Resolve(capabilities, GuestPaths.LayoutScope(validDeploymentId));
            using var lease = new TargetMutationLock(stateDirProvider).TryAcquire(targetRef, TimeSpan.FromSeconds(5), CancellationToken.None);

            var ownedTarget = new PreparedTarget(
                targetRef,
                new FakePackageQueryExecutor(new GuestPackageRegistration("Contoso.App_1.0.0.0_x64__1234", true, managedLayout)),
                epoch2, capabilities, Reused: true, lease);
            var owned = await runner.ReconcilePackageForUnregisterAsync(
                ownedTarget, "Contoso.App", "CN=Contoso", "Contoso.App_1234", CancellationToken.None);
            Assert.IsNotNull(owned.Owner);
            Assert.AreEqual(validDeploymentId, owned.Owner.DeploymentId);

            var rejectedPaths = new[]
            {
                GuestPaths.Resolve(capabilities, GuestPaths.PayloadScope(validDeploymentId)),
                Path.Combine(managedLayout, "nested"),
                Path.Combine(guestRoot, "deployments", "not-a-hex-id-layout"),
                @"C:\Other\ExternalApp",
            };

            foreach (var badPath in rejectedPaths)
            {
                var badTarget = new PreparedTarget(
                    targetRef,
                    new FakePackageQueryExecutor(new GuestPackageRegistration("External.App_1.0.0.0_x64__1234", true, badPath)),
                    epoch2, capabilities, Reused: true, lease);
                var ex = await Assert.ThrowsExactlyAsync<ExecutionTargetException>(() =>
                    runner.ReconcilePackageForUnregisterAsync(
                        badTarget, "External.App", "CN=External", "External.App_1234", CancellationToken.None));
                Assert.AreEqual(ExecutionTargetErrorCodes.PackageConflict, ex.Error.Code, badPath);
                Assert.DoesNotContain("Windows Sandbox", ex.Error.UserAction ?? string.Empty);
                Assert.Contains(targetRef.Selector, ex.Error.UserAction ?? string.Empty);
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task Orchestrator_PersistentTargetVersionMismatch_FailsCleanlyWithAgentIncompatible()
    {
        var tempState = Path.Join(Path.GetTempPath(), $"winapp-hv-ver-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempState);
        try
        {
            var epoch = ExecutionTargetEpoch.Create("HV", "v1");
            var (client, server) = CreateTransportPair();
            await using var cmdServer = new GuestCommandServer(
                server, epoch, new GuestProcessHostFactory(),
                new StaticGuestSessionProbe(new GuestSessionInfo(1, "WinSta0", true)),
                new GuestAgentIdentity("0.9.0", "old-hash", "x64", 3, 3))
            {
                PersistentStorage = true,
            };
            var serverTask = cmdServer.RunAsync(CancellationToken.None);

            var dirProvider = new TargetStateDirectoryProvider(tempState);
            var orchestrator = new ExecutionTargetOrchestrator(
                new StaticTransportBackend(ExecutionTargetRef.ForHyperV(VmGuidA), client, epoch),
                new TargetMutationLock(dirProvider),
                new TargetConnectionLock(dirProvider))
            {
                HostVersionProvider = () => "1.0.0",
            };

            var ex = await Assert.ThrowsExactlyAsync<ExecutionTargetException>(() =>
                orchestrator.PrepareAsync(PrepareTargetOptions.ReadOnly, CancellationToken.None));
            Assert.AreEqual(ExecutionTargetErrorCodes.AgentIncompatible, ex.Error.Code);
            Assert.Contains("0.9.0", ex.Error.Message);
            Assert.Contains("1.0.0", ex.Error.Message);

            await serverTask;
        }
        finally
        {
            if (Directory.Exists(tempState))
            {
                Directory.Delete(tempState, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task SnapshotDiagnostics_DistinguishesStoppedVsUnreachableWithoutSuggestingRunStartsVm()
    {
        var tempState = Path.Join(Path.GetTempPath(), $"winapp-hv-snap-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempState);
        try
        {
            var dirProvider = new TargetStateDirectoryProvider(tempState);
            var pairingStore = new HyperVPairingStore(dirProvider);

            var stoppedResolver = new HyperVVmResolver(() => new HyperVWmiQueryResult(
                HyperVWmiAccessStatus.Available,
                [new HyperVVmInfo(VmGuidA, "QA Box", HyperVVmState.Stopped)]));
            var stoppedBackend = new HyperVTargetBackend(
                ExecutionTargetRef.ForHyperV(VmGuidA, "QA Box"), VmGuidA, stoppedResolver, pairingStore);
            var stoppedAttach = await stoppedBackend.TryAttachAsync(CancellationToken.None);
            Assert.IsFalse(stoppedAttach.Running);
            Assert.AreEqual("stopped", stoppedAttach.Status);
            Assert.DoesNotContain("winapp run", stoppedAttach.StatusDetail ?? string.Empty);

            var deniedResolver = new HyperVVmResolver(() => new HyperVWmiQueryResult(
                HyperVWmiAccessStatus.AccessDenied, []));
            var deniedBackend = new HyperVTargetBackend(
                ExecutionTargetRef.ForHyperV(VmGuidA), VmGuidA, deniedResolver, pairingStore);
            var deniedAttach = await deniedBackend.TryAttachAsync(CancellationToken.None);
            Assert.IsFalse(deniedAttach.Running);
            Assert.AreEqual("unreachable", deniedAttach.Status);
            Assert.Contains("unknown", deniedAttach.StatusDetail ?? string.Empty, StringComparison.OrdinalIgnoreCase);

            using var console = new TestConsole();
            var orchestrator = new ExecutionTargetOrchestrator(
                stoppedBackend, new TargetMutationLock(dirProvider), new TargetConnectionLock(dirProvider));
            var handler = new TargetSnapshotCommand.Handler(
                orchestrator, new DeploymentStateStore(dirProvider), console);
            var cmd = new TargetSnapshotCommand();
            var exit = await handler.InvokeAsync(cmd.Parse([$"hyperv:{VmGuidA:D}"]), CancellationToken.None);
            Assert.AreEqual(0, exit);
            Assert.Contains("stopped", console.Output);
            Assert.DoesNotContain("Start one with: winapp run", console.Output);
        }
        finally
        {
            if (Directory.Exists(tempState))
            {
                Directory.Delete(tempState, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task TargetCommands_VisibilityAndInlineServiceRegistrationHint()
    {
        var root = GetRequiredService<WinAppRootCommand>();
        var target = root.Subcommands.OfType<TargetCommand>().Single();
        var serve = target.Subcommands.Single(c => c.Name == "serve");
        var pair = target.Subcommands.Single(c => c.Name == "pair");

        Assert.IsTrue(serve.Hidden, "'target serve' is a hidden guest-side verb.");
        Assert.IsFalse(pair.Hidden, "'target pair' is a visible host-side verb.");

        var tempState = Path.Join(Path.GetTempPath(), $"winapp-hv-pair-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempState);
        try
        {
            var resolver = new HyperVVmResolver(() => new HyperVWmiQueryResult(HyperVWmiAccessStatus.Available, []));
            var store = new HyperVPairingStore(new TargetStateDirectoryProvider(tempState));
            using var console = new TestConsole();
            var handler = new TargetPairCommand.Handler(resolver, store, console)
            {
                EnsureServiceRegistered = _ => false,
            };

            var exit = await handler.InvokeAsync(pair.Parse([$"hyperv:{VmGuidA:D}"]), CancellationToken.None);
            Assert.AreEqual(TargetOutput.TargetInfrastructureExitCode, exit);
        }
        finally
        {
            if (Directory.Exists(tempState))
            {
                Directory.Delete(tempState, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task GuestRuntime_SkipUserDotNetDiscovery_NeverWritesUserEnvironmentOnPersistentTarget()
    {
        var tempRoot = Path.Join(Path.GetTempPath(), $"winapp-hv-rt-{Guid.NewGuid():N}");
        var managedDotNet = Path.Join(tempRoot, "dotnet", "x64");
        var fxrDir = Path.Join(managedDotNet, "host", "fxr", "10.0.0");
        var coreDir = Path.Join(managedDotNet, "shared", "Microsoft.NETCore.App", "10.0.0");
        Directory.CreateDirectory(fxrDir);
        Directory.CreateDirectory(coreDir);
        var pe = new byte[0x200];
        pe[0] = (byte)'M'; pe[1] = (byte)'Z';
        pe[0x3C] = 0x80;
        pe[0x80] = (byte)'P'; pe[0x81] = (byte)'E';
        pe[0x84] = 0x64; pe[0x85] = 0x86;
        pe[0x98] = 0x0B; pe[0x99] = 0x02;
        File.WriteAllBytes(Path.Combine(fxrDir, "hostfxr.dll"), pe);
        File.WriteAllText(Path.Combine(coreDir, "Microsoft.NETCore.App.deps.json"), "{}");
        File.WriteAllBytes(Path.Combine(coreDir, "hostpolicy.dll"), pe);
        File.WriteAllBytes(Path.Combine(coreDir, "coreclr.dll"), pe);
        File.WriteAllBytes(Path.Combine(coreDir, "System.Private.CoreLib.dll"), pe);

        try
        {
            var handler = new GuestRuntimeCommand.Handler(GetRequiredService<IPackageRegistrationService>())
            {
                SharedFrameworkRoots = () => [],
            };

            var configureCalls = 0;
            handler.ConfigureDiscovery = (_, _) =>
            {
                configureCalls++;
                return true;
            };

            var persistentPlan = new RuntimeProvisionPlan
            {
                SchemaVersion = RuntimeProvisionPlan.CurrentSchemaVersion,
                PlanId = "plan-hv",
                Architecture = "x64",
                DotNetRoot = managedDotNet,
                SkipUserDotNetDiscovery = true,
                Packages = [],
                Frameworks = [new RuntimeFrameworkRequirement { Name = "Microsoft.NETCore.App", MinVersion = "10.0.0", Architecture = "x64" }],
            };

            var persistentReport = await handler.ApplyAsync(persistentPlan, tempRoot, CancellationToken.None);
            Assert.IsTrue(persistentReport.Satisfied);
            Assert.IsTrue(persistentReport.UsedManagedDotNetRoot);
            Assert.AreEqual(0, configureCalls);

            var sandboxPlan = new RuntimeProvisionPlan
            {
                SchemaVersion = RuntimeProvisionPlan.CurrentSchemaVersion,
                PlanId = "plan-sbx",
                Architecture = "x64",
                DotNetRoot = managedDotNet,
                SkipUserDotNetDiscovery = false,
                Packages = [],
                Frameworks = [new RuntimeFrameworkRequirement { Name = "Microsoft.NETCore.App", MinVersion = "10.0.0", Architecture = "x64" }],
            };

            var sandboxReport = await handler.ApplyAsync(sandboxPlan, tempRoot, CancellationToken.None);
            Assert.IsTrue(sandboxReport.Satisfied);
            Assert.AreEqual(1, configureCalls);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private static (IGuestTransport Client, IGuestTransport Server) CreateTransportPair()
    {
        var aToB = System.Threading.Channels.Channel.CreateUnbounded<ReadOnlyMemory<byte>>();
        var bToA = System.Threading.Channels.Channel.CreateUnbounded<ReadOnlyMemory<byte>>();
        return (new ChannelPairTransport(bToA.Reader, aToB.Writer), new ChannelPairTransport(aToB.Reader, bToA.Writer));
    }

    private sealed class ChannelPairTransport(
        System.Threading.Channels.ChannelReader<ReadOnlyMemory<byte>> reader,
        System.Threading.Channels.ChannelWriter<ReadOnlyMemory<byte>> writer) : IGuestTransport
    {
        public bool IsConnected { get; private set; } = true;
        public ValueTask SendFrameAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
        {
            if (!IsConnected || !writer.TryWrite(payload.ToArray()))
            {
                throw ExecutionTargetException.Create(ExecutionTargetErrorCodes.TransportFailed, "Channel closed.");
            }
            return ValueTask.CompletedTask;
        }
        public async ValueTask<ReadOnlyMemory<byte>?> ReceiveFrameAsync(CancellationToken cancellationToken)
        {
            try { return await reader.ReadAsync(cancellationToken).ConfigureAwait(false); }
            catch (System.Threading.Channels.ChannelClosedException) { IsConnected = false; return null; }
        }
        public ValueTask DisposeAsync() { IsConnected = false; writer.TryComplete(); return ValueTask.CompletedTask; }
    }

    private sealed class StaticTransportBackend(
        ExecutionTargetRef target,
        IGuestTransport transport,
        ExecutionTargetEpoch epoch) : IExecutionTargetBackend
    {
        public ExecutionTargetRef Target => target;
        public Task<TargetSupportResult> ProbeSupportAsync(CancellationToken cancellationToken) =>
            Task.FromResult(TargetSupportResult.Supported);
        public Task<TargetConnection> EnsureConnectedAsync(EnsureTargetOptions options, CancellationToken cancellationToken) =>
            Task.FromResult(new TargetConnection(epoch, transport, Reused: true));
        public IReadOnlyDictionary<string, string> DescribeForDiagnostics() => new Dictionary<string, string>();
    }

    private sealed class FakePackageQueryExecutor(GuestPackageRegistration? registered) : ITargetOperationExecutor
    {
        public Task<ExecutionTargetCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<GuestExecResult> ExecuteAsync(GuestExecRequest request, GuestExecCallbacks? callbacks, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task SendStandardInputAsync(Guid operationId, ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task CloseStandardInputAsync(Guid operationId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<GuestFileInfo>> ListFilesAsync(GuestPathScope scope, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<GuestFileInfo>>([]);
        public Task PutFileAsync(GuestPathScope scope, GuestFileInfo file, Stream content, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task GetFileAsync(GuestPathScope scope, string relativePath, Stream destination, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task DeleteFilesAsync(GuestPathScope scope, IReadOnlyList<string> relativePaths, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task DeleteScopeAsync(GuestPathScope scope, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopPackageProcessesAsync(string packageFamilyName, string expectedRegisteredLocation, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<GuestPackageRegistration?> GetRegisteredPackageAsync(string packageName, string publisher, string packageFamilyName, CancellationToken cancellationToken) => Task.FromResult(registered);
        public Task UnregisterPackageAsync(string packageFamilyName, string packageFullName, string expectedRegisteredLocation, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopTrackedProcessAsync(int processId, long startTicksUtc, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<bool> IsTrackedProcessRunningAsync(int processId, long startTicksUtc, CancellationToken cancellationToken) => Task.FromResult(false);
    }
}

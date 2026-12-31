// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Invocation;
using System.Net.Sockets;
using System.Security.Cryptography;
using WinApp.Cli.ExecutionTargets.Abstractions;
using WinApp.Cli.ExecutionTargets.GuestAgent;
using WinApp.Cli.ExecutionTargets.HyperV;
using WinApp.Cli.ExecutionTargets.Orchestration;
using WinApp.Cli.Services;

namespace WinApp.Cli.Commands;

/// <summary>
/// Hidden guest-side <c>AF_HYPERV</c> listener for persistent Hyper-V VMs (matching <c>guest-agent</c>).
/// Reuses <see cref="GuestSecureChannel"/> with a 32-byte DPAPI-protected pre-shared key stored under
/// <c>C:\WinApp\hyperv-agent\key.bin</c> (owner-only DACL on <c>hyperv-agent\</c> only).
/// </summary>
internal sealed class TargetServeCommand : Command, IShortDescription
{
    public string ShortDescription => "Listen for host commands inside a Hyper-V VM over AF_HYPERV";

    public static Option<bool> ResetPairingOption { get; } = new("--reset-pairing")
    {
        Description = "Rotate the stored DPAPI pairing key so hosts must re-pair with the new key.",
    };

    public static Option<string?> ManagedRootOption { get; } = new("--managed-root")
    {
        Description = "Override the guest managed root directory (default: C:\\WinApp).",
        Hidden = true,
    };

    public TargetServeCommand()
        : base(
            "serve",
            "Run the persistent winapp guest listener inside a Hyper-V VM over native AF_HYPERV sockets.")
    {
        Hidden = true;

        Options.Add(ResetPairingOption);
        Options.Add(ManagedRootOption);
    }

    public sealed class Handler(
        IGuestSessionProbe sessionProbe,
        IGuestProcessHostFactory processes,
        IAppLauncherService appLauncher,
        IPackageRegistrationService packageRegistration)
        : AsynchronousCommandLineAction
    {
        /// <summary>Test-only bind VM ID override (for example <see cref="HyperVSocketEndpoint.HvGuidLoopback"/>).</summary>
        internal Guid? BindVmIdOverride { get; set; }

        public override async Task<int> InvokeAsync(
            ParseResult parseResult,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(parseResult);

            var resetPairing = parseResult.GetValue(ResetPairingOption);
            var managedRoot = parseResult.GetValue(ManagedRootOption);
            if (string.IsNullOrWhiteSpace(managedRoot))
            {
                managedRoot = GuestAgentRunner.DefaultManagedRoot;
            }

            var serviceId = HyperVSocketEndpoint.ResolveServiceId();
            var bindVmId = BindVmIdOverride ?? HyperVSocketEndpoint.HvGuidParent;

            GuestJobObject.EnsureAgentContainment();
            // Keep default inherited ACL on C:\WinApp (never strip SYSTEM/Administrators);
            // owner-only DACL is applied strictly to C:\WinApp\hyperv-agent\ below.
            Directory.CreateDirectory(managedRoot);

            // Bind AF_HYPERV listener BEFORE resetting any stored key so a failed bind never wipes a live key.
            Socket listener;
            try
            {
                listener = HyperVSocketTransport.CreateListener(bindVmId, serviceId);
            }
            catch (SocketException ex)
            {
                parseResult.InvocationConfiguration.Error.WriteLine(
                    $"Failed to bind AF_HYPERV listener ({bindVmId:D}/{serviceId:D}): {ex.SocketErrorCode} - {ex.Message}");
                return 1;
            }

            var stdout = parseResult.InvocationConfiguration.Output;
            var stderr = parseResult.InvocationConfiguration.Error;

            try
            {
                var keyPath = TargetPathSafety.CombineInsideRoot(managedRoot, "hyperv-agent", "key.bin");
                if (resetPairing)
                {
                    HyperVDpapiKeyFile.Delete(keyPath);
                }

                byte[] key;
                try
                {
                    key = HyperVDpapiKeyFile.ReadIfPresent(
                        keyPath,
                        "Restart with 'winapp target serve --reset-pairing' to generate a fresh pairing key.")
                        ?? GenerateAndSaveKey(keyPath);
                }
                catch (ExecutionTargetException ex)
                {
                    stderr.WriteLine(ex.Error.Message);
                    if (ex.Error.UserAction is { Length: > 0 } action)
                    {
                        stderr.WriteLine(action);
                    }
                    return 1;
                }

                var identity = await GuestAgentIdentity.ForCurrentProcessAsync(cancellationToken).ConfigureAwait(false);
                var bootNonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
                var epoch = ExecutionTargetEpoch.Create(Environment.MachineName, bootNonce);

                var bindLabel = bindVmId == HyperVSocketEndpoint.HvGuidLoopback ? "loopback" : "parent";
                var detectedVmId = HyperVSocketEndpoint.TryReadGuestVmId();
                var selectorHint = detectedVmId is { } vmGuid
                    ? $"hyperv:{vmGuid:D}"
                    : "hyperv:<vm-name-or-guid>";

                stdout.WriteLine($"Listening on AF_HYPERV ({bindLabel}, service {serviceId:D})");
                stdout.WriteLine($"Epoch: {epoch.Value}");
                stdout.WriteLine($"Pairing key: {HyperVDpapiKeyFile.FormatKey(key)}");
                stdout.WriteLine($"Run on host: winapp target pair {selectorHint}");
                stdout.Flush();

                var files = new GuestFileService(managedRoot);
                var acceptor = new GuestConnectionAcceptor(
                    new HyperVConnectionSource(listener, key, epoch),
                    (transport, refusal) => new GuestCommandServer(
                        transport,
                        epoch,
                        processes,
                        sessionProbe,
                        identity,
                        files,
                        Environment.ProcessPath,
                        appLauncher,
                        packageRegistration)
                    {
                        AdmissionRefusal = refusal,
                        PersistentStorage = true,
                    });

                using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                ConsoleCancelEventHandler onCancel = (_, e) =>
                {
                    e.Cancel = true;
                    shutdown.Cancel();
                };
                Console.CancelKeyPress += onCancel;

                try
                {
                    await acceptor.RunAsync(shutdown.Token).ConfigureAwait(false);
                    return 0;
                }
                catch (OperationCanceledException)
                {
                    return 0;
                }
                finally
                {
                    Console.CancelKeyPress -= onCancel;
                }
            }
            finally
            {
                listener.Dispose();
            }
        }

        private static byte[] GenerateAndSaveKey(string keyPath)
        {
            var generated = RandomNumberGenerator.GetBytes(GuestProtocol.PreSharedKeySize);
            HyperVDpapiKeyFile.Save(keyPath, generated, ownerOnlyDirectory: true);
            return generated;
        }
    }
}

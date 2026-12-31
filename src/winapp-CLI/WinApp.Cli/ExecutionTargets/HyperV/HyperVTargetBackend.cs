// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Net.Sockets;
using WinApp.Cli.ExecutionTargets.Abstractions;
using WinApp.Cli.ExecutionTargets.GuestAgent;
using WinApp.Cli.ExecutionTargets.Orchestration;

namespace WinApp.Cli.ExecutionTargets.HyperV;

/// <summary>Stable failure codes for the native Hyper-V execution target provider.</summary>
internal static class HyperVErrorCodes
{
    public const string NotPaired = "hyperv_not_paired";
    public const string AuthFailed = "hyperv_auth_failed";
    public const string VmNotFound = "hyperv_vm_not_found";
    public const string VmAmbiguous = "hyperv_vm_ambiguous";
    public const string TransportFailed = "hyperv_transport_failed";
    public const string Unsupported = "hyperv_unsupported";
}

/// <summary>
/// Execution target backend for a persistent Hyper-V VM reached over native <c>AF_HYPERV</c>
/// sockets reusing <see cref="GuestSecureChannel"/> with a 32-byte DPAPI-protected PSK.
/// Deliberately does NOT implement <see cref="IHostRenderedTarget"/>: input and capture readiness
/// live inside the guest.
/// </summary>
internal sealed class HyperVTargetBackend(
    ExecutionTargetRef canonicalTarget,
    Guid vmGuid,
    IHyperVVmResolver vmResolver,
    IHyperVPairingStore pairingStore,
    Guid? serviceIdOverride = null,
    Guid? connectVmIdOverride = null)
    : IExecutionTargetBackend, IInspectableTarget, IHostReadinessTarget
{
    internal static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);
    internal static readonly TimeSpan InspectTimeout = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);

    public ExecutionTargetRef Target { get; } = canonicalTarget;

    public Guid VmGuid { get; } = vmGuid;

    public Task<TargetSupportResult> ProbeSupportAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!IsAfHyperVSupported(out var socketError))
        {
            return Task.FromResult(TargetSupportResult.Unsupported(new ExecutionTargetErrorInfo
            {
                Code = HyperVErrorCodes.Unsupported,
                Message = $"Hyper-V sockets (AF_HYPERV) are not available on this host ({socketError}).",
                UserAction = "Enable Hyper-V on this machine or run on a Windows build that supports AF_HYPERV sockets.",
            }));
        }

        if (pairingStore.ReadKey(Target) is null)
        {
            return Task.FromResult(TargetSupportResult.Unsupported(new ExecutionTargetErrorInfo
            {
                Code = HyperVErrorCodes.NotPaired,
                Message = $"Hyper-V target '{Target.Selector}' is not paired with this host.",
                UserAction = $"Run 'winapp target serve' inside the VM, then pair from this host with 'winapp target pair {Target.Selector}'.",
                Example = $"winapp target pair {Target.Selector}",
            }));
        }

        return Task.FromResult(TargetSupportResult.Supported);
    }

    public async Task<TargetConnection> EnsureConnectedAsync(
        EnsureTargetOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);

        var key = pairingStore.ReadKey(Target)
            ?? throw ExecutionTargetException.Create(
                HyperVErrorCodes.NotPaired,
                $"Hyper-V target '{Target.Selector}' is not paired with this host.",
                userAction: $"Run 'winapp target serve' inside the VM, then pair from this host with 'winapp target pair {Target.Selector}'.",
                example: $"winapp target pair {Target.Selector}");

        return await ConnectWithKeyAsync(
            connectVmIdOverride ?? VmGuid,
            HyperVSocketEndpoint.ResolveServiceId(serviceIdOverride),
            key,
            ConnectTimeout,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<TargetAttachment> TryAttachAsync(CancellationToken cancellationToken)
    {
        var wmi = vmResolver.QueryVms();
        var vm = wmi.Status == HyperVWmiAccessStatus.Available
            ? wmi.Vms.FirstOrDefault(candidate => candidate.Id == VmGuid)
            : null;

        if (vm is not null && vm.State is HyperVVmState.Stopped or HyperVVmState.Saved or HyperVVmState.Paused)
        {
            return new TargetAttachment(
                Running: false,
                ExecutionTargetEpoch.None,
                Connection: null,
                Status: "stopped",
                StatusDetail:
                    $"VM '{vm.Name}' is {vm.State.ToString().ToLowerInvariant()}. Start the VM in Hyper-V Manager (or Start-VM), then run 'winapp target serve' inside it.");
        }

        var key = pairingStore.ReadKey(Target);
        if (key is null)
        {
            var isRunning = vm?.State == HyperVVmState.Running;
            return new TargetAttachment(
                Running: isRunning,
                ExecutionTargetEpoch.None,
                Connection: null,
                Status: isRunning ? "unpaired" : "unreachable",
                StatusDetail: wmi.Status == HyperVWmiAccessStatus.AccessDenied
                    ? $"VM state unknown (Hyper-V WMI access denied) and target is not paired. Run 'winapp target serve' inside the VM, then 'winapp target pair {Target.Selector}'."
                    : $"Target is not paired. Run 'winapp target serve' inside the VM, then 'winapp target pair {Target.Selector}'.");
        }

        try
        {
            var connection = await ConnectWithKeyAsync(
                connectVmIdOverride ?? VmGuid,
                HyperVSocketEndpoint.ResolveServiceId(serviceIdOverride),
                key,
                InspectTimeout,
                cancellationToken).ConfigureAwait(false);

            return new TargetAttachment(
                Running: true,
                connection.Epoch,
                connection,
                Status: "running");
        }
        catch (ExecutionTargetException ex)
        {
            if (vm?.State == HyperVVmState.Running)
            {
                return new TargetAttachment(
                    Running: true,
                    ExecutionTargetEpoch.None,
                    Connection: null,
                    Status: "unreachable",
                    StatusDetail: $"VM '{vm.Name}' is running, but 'winapp target serve' did not answer: {ex.Error.Message}");
            }

            var detail = wmi.Status switch
            {
                HyperVWmiAccessStatus.AccessDenied =>
                    $"VM state unknown (caller lacks Hyper-V Administrators / WMI access) and agent was unreachable over AF_HYPERV: {ex.Error.Message}",
                HyperVWmiAccessStatus.HyperVUnavailable =>
                    $"VM state unknown (Hyper-V management WMI namespace unavailable) and agent was unreachable over AF_HYPERV: {ex.Error.Message}",
                HyperVWmiAccessStatus.Available when vm is null =>
                    $"No Hyper-V VM with GUID '{VmGuid:D}' was listed by WMI and agent was unreachable over AF_HYPERV: {ex.Error.Message}",
                _ =>
                    $"VM state unknown and agent was unreachable over AF_HYPERV: {ex.Error.Message}",
            };

            return new TargetAttachment(
                Running: false,
                ExecutionTargetEpoch.None,
                Connection: null,
                Status: "unreachable",
                StatusDetail: detail);
        }
    }

    public Task<TargetHostReadiness?> DescribeHostAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var serviceId = HyperVSocketEndpoint.ResolveServiceId(serviceIdOverride);
        var afSupported = IsAfHyperVSupported(out var socketError);
        var serviceRegistered = HyperVSocketEndpoint.IsServiceRegisteredOnHost(serviceId);
        var paired = pairingStore.ReadKey(Target) is not null;
        var wmi = vmResolver.QueryVms();

        var checks = new TargetHostCheck[]
        {
            new()
            {
                Name = "afHyperV",
                Status = afSupported ? TargetHostCheckStatus.Passed : TargetHostCheckStatus.Failed,
                Detail = afSupported ? "AF_HYPERV sockets available" : $"AF_HYPERV unavailable ({socketError})",
                Fix = afSupported ? null : "Enable Hyper-V on this host.",
            },
            new()
            {
                Name = "serviceRegistration",
                Status = serviceRegistered ? TargetHostCheckStatus.Passed : TargetHostCheckStatus.Failed,
                Detail = serviceRegistered
                    ? $"GuestCommunicationServices GUID {serviceId:D} registered"
                    : $"GuestCommunicationServices GUID {serviceId:D} not registered on this host",
                Fix = serviceRegistered ? null : "Run the command below once in an elevated PowerShell terminal.",
                NextCommand = serviceRegistered ? null : new ExecutionTargetNextCommand
                {
                    Command = HyperVSocketEndpoint.RegistrationPowerShellCommand(serviceId),
                    Advisory = true,
                },
            },
            wmi.Status switch
            {
                HyperVWmiAccessStatus.Available => new TargetHostCheck
                {
                    Name = "hypervManagement",
                    Status = TargetHostCheckStatus.Passed,
                    Detail = $"Hyper-V WMI accessible ({wmi.Vms.Count} VM(s) visible)",
                },
                HyperVWmiAccessStatus.AccessDenied => new TargetHostCheck
                {
                    Name = "hypervManagement",
                    Status = TargetHostCheckStatus.NotChecked,
                    Detail = "No Hyper-V WMI permission (VM name resolution unavailable; GUID selectors still work)",
                },
                _ => new TargetHostCheck
                {
                    Name = "hypervManagement",
                    Status = TargetHostCheckStatus.NotChecked,
                    Detail = wmi.ErrorDetail ?? "Hyper-V WMI unavailable (GUID selectors still work)",
                },
            },
            new()
            {
                Name = "pairing",
                Status = paired ? TargetHostCheckStatus.Passed : TargetHostCheckStatus.Failed,
                Detail = paired ? $"Paired with {Target.Selector}" : $"Not paired with {Target.Selector}",
                Fix = paired ? null : $"Run 'winapp target serve' inside the VM, then 'winapp target pair {Target.Selector}'.",
                NextCommand = paired ? null : new ExecutionTargetNextCommand
                {
                    Command = $"winapp target pair {Target.Selector}",
                    Advisory = true,
                },
            },
        };

        return Task.FromResult<TargetHostReadiness?>(new TargetHostReadiness
        {
            Ready = afSupported && serviceRegistered && paired,
            Checks = checks,
        });
    }

    public IReadOnlyDictionary<string, string> DescribeForDiagnostics()
    {
        var info = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["targetKind"] = Target.Kind,
            ["vmGuid"] = VmGuid.ToString("D"),
            ["serviceId"] = HyperVSocketEndpoint.ResolveServiceId(serviceIdOverride).ToString("D"),
        };
        if (Target.DisplayName is { Length: > 0 } name)
        {
            info["vmName"] = name;
        }
        return info;
    }

    /// <summary>
    /// Connects over <c>AF_HYPERV</c> and establishes an authenticated <see cref="GuestSecureChannel"/>
    /// using the 32-byte PSK (reused by <see cref="EnsureConnectedAsync"/>, <see cref="TryAttachAsync"/>,
    /// and <c>winapp target pair</c>).
    /// </summary>
    internal static async Task<TargetConnection> ConnectWithKeyAsync(
        Guid connectVmId,
        Guid serviceId,
        byte[] preSharedKey,
        TimeSpan connectTimeout,
        CancellationToken cancellationToken)
    {
        var stream = await HyperVSocketTransport
            .ConnectAsync(connectVmId, serviceId, connectTimeout, cancellationToken)
            .ConfigureAwait(false);

        using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        handshakeCts.CancelAfter(HandshakeTimeout);

        try
        {
            var channel = await GuestSecureChannel.EstablishAsync(
                stream,
                GuestRole.Host,
                preSharedKey,
                targetId: HyperVDpapiKeyFile.ComputeKeyId(preSharedKey),
                targetEpoch: string.Empty,
                handshakeCts.Token).ConfigureAwait(false);

            return new TargetConnection(new ExecutionTargetEpoch(channel.RemoteTargetEpoch), channel, Reused: true);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw ExecutionTargetException.Create(
                HyperVErrorCodes.TransportFailed,
                "Timed out completing the handshake with the Hyper-V guest agent.",
                userAction: "Check that 'winapp target serve' is running inside the VM, then retry.");
        }
        catch (ExecutionTargetException ex) when (ex.Error.Code == ExecutionTargetErrorCodes.TransportFailed)
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw ExecutionTargetException.Create(
                HyperVErrorCodes.AuthFailed,
                "Authentication with the Hyper-V VM failed (the pairing key does not match, or the VM was reset).",
                userAction: "Copy the pairing key from 'winapp target serve' inside the VM and run 'winapp target pair hyperv:<vm-guid>'.",
                innerException: ex);
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    internal static bool IsAfHyperVSupported(out string? error)
    {
        try
        {
            using var probe = new Socket(
                HyperVSocketEndpoint.AfHyperV,
                SocketType.Stream,
                HyperVSocketEndpoint.HvProtocolRaw);
            error = null;
            return true;
        }
        catch (SocketException ex)
        {
            error = ex.SocketErrorCode.ToString();
            return false;
        }
    }
}

/// <summary>Thin <see cref="IGuestConnectionSource"/> adapting <c>AF_HYPERV</c> accepts to <see cref="GuestSecureChannel"/>.</summary>
internal sealed class HyperVConnectionSource(
    Socket listener,
    byte[] preSharedKey,
    ExecutionTargetEpoch guestEpoch) : IGuestConnectionSource
{
    private readonly string _keyId = HyperVDpapiKeyFile.ComputeKeyId(preSharedKey);

    public async Task<IGuestPendingConnection> AcceptAsync(CancellationToken cancellationToken)
    {
        var accepted = await listener.AcceptAsync(cancellationToken).ConfigureAwait(false);
        return new PendingHyperVConnection(accepted, preSharedKey, _keyId, guestEpoch.Value);
    }

    private sealed class PendingHyperVConnection(
        Socket socket,
        byte[] preSharedKey,
        string keyId,
        string guestEpoch) : IGuestPendingConnection
    {
        private NetworkStream? _stream;
        private bool _transferred;

        public async Task<IGuestTransport> AuthenticateAsync(CancellationToken cancellationToken)
        {
            var stream = new NetworkStream(socket, ownsSocket: true);
            _stream = stream;
            var channel = await GuestSecureChannel.EstablishAsync(
                stream,
                GuestRole.Guest,
                preSharedKey,
                keyId,
                guestEpoch,
                cancellationToken).ConfigureAwait(false);
            _transferred = true;
            return channel;
        }

        public void Dispose()
        {
            if (_transferred)
            {
                return;
            }

            if (_stream is not null)
            {
                _stream.Dispose();
            }
            else
            {
                socket.Dispose();
            }
        }
    }
}

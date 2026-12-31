// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using WinApp.Cli.ExecutionTargets.Abstractions;

namespace WinApp.Cli.ExecutionTargets.HyperV;

/// <summary>
/// Native Windows <c>SOCKADDR_HV</c> endpoint (36 bytes) for <c>AF_HYPERV</c> sockets.
/// </summary>
internal sealed class HyperVSocketEndpoint : EndPoint
{
    public const AddressFamily AfHyperV = (AddressFamily)34;
    public const ProtocolType HvProtocolRaw = (ProtocolType)1;
    public const int SockAddrSize = 36;

    public static readonly Guid HvGuidZero = Guid.Empty;
    public static readonly Guid HvGuidParent = new("a42e7cda-d03f-480c-9cc2-a4de20abb878");
    public static readonly Guid HvGuidChildren = new("90db8b89-0d35-4f79-8ce9-49ea0ac8b7cd");
    public static readonly Guid HvGuidLoopback = new("e0e16197-dd56-4a10-9195-5ee7a155a838");

    /// <summary>Default winapp Hyper-V socket service GUID.</summary>
    public static readonly Guid DefaultServiceId = new("7c9b3a10-4e2d-4c8a-9f1b-6d5e8a2c4b01");

    internal const string GuestCommunicationServicesRegistryPath =
        @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Virtualization\GuestCommunicationServices";

    internal const string GuestParametersRegistryPath =
        @"SOFTWARE\Microsoft\Virtual Machine\Guest\Parameters";

    internal const string ServiceIdOverrideVariable = "WINAPP_HYPERV_SERVICE_ID";

    public HyperVSocketEndpoint(Guid vmId, Guid serviceId)
    {
        VmId = vmId;
        ServiceId = serviceId;
    }

    public Guid VmId { get; }
    public Guid ServiceId { get; }

    public override AddressFamily AddressFamily => AfHyperV;

    public override SocketAddress Serialize()
    {
        var address = new SocketAddress(AfHyperV, SockAddrSize);
        var span = address.Buffer.Span;
        span.Clear();
        BinaryPrimitives.WriteUInt16LittleEndian(span[..2], (ushort)AfHyperV);
        VmId.TryWriteBytes(span.Slice(4, 16));
        ServiceId.TryWriteBytes(span.Slice(20, 16));
        return address;
    }

    public override EndPoint Create(SocketAddress socketAddress)
    {
        ArgumentNullException.ThrowIfNull(socketAddress);
        if (socketAddress.Family != AfHyperV || socketAddress.Size < SockAddrSize)
        {
            throw new ArgumentException(
                $"Expected AF_HYPERV ({(int)AfHyperV}) SocketAddress of at least {SockAddrSize} bytes, got family {(int)socketAddress.Family} ({socketAddress.Size} bytes).",
                nameof(socketAddress));
        }

        var span = socketAddress.Buffer.Span;
        var vmId = new Guid(span.Slice(4, 16));
        var serviceId = new Guid(span.Slice(20, 16));
        return new HyperVSocketEndpoint(vmId, serviceId);
    }

    public override bool Equals(object? obj) =>
        obj is HyperVSocketEndpoint other && VmId == other.VmId && ServiceId == other.ServiceId;

    public override int GetHashCode() => HashCode.Combine(VmId, ServiceId);

    public override string ToString() => $"hv://{VmId:D}/{ServiceId:D}";

    public static Guid ResolveServiceId(Guid? explicitServiceId = null)
    {
        if (explicitServiceId is { } guid && guid != Guid.Empty)
        {
            return guid;
        }

        var raw = Environment.GetEnvironmentVariable(ServiceIdOverrideVariable);
        return !string.IsNullOrWhiteSpace(raw) && Guid.TryParse(raw.Trim(), out var parsed) && parsed != Guid.Empty
            ? parsed
            : DefaultServiceId;
    }

    public static bool IsServiceRegisteredOnHost(Guid serviceId)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                $@"{GuestCommunicationServicesRegistryPath}\{serviceId:D}");
            return key is not null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    /// <summary>Registers <paramref name="serviceId"/> inline when running elevated; returns false otherwise.</summary>
    public static bool TryRegisterServiceOnHost(Guid serviceId)
    {
        if (IsServiceRegisteredOnHost(serviceId))
        {
            return true;
        }

        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            if (!new System.Security.Principal.WindowsPrincipal(identity)
                .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
            {
                return false;
            }

            using var key = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(
                $@"{GuestCommunicationServicesRegistryPath}\{serviceId:D}",
                writable: true);
            key?.SetValue("ElementName", "WinApp CLI Hyper-V Target", Microsoft.Win32.RegistryValueKind.String);
            return key is not null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    /// <summary>One-line elevated PowerShell command to register <paramref name="serviceId"/> on the host.</summary>
    public static string RegistrationPowerShellCommand(Guid serviceId) =>
        $@"New-Item -Path 'HKLM:\{GuestCommunicationServicesRegistryPath}\{serviceId:D}' -Force | Set-ItemProperty -Name ElementName -Value 'WinApp CLI Hyper-V Target'";

    /// <summary>
    /// Reads the current VM's GUID from Hyper-V KVP guest parameters when running inside a Hyper-V guest.
    /// </summary>
    public static Guid? TryReadGuestVmId()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(GuestParametersRegistryPath);
            var raw = key?.GetValue("VirtualMachineId") as string;
            return !string.IsNullOrWhiteSpace(raw) && Guid.TryParse(raw.Trim(), out var id) && id != Guid.Empty
                ? id
                : null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}

/// <summary>Low-level native <c>AF_HYPERV</c> socket listener and explicit-bind client helpers.</summary>
internal static class HyperVSocketTransport
{
    public static Socket CreateListener(Guid bindVmId, Guid serviceId, int backlog = 16)
    {
        var socket = new Socket(HyperVSocketEndpoint.AfHyperV, SocketType.Stream, HyperVSocketEndpoint.HvProtocolRaw);
        try
        {
            socket.Bind(new HyperVSocketEndpoint(bindVmId, serviceId));
            socket.Listen(backlog);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Connects a client <c>AF_HYPERV</c> socket with an explicit wildcard <c>Bind</c> before
    /// <c>ConnectAsync</c>, avoiding <c>WSAEINVAL (10022)</c> on Windows <c>ConnectEx</c>.
    /// </summary>
    public static async Task<NetworkStream> ConnectAsync(
        Guid targetVmId,
        Guid serviceId,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var socket = new Socket(HyperVSocketEndpoint.AfHyperV, SocketType.Stream, HyperVSocketEndpoint.HvProtocolRaw);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);

        try
        {
            socket.Bind(new HyperVSocketEndpoint(HyperVSocketEndpoint.HvGuidZero, HyperVSocketEndpoint.HvGuidZero));
            await socket.ConnectAsync(new HyperVSocketEndpoint(targetVmId, serviceId), deadline.Token)
                .ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            socket.Dispose();
            throw ExecutionTargetException.Create(
                HyperVErrorCodes.TransportFailed,
                $"Timed out connecting to Hyper-V target '{targetVmId:D}' over AF_HYPERV.",
                userAction: "Ensure the VM is running, 'winapp target serve' is active inside it, and the winapp Hyper-V service GUID is registered on the host.");
        }
        catch (SocketException ex)
        {
            socket.Dispose();
            throw ClassifyConnectFailure(targetVmId, serviceId, ex);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static ExecutionTargetException ClassifyConnectFailure(Guid targetVmId, Guid serviceId, SocketException ex)
    {
        var hint = ex.SocketErrorCode switch
        {
            SocketError.AddressFamilyNotSupported or SocketError.ProtocolNotSupported =>
                "Hyper-V sockets (AF_HYPERV) are not available on this host. Enable Hyper-V or run on a Windows build with Hyper-V sockets.",
            SocketError.ConnectionRefused or SocketError.HostUnreachable or SocketError.NetworkUnreachable =>
                "Ensure the VM is running, 'winapp target serve' is listening inside the guest, and the Hyper-V service GUID is registered under HKLM\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Virtualization\\GuestCommunicationServices.",
            _ =>
                "Ensure the VM is running and 'winapp target serve' is listening inside the guest, then retry.",
        };

        return ExecutionTargetException.Create(
            ex.SocketErrorCode is SocketError.AddressFamilyNotSupported or SocketError.ProtocolNotSupported
                ? HyperVErrorCodes.Unsupported
                : HyperVErrorCodes.TransportFailed,
            $"Could not connect to Hyper-V target '{targetVmId:D}' over AF_HYPERV ({ex.SocketErrorCode}: {ex.Message}).",
            userAction: hint,
            context: new Dictionary<string, string>
            {
                ["vmGuid"] = targetVmId.ToString("D"),
                ["serviceId"] = serviceId.ToString("D"),
                ["socketError"] = ex.SocketErrorCode.ToString(),
            },
            innerException: ex);
    }
}

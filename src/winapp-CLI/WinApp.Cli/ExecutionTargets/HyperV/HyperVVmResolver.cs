// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Runtime.InteropServices;
using WinApp.Cli.ExecutionTargets.Abstractions;

namespace WinApp.Cli.ExecutionTargets.HyperV;

internal enum HyperVVmState
{
    Unknown = 0,
    Running = 2,
    Stopped = 3,
    Stopping = 4,
    Paused = 9,
    Saved = 32768,
    Starting = 32770,
}

internal enum HyperVWmiAccessStatus
{
    Available,
    AccessDenied,
    HyperVUnavailable,
    Error,
}

internal sealed record HyperVVmInfo(Guid Id, string Name, HyperVVmState State);

internal sealed record HyperVWmiQueryResult(
    HyperVWmiAccessStatus Status,
    IReadOnlyList<HyperVVmInfo> Vms,
    string? ErrorDetail = null);

/// <summary>
/// Resolves <c>hyperv:&lt;name-or-guid&gt;</c> to a canonical normalized VM GUID up front, and
/// queries Hyper-V VM state via Native AOT-safe unmanaged COM vtables (<c>IWbemLocator</c> on
/// <c>root\virtualization\v2</c>) with zero <c>System.Management</c> or runtime marshalling.
/// </summary>
internal interface IHyperVVmResolver
{
    HyperVWmiQueryResult QueryVms();
    ExecutionTargetRef ResolveCanonicalTarget(ExecutionTargetRef parsed);
}

internal sealed partial class HyperVVmResolver : IHyperVVmResolver
{
    private const int WbemEAccessDenied = unchecked((int)0x80041003);
    private const int WbemEInvalidNamespace = unchecked((int)0x8004100E);
    private const int EAccessDenied = unchecked((int)0x80070005);
    private const int RpcEChangedMode = unchecked((int)0x80010106);

    private static readonly Guid ClsidWbemLocator = new("4590f811-1d3a-11d0-891f-00aa004b2e24");
    private static readonly Guid IidIWbemLocator = new("dc12a687-737f-11cf-884d-00aa004b2e24");

    private readonly Func<HyperVWmiQueryResult> _queryVms;

    public HyperVVmResolver()
        : this(QueryWmiNative)
    {
    }

    internal HyperVVmResolver(Func<HyperVWmiQueryResult> queryVms)
    {
        _queryVms = queryVms;
    }

    public HyperVWmiQueryResult QueryVms() => _queryVms();

    /// <summary>
    /// Resolves <c>hyperv:&lt;name&gt;</c> or <c>hyperv:&lt;guid&gt;</c> to a canonical lowercase GUID
    /// <see cref="ExecutionTargetRef"/> BEFORE locks, state keys, pairing lookup, or UI hints are built.
    /// </summary>
    public ExecutionTargetRef ResolveCanonicalTarget(ExecutionTargetRef parsed)
    {
        ArgumentNullException.ThrowIfNull(parsed);

        if (Guid.TryParse(parsed.Id, out var directGuid))
        {
            if (directGuid == Guid.Empty)
            {
                throw ExecutionTargetException.Create(
                    ExecutionTargetErrorCodes.TargetInvalid,
                    "The Hyper-V VM GUID cannot be all zeros.",
                    userAction: "Pass the VM's GUID from Get-VM, or pass its VM name.");
            }

            // Skip WMI completely when the user already passed a VM GUID: faster, bounded, and
            // works without Hyper-V Administrators permissions.
            return ExecutionTargetRef.ForHyperV(directGuid);
        }

        var query = _queryVms();
        switch (query.Status)
        {
            case HyperVWmiAccessStatus.AccessDenied:
                throw ExecutionTargetException.Create(
                    HyperVErrorCodes.Unsupported,
                    $"Cannot resolve Hyper-V VM name '{parsed.Id}': this user lacks Hyper-V WMI management permissions (Hyper-V Administrators).",
                    userAction: "Pass the VM's GUID directly as 'hyperv:<vm-guid>' (GUID selectors do not require Hyper-V Administrators), or ask an administrator to add your account to Hyper-V Administrators.",
                    context: new Dictionary<string, string> { ["vmName"] = parsed.Id });

            case HyperVWmiAccessStatus.HyperVUnavailable:
                throw ExecutionTargetException.Create(
                    HyperVErrorCodes.Unsupported,
                    $"Cannot resolve Hyper-V VM name '{parsed.Id}': the Hyper-V management WMI namespace (root\\virtualization\\v2) is not available on this machine.",
                    userAction: "Enable the Hyper-V management feature, or pass the VM's GUID directly as 'hyperv:<vm-guid>'.",
                    context: new Dictionary<string, string> { ["vmName"] = parsed.Id });

            case HyperVWmiAccessStatus.Error:
                throw ExecutionTargetException.Create(
                    HyperVErrorCodes.Unsupported,
                    $"Cannot resolve Hyper-V VM name '{parsed.Id}': querying Hyper-V WMI failed ({query.ErrorDetail ?? "unknown error"}).",
                    userAction: "Pass the VM's GUID directly as 'hyperv:<vm-guid>', or check that the Hyper-V Virtual Machine Management service (vmms) is running.",
                    context: new Dictionary<string, string> { ["vmName"] = parsed.Id });
        }

        var matches = query.Vms
            .Where(vm => string.Equals(vm.Name, parsed.Id, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matches.Count == 0)
        {
            throw ExecutionTargetException.Create(
                HyperVErrorCodes.VmNotFound,
                $"No Hyper-V virtual machine named '{parsed.Id}' was found.",
                userAction: "Check the VM name in Hyper-V Manager (or Get-VM), or pass 'hyperv:<vm-guid>'.",
                context: new Dictionary<string, string> { ["vmName"] = parsed.Id });
        }

        if (matches.Count > 1)
        {
            var guids = string.Join(", ", matches.Select(m => m.Id.ToString("D")));
            throw ExecutionTargetException.Create(
                HyperVErrorCodes.VmAmbiguous,
                $"Multiple Hyper-V virtual machines are named '{parsed.Id}' ({guids}).",
                userAction: $"Select one explicitly by GUID: 'hyperv:{matches[0].Id:D}'.",
                context: new Dictionary<string, string>
                {
                    ["vmName"] = parsed.Id,
                    ["matchingGuids"] = guids,
                });
        }

        return ExecutionTargetRef.ForHyperV(matches[0].Id, matches[0].Name);
    }

    /// <summary>
    /// Native AOT-safe COM query against <c>root\virtualization\v2</c> (<c>Msvm_ComputerSystem</c>)
    /// using unmanaged COM vtable pointers directly. Zero <c>System.Management</c>, zero child processes.
    /// </summary>
    internal static unsafe HyperVWmiQueryResult QueryWmiNative()
    {
        const uint CoinitMultithreaded = 0x0;
        const uint ClsctxInprocServer = 0x1;
        const int WbemFlagForwardOnly = 0x20;
        const int WbemFlagReturnImmediately = 0x10;
        const int WbemTimeoutMs = 5_000;
        const int WbemSTimedOut = 0x00040004;

        var initHr = CoInitializeEx(null, CoinitMultithreaded);
        var shouldUninit = initHr >= 0;
        if (initHr < 0 && initHr != RpcEChangedMode)
        {
            return new HyperVWmiQueryResult(HyperVWmiAccessStatus.Error, [], $"CoInitializeEx 0x{initHr:X8}");
        }

        void* locator = null;
        void* services = null;
        void* enumerator = null;

        try
        {
            var clsid = ClsidWbemLocator;
            var iid = IidIWbemLocator;
            var hr = CoCreateInstance(&clsid, null, ClsctxInprocServer, &iid, &locator);
            if (hr < 0 || locator is null)
            {
                return ClassifyHResult(hr, "CoCreateInstance(WbemLocator)");
            }

            // IWbemLocator::ConnectServer (vtable slot 3)
            var ns = Marshal.StringToBSTR(@"root\virtualization\v2");
            try
            {
                var connectServer = (delegate* unmanaged[Stdcall]<void*, nint, nint, nint, nint, int, nint, void*, void**, int>)VtableSlot(locator, 3);
                hr = connectServer(locator, ns, 0, 0, 0, 0, 0, null, &services);
            }
            finally
            {
                Marshal.FreeBSTR(ns);
            }

            if (hr < 0 || services is null)
            {
                return ClassifyHResult(hr, "IWbemLocator.ConnectServer");
            }

            // Set impersonation blanket on IWbemServices so WMI accepts calls on this thread.
            const uint RpcCAuthnWinnt = 10;
            const uint RpcCAuthzNone = 0;
            const uint RpcCAuthnLevelCall = 3;
            const uint RpcCImpLevelImpersonate = 3;
            hr = CoSetProxyBlanket(
                services,
                RpcCAuthnWinnt,
                RpcCAuthzNone,
                null,
                RpcCAuthnLevelCall,
                RpcCImpLevelImpersonate,
                null,
                0);
            if (hr < 0)
            {
                return ClassifyHResult(hr, "CoSetProxyBlanket");
            }

            // IWbemServices::ExecQuery (vtable slot 20)
            var wql = Marshal.StringToBSTR("WQL");
            var query = Marshal.StringToBSTR(
                "SELECT Name, ElementName, EnabledState FROM Msvm_ComputerSystem WHERE Caption = 'Virtual Machine'");
            try
            {
                var execQuery = (delegate* unmanaged[Stdcall]<void*, nint, nint, int, void*, void**, int>)VtableSlot(services, 20);
                hr = execQuery(services, wql, query, WbemFlagForwardOnly | WbemFlagReturnImmediately, null, &enumerator);
            }
            finally
            {
                Marshal.FreeBSTR(wql);
                Marshal.FreeBSTR(query);
            }

            if (hr < 0 || enumerator is null)
            {
                return ClassifyHResult(hr, "IWbemServices.ExecQuery");
            }

            // IEnumWbemClassObject::Next (vtable slot 4)
            var next = (delegate* unmanaged[Stdcall]<void*, int, uint, void**, uint*, int>)VtableSlot(enumerator, 4);
            var vms = new List<HyperVVmInfo>();

            while (true)
            {
                void* obj = null;
                uint returned = 0;
                hr = next(enumerator, WbemTimeoutMs, 1, &obj, &returned);
                if (hr == WbemSTimedOut)
                {
                    return new HyperVWmiQueryResult(HyperVWmiAccessStatus.Error, [], "WMI enumeration timed out after 5 s");
                }
                if (hr < 0)
                {
                    return ClassifyHResult(hr, "IEnumWbemClassObject.Next");
                }

                if (returned == 0 || obj is null)
                {
                    break;
                }

                try
                {
                    var idText = ReadStringProperty(obj, "Name");
                    var elementName = ReadStringProperty(obj, "ElementName");
                    var enabledState = ReadIntProperty(obj, "EnabledState");

                    if (Guid.TryParse(idText, out var vmGuid) && !string.IsNullOrWhiteSpace(elementName))
                    {
                        vms.Add(new HyperVVmInfo(vmGuid, elementName, MapEnabledState(enabledState)));
                    }
                }
                finally
                {
                    ReleaseCom(obj);
                }
            }

            if (vms.Count == 0 && !HasHyperVManagementPrivilege())
            {
                // Hyper-V WMI returns S_OK with 0 Msvm_ComputerSystem Virtual Machine rows (rather
                // than WBEM_E_ACCESS_DENIED) when the caller is neither elevated nor in Hyper-V Administrators.
                return new HyperVWmiQueryResult(
                    HyperVWmiAccessStatus.AccessDenied,
                    [],
                    "Hyper-V WMI returned 0 VMs for this non-admin token (caller is not in Hyper-V Administrators or elevated).");
            }

            return new HyperVWmiQueryResult(HyperVWmiAccessStatus.Available, vms);
        }
        finally
        {
            ReleaseCom(enumerator);
            ReleaseCom(services);
            ReleaseCom(locator);

            if (shouldUninit)
            {
                CoUninitialize();
            }
        }
    }

    private static bool HasHyperVManagementPrivilege()
    {
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            var principal = new System.Security.Principal.WindowsPrincipal(identity);
            if (principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
            {
                return true;
            }

            // Built-in Hyper-V Administrators well-known SID: S-1-5-32-578.
            var hyperVAdmins = new System.Security.Principal.SecurityIdentifier("S-1-5-32-578");
            return principal.IsInRole(hyperVAdmins);
        }
        catch
        {
            return true;
        }
    }

    private static unsafe void* VtableSlot(void* comObject, int slot) =>
        (*(void***)comObject)[slot];

    private static unsafe void ReleaseCom(void* comObject)
    {
        if (comObject is not null)
        {
            var release = (delegate* unmanaged[Stdcall]<void*, uint>)VtableSlot(comObject, 2);
            _ = release(comObject);
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct RawVariant
    {
        [FieldOffset(0)] public ushort Vt;
        [FieldOffset(8)] public nint PtrValue;
        [FieldOffset(8)] public short I2Value;
        [FieldOffset(8)] public ushort Ui2Value;
        [FieldOffset(8)] public int I4Value;
        [FieldOffset(8)] public uint Ui4Value;
    }

    private static unsafe string? ReadStringProperty(void* obj, string propertyName)
    {
        const ushort VtBstr = 8;
        RawVariant val = default;
        var get = (delegate* unmanaged[Stdcall]<void*, char*, int, RawVariant*, int*, int*, int>)VtableSlot(obj, 4);
        fixed (char* pName = propertyName)
        {
            var hr = get(obj, pName, 0, &val, null, null);
            if (hr < 0)
            {
                return null;
            }
        }

        try
        {
            return val.Vt == VtBstr && val.PtrValue != nint.Zero
                ? Marshal.PtrToStringBSTR(val.PtrValue)
                : null;
        }
        finally
        {
            _ = VariantClear(&val);
        }
    }

    private static unsafe int ReadIntProperty(void* obj, string propertyName)
    {
        const ushort VtI2 = 2;
        const ushort VtI4 = 3;
        const ushort VtUi2 = 18;
        const ushort VtUi4 = 19;

        RawVariant val = default;
        var get = (delegate* unmanaged[Stdcall]<void*, char*, int, RawVariant*, int*, int*, int>)VtableSlot(obj, 4);
        fixed (char* pName = propertyName)
        {
            var hr = get(obj, pName, 0, &val, null, null);
            if (hr < 0)
            {
                return 0;
            }
        }

        try
        {
            return val.Vt switch
            {
                VtI2 => val.I2Value,
                VtUi2 => val.Ui2Value,
                VtI4 => val.I4Value,
                VtUi4 => (int)val.Ui4Value,
                _ => 0,
            };
        }
        finally
        {
            _ = VariantClear(&val);
        }
    }

    private static HyperVVmState MapEnabledState(int state) => state switch
    {
        2 => HyperVVmState.Running,
        3 or 6 => HyperVVmState.Stopped,
        4 or 32771 => HyperVVmState.Stopping,
        9 => HyperVVmState.Paused,
        32768 or 32769 => HyperVVmState.Saved,
        32770 => HyperVVmState.Starting,
        _ => HyperVVmState.Unknown,
    };

    private static HyperVWmiQueryResult ClassifyHResult(int hr, string operation) => hr switch
    {
        WbemEAccessDenied or EAccessDenied =>
            new HyperVWmiQueryResult(HyperVWmiAccessStatus.AccessDenied, [], $"{operation} access denied (0x{hr:X8})"),
        WbemEInvalidNamespace =>
            new HyperVWmiQueryResult(HyperVWmiAccessStatus.HyperVUnavailable, [], $"{operation} namespace missing (0x{hr:X8})"),
        _ =>
            new HyperVWmiQueryResult(HyperVWmiAccessStatus.Error, [], $"{operation} failed (0x{hr:X8})"),
    };

    [LibraryImport("ole32.dll")]
    private static unsafe partial int CoInitializeEx(void* pvReserved, uint dwCoInit);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    private static unsafe partial int CoCreateInstance(
        Guid* rclsid,
        void* pUnkOuter,
        uint dwClsContext,
        Guid* riid,
        void** ppv);

    [LibraryImport("ole32.dll")]
    private static unsafe partial int CoSetProxyBlanket(
        void* pProxy,
        uint dwAuthnSvc,
        uint dwAuthzSvc,
        char* pServerPrincName,
        uint dwAuthnLevel,
        uint dwImpLevel,
        void* pAuthInfo,
        uint dwCapabilities);

    [LibraryImport("oleaut32.dll")]
    private static unsafe partial int VariantClear(RawVariant* pvarg);
}

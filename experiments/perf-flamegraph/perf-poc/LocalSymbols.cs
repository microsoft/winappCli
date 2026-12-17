using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Tracing.Etlx;

internal sealed unsafe class LocalSymbols : IDisposable
{
    private const int MaxName = 2048;
    private readonly nint handle = 1;
    private readonly Dictionary<ulong, string> names = [];
    private readonly HashSet<ulong> bases = [];

    [StructLayout(LayoutKind.Sequential)]
    private struct SymbolInfo
    {
        public uint SizeOfStruct, TypeIndex;
        public ulong Reserved1, Reserved2;
        public uint Index, Size;
        public ulong ModBase;
        public uint Flags;
        public ulong Value, Address;
        public uint Register, Scope, Tag, NameLen, MaxNameLen;
        public char Name;
    }

    public LocalSymbols()
    {
        var dirs = Directory.EnumerateFiles(Path.GetFullPath("symbols"), "*.pdb", SearchOption.AllDirectories)
            .Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase);
        string path = string.Join(";", dirs);
        if (path.Length == 0)
        {
            throw new InvalidDataException("Local PDBs required in the symbols directory.");
        }

        // Undecorate names, require exact symbols, ignore the environment's symbol path and suppress dialogs.
        SymSetOptions(0x2 | 0x200 | 0x400 | 0x1000 | 0x80000);
        fixed (char* p = path)
        {
            if (SymInitializeW(handle, p, 0) == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }
    }

    public string Lookup(TraceCodeAddress addr)
    {
        if (names.TryGetValue(addr.Address, out string? n))
        {
            return n;
        }

        var module = addr.ModuleFile;
        if (module == null || module.ImageBase == 0 || addr.Address < module.ImageBase || addr.Address >= module.ImageEnd)
        {
            throw new InvalidDataException($"Invalid mapping for {addr.ModuleName}");
        }
        if (bases.Add(module.ImageBase))
        {
            var binary = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerToys", "WinUI3Apps", addr.ModuleName + ".dll");
            if (!string.Equals(module.FilePath, binary, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Expected the traced image to be {binary}.");
            }
            var pdb = Path.GetFileName(module.PdbName);
            if (string.IsNullOrEmpty(pdb) || !File.Exists(Path.Combine("symbols", pdb, $"{module.PdbSignature:N}{module.PdbAge:x}", pdb)))
            {
                throw new InvalidDataException("Missing matching symbols: " + pdb);
            }
            fixed (char* f = binary)
            {
                if (SymLoadModuleExW(handle, 0, f, null, module.ImageBase, checked((uint)module.ImageSize), null, 0) != module.ImageBase)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to load " + addr.ModuleName);
                }
            }
            Console.WriteLine($"DbgHelp: {addr.ModuleName} {module.PdbSignature:N}{module.PdbAge:x}");
        }

        byte* buf = stackalloc byte[sizeof(SymbolInfo) + MaxName * sizeof(char)];
        var info = (SymbolInfo*)buf;
        *info = default;
        info->SizeOfStruct = (uint)sizeof(SymbolInfo);
        info->MaxNameLen = MaxName;
        ulong displacement;
        if (SymFromAddrW(handle, addr.Address, &displacement, info) == 0 ||
            info->ModBase != module.ImageBase || info->NameLen >= MaxName || (info->Size != 0 && displacement >= info->Size))
        {
            return names[addr.Address] = "";
        }
        return names[addr.Address] = new string(&info->Name, 0, (int)info->NameLen);
    }

    public void Dispose()
    {
        if (SymCleanup(handle) == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("dbghelp.dll", ExactSpelling = true)]
    private static extern uint SymSetOptions(uint options);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("dbghelp.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int SymInitializeW(nint handle, char* path, int invade);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("dbghelp.dll", ExactSpelling = true, SetLastError = true)]
    private static extern ulong SymLoadModuleExW(nint handle, nint file, char* image, char* module, ulong imageBase, uint size, void* data, uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("dbghelp.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int SymFromAddrW(nint handle, ulong address, ulong* displacement, SymbolInfo* symbol);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("dbghelp.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int SymCleanup(nint handle);
}

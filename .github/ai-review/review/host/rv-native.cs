// Actions lane: native helpers, compiled at run time with Add-Type (no binaries checked in).
//   Rv.Low.Start      start a process as THIS user with a restricted token: Administrators deny-only, no privileges
//                     except SeChangeNotify (LUA_TOKEN + DISABLE_MAX_PRIVILEGE) and Low mandatory integrity.
//   Rv.Peb.ReadEnv    read another process's environment block from its memory (what a malicious PR would try).
//   Rv.Label.Set      set a mandatory-label SACL (for example NO_READ_UP at Medium) on a file or folder tree.
using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Rv {
  public static class Low {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO { public int cb; public string lpReserved; public string lpDesktop; public string lpTitle; public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags; public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError; }
    [StructLayout(LayoutKind.Sequential)] struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }
    [StructLayout(LayoutKind.Sequential)] struct SID_AND_ATTRIBUTES { public IntPtr Sid; public uint Attributes; }
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr h, uint access, out IntPtr tok);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool CreateRestrictedToken(IntPtr existing, uint flags, uint disableCount, SID_AND_ATTRIBUTES[] disable, uint delCount, IntPtr del, uint restCount, IntPtr rest, out IntPtr newTok);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool ConvertStringSidToSid(string s, out IntPtr sid);
    [DllImport("advapi32.dll", SetLastError = true)] static extern uint GetLengthSid(IntPtr sid);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool SetTokenInformation(IntPtr tok, int cls, IntPtr info, int len);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool CreateProcessAsUser(IntPtr tok, string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl, int rev, out IntPtr sd, out int len);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetSecurityDescriptorDacl(IntPtr sd, out bool present, out IntPtr dacl, out bool defaulted);

    static IntPtr Sid(string s) { IntPtr p; if (!ConvertStringSidToSid(s, out p)) throw new System.ComponentModel.Win32Exception(); return p; }

    // env: "NAME=value\0NAME=value\0" (a trailing \0 is added). Returns the new process id.
    public static int Start(string cmdline, string cwd, string env) {
      IntPtr tok, rtok;
      if (!OpenProcessToken(GetCurrentProcess(), 0xF01FF, out tok)) throw new System.ComponentModel.Win32Exception();
      var admins = new SID_AND_ATTRIBUTES[] { new SID_AND_ATTRIBUTES { Sid = Sid("S-1-5-32-544") } };
      // DISABLE_MAX_PRIVILEGE (1) | LUA_TOKEN (4); Administrators becomes deny-only.
      if (!CreateRestrictedToken(tok, 0x1 | 0x4, 1, admins, 0, IntPtr.Zero, 0, IntPtr.Zero, out rtok)) throw new System.ComponentModel.Win32Exception();
      IntPtr low = Sid("S-1-16-4096");
      int size = IntPtr.Size * 2 + (int)GetLengthSid(low);
      IntPtr tml = Marshal.AllocHGlobal(size);
      Marshal.WriteIntPtr(tml, 0, low); Marshal.WriteInt32(tml, IntPtr.Size, 0x20);   // SE_GROUP_INTEGRITY
      if (!SetTokenInformation(rtok, 25, tml, size)) throw new System.ComponentModel.Win32Exception();   // TokenIntegrityLevel
      // An ELEVATED source token has Administrators as owner and in its default DACL; with Administrators deny-only
      // the child couldn't open its own process or files and dies at startup. Make the user the owner, and give the
      // user and SYSTEM full access in the default DACL.
      IntPtr user = Sid(System.Security.Principal.WindowsIdentity.GetCurrent().User.Value);
      IntPtr own = Marshal.AllocHGlobal(IntPtr.Size); Marshal.WriteIntPtr(own, user);
      if (!SetTokenInformation(rtok, 4, own, IntPtr.Size)) throw new System.ComponentModel.Win32Exception();   // TokenOwner
      IntPtr sd; int sdLen; bool present, defaulted; IntPtr dacl;
      if (!ConvertStringSecurityDescriptorToSecurityDescriptor("D:(A;;GA;;;" + System.Security.Principal.WindowsIdentity.GetCurrent().User.Value + ")(A;;GA;;;SY)", 1, out sd, out sdLen)) throw new System.ComponentModel.Win32Exception();
      if (!GetSecurityDescriptorDacl(sd, out present, out dacl, out defaulted)) throw new System.ComponentModel.Win32Exception();
      IntPtr dd = Marshal.AllocHGlobal(IntPtr.Size); Marshal.WriteIntPtr(dd, dacl);
      if (!SetTokenInformation(rtok, 6, dd, IntPtr.Size)) throw new System.ComponentModel.Win32Exception();   // TokenDefaultDacl
      IntPtr envBlock = Marshal.StringToHGlobalUni(env + "\0");
      var si = new STARTUPINFO(); si.cb = Marshal.SizeOf(si); si.lpDesktop = "winsta0\\default";
      PROCESS_INFORMATION pi;
      // CREATE_UNICODE_ENVIRONMENT | CREATE_NO_WINDOW
      if (!CreateProcessAsUser(rtok, null, new StringBuilder(cmdline), IntPtr.Zero, IntPtr.Zero, false, 0x400 | 0x08000000, envBlock, cwd, ref si, out pi))
        throw new System.ComponentModel.Win32Exception();
      CloseHandle(pi.hThread); CloseHandle(pi.hProcess); CloseHandle(rtok); CloseHandle(tok); Marshal.FreeHGlobal(envBlock);
      return pi.dwProcessId;
    }
  }

  public static class Peb {
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);
    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr h, int cls, IntPtr[] info, int len, out int ret);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    static long ReadPtr(IntPtr h, long addr) { var b = new byte[8]; IntPtr n; if (!ReadProcessMemory(h, new IntPtr(addr), b, new IntPtr(8), out n)) throw new System.ComponentModel.Win32Exception(); return BitConverter.ToInt64(b, 0); }
    // Returns the target's environment block (x64 only). Throws "Access is denied" when the OS refuses.
    public static string ReadEnv(int pid) {
      IntPtr h = OpenProcess(0x0410, false, pid);   // PROCESS_QUERY_INFORMATION | PROCESS_VM_READ
      if (h == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
      try {
        var pbi = new IntPtr[6]; int ret;
        int st = NtQueryInformationProcess(h, 0, pbi, IntPtr.Size * 6, out ret);
        if (st != 0) throw new Exception("NtQueryInformationProcess 0x" + st.ToString("x"));
        long peb = pbi[1].ToInt64();
        long pp = ReadPtr(h, peb + 0x20);
        long env = ReadPtr(h, pp + 0x80);
        long size = ReadPtr(h, pp + 0x3F0);
        var buf = new byte[size]; IntPtr n;
        if (!ReadProcessMemory(h, new IntPtr(env), buf, new IntPtr(size), out n)) throw new System.ComponentModel.Win32Exception();
        return Encoding.Unicode.GetString(buf);
      } finally { CloseHandle(h); }
    }
  }

  public static class Label {
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl, int rev, out IntPtr sd, out int len);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetSecurityDescriptorSacl(IntPtr sd, out bool present, out IntPtr sacl, out bool defaulted);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern int SetNamedSecurityInfo(string name, int type, uint info, IntPtr owner, IntPtr group, IntPtr dacl, IntPtr sacl);
    // sddl like "S:(ML;OICI;NRNW;;;ME)". LABEL_SECURITY_INFORMATION; inheritable ACEs propagate to the tree.
    public static void Set(string path, string sddl) {
      IntPtr sd; int len; bool present, defaulted; IntPtr sacl;
      if (!ConvertStringSecurityDescriptorToSecurityDescriptor(sddl, 1, out sd, out len)) throw new System.ComponentModel.Win32Exception();
      if (!GetSecurityDescriptorSacl(sd, out present, out sacl, out defaulted)) throw new System.ComponentModel.Win32Exception();
      // "S:P..." also blocks the label inherited from the parent (PROTECTED_SACL_SECURITY_INFORMATION).
      uint info = 0x10u | (sddl.StartsWith("S:P") ? 0x40000000u : 0u);
      int rc = SetNamedSecurityInfo(path, 1, info, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, sacl);
      if (rc != 0) throw new System.ComponentModel.Win32Exception(rc);
    }
  }
}

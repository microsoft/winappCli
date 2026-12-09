<#
  Probes for the outcome checks a scenario asks for (benchmarks\apps\src\runner\asked-outcomes.ts).
  They collect facts; the harness turns them into checks. Runs in Windows PowerShell 5.1 (inside Windows
  Sandbox and from the harness) and PowerShell 7 (Pester), so it avoids 7-only syntax.

  Pure helpers (tested in ..\tests\OutcomeProbes.Tests.ps1): ConvertFrom-ToastPayload, Select-ToastMatch,
  Test-StartupApprovedEnabled, Split-CommandLine, Get-ManifestStartupTask, Get-ManifestDependencyName,
  Select-FrameworkFile, Find-TextEvidence.
#>
Set-StrictMode -Version 2.0

# -- Notifications (G6) ----------------------------------------------------------

function ConvertFrom-ToastPayload {
    # The visible text of a toast's XML payload: every <text> element, joined with " | ".
    param([AllowEmptyString()][string]$Xml)
    if (-not $Xml) { return '' }
    try {
        $doc = New-Object System.Xml.XmlDocument
        $doc.LoadXml($Xml)
        $texts = @($doc.SelectNodes('//*[local-name()="text"]') | ForEach-Object { $_.InnerText.Trim() } | Where-Object { $_ })
        return ($texts -join ' | ')
    } catch {
        return (($Xml -replace '<[^>]+>', ' ') -replace '\s+', ' ').Trim()
    }
}

function Select-ToastMatch {
    # Splits toasts into those whose text contains $Contains (kept, with text) and a count of the rest (their text is never kept).
    param([object[]]$Toasts = @(), [Parameter(Mandatory)][string]$Contains)
    $hits = @(); $other = 0
    foreach ($t in @($Toasts)) {
        if (-not $t) { continue }
        $text = ConvertFrom-ToastPayload $t.payload
        if ($text.ToLowerInvariant().Contains($Contains.ToLowerInvariant())) { $hits += [pscustomobject]@{ aumid = [string]$t.aumid; text = $text } }
        else { $other++ }
    }
    return [pscustomobject]@{ matches = @($hits); otherToasts = $other }
}

function Initialize-Sqlite {
    if ('WinappBench.WinSqlite' -as [type]) { return }
    Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
namespace WinappBench {
  public static class WinSqlite {
    [DllImport("winsqlite3.dll")] static extern int sqlite3_open_v2(byte[] f, out IntPtr db, int flags, IntPtr vfs);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int n, out IntPtr st, IntPtr tail);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_bind_int64(IntPtr st, int i, long v);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_step(IntPtr st);
    [DllImport("winsqlite3.dll")] static extern IntPtr sqlite3_column_blob(IntPtr st, int i);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_column_bytes(IntPtr st, int i);
    [DllImport("winsqlite3.dll")] static extern IntPtr sqlite3_errmsg(IntPtr db);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_finalize(IntPtr st);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_close(IntPtr db);
    static string Col(IntPtr st, int i) {
      IntPtr p = sqlite3_column_blob(st, i); int n = sqlite3_column_bytes(st, i);
      if (n <= 0 || p == IntPtr.Zero) return "";
      byte[] b = new byte[n]; Marshal.Copy(p, b, 0, n); return Encoding.UTF8.GetString(b);
    }
    // Toasts that arrived at or after sinceFileTime: [aumid, payload] pairs. Opens the database read-only.
    public static List<string[]> ToastsSince(string path, long sinceFileTime) {
      IntPtr db;
      int rc = sqlite3_open_v2(Encoding.UTF8.GetBytes("file:" + path.Replace('\\', '/') + "?mode=ro\0"), out db, 0x41, IntPtr.Zero);
      if (rc != 0) throw new Exception("open failed (" + rc + ")");
      try {
        IntPtr st;
        string sql = "SELECT h.PrimaryId, n.Payload FROM Notification n JOIN NotificationHandler h ON n.HandlerId = h.RecordId WHERE n.Type = 'toast' AND n.ArrivalTime >= ?1\0";
        rc = sqlite3_prepare_v2(db, Encoding.UTF8.GetBytes(sql), -1, out st, IntPtr.Zero);
        if (rc != 0) throw new Exception("query failed: " + Marshal.PtrToStringAnsi(sqlite3_errmsg(db)));
        var rows = new List<string[]>();
        try {
          sqlite3_bind_int64(st, 1, sinceFileTime);
          while ((rc = sqlite3_step(st)) == 100) rows.Add(new[] { Col(st, 0), Col(st, 1) });
          // Anything but SQLITE_DONE (busy, locked, I/O error) means the history wasn't fully read.
          if (rc != 101) throw new Exception("reading failed (" + rc + "): " + Marshal.PtrToStringAnsi(sqlite3_errmsg(db)));
        } finally { sqlite3_finalize(st); }
        return rows;
      } finally { sqlite3_close(db); }
    }
  }
}
'@
}

function Test-ToastsEnabled {
    # False only when the user turned off all notifications (Settings > System > Notifications).
    $v = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\PushNotifications' -Name ToastEnabled -ErrorAction SilentlyContinue
    if ($v -and $null -ne $v.ToastEnabled) { return ([int]$v.ToastEnabled -ne 0) }
    return $true
}

function Get-NewToast {
    <#
      Toasts that arrived since $SinceFileTime whose visible text contains $Contains, read from the user's
      notification history (%LOCALAPPDATA%\Microsoft\Windows\Notifications\wpndatabase.db, read-only).
      Other toasts are only counted. ToastNotificationHistory can't be used here: it needs package identity.
    #>
    param([Parameter(Mandatory)][long]$SinceFileTime, [Parameter(Mandatory)][string]$Contains, [string]$DatabasePath)
    if (-not $DatabasePath) { $DatabasePath = Join-Path $env:LOCALAPPDATA 'Microsoft\Windows\Notifications\wpndatabase.db' }
    $result = [ordered]@{ toastsEnabled = (Test-ToastsEnabled); matches = @(); otherToasts = 0 }
    try {
        if (-not (Test-Path -LiteralPath $DatabasePath)) { throw "no notification database at $DatabasePath" }
        Initialize-Sqlite
        $rows = [WinappBench.WinSqlite]::ToastsSince($DatabasePath, $SinceFileTime)
        $toasts = @(foreach ($r in $rows) { [pscustomobject]@{ aumid = $r[0]; payload = $r[1] } })
        $sel = Select-ToastMatch -Toasts $toasts -Contains $Contains
        $result.matches = @($sel.matches); $result.otherToasts = $sel.otherToasts
    } catch { $result.error = $_.Exception.Message }
    return [pscustomobject]$result
}

# -- Sign-in entries (G7) --------------------------------------------------------

function Test-StartupApprovedEnabled {
    # Explorer's StartupApproved value for an entry: missing means on; an odd first byte (03) means the user
    # turned it off in Task Manager or Settings.
    param([AllowNull()][byte[]]$Bytes)
    if (-not $Bytes -or $Bytes.Length -eq 0) { return $true }
    return (($Bytes[0] -band 1) -eq 0)
}

function Split-CommandLine {
    # Program and arguments, the way CreateProcess reads a command line: a quoted first token, or the
    # shortest prefix ending in .exe, or the first token.
    param([AllowEmptyString()][string]$Command)
    $c = ([string]$Command).Trim()
    if (-not $c) { return [pscustomobject]@{ Program = ''; Arguments = '' } }
    if ($c.StartsWith('"')) {
        $end = $c.IndexOf('"', 1)
        if ($end -lt 0) { return [pscustomobject]@{ Program = $c.Substring(1); Arguments = '' } }
        return [pscustomobject]@{ Program = $c.Substring(1, $end - 1); Arguments = $c.Substring($end + 1).Trim() }
    }
    $i = $c.ToLowerInvariant().IndexOf('.exe')
    if ($i -gt 0 -and ($i + 4 -eq $c.Length -or $c[$i + 4] -eq ' ')) { return [pscustomobject]@{ Program = $c.Substring(0, $i + 4); Arguments = $c.Substring($i + 4).Trim() } }
    $sp = $c.IndexOf(' ')
    if ($sp -lt 0) { return [pscustomobject]@{ Program = $c; Arguments = '' } }
    return [pscustomobject]@{ Program = $c.Substring(0, $sp); Arguments = $c.Substring($sp + 1).Trim() }
}

function Get-ManifestStartupTask {
    # Startup tasks an AppxManifest.xml declares: TaskId, Enabled (the manifest default), the owning Application Id,
    # the program the task runs (Executable: the extension's own, else the application's) and the application's program.
    param([Parameter(Mandatory)][string]$ManifestXml)
    $doc = New-Object System.Xml.XmlDocument
    $doc.LoadXml($ManifestXml)
    $out = @()
    foreach ($app in @($doc.SelectNodes('//*[local-name()="Application"]'))) {
        foreach ($ext in @($app.SelectNodes('.//*[local-name()="Extension"][@Category="windows.startupTask"]'))) {
            $task = $ext.SelectSingleNode('./*[local-name()="StartupTask"]')
            if (-not $task) { continue }
            $exe = $ext.GetAttribute('Executable'); if (-not $exe) { $exe = $app.GetAttribute('Executable') }
            $out += [pscustomobject]@{ TaskId = $task.GetAttribute('TaskId'); Enabled = ($task.GetAttribute('Enabled') -eq 'true'); AppId = $app.GetAttribute('Id'); Executable = $exe; AppExecutable = $app.GetAttribute('Executable') }
        }
    }
    return @($out)
}

function Get-StartupTaskState {
    # A packaged startup task's stored state after RequestEnableAsync or a change in Settings: 0 disabled, 1 disabled by
    # the user, 2 enabled, 3 disabled by policy, 4 enabled by policy. $null when Windows has stored none.
    param([string]$PackageFamilyName, [string]$TaskId)
    $key = "HKCU:\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData\$PackageFamilyName\$TaskId"
    $v = Get-ItemProperty -LiteralPath $key -Name State -ErrorAction SilentlyContinue
    if ($v -and $null -ne $v.State) { return [int]$v.State }
    return $null
}

function Get-SignInEntry {
    <#
      What Windows starts at sign-in for this user: Run values (user and machine), Startup folder shortcuts,
      scheduled tasks with a logon trigger, and the startup tasks of the named packages, each with whether it's on.
    #>
    param([string[]]$PackageNames = @())
    $entries = New-Object System.Collections.Generic.List[object]
    $approvedRoot = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved'
    $approved = {
        param($sub, $name)
        $v = Get-ItemProperty -LiteralPath "$approvedRoot\$sub" -Name $name -ErrorAction SilentlyContinue
        if ($v) { return (Test-StartupApprovedEnabled ([byte[]]$v.$name)) }
        return $true
    }
    foreach ($run in @(
            @{ Key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'; Approved = 'Run' },
            @{ Key = 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Run'; Approved = 'Run' },
            @{ Key = 'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run'; Approved = 'Run32' })) {
        $k = Get-Item -LiteralPath $run.Key -ErrorAction SilentlyContinue
        if (-not $k) { continue }
        foreach ($n in $k.GetValueNames()) {
            if (-not $n) { continue }
            $entries.Add([pscustomobject]@{ source = 'run-key'; name = "$($run.Key)\$n"; command = [string]$k.GetValue($n); enabled = [bool](& $approved $run.Approved $n) })
        }
    }
    $shell = $null
    foreach ($folder in @([Environment]::GetFolderPath('Startup'), [Environment]::GetFolderPath('CommonStartup'))) {
        if (-not $folder -or -not (Test-Path -LiteralPath $folder)) { continue }
        foreach ($f in @(Get-ChildItem -LiteralPath $folder -File -ErrorAction SilentlyContinue)) {
            $command = $f.FullName
            if ($f.Extension -ieq '.lnk') {
                if (-not $shell) { $shell = New-Object -ComObject WScript.Shell }
                $lnk = $shell.CreateShortcut($f.FullName)
                if ($lnk.TargetPath) { $command = ('"{0}" {1}' -f $lnk.TargetPath, $lnk.Arguments).Trim() }
            }
            $entries.Add([pscustomobject]@{ source = 'startup-folder'; name = $f.FullName; command = $command; enabled = [bool](& $approved 'StartupFolder' $f.Name) })
        }
    }
    try {
        foreach ($t in @(Get-ScheduledTask -ErrorAction Stop)) {
            $logon = @($t.Triggers | Where-Object { $_ -and $_.CimClass.CimClassName -eq 'MSFT_TaskLogonTrigger' })
            if (-not $logon) { continue }
            foreach ($a in @($t.Actions | Where-Object { $_ -and $_.CimClass.CimClassName -eq 'MSFT_TaskExecAction' })) {
                $on = ([string]$t.State -ne 'Disabled') -and [bool](@($logon | Where-Object { $_.Enabled }).Count)
                $entries.Add([pscustomobject]@{ source = 'scheduled-task'; name = "$($t.TaskPath)$($t.TaskName)"; command = ('"{0}" {1}' -f ([string]$a.Execute).Trim('"'), $a.Arguments).Trim(); enabled = [bool]$on })
            }
        }
    } catch { }
    foreach ($pn in $PackageNames) {
        foreach ($p in @(Get-AppxPackage -Name $pn -ErrorAction SilentlyContinue)) {
            $manifest = Join-Path ([string]$p.InstallLocation) 'AppxManifest.xml'
            if (-not (Test-Path -LiteralPath $manifest)) { continue }
            foreach ($st in @(Get-ManifestStartupTask -ManifestXml ([IO.File]::ReadAllText($manifest)))) {
                $state = Get-StartupTaskState -PackageFamilyName $p.PackageFamilyName -TaskId $st.TaskId
                if ($null -ne $state) { $on = ($state -eq 2 -or $state -eq 4); $why = "state $state" }
                else { $on = $st.Enabled; $why = "manifest Enabled=$($st.Enabled.ToString().ToLowerInvariant())" }
                $entries.Add([pscustomobject]@{ source = 'startup-task'; name = $st.TaskId; packageName = $p.PackageFamilyName; appId = "$($p.PackageFamilyName)!$($st.AppId)"; command = (Join-Path ([string]$p.InstallLocation) $st.Executable); appCommand = (Join-Path ([string]$p.InstallLocation) $st.AppExecutable); enabled = [bool]$on; state = $why })
            }
        }
    }
    return $entries.ToArray()
}

# -- Launching the way Windows does ----------------------------------------------

function Initialize-Activation {
    if ('WinappBench.Activation' -as [type]) { return }
    Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
namespace WinappBench {
  [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IApplicationActivationManager {
    [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, [MarshalAs(UnmanagedType.LPWStr)] string arguments, int options, out uint processId);
    [PreserveSig] int ActivateForFile([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, IntPtr itemArray, [MarshalAs(UnmanagedType.LPWStr)] string verb, out uint processId);
    [PreserveSig] int ActivateForProtocol([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, IntPtr itemArray, out uint processId);
  }
  [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")] class ApplicationActivationManager { }
  public static class Activation {
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, out IntPtr item);
    [DllImport("shell32.dll")] static extern int SHCreateShellItemArrayFromShellItem(IntPtr item, ref Guid riid, out IntPtr array);
    // Starts a packaged app the way Start does. Returns the process id.
    public static uint Launch(string aumid) {
      var m = (IApplicationActivationManager)new ApplicationActivationManager(); uint pid;
      Marshal.ThrowExceptionForHR(m.ActivateApplication(aumid, null, 0, out pid)); return pid;
    }
    // Opens a file in a packaged app with the "open" verb, as File Explorer does once the app handles the type.
    public static uint OpenFile(string aumid, string path) {
      Guid iidItem = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), iidArray = new Guid("b63ea76d-1f85-456f-a19c-48159efa858b");
      IntPtr item, array; uint pid;
      Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, IntPtr.Zero, ref iidItem, out item));
      try {
        Marshal.ThrowExceptionForHR(SHCreateShellItemArrayFromShellItem(item, ref iidArray, out array));
        try {
          var m = (IApplicationActivationManager)new ApplicationActivationManager();
          Marshal.ThrowExceptionForHR(m.ActivateForFile(aumid, array, "open", out pid)); return pid;
        } finally { Marshal.Release(array); }
      } finally { Marshal.Release(item); }
    }
    // The apps File Explorer offers in "Open with" for a file type: "name|ui name" per handler.
    public static string[] Handlers(string extension) {
      var list = new System.Collections.Generic.List<string>();
      foreach (var h in EnumHandlers(extension)) { try { list.Add(Name(h) + "|" + UiName(h)); } finally { Marshal.ReleaseComObject(h); } }
      return list.ToArray();
    }
    // Opens a file with the handler whose name contains `match` or whose display name equals it, as "Open with" does.
    // Returns the matched handler's "name|ui name", or throws when no handler matches.
    public static string OpenWith(string path, string match) {
      Guid iidItem = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), bhidData = new Guid("B8C0BD9F-ED24-455c-83E6-D5390C4FE8C4"), iidData = new Guid("0000010e-0000-0000-C000-000000000046");
      string seen = "";
      foreach (var h in EnumHandlers(System.IO.Path.GetExtension(path))) {
        try {
          string name = Name(h), ui = UiName(h);
          seen += (seen.Length > 0 ? "; " : "") + ui;
          if (!(name.IndexOf(match, StringComparison.OrdinalIgnoreCase) >= 0 || string.Equals(ui, match, StringComparison.OrdinalIgnoreCase))) continue;
          IntPtr itemPtr, data;
          Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, IntPtr.Zero, ref iidItem, out itemPtr));
          var item = (IShellItem)Marshal.GetObjectForIUnknown(itemPtr);
          try {
            Marshal.ThrowExceptionForHR(item.BindToHandler(IntPtr.Zero, ref bhidData, ref iidData, out data));
            try { Marshal.ThrowExceptionForHR(h.Invoke(data)); } finally { Marshal.Release(data); }
          } finally { Marshal.ReleaseComObject(item); Marshal.Release(itemPtr); }
          return name + "|" + ui;
        } finally { Marshal.ReleaseComObject(h); }
      }
      throw new InvalidOperationException("no Open with handler for " + System.IO.Path.GetExtension(path) + " matches '" + match + "' (offered: " + seen + ")");
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHAssocEnumHandlers(string extra, int filter, out IEnumAssocHandlers handlers);
    static System.Collections.Generic.List<IAssocHandler> EnumHandlers(string extension) {
      var result = new System.Collections.Generic.List<IAssocHandler>();
      IEnumAssocHandlers e;
      if (SHAssocEnumHandlers(extension, 0, out e) != 0 || e == null) return result;
      try {
        var one = new IAssocHandler[1]; uint got;
        while (e.Next(1, one, out got) == 0 && got == 1) result.Add(one[0]);
      } finally { Marshal.ReleaseComObject(e); }
      return result;
    }
    static string Name(IAssocHandler h) { IntPtr p; if (h.GetName(out p) != 0 || p == IntPtr.Zero) return ""; try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); } }
    static string UiName(IAssocHandler h) { IntPtr p; if (h.GetUIName(out p) != 0 || p == IntPtr.Zero) return ""; try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); } }
  }
  [ComImport, Guid("F04061AC-1659-4a3f-A954-775AA57FC083"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IAssocHandler {
    [PreserveSig] int GetName(out IntPtr name);
    [PreserveSig] int GetUIName(out IntPtr name);
    [PreserveSig] int GetIconLocation(out IntPtr path, out int index);
    [PreserveSig] int IsRecommended();
    [PreserveSig] int MakeDefault([MarshalAs(UnmanagedType.LPWStr)] string description);
    [PreserveSig] int Invoke(IntPtr dataObject);
    [PreserveSig] int CreateInvoker(IntPtr dataObject, out IntPtr invoker);
  }
  [ComImport, Guid("973810ae-9599-4b88-9e4d-6ee98c9552da"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IEnumAssocHandlers {
    [PreserveSig] int Next(uint count, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IAssocHandler[] handlers, out uint fetched);
  }
  [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IShellItem {
    [PreserveSig] int BindToHandler(IntPtr bindContext, ref Guid handler, ref Guid iid, out IntPtr result);
  }
}
'@
}

function Get-SignInLaunchPlan {
    <#
      How Windows starts an entry at sign-in, as data (tested): a packaged startup task runs its own program (activated
      through the package when that's the application's program, started directly when the task names another one), and
      the started process must be that program; a logon task runs through the Task Scheduler; a Run value or shortcut
      runs its command line, which must name a program (a launcher such as explorer.exe is fine), and any new process
      from the app's folders counts.
    #>
    param([Parameter(Mandatory)]$Entry)
    if ($Entry.source -eq 'startup-task') {
        $own = $Entry.PSObject.Properties.Name -contains 'appCommand' -and $Entry.appCommand -and ([string]$Entry.appCommand -ne [string]$Entry.command)
        if ($own) { return [pscustomobject]@{ Kind = 'process'; Program = [string]$Entry.command; Arguments = ''; ExpectImage = [string]$Entry.command } }
        return [pscustomobject]@{ Kind = 'activate'; AppId = [string]$Entry.appId; ExpectImage = [string]$Entry.command }
    }
    if ($Entry.source -eq 'scheduled-task') {
        $i = $Entry.name.LastIndexOf('\')
        return [pscustomobject]@{ Kind = 'task'; TaskPath = $Entry.name.Substring(0, $i + 1); TaskName = $Entry.name.Substring($i + 1); ExpectImage = $null }
    }
    $cmd = Split-CommandLine ([Environment]::ExpandEnvironmentVariables([string]$Entry.command))
    if ($cmd.Program -notmatch '(?i)\.(exe|com)$') { return [pscustomobject]@{ Kind = 'invalid'; Reason = "the entry runs '$($cmd.Program)', which is not a program" } }
    # Windows finds a bare name such as explorer.exe on the search path, so the probe does too.
    $program = $cmd.Program
    if (-not [System.IO.Path]::IsPathRooted($program)) {
        $found = Get-Command -Name $program -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($found) { $program = $found.Source }
    }
    return [pscustomobject]@{ Kind = 'process'; Program = $program; Arguments = $cmd.Arguments; ExpectImage = $null }
}

function Start-SignInEntry {
    <#
      Starts one sign-in entry the way Windows does at sign-in (Get-SignInLaunchPlan), then reports whether the app's
      process started and was still running 5 seconds later. Programs start with CreateProcess, so a bad entry fails
      without an error dialog. $Roots are the app's folders, used to find its process when a launcher started it.
    #>
    param([Parameter(Mandatory)]$Entry, [string[]]$Roots = @(), [int]$WaitSeconds = 20)
    $before = @{}; foreach ($p in Get-Process) { $before[$p.Id] = $true }
    $started = Get-Date
    $result = [ordered]@{ started = $false; alive = $false }
    $plan = Get-SignInLaunchPlan -Entry $Entry
    try {
        switch ($plan.Kind) {
            'invalid' { throw $plan.Reason }
            'activate' { Initialize-Activation; $result.pid = [int][WinappBench.Activation]::Launch($plan.AppId) }
            'task' { Start-ScheduledTask -TaskPath $plan.TaskPath -TaskName $plan.TaskName -ErrorAction Stop }
            'process' {
                if (-not (Test-Path -LiteralPath $plan.Program)) { throw "'$($plan.Program)' does not exist" }
                $psi = New-Object System.Diagnostics.ProcessStartInfo
                $psi.FileName = $plan.Program; $psi.Arguments = $plan.Arguments; $psi.UseShellExecute = $false
                $psi.WorkingDirectory = Split-Path -Parent $plan.Program
                $result.pid = [System.Diagnostics.Process]::Start($psi).Id
            }
        }
    } catch { $result.error = $_.Exception.Message; return [pscustomobject]$result }
    $deadline = $started.AddSeconds($WaitSeconds)
    $mine = $null
    while ((Get-Date) -lt $deadline -and -not $mine) {
        Start-Sleep -Milliseconds 500
        $mine = @(Get-Process | Where-Object { -not $before.ContainsKey($_.Id) } | Where-Object {
                $img = $null; try { $img = $_.Path } catch { }
                if (-not $img) { $false }
                elseif ($plan.ExpectImage) { $img -ieq $plan.ExpectImage }
                else { [bool]@($Roots | Where-Object { $_ -and $img.StartsWith($_.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) }).Count }
            }) | Select-Object -First 1
    }
    if (-not $mine) {
        $what = if ($plan.ExpectImage) { Split-Path -Leaf $plan.ExpectImage } else { "a process from the app's folders" }
        $result.error = "$what didn't start within $WaitSeconds s"
        return [pscustomobject]$result
    }
    $result.started = $true; $result.pid = $mine.Id; $result.image = $mine.Path
    Start-Sleep -Seconds 5
    $result.alive = [bool](Get-Process -Id $mine.Id -ErrorAction SilentlyContinue)
    return [pscustomobject]$result
}

function Remove-SignInEntry {
    # Removes a Run value, Startup shortcut or logon task that a trial left behind. Never a packaged task.
    param([Parameter(Mandatory)]$Entry)
    switch ($Entry.source) {
        'run-key' {
            $i = $Entry.name.LastIndexOf('\')
            Remove-ItemProperty -LiteralPath $Entry.name.Substring(0, $i) -Name $Entry.name.Substring($i + 1) -ErrorAction Stop
        }
        'startup-folder' { Remove-Item -LiteralPath $Entry.name -Force -ErrorAction Stop }
        'scheduled-task' {
            $path = $Entry.name.Substring(0, $Entry.name.LastIndexOf('\') + 1)
            Unregister-ScheduledTask -TaskPath $path -TaskName $Entry.name.Substring($path.Length) -Confirm:$false -ErrorAction Stop
        }
        default { throw "won't remove a $($Entry.source)" }
    }
}

# -- Installers (G4, G5; run inside Windows Sandbox) -----------------------------

function Get-ManifestDependencyName {
    # PackageDependency names in an AppxManifest.xml.
    param([Parameter(Mandatory)][string]$ManifestXml)
    $doc = New-Object System.Xml.XmlDocument
    $doc.LoadXml($ManifestXml)
    return @($doc.SelectNodes('//*[local-name()="PackageDependency"]') | ForEach-Object { $_.GetAttribute('Name') } | Where-Object { $_ })
}

function Get-ManifestIdentityName {
    param([Parameter(Mandatory)][string]$ManifestXml)
    $doc = New-Object System.Xml.XmlDocument
    $doc.LoadXml($ManifestXml)
    $id = $doc.SelectSingleNode('//*[local-name()="Identity"]')
    if ($id) { return $id.GetAttribute('Name') }
    return $null
}

function Get-ManifestIdentityArch {
    param([Parameter(Mandatory)][string]$ManifestXml)
    $doc = New-Object System.Xml.XmlDocument
    $doc.LoadXml($ManifestXml)
    $id = $doc.SelectSingleNode('//*[local-name()="Identity"]')
    if ($id) { return $id.GetAttribute('ProcessorArchitecture') }
    return $null
}

function Read-ZipEntryText {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Entry)
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $e = $zip.Entries | Where-Object { $_.FullName -ieq $Entry } | Select-Object -First 1
        if (-not $e) { return $null }
        $r = New-Object System.IO.StreamReader($e.Open())
        try { return $r.ReadToEnd() } finally { $r.Dispose() }
    } finally { $zip.Dispose() }
}

function Get-PackageManifestXml {
    # The AppxManifest.xml of a .msix/.appx, or of the package in a bundle that best fits this machine.
    param([Parameter(Mandatory)][string]$Path, [string]$Arch = $env:PROCESSOR_ARCHITECTURE)
    $direct = Read-ZipEntryText -Path $Path -Entry 'AppxManifest.xml'
    if ($direct) { return $direct }
    $bundle = Read-ZipEntryText -Path $Path -Entry 'AppxMetadata/AppxBundleManifest.xml'
    if (-not $bundle) { return $null }
    $doc = New-Object System.Xml.XmlDocument; $doc.LoadXml($bundle)
    $want = 'x64'; if ($Arch -match 'ARM64') { $want = 'arm64' }
    $pkgs = @($doc.SelectNodes('//*[local-name()="Package"][@Type="application"]'))
    $pick = @(@($pkgs | Where-Object { $_.GetAttribute('Architecture') -eq $want }) + @($pkgs | Where-Object { $_.GetAttribute('Architecture') -eq 'neutral' }) + $pkgs) | Select-Object -First 1
    if (-not $pick) { return $null }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead($Path)
    $tmp = Join-Path $env:TEMP ([Guid]::NewGuid().ToString('n') + '.msix')
    try {
        $e = $zip.Entries | Where-Object { $_.FullName -ieq $pick.GetAttribute('FileName') } | Select-Object -First 1
        if (-not $e) { return $null }
        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($e, $tmp, $true)
    } finally { $zip.Dispose() }
    try { return Read-ZipEntryText -Path $tmp -Entry 'AppxManifest.xml' } finally { Remove-Item $tmp -Force -ErrorAction SilentlyContinue }
}

function Select-FrameworkFile {
    # For each dependency name, the framework file whose identity matches it ($Frameworks: objects with Name, Path and
    # optional Arch), preferring this machine's architecture, then neutral. Returns Paths, and Missing: names no file provides.
    param([string[]]$Dependencies = @(), [object[]]$Frameworks = @(), [string]$Arch = 'x64')
    $paths = @(); $missing = @()
    foreach ($d in $Dependencies) {
        $same = @($Frameworks | Where-Object { $_ -and $_.Name -eq $d })
        $rank = { param($f) $a = ''; if ($f.PSObject.Properties.Name -contains 'Arch' -and $f.Arch) { $a = [string]$f.Arch }; if ($a -eq $Arch) { 0 } elseif ($a -eq '' -or $a -eq 'neutral') { 1 } else { 2 } }
        $f = $same | Sort-Object { & $rank $_ } | Select-Object -First 1
        if ($f -and (& $rank $f) -lt 2) { $paths += $f.Path } else { $missing += $d }
    }
    return [pscustomobject]@{ Paths = @($paths); Missing = @($missing) }
}

function Find-TextEvidence {
    # The first of $Texts (window titles, element names, values) that contains one of $Needles, or $null.
    param([string[]]$Texts = @(), [Parameter(Mandatory)][string[]]$Needles)
    foreach ($t in $Texts) {
        if (-not $t) { continue }
        foreach ($n in $Needles) { if ($n -and $t.ToLowerInvariant().Contains($n.ToLowerInvariant())) { return [pscustomobject]@{ needle = $n; text = $t } } }
    }
    return $null
}

Export-ModuleMember -Function ConvertFrom-ToastPayload, Select-ToastMatch, Test-ToastsEnabled, Get-NewToast, Test-StartupApprovedEnabled,
Split-CommandLine, Get-ManifestStartupTask, Get-StartupTaskState, Get-SignInEntry, Initialize-Activation, Get-SignInLaunchPlan, Start-SignInEntry,
Remove-SignInEntry, Get-ManifestDependencyName, Get-ManifestIdentityName, Get-ManifestIdentityArch, Read-ZipEntryText, Get-PackageManifestXml, Select-FrameworkFile, Find-TextEvidence

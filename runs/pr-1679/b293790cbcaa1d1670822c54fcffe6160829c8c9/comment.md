<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `b293790` · re-checked the changes since `c9c4662` · AI-generated, maintainers decide</sub>

This PR makes `winapp run --detach` (and `--json`) start the app with its output going to `NUL`, so the app can keep printing after winapp exits and a script that captures winapp's output returns as soon as the app starts. No findings are open. The earlier minor finding is fixed: on `b293790`, `winapp run --detach` started an app whose `RunCommand` path has no drive letter.

<details><summary>Since the last review (`c9c4662` → `b293790`)</summary>

The new commit turns the app path into a full path before a detached launch, so a path like `\Windows\System32\notepad.exe` works the same with and without `--detach`. It also adds a test for this.

| Earlier finding | Status |
|---|---|
| `winapp run --detach` rejects a `RunCommand` without a drive letter | ✅ fixed: [`AppLauncherService.cs:105`](https://github.com/microsoft/winappCli/blob/b293790cbcaa1d1670822c54fcffe6160829c8c9/src/winapp-CLI/WinApp.Cli/Services/AppLauncherService.cs#L105) now calls `Path.GetFullPath`. Tested live: notepad started with `--detach`. |

![PR build: a RunCommand without a drive letter starts with --detach](https://github.com/microsoft/winappCli/blob/22a65dd432c82cbd7264144e6cc6b172391a1107/pr-1679/b293790-53042812343/r1-finding-1.png?raw=true)
</details>

#### Findings
None blocking ✅

#### Public surface
<sub>From the review of `c9c4662` · This push changes no command, option or output.</sub>
No public surface changes.

#### What changed, for the user
<sub>From the review of `c9c4662` · This push didn't change what users see in the main flow.</sub>
![A script that captures winapp run --detach --json output now returns in 1 s instead of 17 s, and the app's prints succeed instead of failing with error 232](https://github.com/microsoft/winappCli/blob/396bc3263dbc056ba577f974bcd57aaa6aa33ed3/pr-1679/c9c4662-53021723499/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: script returned after 17 s, and print 1-8 FAILED (error 232)](https://github.com/microsoft/winappCli/blob/396bc3263dbc056ba577f974bcd57aaa6aa33ed3/pr-1679/c9c4662-53021723499/r1-before-term.png?raw=true)

**After · this PR**

![PR: script returned after 1 s, and print 1-8 ok](https://github.com/microsoft/winappCli/blob/396bc3263dbc056ba577f974bcd57aaa6aa33ed3/pr-1679/c9c4662-53021723499/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>From the review of `c9c4662` · This push adds one line inside the same component; the diagrams still hold.</sub>
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_run["winapp run --detach"] --> b_launch["AppLauncherService<br/>Suppress mode"]
    b_launch --> b_start["Process.Start<br/>stdout/stderr redirected to pipes winapp drains"]
    b_launch --> b_clear["🗑️ ClearStdHandleInheritance<br/>hides winapp's own handles while starting"]:::del
    b_start --> b_app["Your app<br/>writes into winapp's pipes"]
    b_run --> b_caller["Calling script's pipe<br/>could leak into the app"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_run["winapp run --detach"] --> a_launch["✏️ AppLauncherService<br/>Suppress mode calls OutlivingProcess"]:::chg
    a_launch --> a_out["🆕 OutlivingProcess.StartDiscardingOutput<br/>stdin/stdout/stderr = NUL"]:::new
    a_out --> a_create["✏️ OutlivingProcess.Create<br/>passes Arguments; only NUL handles inherited"]:::chg
    a_create --> a_app["Your app<br/>writes to NUL, never fails"]
    a_run --> a_caller["Calling script's pipe<br/>closes when winapp exits"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

**How it works now**
- ✏️ `AppLauncherService` (Suppress mode, used by `--detach`, `--json` and DevTools launches): before, it redirected the app's stdout and stderr into pipes that winapp drained, so prints failed once winapp exited. Now it calls `OutlivingProcess.StartDiscardingOutput`.
- 🆕 `OutlivingProcess.StartDiscardingOutput`: opens NUL and passes it as the app's stdin, stdout and stderr. The app can print for its whole life, and the output is discarded.
- ✏️ `OutlivingProcess.Create`: before, any inheritable handle in winapp could leak into the app, including a copy of the calling script's pipe. Now an explicit handle list lets only those three NUL handles through, so the script's pipe closes when winapp exits. It also passes `ProcessStartInfo.Arguments` through now.
- 🗑️ `ClearStdHandleInheritance` / `RestoreStdHandleInheritance` and their Win32 imports (`GetStdHandle`, `Get/SetHandleInformation`): no longer needed, because the handle list replaces them.

<details><summary><b>How it flows</b> · 🆕 the app starts with NUL handles only · ✏️ the script's pipe closes when winapp exits · ✏️ the app's prints succeed</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant S as Script (captures output)
  participant W as winapp run --detach --json
  participant A as Your app
  S->>W: start, stdout = pipe P
  W->>A: start, stdout/stderr = winapp's own pipes
  Note over A: also inherits pipe P from the script
  W-->>S: prints JSON and exits
  A->>W: print -> fails (error 232, pipe closed)
  Note over S: P stays open while the app runs
  S-->>S: waits until the app closes
```

**After · this PR**

```mermaid
sequenceDiagram
  participant S as Script (captures output)
  participant W as winapp run --detach --json
  participant A as Your app
  S->>W: start, stdout = pipe P
  W->>A: 🆕 start with stdin/stdout/stderr = NUL, only those handles inherited
  W-->>S: prints JSON and exits
  Note over S: ✏️ P closes now, script continues
  A->>A: ✏️ print -> goes to NUL, succeeds
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

`winapp run --detach` starts your app and should return right away. Before this PR, the app was wired to winapp's own output channel. When winapp exited, that channel closed. After that, any `printf` or `println!` in the app failed, which could crash some apps. The app could also keep hold of the calling script's output channel, so a script that captured winapp's output sat waiting until you closed the app. Now winapp gives the app the Windows "nowhere" device (NUL) for its output and hands it nothing else. Prints always succeed, and the script continues as soon as winapp is done.
</details>

#### Before → after · recorded live
<sub>PR build, portable exe: a project whose `RunCommand` is `\Windows\System32\notepad.exe`, run with `winapp run . --detach`. This is the earlier finding's repro. `main` wasn't re-recorded because it hasn't changed.</sub>

**After · this PR · portable exe**

[![After · this PR · portable exe: PR build: shows RunCommand = \Windows\System32\notepad.exe in the csproj, runs `winapp run . --detach`, notepad opens, Get-Process shows it at C:\Windows\System32\notepad.exe](https://github.com/microsoft/winappCli/blob/22a65dd432c82cbd7264144e6cc6b172391a1107/pr-1679/b293790-53042812343/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/22a65dd432c82cbd7264144e6cc6b172391a1107/pr-1679/b293790-53042812343/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 52 s)](https://github.com/microsoft/winappCli/blob/22a65dd432c82cbd7264144e6cc6b172391a1107/pr-1679/b293790-53042812343/r1-after.mp4?raw=true)</sub>

<details><summary>Earlier: Before → after · recorded live · `c9c4662` (full review)</summary>

<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: Show launch.ps1, run it through cmd /c redirect with Measure-Command (returns after 17 s), then show prints.log: every print FAILED (error 232)](https://github.com/microsoft/winappCli/blob/396bc3263dbc056ba577f974bcd57aaa6aa33ed3/pr-1679/c9c4662-53021723499/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/396bc3263dbc056ba577f974bcd57aaa6aa33ed3/pr-1679/c9c4662-53021723499/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 37 s)](https://github.com/microsoft/winappCli/blob/396bc3263dbc056ba577f974bcd57aaa6aa33ed3/pr-1679/c9c4662-53021723499/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same steps on the PR: script returns after 2 s, prints.log shows print 1-8 ok](https://github.com/microsoft/winappCli/blob/396bc3263dbc056ba577f974bcd57aaa6aa33ed3/pr-1679/c9c4662-53021723499/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/396bc3263dbc056ba577f974bcd57aaa6aa33ed3/pr-1679/c9c4662-53021723499/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 40 s)](https://github.com/microsoft/winappCli/blob/396bc3263dbc056ba577f974bcd57aaa6aa33ed3/pr-1679/c9c4662-53021723499/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same steps through the MSIX winapp alias on main: returns after 17 s, every print FAILED (error 232)](https://github.com/microsoft/winappCli/blob/396bc3263dbc056ba577f974bcd57aaa6aa33ed3/pr-1679/c9c4662-53021723499/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/396bc3263dbc056ba577f974bcd57aaa6aa33ed3/pr-1679/c9c4662-53021723499/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 35 s)](https://github.com/microsoft/winappCli/blob/396bc3263dbc056ba577f974bcd57aaa6aa33ed3/pr-1679/c9c4662-53021723499/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same steps through the MSIX winapp alias on the PR: returns after 2 s, print 1-8 ok](https://github.com/microsoft/winappCli/blob/396bc3263dbc056ba577f974bcd57aaa6aa33ed3/pr-1679/c9c4662-53021723499/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/396bc3263dbc056ba577f974bcd57aaa6aa33ed3/pr-1679/c9c4662-53021723499/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 37 s)](https://github.com/microsoft/winappCli/blob/396bc3263dbc056ba577f974bcd57aaa6aa33ed3/pr-1679/c9c4662-53021723499/r1-after-msix.mp4?raw=true)</sub>

</details>
</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `RunCommand` without a drive letter (`\Windows\System32\notepad.exe`) with `winapp run . --detach`: notepad starts, no "absolute path" error | ✅ | – |
| `winapp run . --detach --json` with the same project prints only `{"ProcessId": …}` and exits 0 | ✅ | – |

<details><summary>Earlier: Tested live (things CI doesn't check) · `c9c4662` (full review)</summary>

| | Portable exe | MSIX install |
|---|---|---|
| A script that captures `winapp run --detach --json` output returns right away (17 s → 1-2 s; one run reproduced the wait on `main` via a `cmd /c` redirect, the other's plain `*>` capture returned promptly on `main` too) | ✅ | ✅ |
| The detached app can still print after winapp exits (error 232 → ok) | ✅ | ✅ |
| `--detach --json` output is still only `{"ProcessId": N}` | ✅ | ✅ |
| Foreground `winapp run` still shows the app's output | ✅ | – |
| `winapp run --json` without `--detach` still prints only JSON | ✅ | – |
| Live repro of the minor finding (drive-relative `RunCommand` with `--detach`): not run, test runner stopped responding | – | – |
</details>

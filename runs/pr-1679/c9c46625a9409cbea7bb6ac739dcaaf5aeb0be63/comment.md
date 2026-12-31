<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `c9c4662` · tested with CI run 53017313920 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 1 minor finding</summary>

- `winapp run --detach` rejects a drive-relative `RunCommand` such as `\Windows\System32\cmd.exe` with "must be started from an absolute path", but the same path works without `--detach`. Fix: return `Path.GetFullPath(runCommand)` in [`ResolveRunCommand`](https://github.com/microsoft/winappCli/blob/c9c46625a9409cbea7bb6ac739dcaaf5aeb0be63/src/winapp-CLI/WinApp.Cli/Services/ProjectRunService.cs#L832). Check: [`OutlivingProcess.cs:114`](https://github.com/microsoft/winappCli/blob/c9c46625a9409cbea7bb6ac739dcaaf5aeb0be63/src/winapp-CLI/WinApp.Cli/Helpers/OutlivingProcess.cs#L114). Only hand-written overrides hit this, so it can be a follow-up. <sub>Found by 1 of 2 review runs.</sub> <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
</details>

#### Public surface
No public surface changes.

#### What changed, for the user
![A script that captures winapp run --detach --json output now returns in 1 s instead of 17 s, and the app's prints succeed instead of failing with error 232](https://github.com/microsoft/winappCli/blob/396bc3263dbc056ba577f974bcd57aaa6aa33ed3/pr-1679/c9c4662-53021723499/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: script returned after 17 s, and print 1-8 FAILED (error 232)](https://github.com/microsoft/winappCli/blob/396bc3263dbc056ba577f974bcd57aaa6aa33ed3/pr-1679/c9c4662-53021723499/r1-before-term.png?raw=true)

**After · this PR**

![PR: script returned after 1 s, and print 1-8 ok](https://github.com/microsoft/winappCli/blob/396bc3263dbc056ba577f974bcd57aaa6aa33ed3/pr-1679/c9c4662-53021723499/r1-after-term.png?raw=true)
</details>

#### What changed in the code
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

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| A script that captures `winapp run --detach --json` output returns right away (17 s → 1-2 s; one run reproduced the wait on `main` via a `cmd /c` redirect, the other's plain `*>` capture returned promptly on `main` too) | ✅ | ✅ |
| The detached app can still print after winapp exits (error 232 → ok) | ✅ | ✅ |
| `--detach --json` output is still only `{"ProcessId": N}` | ✅ | ✅ |
| Foreground `winapp run` still shows the app's output | ✅ | – |
| `winapp run --json` without `--detach` still prints only JSON | ✅ | – |
| Live repro of the minor finding (drive-relative `RunCommand` with `--detach`): not run, test runner stopped responding | – | – |

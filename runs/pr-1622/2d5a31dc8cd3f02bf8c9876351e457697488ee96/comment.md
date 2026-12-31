<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `2d5a31d` · re-checked the changes since `5a96d2b` · AI-generated, maintainers decide</sub>

This PR makes winapp start `dotnet` by its full path (found from `DOTNET_HOST_PATH`, absolute `PATH` folders, `DOTNET_ROOT`, then Program Files) instead of by name. A `dotnet.exe` in the current folder is no longer picked up by `winapp new`, `winapp run`, `winapp package` and the other .NET commands. Nothing is open. The live test on `5a96d2b` showed `main` running a stand-in `dotnet.exe` from the current folder and this PR using the installed SDK. The later commits don't change that path.

<details><summary>Since the last review (`5a96d2b` → `2d5a31d`)</summary>

`winapp run` now resolves a bare program name in a project's `RunCommand` (for example `mytool`) the way Windows starts a program directly: only `mytool.exe` on an absolute `PATH` folder, so a `mytool.cmd` earlier on `PATH` no longer wins. A [new test](https://github.com/microsoft/winappCli/blob/2d5a31dc8cd3f02bf8c9876351e457697488ee96/src/winapp-CLI/WinApp.Cli.Tests/ProjectRunServiceTests.cs#L420-L446) covers it. Not re-tested live: the earlier checks never reach this code. With an app host, `RunCommand` is a full path, and with `dotnet` it takes the unchanged `dotnet` branch.

| Earlier finding | Status |
|---|---|
| None (the previous review had no findings) | – |
</details>

#### Findings
None blocking ✅

#### What changed, for the user
<sub>From the review of `5a96d2b` · the new commits only change how a bare non-dotnet RunCommand is found; what users see with dotnet is unchanged</sub>
![Running winapp new --list in a folder that holds another dotnet.exe: main runs that file and says the SDK is missing, this PR runs the installed SDK and lists the templates](https://github.com/microsoft/winappCli/blob/2754c98c6f0eb86390c69fb04260bef69e95ea25/pr-1622/5a96d2b-52829284358/r2-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: "The .NET SDK is required to create a WinUI app"](https://github.com/microsoft/winappCli/blob/2754c98c6f0eb86390c69fb04260bef69e95ea25/pr-1622/5a96d2b-52829284358/r2-before-term.png?raw=true)

**After · this PR**

![PR: the WinUI template list](https://github.com/microsoft/winappCli/blob/2754c98c6f0eb86390c69fb04260bef69e95ea25/pr-1622/5a96d2b-52829284358/r2-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>From the review of `5a96d2b` · same components and flow; only the PATH lookup for a bare RunCommand now matches <name>.exe only</sub>
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["winapp new / run / package"] --> b_svc["DotNetService"]
    b_watch["winapp run --watch"] --> b_bare["bare name 'dotnet'<br/>🗑️ Windows picks the file"]:::del
    b_svc --> b_bare
    b_prs["ProjectRunService<br/>RunCommandIsLaunchable"] --> b_bare
    b_bare --> b_exe["first dotnet.exe found<br/>(current folder first)"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["winapp new / run / package"] --> a_svc["✏️ DotNetService<br/>starts the full path"]:::chg
    a_watch["✏️ winapp run --watch"]:::chg --> a_host["🆕 DotNetHost<br/>HOST_PATH → PATH → DOTNET_ROOT → Program Files"]:::new
    a_svc --> a_host
    a_prs["✏️ ProjectRunService<br/>ResolveRunCommand"]:::chg --> a_host
    a_host --> a_exe["installed dotnet.exe<br/>(current folder skipped)"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🆕 winapp finds the installed dotnet.exe first · ✏️ then starts it by full path, never by the bare name</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User (in cloned-repo folder)
  participant W as winapp
  participant OS as Windows
  participant D as dotnet.exe
  U->>W: winapp new --list
  W->>OS: start "dotnet --version" by bare name
  OS->>OS: search current folder, then PATH
  OS->>D: runs cloned-repo\dotnet.exe if present
  D-->>W: wrong output / exit 1
  W-->>U: "The .NET SDK is required..."
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User (in cloned-repo folder)
  participant W as winapp
  participant H as DotNetHost
  participant D as installed dotnet.exe
  U->>W: winapp new --list
  W->>H: 🆕 GetPath()
  H->>H: 🆕 DOTNET_HOST_PATH, absolute PATH folders (not current folder), DOTNET_ROOT, Program Files
  H-->>W: 🆕 C:\Program Files\dotnet\dotnet.exe (cached)
  W->>D: ✏️ start by full path: dotnet --version
  D-->>W: 11.0.101
  W-->>U: template list
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

When winapp needed the .NET SDK, it asked Windows to start a program called `dotnet` and let Windows find it. Windows looks in the current folder before `PATH`, so a `dotnet.exe` inside a cloned repo would run instead of the real SDK. This PR makes winapp find the installed `dotnet.exe` itself (from `DOTNET_HOST_PATH`, then `PATH` folders other than the current one, then `DOTNET_ROOT`, then `Program Files\dotnet`) and start it by its full path. In the recording, the same `winapp new --list` in a folder with a stand-in `dotnet.exe` fails on `main` and works on this PR.
</details>

#### Before → after · recorded live
<sub>Recorded on `5a96d2b` · the recorded steps (stand-in dotnet.exe in the current folder) don't reach the changed code</sub>
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: winapp new --list in cloned-repo (holds a stand-in dotnet.exe): main prints 'The .NET SDK is required to create a WinUI app'](https://github.com/microsoft/winappCli/blob/2754c98c6f0eb86390c69fb04260bef69e95ea25/pr-1622/5a96d2b-52829284358/r2-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/2754c98c6f0eb86390c69fb04260bef69e95ea25/pr-1622/5a96d2b-52829284358/r2-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 22 s)](https://github.com/microsoft/winappCli/blob/2754c98c6f0eb86390c69fb04260bef69e95ea25/pr-1622/5a96d2b-52829284358/r2-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: same command in the same kind of folder: PR lists the WinUI templates from the installed SDK](https://github.com/microsoft/winappCli/blob/2754c98c6f0eb86390c69fb04260bef69e95ea25/pr-1622/5a96d2b-52829284358/r2-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/2754c98c6f0eb86390c69fb04260bef69e95ea25/pr-1622/5a96d2b-52829284358/r2-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 25 s)](https://github.com/microsoft/winappCli/blob/2754c98c6f0eb86390c69fb04260bef69e95ea25/pr-1622/5a96d2b-52829284358/r2-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: same steps through the main MSIX winapp alias: 'The .NET SDK is required'](https://github.com/microsoft/winappCli/blob/2754c98c6f0eb86390c69fb04260bef69e95ea25/pr-1622/5a96d2b-52829284358/r2-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/2754c98c6f0eb86390c69fb04260bef69e95ea25/pr-1622/5a96d2b-52829284358/r2-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 22 s)](https://github.com/microsoft/winappCli/blob/2754c98c6f0eb86390c69fb04260bef69e95ea25/pr-1622/5a96d2b-52829284358/r2-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: same steps through the PR MSIX winapp alias: WinUI template list](https://github.com/microsoft/winappCli/blob/2754c98c6f0eb86390c69fb04260bef69e95ea25/pr-1622/5a96d2b-52829284358/r2-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/2754c98c6f0eb86390c69fb04260bef69e95ea25/pr-1622/5a96d2b-52829284358/r2-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 22 s)](https://github.com/microsoft/winappCli/blob/2754c98c6f0eb86390c69fb04260bef69e95ea25/pr-1622/5a96d2b-52829284358/r2-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
<sub>Tested on `5a96d2b` · no earlier check exercises the changed branch, so they still hold</sub>
| | Portable exe | MSIX install |
|---|---|---|
| `winapp new --list` from a folder holding a stand-in `dotnet.exe` runs the installed SDK and lists templates (`main`: "The .NET SDK is required") | ✅ | ✅ |
| `winapp new --list -v` logs `dotnet --version (exit 0)`, `11.0.101` (`main`: exit 1) | ✅ | – |
| `winapp run .\winui-app` (unpackaged) from that folder builds and connects DevTools (`main`: "Could not determine the .NET SDK version") | ✅ | – |
| MSIX alias runs the expected build | – | ✅ |

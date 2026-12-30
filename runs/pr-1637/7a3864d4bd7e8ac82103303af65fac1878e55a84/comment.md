<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `7a3864d` · tested with CI run 52825174464 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 1 minor finding(s)</summary>

- The .NET check can pass on an SDK that the C# addon build won't use. It accepts any `dotnet.exe` that lists the SDK, but `dotnet publish` (via `npm run build-csAddon`) runs the first `dotnet` on PATH. Example: PATH has an x86 dotnet with only an older SDK ahead of an x64 dotnet with SDK 10; this PR passes the check, then the build fails with "SDK not found". `main` also ends in a failure in that setup, and with a runtime-only x86 `dotnet` first (the more common case) `main` and this PR give the same answer (checked live). Smallest fix: check only the first `dotnet.exe` on PATH, and fall back to Program Files when there is none. Optional follow-up · [`src/winapp-npm/src/dependency-utils.ts:79`](https://github.com/microsoft/winappCli/blob/7a3864d4bd7e8ac82103303af65fac1878e55a84/src/winapp-npm/src/dependency-utils.ts#L79) <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
</details>

#### What changed, for the user
![Addon setup no longer runs a dotnet.cmd from the project folder, and says plainly when winget is missing](https://github.com/microsoft/winappCli/blob/0407f5f996d4bdfaa715a913cd0417f8c185fc5c/pr-1637/7a3864d-52831554141/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: the .NET 99 check passes because the project folder's dotnet.cmd ran and created PLANTED-RAN.txt](https://github.com/microsoft/winappCli/blob/0407f5f996d4bdfaa715a913cd0417f8c185fc5c/pr-1637/7a3864d-52831554141/r1-before-term.png?raw=true)

**After · this PR**

![PR: the dotnet.cmd is ignored, setup offers the winget install, says winget was not found, and no marker file is created](https://github.com/microsoft/winappCli/blob/0407f5f996d4bdfaa715a913cd0417f8c185fc5c/pr-1637/7a3864d-52831554141/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_addon["node create-addon<br/>(C++ / C# addon setup)"] --> b_dep["dependency-utils.ts<br/>setup checks"]
    b_dep --> b_shell["🗑️ cmd.exe shell<br/>tools started by name"]:::del
    b_shell --> b_tools["winget · dotnet · powershell<br/>vswhere · python"]
    b_shell -. "searches project folder first" .-> b_cwd["Project folder"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_addon["node create-addon<br/>(C++ / C# addon setup)"] --> a_dep["✏️ dependency-utils.ts<br/>starts full paths, no shell"]:::chg
    a_dep --> a_find["🆕 windows-tools.ts<br/>finds each tool's full path"]:::new
    a_find --> a_tools["winget · dotnet · powershell<br/>vswhere · python"]
    a_dep --> a_cmd["✏️ System32 cmd.exe<br/>only for .bat/.cmd Python launchers"]:::chg
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🆕 find each tool's full path first · ✏️ start dotnet and winget by full path, with no shell · 🆕 clear "winget was not found" message</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as Addon setup
  participant D as dependency-utils
  participant C as cmd.exe
  participant T as dotnet / winget
  U->>D: checkAndInstallDotnetSdk('10')
  D->>C: "dotnet --version" (by name)
  C->>T: first dotnet found (project folder, then PATH)
  D->>C: "dotnet" --list-sdks
  D-->>U: SDK missing? ask to install
  U->>D: y
  D->>C: winget install ... (shell: true)
  C-->>U: winget missing → "'winget' is not recognized"
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as Addon setup
  participant D as dependency-utils
  participant W as windows-tools
  participant T as dotnet / winget
  U->>D: checkAndInstallDotnetSdk('10')
  D->>W: 🆕 findDotnetCandidates() (PATH folders, not the project folder, then Program Files)
  D->>T: ✏️ each dotnet.exe --list-sdks, no shell, until one has SDK 10
  D-->>U: SDK missing? ask to install
  U->>D: y
  D->>W: 🆕 findWinget() (WindowsApps alias, then PATH)
  D->>T: ✏️ winget.exe install ... by full path, no shell
  D-->>U: 🆕 winget missing → "winget was not found. Install App Installer..."
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

When you create a C++ or C# addon with the npm package, winapp first checks that tools like .NET, Python, Visual Studio and winget are installed. Before this PR, it ran those tools by name through `cmd.exe`. On Windows, that also looks in the current folder, so a `dotnet.cmd` or `winget.bat` in the project folder would run instead of the real tool. Now a new helper finds each tool's full path, skipping the current folder, and starts it without a shell. When winget isn't installed, setup now says so in plain words instead of showing cmd's "not recognized" error.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: winapp --version; .NET 99 check in a folder with a planted dotnet.cmd, answering y: check passes falsely; Test-Path marker - True](https://github.com/microsoft/winappCli/blob/0407f5f996d4bdfaa715a913cd0417f8c185fc5c/pr-1637/7a3864d-52831554141/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/0407f5f996d4bdfaa715a913cd0417f8c185fc5c/pr-1637/7a3864d-52831554141/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 27 s)](https://github.com/microsoft/winappCli/blob/0407f5f996d4bdfaa715a913cd0417f8c185fc5c/pr-1637/7a3864d-52831554141/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same steps: dotnet.cmd ignored, install prompt, 'winget was not found' message, exit 1; Test-Path marker - False](https://github.com/microsoft/winappCli/blob/0407f5f996d4bdfaa715a913cd0417f8c185fc5c/pr-1637/7a3864d-52831554141/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/0407f5f996d4bdfaa715a913cd0417f8c185fc5c/pr-1637/7a3864d-52831554141/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 26 s)](https://github.com/microsoft/winappCli/blob/0407f5f996d4bdfaa715a913cd0417f8c185fc5c/pr-1637/7a3864d-52831554141/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same steps with the MSIX winapp alias on main](https://github.com/microsoft/winappCli/blob/0407f5f996d4bdfaa715a913cd0417f8c185fc5c/pr-1637/7a3864d-52831554141/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/0407f5f996d4bdfaa715a913cd0417f8c185fc5c/pr-1637/7a3864d-52831554141/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 32 s)](https://github.com/microsoft/winappCli/blob/0407f5f996d4bdfaa715a913cd0417f8c185fc5c/pr-1637/7a3864d-52831554141/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same steps with the MSIX winapp alias on this PR](https://github.com/microsoft/winappCli/blob/0407f5f996d4bdfaa715a913cd0417f8c185fc5c/pr-1637/7a3864d-52831554141/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/0407f5f996d4bdfaa715a913cd0417f8c185fc5c/pr-1637/7a3864d-52831554141/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 27 s)](https://github.com/microsoft/winappCli/blob/0407f5f996d4bdfaa715a913cd0417f8c185fc5c/pr-1637/7a3864d-52831554141/r1-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| A `dotnet.cmd` in the project folder no longer runs during the .NET check (main ran it and faked SDK 99) | ✅ | ✅ |
| winget missing: "winget was not found. Install App Installer…" instead of cmd's error, then exits 1 | ✅ | ✅ |
| Native CLI starts (`winapp --version`); unchanged by this PR | ✅ | ✅ |
| Python, Visual Studio (vswhere) and installed .NET 8 SDK still found with no prompt | ✅ | – |
| PR's tool lookups, run with Node as a standard user, find PowerShell, vswhere, cmd, dotnet with .NET 10, and python/python3/py, and start them without a shell | ✅ (npm code) | – |
| Runtime-only x86 `dotnet` first on PATH: .NET 10 check gives the same answer as `main` | ✅ (npm code) | – |
| Real winget install through the WindowsApps alias (runner has no winget) | – | – |

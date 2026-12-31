<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `538a17b` · re-checked the changes since `7a3864d` · AI-generated, maintainers decide</sub>

This PR makes the npm package's setup checks (.NET SDK, Visual Studio, Python, winget) start each program from its full installed path, without a shell. Before, they started programs by name, so a `dotnet.cmd` in the project folder could run in place of the real one. All CI checks pass, and there are no open findings. On `538a17b`, the .NET check was tested live: when the SDK is not in the `dotnet` the terminal will start, it now says which folder to move first on PATH.

<details><summary>Since the last review (`7a3864d` → `538a17b`)</summary>

The .NET check now tries the terminal's own `dotnet` first. If the SDK is only in another `dotnet`, it prints a warning that names both folders. When npm isn't next to `node.exe`, the `node-api-dotnet` install now runs npm from a full PATH location instead of a bare `npm`.

| Earlier finding | Status |
|---|---|
| The .NET check can pass on an SDK that the C# addon build won't use | ✅ fixed: the check still passes, but now warns that `npm run build-csAddon` will start a different `dotnet` and says which folder to move first ([`dependency-utils.ts:88`](https://github.com/microsoft/winappCli/blob/538a17b8109341b63dccf1cc96c78d2b6d7de572/src/winapp-npm/src/dependency-utils.ts#L88)); checked live |

![The PR's .NET check warns that the terminal's first dotnet has no SDK](https://github.com/microsoft/winappCli/blob/670d9eb0bec3f2fa5eca61a024755e5fd59eb8d5/pr-1637/538a17b-52892768158/r1-finding-1.png?raw=true)
</details>

#### Findings
None blocking ✅

#### What changed, for the user
<sub>From the review of `7a3864d` · This PR's main user-visible change (no shell, full tool paths) is unchanged; the new .NET PATH warning is shown in the Since-the-last-review block</sub>
![Addon setup no longer runs a dotnet.cmd from the project folder, and says plainly when winget is missing](https://github.com/microsoft/winappCli/blob/0407f5f996d4bdfaa715a913cd0417f8c185fc5c/pr-1637/7a3864d-52831554141/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: the .NET 99 check passes because the project folder's dotnet.cmd ran and created PLANTED-RAN.txt](https://github.com/microsoft/winappCli/blob/0407f5f996d4bdfaa715a913cd0417f8c185fc5c/pr-1637/7a3864d-52831554141/r1-before-term.png?raw=true)

**After · this PR**

![PR: the dotnet.cmd is ignored, setup offers the winget install, says winget was not found, and no marker file is created](https://github.com/microsoft/winappCli/blob/0407f5f996d4bdfaa715a913cd0417f8c185fc5c/pr-1637/7a3864d-52831554141/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>From the review of `7a3864d` · Same components; the new commits only change how the .NET check picks and reports a dotnet host</sub>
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
<sub>PR build only: `main` hasn't changed since the last review. A runtime-only `dotnet` comes first on PATH, then the PR's .NET 10 check runs, then `dotnet --version` shows what `npm run build-csAddon` would start</sub>

**After · this PR · portable exe**

[![After · this PR · portable exe: A runtime-only dotnet is put first on PATH. The PR's .NET 10 check passes and warns that the SDK is in C:\Program Files\dotnet but this terminal starts the other dotnet. dotnet --version then fails with 'No .NET SDKs were found'.](https://github.com/microsoft/winappCli/blob/670d9eb0bec3f2fa5eca61a024755e5fd59eb8d5/pr-1637/538a17b-52892768158/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/670d9eb0bec3f2fa5eca61a024755e5fd59eb8d5/pr-1637/538a17b-52892768158/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 27 s)](https://github.com/microsoft/winappCli/blob/670d9eb0bec3f2fa5eca61a024755e5fd59eb8d5/pr-1637/538a17b-52892768158/r1-after.mp4?raw=true)</sub>

<details><summary>Earlier: Before → after · recorded live · `7a3864d` (full review)</summary>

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
</details>

#### Tested live (things CI doesn't check)
<sub>The CI builds don't include the npm package, so the PR's check code ran as-is with node 22, as a standard user. The `⚠️` shows as garbled characters in the recording because of how the test terminal captures error output.</sub>

| | Portable exe | MSIX install |
|---|---|---|
| Runtime-only `dotnet` first on PATH, SDK 10 in Program Files: the check passes and warns which folder to move first (that terminal's `dotnet` finds no SDK) | ✅ | – |
| No `dotnet` on the terminal's PATH: the check passes and says to add `C:\Program Files\dotnet` to PATH | ✅ | – |
| Normal PATH: the check passes with no warning | ✅ | – |

<details><summary>Earlier: Tested live (things CI doesn't check) · `7a3864d` (full review)</summary>

| | Portable exe | MSIX install |
|---|---|---|
| A `dotnet.cmd` in the project folder no longer runs during the .NET check (main ran it and faked SDK 99) | ✅ | ✅ |
| winget missing: "winget was not found. Install App Installer…" instead of cmd's error, then exits 1 | ✅ | ✅ |
| Native CLI starts (`winapp --version`); unchanged by this PR | ✅ | ✅ |
| Python, Visual Studio (vswhere) and installed .NET 8 SDK still found with no prompt | ✅ | – |
| PR's tool lookups, run with Node as a standard user, find PowerShell, vswhere, cmd, dotnet with .NET 10, and python/python3/py, and start them without a shell | ✅ (npm code) | – |
| Runtime-only x86 `dotnet` first on PATH: .NET 10 check gives the same answer as `main` | ✅ (npm code) | – |
| Real winget install through the WindowsApps alias (runner has no winget) | – | – |
</details>

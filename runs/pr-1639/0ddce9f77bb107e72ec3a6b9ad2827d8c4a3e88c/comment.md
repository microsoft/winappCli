<!-- winapp-reviewer v1 -->
### 🤖 AI review · ⚠️ 1 blocking finding
**Next →** @nmetulev fix 1 finding (start `dotnet` by a full path, or merge after #1622). Maintainers: nothing yet.

<sub>Reviewed `0ddce9f` · re-checked the changes since `cbf7a04` · AI-generated, maintainers decide</sub>

This PR makes `winapp find-api`, `new`, `devtools get-source` and `devtools comments add` find restored packages in any project layout (for example `UseArtifactsOutput`), by asking MSBuild where `project.assets.json` is. One finding still blocks it. To ask MSBuild, `find-api` starts `dotnet` by its bare name, so a `dotnet.exe` in the folder you run it from gets run. This was reproduced live again on `0ddce9f`. The default `obj` layout still works.

<details><summary>Since the last review (`cbf7a04` → `0ddce9f`)</summary>

The new commit starts the MSBuild lookup from the Windows system folder. That way a repo's `global.json` can't pick an SDK that ships inside the repo. A project restored into `obj\x64` (with `-p:Platform=x64`) is now still found. The commit also adds tests for both.

| Earlier finding | Status |
|---|---|
| `find-api` runs a `dotnet.exe` that sits in the project folder | still open: the start folder of the `dotnet` process doesn't affect where Windows looks for `dotnet.exe`, and the planted exe still ran on `0ddce9f` ([`DotNetService.cs:527`](https://github.com/microsoft/winappCli/blob/0ddce9f77bb107e72ec3a6b9ad2827d8c4a3e88c/src/winapp-CLI/WinApp.Cli/Services/DotNetService.cs#L527)) |
| Each warm `find-api` query runs one `dotnet msbuild` evaluation per project | still open (minor): this commit doesn't change it ([`ApiMetadataService.cs:403`](https://github.com/microsoft/winappCli/blob/0ddce9f77bb107e72ec3a6b9ad2827d8c4a3e88c/src/winapp-CLI/WinApp.Cli/Services/ApiSearch/ApiMetadataService.cs#L403)) |
</details>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

**🟠 Blocking** · `winapp find-api` now runs a `dotnet.exe` that sits in the project folder · [`DotNetService.cs:527`](https://github.com/microsoft/winappCli/blob/0ddce9f77bb107e72ec3a6b9ad2827d8c4a3e88c/src/winapp-CLI/WinApp.Cli/Services/DotNetService.cs#L527) <!-- finding F1 -->
<details><summary>Show me · why it matters · smallest fix</summary>

![On the PR build at 0ddce9f, a read-only find-api call ran the test dotnet.exe in the project folder](https://github.com/microsoft/winappCli/blob/366e9a229c502785431ae766ea3a2d70abd93bf7/pr-1639/0ddce9f-52856750193/r1-finding-1.png?raw=true)

To find the restore file, `find-api` starts `dotnet msbuild … --getProperty` by the bare name `dotnet` ([`ProjectAssetsLocator.cs:52`](https://github.com/microsoft/winappCli/blob/0ddce9f77bb107e72ec3a6b9ad2827d8c4a3e88c/src/winapp-CLI/WinApp.Cli/Services/ProjectAssetsLocator.cs#L52) → [`DotNetService.cs:527`](https://github.com/microsoft/winappCli/blob/0ddce9f77bb107e72ec3a6b9ad2827d8c4a3e88c/src/winapp-CLI/WinApp.Cli/Services/DotNetService.cs#L527)). Windows looks for `dotnet.exe` in winapp's own current folder before `PATH`. Since `0ddce9f`, the `dotnet` process starts in the system folder, but that is the folder it runs in, not where Windows looks for it. On `main`, `find-api` only reads files and starts no process.

```console
> # project folder with App.csproj + a test dotnet.exe that writes %TEMP%\rv-marker.txt
> winapp find-api check-property InfoBar Severity
> Test-Path $env:TEMP\rv-marker.txt
main:            False
this PR 0ddce9f: True   (it ran: msbuild ...\App.csproj -noAutoResponse --getProperty:ProjectAssetsFile ...)
```

**Why it matters:** if a repo author commits a `dotnet.exe`, it runs as the user whenever anyone does a read-only API lookup in the clone. That is often an AI agent following the `winapp-find-api` skill. `devtools get-source` and `devtools comments add` reach the same call.

**Smallest fix:** start `dotnet` by a full path that never comes from the current folder. The PR body already plans to merge after #1622, which does that. Merge #1622 first, or include its fix here. Don't skip evaluation when `obj` already has a file: that brings back the stale-`obj` bug this PR fixes.
</details>

- [ ] 👍 useful <!-- wr-rate 1 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
- [ ] 😕 unsure <!-- wr-rate 1 unsure -->


<details><summary>⚪ 1 minor finding</summary>

- Optional: each `find-api` call is a new process, so every warm query runs one `dotnet msbuild` evaluation per project before checking the index. Measured live on `cbf7a04`: 0.30 s → 0.53 s (one default-layout project) and 0.70 s → 1.05 s (`samples\winui-app`). The PR body discloses this cost, so a follow-up is fine. For example, cache the evaluated path in the index and evaluate again when the project or its `Directory.Build.*` files change. · [`ApiMetadataService.cs:403`](https://github.com/microsoft/winappCli/blob/0ddce9f77bb107e72ec3a6b9ad2827d8c4a3e88c/src/winapp-CLI/WinApp.Cli/Services/ApiSearch/ApiMetadataService.cs#L403) <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
</details>

#### What changed, for the user
<sub>From the review of `cbf7a04` · This PR's later commits didn't change what users see in the UseArtifactsOutput flow</sub>
![In a restored UseArtifactsOutput project, main asks to restore, and this PR finds InfoBar.Severity](https://github.com/microsoft/winappCli/blob/b0cc794acdf58908d1b1bda88c9990362e3b5fe1/pr-1639/cbf7a04-52831558700/r2-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: No indexed API metadata was found for this project](https://github.com/microsoft/winappCli/blob/b0cc794acdf58908d1b1bda88c9990362e3b5fe1/pr-1639/cbf7a04-52831558700/r2-before-term.png?raw=true)

**After · this PR**

![PR: Microsoft.UI.Xaml.Controls.InfoBar.Severity found](https://github.com/microsoft/winappCli/blob/b0cc794acdf58908d1b1bda88c9990362e3b5fe1/pr-1639/cbf7a04-52831558700/r2-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>From the review of `cbf7a04` · Same components and flow; the later commits only change the lookup's start folder and the default-obj fallback</sub>
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmds["find-api · new ·<br/>devtools get-source · comments add"] --> b_res["NuGetResolver / path helpers"]
    b_res --> b_obj["project\obj\project.assets.json"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmds["✏️ find-api · new ·<br/>devtools get-source · comments add<br/>pass the locator"] --> a_loc["🆕 ProjectAssetsLocator<br/>cached per process"]
    a_loc --> a_dotnet["🆕 dotnet msbuild --getProperty<br/>(30 s limit)"]
    a_cmds --> a_res["✏️ NuGetResolver<br/>evaluated path wins"]
    a_res --> a_file["✏️ project.assets.json<br/>wherever MSBuild says"]
    a_res -. "evaluation unknown" .-> a_obj["project\obj\project.assets.json"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
  class a_loc,a_dotnet new
  class a_cmds,a_res,a_file chg
```

<details><summary><b>How it flows</b> · 🆕 find-api asks <code>dotnet msbuild</code> where the restore file is · ✏️ reads that path instead of only <code>obj</code></summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant W as winapp find-api
  participant F as project folder
  U->>W: winapp find-api check-property InfoBar Severity
  W->>F: read obj\project.assets.json
  F-->>W: missing (UseArtifactsOutput moved it)
  W-->>U: "No indexed API metadata... restore first"
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant W as winapp find-api
  participant D as dotnet msbuild
  participant F as project folder
  U->>W: winapp find-api check-property InfoBar Severity
  W->>D: 🆕 --getProperty:ProjectAssetsFile (each project, each run)
  D-->>W: 🆕 artifacts\obj\artapp\project.assets.json
  W->>F: ✏️ read the evaluated path (obj only if evaluation fails)
  F-->>W: restored packages
  W-->>U: InfoBar.Severity found
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

When you restore a .NET project, NuGet writes a file (`project.assets.json`) listing the packages it uses. winapp only looked for it in the project's `obj` folder. Some projects move build output elsewhere (for example `UseArtifactsOutput`), so `find-api` said "restore first" even after a restore, and three other commands had the same problem. Now winapp asks MSBuild where the file is, so it works in any layout. The catch is that asking MSBuild means starting `dotnet`, and today that can pick up a `dotnet.exe` sitting in the repo you're in. That needs fixing before this ships.
</details>

#### Before → after · recorded live
<sub>Re-check on this PR at `0ddce9f`, portable exe: the blocking finding's steps (`main` unchanged; its recording is below)</sub>

**After · this PR · portable exe**

[![After · this PR · portable exe: PR build at 0ddce9f: in a folder with App.csproj and a test dotnet.exe, run winapp find-api check-property InfoBar Severity, then Test-Path on the marker - True and the marker shows the planted exe got winapp's msbuild arguments](https://github.com/microsoft/winappCli/blob/366e9a229c502785431ae766ea3a2d70abd93bf7/pr-1639/0ddce9f-52856750193/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/366e9a229c502785431ae766ea3a2d70abd93bf7/pr-1639/0ddce9f-52856750193/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 21 s)](https://github.com/microsoft/winappCli/blob/366e9a229c502785431ae766ea3a2d70abd93bf7/pr-1639/0ddce9f-52856750193/r1-after.mp4?raw=true)</sub>

<details><summary>Earlier: Before → after · recorded live · `cbf7a04` (full review)</summary>

<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: winapp find-api check-property InfoBar Severity in a restored UseArtifactsOutput project: main says no indexed API metadata, restore first](https://github.com/microsoft/winappCli/blob/b0cc794acdf58908d1b1bda88c9990362e3b5fe1/pr-1639/cbf7a04-52831558700/r2-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/b0cc794acdf58908d1b1bda88c9990362e3b5fe1/pr-1639/cbf7a04-52831558700/r2-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 24 s)](https://github.com/microsoft/winappCli/blob/b0cc794acdf58908d1b1bda88c9990362e3b5fe1/pr-1639/cbf7a04-52831558700/r2-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same command on the PR: finds Microsoft.UI.Xaml.Controls.InfoBar.Severity](https://github.com/microsoft/winappCli/blob/b0cc794acdf58908d1b1bda88c9990362e3b5fe1/pr-1639/cbf7a04-52831558700/r2-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/b0cc794acdf58908d1b1bda88c9990362e3b5fe1/pr-1639/cbf7a04-52831558700/r2-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 30 s)](https://github.com/microsoft/winappCli/blob/b0cc794acdf58908d1b1bda88c9990362e3b5fe1/pr-1639/cbf7a04-52831558700/r2-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same command through the main MSIX winapp alias: restore-first error](https://github.com/microsoft/winappCli/blob/b0cc794acdf58908d1b1bda88c9990362e3b5fe1/pr-1639/cbf7a04-52831558700/r2-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/b0cc794acdf58908d1b1bda88c9990362e3b5fe1/pr-1639/cbf7a04-52831558700/r2-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 30 s)](https://github.com/microsoft/winappCli/blob/b0cc794acdf58908d1b1bda88c9990362e3b5fe1/pr-1639/cbf7a04-52831558700/r2-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same command through the PR MSIX winapp alias: finds InfoBar.Severity](https://github.com/microsoft/winappCli/blob/b0cc794acdf58908d1b1bda88c9990362e3b5fe1/pr-1639/cbf7a04-52831558700/r2-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/b0cc794acdf58908d1b1bda88c9990362e3b5fe1/pr-1639/cbf7a04-52831558700/r2-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 30 s)](https://github.com/microsoft/winappCli/blob/b0cc794acdf58908d1b1bda88c9990362e3b5fe1/pr-1639/cbf7a04-52831558700/r2-after-msix.mp4?raw=true)</sub>

</details>
</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `find-api` does not run a `dotnet.exe` placed in the project folder (on `0ddce9f`) | ❌ | – |
| `find-api` still answers in the default `obj` layout (`samples\winui-app`, on `0ddce9f`) | ✅ | – |

<details><summary>Earlier: Tested live (things CI doesn't check) · `cbf7a04` (full review)</summary>

| | Portable exe | MSIX install |
|---|---|---|
| `find-api` answers in a restored `UseArtifactsOutput` project (main asks to restore) | ✅ | ✅ |
| `find-api` gives the same answer in the default `obj` layout (warm query 0.30 s → 0.53 s and 0.70 s → 1.05 s) | ✅ | – |
| `find-api` doesn't run a `dotnet.exe` in the project folder | ❌ | ❌ |
</details>

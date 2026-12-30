<!-- winapp-reviewer v1 -->
### 🤖 AI review · ⚠️ 1 blocking finding
**Next →** @nmetulev fix 1 finding (stop `find-api` from starting a `dotnet.exe` in the current folder, e.g. land #1622 first). Maintainers: nothing yet.

<sub>Reviewed `cbf7a04` · tested with CI run 52826177603 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

**🟠 Blocking** · `winapp find-api` now runs a `dotnet.exe` that sits in the project folder · [`ProjectAssetsLocator.cs:51`](https://github.com/microsoft/winappCli/blob/cbf7a040d6f2ab2f7203567b29ae98cda18df3fc/src/winapp-CLI/WinApp.Cli/Services/ProjectAssetsLocator.cs#L51) <!-- finding F1 -->
<details><summary>Show me · why it matters · smallest fix</summary>

![A project folder with a harmless dotnet.exe: after find-api the marker file exists on this PR, not on main](https://github.com/microsoft/winappCli/blob/b0cc794acdf58908d1b1bda88c9990362e3b5fe1/pr-1639/cbf7a04-52831558700/r2-finding-1.png?raw=true)

To find the restore file, `find-api` now starts `dotnet msbuild … --getProperty` by the bare name `dotnet` ([`DotNetService.cs:527`](https://github.com/microsoft/winappCli/blob/cbf7a040d6f2ab2f7203567b29ae98cda18df3fc/src/winapp-CLI/WinApp.Cli/Services/DotNetService.cs#L527)). Windows looks in the current folder before `PATH`, so a `dotnet.exe` at a repo's root runs. On `main`, `find-api` only reads files and starts no process.

```console
> # restored project folder + a test dotnet.exe that writes %TEMP%\rv-marker.txt
> winapp find-api check-property InfoBar Severity
> Test-Path $env:TEMP\rv-marker.txt
main:     False
this PR:  True   (it ran: msbuild ...\artapp.csproj -noAutoResponse --getProperty:ProjectAssetsFile ...)
```

Same on the MSIX install and in the default `obj` layout. A second check (a copy of `cmd.exe` planted as `dotnet.exe`) showed the planted file running, then the query waiting out the 30 s timeout.

**Why it matters:** a repo author who commits a `dotnet.exe` gets it run as the user when anyone, often an AI agent following the `winapp-find-api` skill, runs a read-only API lookup in the clone. `devtools get-source` and `devtools comments add` reach the same call. The new docs line asks the reader to decide trust in advance. It describes the risk as MSBuild evaluation, not as running a program from the repo.

**Smallest fix:** start `dotnet` by a full path that never comes from the current folder before this ships. The PR body already plans to merge after #1622, which does that. Merge that first, or include it here. Don't skip evaluation when `obj` already has a file: that brings back the stale-`obj` bug this PR fixes.
</details>

- [ ] 👍 useful <!-- wr-rate 1 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
- [ ] 😕 unsure <!-- wr-rate 1 unsure -->


<details><summary>⚪ 1 minor finding</summary>

- Optional: each `find-api` call is a new process, so every warm query runs one `dotnet msbuild` evaluation per project before checking the index. Measured live: 0.30 s → 0.53 s (one default-layout project) and 0.70 s → 1.05 s (`samples\winui-app`). The PR body discloses this cost, so a follow-up is fine (e.g. cache the evaluated path in the index, re-evaluate when the project or `Directory.Build.*` files change). · [`ApiMetadataService.cs:403`](https://github.com/microsoft/winappCli/blob/cbf7a040d6f2ab2f7203567b29ae98cda18df3fc/src/winapp-CLI/WinApp.Cli/Services/ApiSearch/ApiMetadataService.cs#L403) <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
</details>

#### What changed, for the user
![In a restored UseArtifactsOutput project, main asks to restore, and this PR finds InfoBar.Severity](https://github.com/microsoft/winappCli/blob/b0cc794acdf58908d1b1bda88c9990362e3b5fe1/pr-1639/cbf7a04-52831558700/r2-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: No indexed API metadata was found for this project](https://github.com/microsoft/winappCli/blob/b0cc794acdf58908d1b1bda88c9990362e3b5fe1/pr-1639/cbf7a04-52831558700/r2-before-term.png?raw=true)

**After · this PR**

![PR: Microsoft.UI.Xaml.Controls.InfoBar.Severity found](https://github.com/microsoft/winappCli/blob/b0cc794acdf58908d1b1bda88c9990362e3b5fe1/pr-1639/cbf7a04-52831558700/r2-after-term.png?raw=true)
</details>

#### What changed in the code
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

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `find-api` answers in a restored `UseArtifactsOutput` project (main asks to restore) | ✅ | ✅ |
| `find-api` gives the same answer in the default `obj` layout (warm query 0.30 s → 0.53 s and 0.70 s → 1.05 s) | ✅ | – |
| `find-api` doesn't run a `dotnet.exe` in the project folder | ❌ | ❌ |

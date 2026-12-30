<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `82b8608` · re-checked the changes since `03697db` · AI-generated, maintainers decide</sub>

This PR makes `winapp package <folder>` (and bundles and `winapp run <folder>`) take the Windows App Runtime version from the app being packaged, so the package lists the right runtime wherever you run the command, and prints a warning when it can't tell. Nothing blocks: the one item that needed a human check (a project next to `--manifest` getting restored) is fixed and was re-tested live on `82b8608` with the portable exe; four minor follow-ups remain.

<details><summary>Since the last review (`03697db` → `82b8608`)</summary>

One commit. A project next to `--manifest` that isn't the current folder is now only read (`obj\project.assets.json`), never run with `dotnet`. A `.deps.json` whose top level isn't an object is skipped. The assets reader ignores entries that aren't a valid package id and version.

| Earlier finding | Status |
|---|---|
| A project next to `--manifest` gets restored, which runs its build steps | ✅ fixed: only its restore output is read; live, its build step no longer runs ([`MsixService.Runtime.cs:674`](https://github.com/microsoft/winappCli/blob/82b86089b3f5b2b2a89227d9d53dafa263075930/src/winapp-CLI/WinApp.Cli/Services/MsixService.Runtime.cs#L674))<br>![The project's build step doesn't run and the restored project still sets the runtime](https://github.com/microsoft/winappCli/blob/27b9a65f2f065456602922972b9bf456b8a97a79/pr-1646/82b8608-52862607274/r1-finding-1.png?raw=true) |
| A `*.deps.json` whose top level isn't an object makes packaging fail | ✅ fixed: such files are skipped; live, packaging succeeds ([`RuntimeRequirementDiscovery.cs:342`](https://github.com/microsoft/winappCli/blob/82b86089b3f5b2b2a89227d9d53dafa263075930/src/winapp-CLI/WinApp.Cli/ExecutionTargets/Orchestration/RuntimeRequirementDiscovery.cs#L342))<br>![Packaging succeeds with a [] .deps.json in the folder](media/r1-finding-2.png) |
| Two apps in one folder: the highest SDK version wins | still open: code unchanged ([`RuntimeRequirementDiscovery.cs:331`](https://github.com/microsoft/winappCli/blob/82b86089b3f5b2b2a89227d9d53dafa263075930/src/winapp-CLI/WinApp.Cli/ExecutionTargets/Orchestration/RuntimeRequirementDiscovery.cs#L331)) |
| A matching SDK version reuses the project's runtime version | still open: code unchanged ([`MsixService.Runtime.cs:711`](https://github.com/microsoft/winappCli/blob/82b86089b3f5b2b2a89227d9d53dafa263075930/src/winapp-CLI/WinApp.Cli/Services/MsixService.Runtime.cs#L711)) |
| A bundle takes one runtime from the first architecture folder | still open: code unchanged ([`MsixService.Bundle.cs:69`](https://github.com/microsoft/winappCli/blob/82b86089b3f5b2b2a89227d9d53dafa263075930/src/winapp-CLI/WinApp.Cli/Services/MsixService.Bundle.cs#L69)) |
| The missing-runtime warning's advice doesn't help | still open: text unchanged ([`MsixService.Runtime.cs:766`](https://github.com/microsoft/winappCli/blob/82b86089b3f5b2b2a89227d9d53dafa263075930/src/winapp-CLI/WinApp.Cli/Services/MsixService.Runtime.cs#L766)) |
</details>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 4 minor findings</summary>

- Two apps in one folder: the highest SDK version wins. `DemoApp.deps.json` 2.7.2 + `Helper.deps.json` 2.9.0 → no runtime dependency and a warning naming 2.9.0 (reproduced live on `03697db`). Fix: prefer `<Executable name>.deps.json`. [`RuntimeRequirementDiscovery.cs:331`](https://github.com/microsoft/winappCli/blob/82b86089b3f5b2b2a89227d9d53dafa263075930/src/winapp-CLI/WinApp.Cli/ExecutionTargets/Orchestration/RuntimeRequirementDiscovery.cs#L331) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F3 -->
  - [ ] 👍 useful <!-- wr-rate 3 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 3 down -->
  - [ ] 😕 unsure <!-- wr-rate 3 unsure -->
- When the project's Windows App SDK version matches the app's, winapp reuses the project's (or `winapp.yaml`'s) runtime and ignores the runtime version the app itself records. Fix: reuse it only when the runtime versions also match. [`MsixService.Runtime.cs:711`](https://github.com/microsoft/winappCli/blob/82b86089b3f5b2b2a89227d9d53dafa263075930/src/winapp-CLI/WinApp.Cli/Services/MsixService.Runtime.cs#L711) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F4 -->
  - [ ] 👍 useful <!-- wr-rate 4 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 4 down -->
  - [ ] 😕 unsure <!-- wr-rate 4 unsure -->
- A bundle takes one runtime from the first architecture folder that has version info, so slices built with different SDK versions (e.g. x64 on 1.7, arm64 on 1.8) share it and the cross-slice check can't catch the mismatch (`main` also used one list for all slices). Follow-up: resolve per slice. [`MsixService.Bundle.cs:69`](https://github.com/microsoft/winappCli/blob/82b86089b3f5b2b2a89227d9d53dafa263075930/src/winapp-CLI/WinApp.Cli/Services/MsixService.Bundle.cs#L69) <!-- finding F5 -->
  - [ ] 👍 useful <!-- wr-rate 5 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 5 down -->
  - [ ] 😕 unsure <!-- wr-rate 5 unsure -->
- The "couldn't look up its Windows App Runtime" warning says "Connect to the internet and restore the project", but winapp only checks the local NuGet cache and never downloads the runtime. Reproduced live on `03697db`: with the runtime removed from the cache and the machine online, rerunning gives the same warning. Fix: reword to "the runtime for Windows App SDK &lt;version> isn't in the NuGet cache; restore a project that uses that version, or add the PackageDependency". [`MsixService.Runtime.cs:766`](https://github.com/microsoft/winappCli/blob/82b86089b3f5b2b2a89227d9d53dafa263075930/src/winapp-CLI/WinApp.Cli/Services/MsixService.Runtime.cs#L766) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F6 -->
  - [ ] 👍 useful <!-- wr-rate 6 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 6 down -->
  - [ ] 😕 unsure <!-- wr-rate 6 unsure -->
</details>

#### What changed, for the user
<sub>From the review of `03697db` · This push didn't change what users see in the main flow; it only stops running a project next to the manifest.</sub>
![winapp package &lt;folder> now lists the app's Windows App Runtime, or warns when it can't tell](https://github.com/microsoft/winappCli/blob/1ab544f58cf48aa26c457d94b549586813744be7/pr-1646/03697db-52842773890/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: both packages list no runtime, with no message](https://github.com/microsoft/winappCli/blob/1ab544f58cf48aa26c457d94b549586813744be7/pr-1646/03697db-52842773890/r1-before-term.png?raw=true)

**After · this PR**

![PR: app.msix lists Microsoft.WindowsAppRuntime.2 2.7.2.0; the Native AOT build prints a warning](https://github.com/microsoft/winappCli/blob/1ab544f58cf48aa26c457d94b549586813744be7/pr-1646/03697db-52842773890/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["winapp package &lt;folder&gt;"] --> b_msix["MsixService"]
    b_msix --> b_cwd["Project in current folder<br/>(dotnet list package)"]
    b_cwd --> b_cache["Runtime lookup<br/>(NuGet cache)"]
    b_cache --> b_man["Package manifest<br/>PackageDependency"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["winapp package &lt;folder&gt;"] --> a_msix["✏️ MsixService<br/>picks the version source"]:::chg
    a_msix --> a_deps["🆕 App's .deps.json<br/>(Windows App SDK version)"]:::new
    a_msix --> a_assets["🆕 Project next to --manifest<br/>obj\project.assets.json, read only"]:::new
    a_msix --> a_cwd["Project in current folder<br/>(dotnet list package)"]
    a_deps --> a_cache["Runtime lookup<br/>(NuGet cache)"]
    a_assets --> a_cache
    a_cwd --> a_cache
    a_cache --> a_man["✏️ Package manifest<br/>PackageDependency from the app"]:::chg
    a_msix --> a_warn["🆕 Warning when the version is unknown"]:::new
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🆕 reads the app's .deps.json · 🆕 reads the restore output of the project next to the manifest, never runs it · ✏️ the package lists the app's runtime · 🆕 warns when it can't tell</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant W as winapp package
  participant P as Project in current folder
  participant N as NuGet cache
  U->>W: winapp package dist --manifest app\Package.appxmanifest
  W->>P: dotnet list package (if a project is here)
  P-->>W: Windows App SDK version, or nothing
  W->>N: find the runtime for that version
  N-->>W: Microsoft.WindowsAppRuntime.x
  W-->>U: .msix (no runtime if no project here, no message)
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant W as winapp package
  participant A as App folder
  participant M as Project next to manifest
  participant P as Project in current folder
  participant N as NuGet cache
  U->>W: winapp package dist --manifest app\Package.appxmanifest
  W->>A: 🆕 read *.deps.json for the Windows App SDK version
  W->>M: 🆕 read obj\project.assets.json (never runs dotnet)
  W->>P: dotnet list package (only when no project is next to the manifest, or it is this folder)
  W->>N: ✏️ find the runtime for the app's version
  N-->>W: Microsoft.WindowsAppRuntime.x
  W-->>U: ✏️ .msix with the app's runtime, 🆕 or a warning if the version is unknown
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

An app built with the Windows App SDK only starts if its package names the matching Windows App Runtime (a shared Windows component the app loads). Before, winapp guessed that version from whatever project sat in the folder you ran the command from, so running it from the repo root left the runtime out and running it from another project could pick the wrong one. Now winapp reads the version the app itself was built with, from its `.deps.json`. If the app doesn't record it, winapp reads what the project next to the manifest was last restored with, without running that project, and then falls back to the current folder's project as before. If it still can't tell, it builds the package and prints a warning.
</details>

#### Before → after · recorded live
<sub>Re-check of the fixed findings on this PR's portable exe (`main` unchanged; the full review's before/after recording is below)</sub>

**After · this PR · portable exe**

[![After · this PR · portable exe: F1: package archive\dist with --manifest beside Archive.csproj (whose build step writes marker.txt) - marker False; then package an app beside a restored Windows App SDK 1.8 project - PackageDependency Microsoft.WindowsAppRuntime.1.8](https://github.com/microsoft/winappCli/blob/27b9a65f2f065456602922972b9bf456b8a97a79/pr-1646/82b8608-52862607274/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/27b9a65f2f065456602922972b9bf456b8a97a79/pr-1646/82b8608-52862607274/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 12 s)](https://github.com/microsoft/winappCli/blob/27b9a65f2f065456602922972b9bf456b8a97a79/pr-1646/82b8608-52862607274/r1-after.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: F2: Other.deps.json contains  - winapp package succeeds and lists Microsoft.WindowsAppRuntime.1.8 from App.deps.json](https://github.com/microsoft/winappCli/blob/27b9a65f2f065456602922972b9bf456b8a97a79/pr-1646/82b8608-52862607274/r1-after-2.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/27b9a65f2f065456602922972b9bf456b8a97a79/pr-1646/82b8608-52862607274/r1-after-2.mp4?raw=true)
<sub>▶ [Full recording (MP4, 28 s)](https://github.com/microsoft/winappCli/blob/27b9a65f2f065456602922972b9bf456b8a97a79/pr-1646/82b8608-52862607274/r1-after-2.mp4?raw=true)</sub>

<details><summary>Earlier: Before → after · recorded live · `03697db` (full review)</summary>

<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: winapp package on a normal publish folder and a Native AOT folder, then list each package's runtime dependency: both 'none', no warning (the first ~10 s are blank while the console opens)](https://github.com/microsoft/winappCli/blob/1ab544f58cf48aa26c457d94b549586813744be7/pr-1646/03697db-52842773890/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/1ab544f58cf48aa26c457d94b549586813744be7/pr-1646/03697db-52842773890/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 38 s)](https://github.com/microsoft/winappCli/blob/1ab544f58cf48aa26c457d94b549586813744be7/pr-1646/03697db-52842773890/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same steps: app.msix lists Microsoft.WindowsAppRuntime.2 2.7.2.0; the Native AOT build prints the 'couldn't tell which version' warning](https://github.com/microsoft/winappCli/blob/1ab544f58cf48aa26c457d94b549586813744be7/pr-1646/03697db-52842773890/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/1ab544f58cf48aa26c457d94b549586813744be7/pr-1646/03697db-52842773890/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 36 s)](https://github.com/microsoft/winappCli/blob/1ab544f58cf48aa26c457d94b549586813744be7/pr-1646/03697db-52842773890/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same steps through the MSIX winapp alias on main: both 'none', no warning](https://github.com/microsoft/winappCli/blob/1ab544f58cf48aa26c457d94b549586813744be7/pr-1646/03697db-52842773890/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/1ab544f58cf48aa26c457d94b549586813744be7/pr-1646/03697db-52842773890/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 37 s)](https://github.com/microsoft/winappCli/blob/1ab544f58cf48aa26c457d94b549586813744be7/pr-1646/03697db-52842773890/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same steps through the MSIX winapp alias on the PR: runtime 2.7.2.0 listed; warning for the Native AOT build](https://github.com/microsoft/winappCli/blob/1ab544f58cf48aa26c457d94b549586813744be7/pr-1646/03697db-52842773890/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/1ab544f58cf48aa26c457d94b549586813744be7/pr-1646/03697db-52842773890/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 36 s)](https://github.com/microsoft/winappCli/blob/1ab544f58cf48aa26c457d94b549586813744be7/pr-1646/03697db-52842773890/r1-after-msix.mp4?raw=true)</sub>

</details>
</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| A project next to `--manifest` isn't run while packaging (`marker.txt` stays absent; previous commit: created) | ✅ | – |
| A restored Windows App SDK 1.8 project next to `--manifest` still sets the runtime when the app has no `.deps.json` | ✅ | – |
| A `.deps.json` containing `[]` doesn't stop packaging; the runtime still comes from the app | ✅ | – |

<details><summary>Earlier: Tested live (things CI doesn't check) · `03697db` (full review)</summary>

| | Portable exe | MSIX install |
|---|---|---|
| Packaging a normal publish folder lists the app's runtime (main: none → PR: 2.7.2.0) | ✅ | ✅ |
| Windows App SDK 1.8 app folder with `.deps.json`, packaged from a folder with no project, lists `Microsoft.WindowsAppRuntime.1.8` (main: none) | ✅ | ✅ |
| Native AOT / no-`.deps.json` folder prints a warning with next steps and still packages (main: silent) | ✅ | ✅ |
| Packaging from the project folder still lists the runtime | ✅ | – |
| A `.deps.json` that isn't a JSON object doesn't stop packaging | ❌ | – |
| Two `.deps.json` with different SDK versions use the main app's version | ❌ | – |
| A project next to `--manifest` isn't restored (no build code runs) | ❌ | – |
| Runtime missing from the NuGet cache while online: the warning's "connect to the internet" advice helps | ❌ | – |
</details>

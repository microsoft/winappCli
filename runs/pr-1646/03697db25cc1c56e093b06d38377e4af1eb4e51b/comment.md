<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer checks the 1 🟡 item below, then can approve.

<sub>Reviewed `03697db` · tested with CI run 52828637330 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

**🟡 Needs a human check** · A project next to `--manifest` now gets restored, which runs its build steps · [`MsixService.Runtime.cs:676`](https://github.com/microsoft/winappCli/blob/03697db25cc1c56e093b06d38377e4af1eb4e51b/src/winapp-CLI/WinApp.Cli/Services/MsixService.Runtime.cs#L676) <!-- finding F1 -->
<details><summary>Show me · why it matters · smallest fix</summary>

When the manifest's folder also holds a `.csproj`, winapp now runs `dotnet list package` on it. That command can restore the project, and restore runs the project's MSBuild targets. Reproduced live with a project whose target writes `marker.txt` before restore:

```console
> dir archive
dist\  Archive.csproj  Package.appxmanifest
> winapp package archive\dist --manifest archive\Package.appxmanifest --no-sign
✅ MSIX package creation completed.
> Test-Path archive\marker.txt
True      # main: False
```

**Why it matters:** packaging a folder you got from someone else can run that person's build code.

**Smallest fix:** pass `noRestore: true` when listing the manifest's project (it then reads the existing `obj\project.assets.json`), or keep it as is.

**Why it isn't marked blocking:** whoever gives you that folder usually also gives you the app you are packaging and will run. `main` already runs the same command on the project in the current folder. And without this step, the PR's own test shows a wrong 1.7 runtime. A maintainer should decide whether restoring here is acceptable.
</details>

- [ ] 👍 useful <!-- wr-rate 1 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
- [ ] 😕 unsure <!-- wr-rate 1 unsure -->


<details><summary>⚪ 5 minor findings</summary>

- A `*.deps.json` whose top level isn't an object (for example `[]`) makes `winapp package` fail with "requires an element of type 'Object'" (reproduced live; `main` succeeds). Fix: skip the file when `RootElement.ValueKind != Object`. [`RuntimeRequirementDiscovery.cs:342`](https://github.com/microsoft/winappCli/blob/03697db25cc1c56e093b06d38377e4af1eb4e51b/src/winapp-CLI/WinApp.Cli/ExecutionTargets/Orchestration/RuntimeRequirementDiscovery.cs#L342) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
- Two apps in one folder: the highest SDK version wins. `DemoApp.deps.json` 2.7.2 + `Helper.deps.json` 2.9.0 → no runtime dependency and a warning naming 2.9.0 (reproduced live). Fix: prefer `<Executable name>.deps.json`. [`RuntimeRequirementDiscovery.cs:331`](https://github.com/microsoft/winappCli/blob/03697db25cc1c56e093b06d38377e4af1eb4e51b/src/winapp-CLI/WinApp.Cli/ExecutionTargets/Orchestration/RuntimeRequirementDiscovery.cs#L331) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F3 -->
  - [ ] 👍 useful <!-- wr-rate 3 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 3 down -->
  - [ ] 😕 unsure <!-- wr-rate 3 unsure -->
- When the project's Windows App SDK version matches the app's, winapp reuses the project's (or `winapp.yaml`'s) runtime and ignores the runtime version the app itself records. Fix: reuse it only when the runtime versions also match. [`MsixService.Runtime.cs:710`](https://github.com/microsoft/winappCli/blob/03697db25cc1c56e093b06d38377e4af1eb4e51b/src/winapp-CLI/WinApp.Cli/Services/MsixService.Runtime.cs#L710) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F4 -->
  - [ ] 👍 useful <!-- wr-rate 4 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 4 down -->
  - [ ] 😕 unsure <!-- wr-rate 4 unsure -->
- A bundle takes one runtime from the first architecture folder that has version info, so slices built with different SDK versions (e.g. x64 on 1.7, arm64 on 1.8) share it and the cross-slice check can't catch the mismatch (`main` also used one list for all slices). Follow-up: resolve per slice. [`MsixService.Bundle.cs:69`](https://github.com/microsoft/winappCli/blob/03697db25cc1c56e093b06d38377e4af1eb4e51b/src/winapp-CLI/WinApp.Cli/Services/MsixService.Bundle.cs#L69) <!-- finding F5 -->
  - [ ] 👍 useful <!-- wr-rate 5 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 5 down -->
  - [ ] 😕 unsure <!-- wr-rate 5 unsure -->
- The new "couldn't look up its Windows App Runtime" warning says "Connect to the internet and restore the project", but winapp only checks the local NuGet cache and never downloads the runtime. Reproduced live: with the runtime removed from the cache and the machine online, rerunning gives the same warning. Fix: reword to "the runtime for Windows App SDK &lt;version> isn't in the NuGet cache; restore a project that uses that version, or add the PackageDependency". [`MsixService.Runtime.cs:774`](https://github.com/microsoft/winappCli/blob/03697db25cc1c56e093b06d38377e4af1eb4e51b/src/winapp-CLI/WinApp.Cli/Services/MsixService.Runtime.cs#L774) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F6 -->
  - [ ] 👍 useful <!-- wr-rate 6 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 6 down -->
  - [ ] 😕 unsure <!-- wr-rate 6 unsure -->
</details>

#### What changed, for the user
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
    b_cmd["winapp package &lt;folder&gt;<br/>(also bundles, winapp run &lt;folder&gt;)"] --> b_msix["MsixService"]
    b_msix --> b_cwd["Project in the current folder<br/>(dotnet list package)"]
    b_cwd --> b_cache["Runtime lookup<br/>(NuGet cache)"]
    b_cache --> b_man["Package manifest<br/>PackageDependency"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["winapp package &lt;folder&gt;<br/>(also bundles, winapp run &lt;folder&gt;)"] --> a_msix["✏️ MsixService<br/>picks where the version comes from"]:::chg
    a_msix --> a_deps["🆕 App's .deps.json<br/>(SDK and runtime versions)"]:::new
    a_msix --> a_proj["🆕 Project beside the manifest"]:::new
    a_msix --> a_cwd["✏️ Project in the current folder<br/>now only a fallback"]:::chg
    a_deps --> a_cache["✏️ Runtime lookup<br/>exact version the app uses"]:::chg
    a_proj --> a_cache
    a_cwd --> a_cache
    a_cache --> a_man["Package manifest<br/>PackageDependency"]
    a_msix --> a_warn["🆕 Warning when the version<br/>can't be found"]:::new
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🆕 reads the version from the app's .deps.json · ✏️ the project beside the manifest, then the current folder, are fallbacks · ✏️ looks up that exact runtime · 🆕 warns when no version is found</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant W as winapp package
  participant P as Project in current folder
  participant N as NuGet cache
  participant M as Package manifest
  U->>W: winapp package publish --manifest pkg\Package.appxmanifest
  W->>P: dotnet list package (current folder)
  P-->>W: no project, or another app's SDK version
  W->>N: look up runtime for that version (if any)
  N-->>W: runtime name and MinVersion, or nothing
  W->>M: write PackageDependency, or none (no message)
  W-->>U: MSIX package creation completed
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant W as winapp package
  participant A as App folder (.deps.json)
  participant P as Project beside manifest / current folder
  participant N as NuGet cache
  participant M as Package manifest
  U->>W: winapp package publish --manifest pkg\Package.appxmanifest
  W->>P: ✏️ dotnet list package: project beside the manifest, else current folder
  W->>A: 🆕 read SDK and runtime versions from *.deps.json
  A-->>W: 🆕 Microsoft.WindowsAppSDK.Runtime 2.7.2
  W->>N: ✏️ look up runtime for exactly that version
  N-->>W: Microsoft.WindowsAppRuntime.2, MinVersion 2.7.2.0
  W->>M: write PackageDependency
  W-->>U: 🆕 warning instead, if the app uses the SDK but no version is found
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

A Windows App SDK app needs the matching Windows App Runtime installed, so its package must say which runtime version it depends on. When you packaged an already-built folder, winapp guessed that version from whatever project sat in your current folder. With no project there, the package named no runtime, and with a different project, it named the wrong one, without telling you. Now winapp reads the version the app was built with from the app's own `.deps.json` file. It falls back to the project next to the manifest or in the current folder, and prints a warning with next steps when it still can't tell.
</details>

#### Before → after · recorded live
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

#### Tested live (things CI doesn't check)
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

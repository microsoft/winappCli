<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `fd5a5eb` · tested with CI run 52841532094 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 1 minor finding</summary>

- A ReadyToRun or trimmed build folder can still pick up non-code files (XAML, images, strings, `resources.pri`) from a later build · [`MsixService.Identity.cs:790`](https://github.com/microsoft/winappCli/blob/fd5a5eba3dd3ca7d2b35efa4af51a0ae6cedc6da/src/winapp-CLI/WinApp.Cli/Services/MsixService.Identity.cs#L790). One R2R file in the recipe turns off the folder-copy fallback for every file. Build Release ReadyToRun to folder A, change only a XAML string or image, build to folder B, then run `winapp run A`: the R2R DLL isn't rebuilt, so the layout mixes A's DLL with B's `.xbf`/`resources.pri` from `obj\`, with no warning. App code is still correct, and `main` does the same today. Optional follow-up: decide per file, and skip the fallback only for the R2R or trimmed entries. <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
</details>

#### What changed, for the user
![An older build folder no longer runs or packages the project's newest build](https://github.com/microsoft/winappCli/blob/c14465df470921b28dcf7240beca78ea70854002/pr-1650/fd5a5eb-52858229275/r2-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: winapp run out\ReleaseA --no-launch registers the package with build B's code](https://github.com/microsoft/winappCli/blob/c14465df470921b28dcf7240beca78ea70854002/pr-1650/fd5a5eb-52858229275/r2-before-term.png?raw=true)

![main: winapp run out\DebugA opens the app showing "Code: build B"](https://github.com/microsoft/winappCli/blob/c14465df470921b28dcf7240beca78ea70854002/pr-1650/fd5a5eb-52858229275/r2-before-app.png?raw=true)

**After · this PR**

![PR: winapp run out\ReleaseA --no-launch stops with "is older than the project's latest build … Rebuild it"](https://github.com/microsoft/winappCli/blob/c14465df470921b28dcf7240beca78ea70854002/pr-1650/fd5a5eb-52858229275/r2-after-term.png?raw=true)

![PR: winapp run out\DebugA opens the app showing "Code: build A"](https://github.com/microsoft/winappCli/blob/c14465df470921b28dcf7240beca78ea70854002/pr-1650/fd5a5eb-52858229275/r2-after-app.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["winapp run / winapp package<br/>&lt;build folder&gt;"] --> b_recipe["*.build.appxrecipe<br/>in the build folder"]
    b_recipe --> b_read["ReadAndValidateRecipe"]
    b_read --> b_obj["Files listed in obj<br/>(always the latest build)"]
    b_obj --> b_layout["AppX layout / .msix"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["winapp run / winapp package<br/>&lt;build folder&gt;"] --> a_recipe["*.build.appxrecipe<br/>in the build folder"]
    a_recipe --> a_read["✏️ ReadAndValidateRecipe<br/>compares file times to the recipe"]:::chg
    a_read --> a_remap["🆕 Copied-folder remap"]:::new
    a_read --> a_own["🆕 Build folder's own copy<br/>for newer or missing files"]:::new
    a_read --> a_err["🆕 'older than the latest build'<br/>error for trimmed / R2R"]:::new
    a_own --> a_layout["AppX layout / .msix"]
    a_remap --> a_layout
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🆕 checks whether each listed file is newer than the recipe · 🆕 uses the build folder's own copy · 🆕 stops with "Rebuild it" for an outdated trimmed / R2R folder</summary>

**Before · main**

```mermaid
sequenceDiagram
  actor User
  participant CLI as winapp run / package
  participant Recipe as build.appxrecipe
  participant Obj as obj (latest build)
  participant Layout as AppX layout
  User->>CLI: winapp run out\DebugA
  CLI->>Recipe: read the listed files
  Recipe-->>CLI: app exe and DLL paths in obj
  CLI->>Obj: copy the listed files
  Obj-->>Layout: build B's files
  CLI-->>User: app shows build B
```

**After · this PR**

```mermaid
sequenceDiagram
  actor User
  participant CLI as winapp run / package
  participant Recipe as build.appxrecipe
  participant Folder as build folder
  participant Layout as AppX layout
  User->>CLI: winapp run out\DebugA
  CLI->>Recipe: read the listed files
  Recipe-->>CLI: app exe and DLL paths in obj
  CLI->>CLI: 🆕 is the obj file newer than the recipe?
  CLI->>Folder: 🆕 yes: use the folder's own copy
  Folder-->>Layout: build A's files
  CLI-->>User: app shows build A
  CLI-->>User: 🆕 trimmed / R2R folder: "older than the project's latest build. Rebuild it"
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

When you build a project, the build writes a list of files to package (the `.build.appxrecipe`) next to its output. That list points at the app's own exe and DLL in the shared `obj` folder. If you built to `out\A` and then to `out\B`, `obj` held B's files. So `winapp run out\A` or `winapp package out\A` quietly used B's code. Now winapp notices that a listed file is newer than the list. It uses the copy in the folder you named instead. For optimized (trimmed or ReadyToRun) builds, the folder doesn't have a usable copy, so winapp stops and asks you to rebuild that folder.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: Portable exe: winapp run out\ReleaseA --no-launch registers the package. Then winapp run out\DebugA --devtools off --with-alias opens the app, which shows 'Code: build B' (the newer build).](https://github.com/microsoft/winappCli/blob/c14465df470921b28dcf7240beca78ea70854002/pr-1650/fd5a5eb-52858229275/r2-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/c14465df470921b28dcf7240beca78ea70854002/pr-1650/fd5a5eb-52858229275/r2-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 24 s)](https://github.com/microsoft/winappCli/blob/c14465df470921b28dcf7240beca78ea70854002/pr-1650/fd5a5eb-52858229275/r2-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Portable exe: winapp run out\ReleaseA --no-launch stops with "is older than the project's latest build … Rebuild it". Then winapp run out\DebugA --devtools off --with-alias opens the app, which shows 'Code: build A'.](https://github.com/microsoft/winappCli/blob/c14465df470921b28dcf7240beca78ea70854002/pr-1650/fd5a5eb-52858229275/r2-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/c14465df470921b28dcf7240beca78ea70854002/pr-1650/fd5a5eb-52858229275/r2-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 25 s)](https://github.com/microsoft/winappCli/blob/c14465df470921b28dcf7240beca78ea70854002/pr-1650/fd5a5eb-52858229275/r2-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: MSIX alias: winapp --version (0.10.0-prerelease.35), then winapp package out\ReleaseA --output pkgs succeeds and packages build B's code. Uses winapp package, which reads the same recipe, because registering from the MSIX alias fails on this runner.](https://github.com/microsoft/winappCli/blob/c14465df470921b28dcf7240beca78ea70854002/pr-1650/fd5a5eb-52858229275/r2-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/c14465df470921b28dcf7240beca78ea70854002/pr-1650/fd5a5eb-52858229275/r2-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 25 s)](https://github.com/microsoft/winappCli/blob/c14465df470921b28dcf7240beca78ea70854002/pr-1650/fd5a5eb-52858229275/r2-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: MSIX alias: winapp --version (0.10.0-nmetulev-run-folders-own-build.37), then winapp package out\ReleaseA --output pkgs stops with "is older than the project's latest build … Rebuild it".](https://github.com/microsoft/winappCli/blob/c14465df470921b28dcf7240beca78ea70854002/pr-1650/fd5a5eb-52858229275/r2-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/c14465df470921b28dcf7240beca78ea70854002/pr-1650/fd5a5eb-52858229275/r2-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 31 s)](https://github.com/microsoft/winappCli/blob/c14465df470921b28dcf7240beca78ea70854002/pr-1650/fd5a5eb-52858229275/r2-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| main reproduces the bug: an older Debug folder runs or packages the newer build | ✅ | ✅ |
| An older Debug folder (`out\DebugA`, after a later build to `out\DebugB`) runs its own build A | ✅ | ✅ |
| `winapp package out\DebugA` puts build A in the MSIX | ✅ | ✅ |
| An outdated ReadyToRun Release folder stops with "Rebuild it" (`run` and `package`) | ✅ | ✅ |
| Up-to-date `out\DebugB` / `out\ReleaseB` still run, with no false stop | ✅ | – |
| An up-to-date ReadyToRun folder isn't refused (the recipe is rewritten on every build) | ✅ | – |
| PR MSIX installs and the `winapp` alias runs the PR version | – | ✅ |

<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `0eca8dc` · re-checked the changes since `fd5a5eb` · AI-generated, maintainers decide</sub>

This PR makes `winapp run <folder>` and `winapp package <folder>` use the build that is actually in that folder. Before, an older folder such as `out\DebugA` picked up newer files from `obj\` and ran build B with no warning. An outdated ReadyToRun or trimmed Release folder now stops and says to rebuild it. There are no open findings. On `0eca8dc`, the portable exe was tested live: the one earlier minor finding is fixed, and the outdated-folder stop still works.

<details><summary>Since the last review (`fd5a5eb` → `0eca8dc`)</summary>

The new commit decides file by file whether a file is ReadyToRun or trimmed. Before, one such file turned off the fallback to the folder's own copy for every file. It also treats a trimmed build's `deps.json` from `obj\` like a trimmed file. It finds the original build folder from the manifest entry only. It adds three tests.

| Earlier finding | Status |
|---|---|
| A ReadyToRun or trimmed build folder can still pick up non-code files from a later build | ✅ fixed: the check now runs per file ([`MsixService.Identity.cs:789`](https://github.com/microsoft/winappCli/blob/0eca8dcdfb2be364c780d8dee431814e568b320e/src/winapp-CLI/WinApp.Cli/Services/MsixService.Identity.cs#L789)). Live: Release ReadyToRun folder A, then only `note.txt` changed and built to B. `winapp run out\ReleaseA` and `winapp package out\ReleaseA` both use A's `note.txt`. |

![PR build: out\ReleaseA's run layout and MSIX both contain note: build A, and an outdated ReadyToRun folder still stops](https://github.com/microsoft/winappCli/blob/f31f145c8e16738434249dbdb395b51b72d430b0/pr-1650/0eca8dc-53055903355/r1-finding-1.png?raw=true)
</details>

#### Findings
None blocking ✅

#### Public surface
No public surface changes.

#### What changed, for the user
<sub>From the review of `fd5a5eb` · this push didn't change what users see in the Debug before/after</sub>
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
    b_cmd["winapp run / winapp package<br/>(build folder input)"] --> b_recipe["*.build.appxrecipe<br/>list of the app's files"]
    b_recipe --> b_read["ReadAndValidateRecipe"]
    b_read --> b_obj["Files listed in obj\<br/>(always used, even if a later build overwrote them)"]
    b_obj --> b_layout["AppX layout / MSIX"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["winapp run / winapp package<br/>(build folder input)"] --> a_recipe["*.build.appxrecipe<br/>its write time = when the folder was built"]
    a_recipe --> a_read["✏️ ReadAndValidateRecipe<br/>checks each listed file against the recipe time"]
    a_read --> a_obj["Files listed in obj\<br/>used when not newer than the recipe"]
    a_read --> a_folder["🆕 The folder's own copy<br/>used when the listed file is newer or missing"]
    a_read --> a_stop["🆕 Stop: 'older than the project's latest build'<br/>for an outdated R2R / trimmed file or obj deps.json"]:::new
    a_obj --> a_layout["AppX layout / MSIX"]
    a_folder --> a_layout
  end
  BEFORE ~~~ AFTER
  class a_read chg
  class a_folder new
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

**How it works now**
- ✏️ `MsixService.ReadAndValidateRecipe`: before, it always copied the files the recipe (`*.build.appxrecipe`, the build's list of app files) points to. Now it compares each file with the recipe's write time. A newer file was overwritten by a later build.
- 🆕 Outdated or missing listed file: the folder's own copy (`<folder>\<package path>`) is used instead. Debug folders now run their own exe and DLL.
- 🆕 Outdated ReadyToRun (`obj\...\R2R`) or trimmed (`obj\...\linked`) file, or a `deps.json` listed from `obj\`: the folder only has plain copies of these, so `run` and `package` stop with "is older than the project's latest build … Rebuild it" before anything is registered. This is checked per file, so the other files in such a folder still fall back to the folder's copy.
- 🆕 Copied folder: files under the original build folder (found from the manifest entry) are read from the copy when it has them.
- ✏️ Duplicate-destination check: compares the listed paths, not the replacement paths, so a fallback copy doesn't cause a false "two different files" error.

<details><summary><b>How it flows</b> · 🆕 each listed file is checked against the recipe time · 🆕 the folder's copy stands in for newer files · 🆕 outdated R2R/trimmed files stop the run</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant W as winapp run / package
  participant R as *.build.appxrecipe
  participant O as obj\ (shared by every build)
  participant L as AppX layout / MSIX
  U->>W: winapp run out\ReleaseA
  W->>R: read the list of files
  W->>O: copy each listed file (may be from a later build B)
  W->>L: register / pack the layout
  L-->>U: build B's files run, no warning
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant W as winapp run / package
  participant R as *.build.appxrecipe
  participant O as obj\ (shared by every build)
  participant F as out\ReleaseA (the folder)
  participant L as AppX layout / MSIX
  U->>W: winapp run out\ReleaseA
  W->>R: read the list of files and ✏️ the recipe's write time
  W->>O: 🆕 is each listed file newer than the recipe?
  W->>F: 🆕 newer or missing: use the folder's own copy
  W-->>U: 🆕 outdated R2R / trimmed file: stop with "Rebuild it"
  W->>L: register / pack the layout
  L-->>U: build A's files run
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

When you build an app twice into two folders, both builds share the project's `obj` folder, and the second build overwrites it. The list of files that winapp reads from the first folder still pointed into `obj`, so running the first folder quietly ran the second build. Now winapp notices when a listed file is newer than the folder's own list and uses the folder's copy instead. Some optimized Release files have no copy in the folder. When those are outdated, winapp stops and asks you to rebuild, instead of running the wrong code.
</details>

#### Before → after · recorded live
<sub>PR build only, portable exe: the earlier finding's steps on a ReadyToRun Release folder (`main` was recorded in the earlier review)</sub>

**After · this PR · portable exe**

[![After · this PR · portable exe: PR build, ReadyToRun Release folder A after build B changed only note.txt: shows the project's note.txt (build B) and the folder's (build A), runs winapp run out\ReleaseA (the layout gets build A's note.txt; the app launch itself fails with this runner's COM error), winapp package out\ReleaseA (the MSIX contains build A's note.txt), then winapp run out\ReleaseC (outdated R2R DLL) stops with 'Rebuild it'](https://github.com/microsoft/winappCli/blob/f31f145c8e16738434249dbdb395b51b72d430b0/pr-1650/0eca8dc-53055903355/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/f31f145c8e16738434249dbdb395b51b72d430b0/pr-1650/0eca8dc-53055903355/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 34 s)](https://github.com/microsoft/winappCli/blob/f31f145c8e16738434249dbdb395b51b72d430b0/pr-1650/0eca8dc-53055903355/r1-after.mp4?raw=true)</sub>

<details><summary>Earlier: Before → after · recorded live · `fd5a5eb` (full review)</summary>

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
</details>

#### Tested live (things CI doesn't check)
<sub>On `0eca8dc`, Windows Server x64, as a standard user</sub>

| | Portable exe | MSIX install |
|---|---|---|
| ReadyToRun folder A, only `note.txt` changed in build B: `winapp run out\ReleaseA` layout has A's `note.txt` | ✅ | – |
| `winapp package out\ReleaseA` ships A's `note.txt` | ✅ | – |
| Outdated ReadyToRun folder (code rebuilt) still stops with "Rebuild it" | ✅ | – |
| Up-to-date ReadyToRun folder (`out\ReleaseB`) builds its layout with no false stop | ✅ | – |
| The test app actually starts | – (every launch on this runner fails with a COM error after registration, as in the earlier review) | – |
| MSIX install and `winapp` alias | – | – (not re-run: the new commit doesn't touch packaging; passed in the earlier review) |

<details><summary>Earlier: Tested live (things CI doesn't check) · `fd5a5eb` (full review)</summary>

| | Portable exe | MSIX install |
|---|---|---|
| main reproduces the bug: an older Debug folder runs or packages the newer build | ✅ | ✅ |
| An older Debug folder (`out\DebugA`, after a later build to `out\DebugB`) runs its own build A | ✅ | ✅ |
| `winapp package out\DebugA` puts build A in the MSIX | ✅ | ✅ |
| An outdated ReadyToRun Release folder stops with "Rebuild it" (`run` and `package`) | ✅ | ✅ |
| Up-to-date `out\DebugB` / `out\ReleaseB` still run, with no false stop | ✅ | – |
| An up-to-date ReadyToRun folder isn't refused (the recipe is rewritten on every build) | ✅ | – |
| PR MSIX installs and the `winapp` alias runs the PR version | – | ✅ |
</details>

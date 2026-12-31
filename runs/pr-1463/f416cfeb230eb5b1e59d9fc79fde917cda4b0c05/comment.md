<!-- winapp-reviewer v1 -->
### 🤖 AI review · ⚠️ 1 blocking finding
**Next →** @pcbeingused33 fix 1 finding. Maintainers: approve this PR's CI run so the build, tests and a live re-test can run.

<sub>Reviewed `f416cfe` · re-checked the changes since `7f259bd` · AI-generated, maintainers decide</sub>

This PR makes `winapp unregister .` and `winapp unregister .\MyMauiApp.csproj` work in a .NET MAUI project: it reads the `AppxManifest.xml` the build wrote under `bin` instead of failing with "No manifest found". The main flow was tested live on `7f259bd` and worked. One blocking gap is left: after a `--unique-identity` run from the Release output folder, when a Debug build also exists, `unregister .` reports nothing found and leaves the app installed. This head was reviewed from code only, because CI hasn't run on it yet.

<details><summary>Since the last review (<code>7f259bd</code> → <code>f416cfe</code>)</summary>

The new commit skips the copy of the manifest that `winapp run` stages in `<output>\AppX`, adds the build output folder to the places a `--unique-identity` name is worked out from, names the file in manifest read errors, and shows the publisher when two built manifests share a name. It adds tests for each.

| Earlier finding | Status |
|---|---|
| `unregister .` fails after `winapp run --unique-identity` (blocking) | ✅ fixed for one build output: the staged `AppX` copy is skipped and the output folder's unique name is checked ([`UnregisterCommand.cs:152`](https://github.com/microsoft/winappCli/blob/f416cfeb230eb5b1e59d9fc79fde917cda4b0c05/src/winapp-CLI/WinApp.Cli/Commands/UnregisterCommand.cs#L152), [`:391`](https://github.com/microsoft/winappCli/blob/f416cfeb230eb5b1e59d9fc79fde917cda4b0c05/src/winapp-CLI/WinApp.Cli/Commands/UnregisterCommand.cs#L391)). With both Debug and Release built, a gap remains: see the new finding below. |
| "Not built" test only checked the exit code | ✅ fixed: it now checks for the placeholder message ([`UnregisterCommandTests.cs:454`](https://github.com/microsoft/winappCli/blob/f416cfeb230eb5b1e59d9fc79fde917cda4b0c05/src/winapp-CLI/WinApp.Cli.Tests/UnregisterCommandTests.cs#L454)) |
| Bare `winapp unregister` in a MAUI folder still fails | still open (minor): the no-input branch is unchanged ([`UnregisterCommand.cs:470`](https://github.com/microsoft/winappCli/blob/f416cfeb230eb5b1e59d9fc79fde917cda4b0c05/src/winapp-CLI/WinApp.Cli/Commands/UnregisterCommand.cs#L470)) |
| Broken `AppxManifest.xml` under `bin` gives an error with no path | ✅ fixed: "Failed to read manifest '&lt;path&gt;'" ([`UnregisterCommand.cs:165`](https://github.com/microsoft/winappCli/blob/f416cfeb230eb5b1e59d9fc79fde917cda4b0c05/src/winapp-CLI/WinApp.Cli/Commands/UnregisterCommand.cs#L165)) |
| "More than one package" error doesn't list manifest paths | still open (minor): it adds the publisher when names repeat, but still no paths ([`UnregisterCommand.cs:338`](https://github.com/microsoft/winappCli/blob/f416cfeb230eb5b1e59d9fc79fde917cda4b0c05/src/winapp-CLI/WinApp.Cli/Commands/UnregisterCommand.cs#L338)) |
| CI samples jobs failed on an unpinned `actions/cache@v5` | no longer applies: CI hasn't run on this head yet, and that failure came from a workflow this PR doesn't change |
</details>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

**🟠 Blocking** · With Debug and Release both built, `winapp unregister .` misses a `--unique-identity` run from the Release folder · [`UnregisterCommand.cs:391`](https://github.com/microsoft/winappCli/blob/f416cfeb230eb5b1e59d9fc79fde917cda4b0c05/src/winapp-CLI/WinApp.Cli/Commands/UnregisterCommand.cs#L391) <!-- finding F7 -->
<details><summary>Show me · why it matters · smallest fix</summary>

<sub>New since `7f259bd`.</sub>

```console
> dotnet build -c Debug   (bin\Debug\net10.0-windows10.0.19041.0\win-x64\AppxManifest.xml)
> dotnet build -c Release (bin\Release\net10.0-windows10.0.19041.0\win-x64\AppxManifest.xml)
> winapp run bin\Release\net10.0-windows10.0.19041.0\win-x64 --no-launch --unique-identity
  registers com.contoso.mauidemo.w<hash of the Release folder>
> winapp unregister .
ℹ No dev-registered package found for 'com.contoso.mauidemo'.
exit 0, app still installed
expected: Unregistered com.contoso.mauidemo.w<hash>_…
```

A `--unique-identity` name (`<name>.w<hash>`) is made from the path `winapp run` was given. `FindBuiltManifestsAsync` keeps only the first built manifest for each name and publisher ([line 161](https://github.com/microsoft/winappCli/blob/f416cfeb230eb5b1e59d9fc79fde917cda4b0c05/src/winapp-CLI/WinApp.Cli/Commands/UnregisterCommand.cs#L161), `TryAdd`). Debug and Release builds have the same identity, so the Release one is dropped, usually because `Debug` is listed first. Line 391 then adds only the Debug folder, so the Release folder's unique name is never searched. The command says nothing was found and exits 0, so a script or a user has no reason to try anything else. This is the same flow as the earlier blocking finding, and the input's help says it "works whether or not the run used --unique-identity".

Not reproduced live: CI hasn't built this head. Two of three review passes rated it blocking. The third rated it minor, because passing the folder given to `run` (`winapp unregister bin\Release\…\win-x64`) works.

**Smallest fix:** keep every build output folder that has the matching identity (for example, a list of files per key), and add each folder to `owners`. Add a test with both a Debug and a Release output.
</details>

- [ ] 👍 useful <!-- wr-rate 7 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 7 down -->
- [ ] 😕 unsure <!-- wr-rate 7 unsure -->


<details><summary>⚪ 2 minor finding(s)</summary>

- Bare `winapp unregister` (no input) in a MAUI folder still says "No manifest found", the same as on main, while `winapp unregister .` works. Possible follow-up: reuse the new lookup in the no-input branch. [`UnregisterCommand.cs:470`](https://github.com/microsoft/winappCli/blob/f416cfeb230eb5b1e59d9fc79fde917cda4b0c05/src/winapp-CLI/WinApp.Cli/Commands/UnregisterCommand.cs#L470) <!-- finding F3 -->
  - [ ] 👍 useful <!-- wr-rate 3 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 3 down -->
  - [ ] 😕 unsure <!-- wr-rate 3 unsure -->
- The "more than one package" error says to pass `--manifest` but lists only package names (and now publishers), not the manifest paths. Print `name (path)` from `built`, which already holds the paths. [`UnregisterCommand.cs:338`](https://github.com/microsoft/winappCli/blob/f416cfeb230eb5b1e59d9fc79fde917cda4b0c05/src/winapp-CLI/WinApp.Cli/Commands/UnregisterCommand.cs#L338) <!-- finding F5 -->
  - [ ] 👍 useful <!-- wr-rate 5 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 5 down -->
  - [ ] 😕 unsure <!-- wr-rate 5 unsure -->
</details>

⏸️ Code-only review. A maintainer needs to approve this PR's CI run; then a full review with a live test runs automatically.
**Safe to approve CI?** ✅ Looks safe: only changes `UnregisterCommand.cs`, its unit tests (temp files and a fake registration service only) and `docs/usage.md`; no workflows, build scripts or test infrastructure touched.

#### What changed, for the user
<sub>From the review of `7f259bd` · This PR's main user flow (unregister . in a built MAUI project) is unchanged by the new commit.</sub>
![In a built .NET MAUI project, winapp unregister . now removes the app instead of saying no manifest was found](https://github.com/microsoft/winappCli/blob/9b493fe7130db4555129913351ba1ffe4387cf94/pr-1463/7f259bd-52408421993/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: winapp unregister . says No manifest found and the app stays installed](https://github.com/microsoft/winappCli/blob/9b493fe7130db4555129913351ba1ffe4387cf94/pr-1463/7f259bd-52408421993/r1-before-term.png?raw=true)

**After · this PR**

![PR: winapp unregister . prints Unregistered and the app is removed](https://github.com/microsoft/winappCli/blob/9b493fe7130db4555129913351ba1ffe4387cf94/pr-1463/7f259bd-52408421993/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>From the review of `7f259bd` · The new commit refines the same components (built-manifest lookup in unregister); no new components or flow steps.</sub>
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["winapp unregister &lt;folder or .csproj&gt;"] --> b_find["Manifest lookup<br/>appxmanifest.xml / Package.appxmanifest in the folder"]
    b_find --> b_err["'No manifest found' error"]
    b_find --> b_pkg["Package lookup by name"]
    b_pkg --> b_win["Windows package manager"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["winapp unregister &lt;folder or .csproj&gt;"] --> a_find["Manifest lookup<br/>appxmanifest.xml / Package.appxmanifest in the folder"]
    a_find --> a_maui["🆕 MAUI check<br/>Platforms\Windows\Package.appxmanifest"]:::new
    a_maui --> a_bin["🆕 Built manifest search<br/>AppxManifest.xml files under bin"]:::new
    a_bin --> a_pkg["Package lookup by name"]
    a_maui --> a_err["🆕 'Build the project first' and<br/>'more than one package' errors"]:::new
    a_pkg --> a_win["Windows package manager"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🆕 checks Platforms\Windows for a MAUI manifest · 🆕 reads the package name from the built AppxManifest.xml under bin</summary>

**Before · main**

```mermaid
sequenceDiagram
  actor U as Developer
  participant C as winapp unregister
  participant F as MAUI project folder
  participant W as Windows package manager
  U->>C: winapp unregister . (in a built MAUI project)
  C->>F: look for appxmanifest.xml / Package.appxmanifest in the folder
  F-->>C: none (MAUI keeps it in Platforms\Windows)
  C->>F: look in the current directory
  F-->>C: none
  C-->>U: "No manifest found…" exit 1, app stays installed
```

**After · this PR**

```mermaid
sequenceDiagram
  actor U as Developer
  participant C as winapp unregister
  participant F as MAUI project folder
  participant W as Windows package manager
  U->>C: winapp unregister . (in a built MAUI project)
  C->>F: look for appxmanifest.xml / Package.appxmanifest in the folder
  F-->>C: none
  C->>F: 🆕 Platforms\Windows\Package.appxmanifest exists? yes
  C->>F: 🆕 find AppxManifest.xml files under bin, read their package names
  F-->>C: 🆕 one name: com.contoso.mauidemo (two names → "more than one package" error)
  C->>W: find and remove the dev package with that name
  C-->>U: "Unregistered com.contoso.mauidemo_…" exit 0
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

`winapp unregister` removes a dev copy of an app from Windows, and it needs the app's manifest to know the package name. A .NET MAUI project keeps its manifest in `Platforms\Windows`, and that file holds only a placeholder name until the app is built. So on main, `winapp unregister .` in a MAUI project said no manifest was found. Now it notices a MAUI project and reads the real name from the manifest the build wrote under `bin`. If the project hasn't been built yet, it tells you to build first.
</details>

#### Before → after · recorded live
<sub>Recorded on `7f259bd` · Recorded on 7f259bd; this head could not be tested live because CI hasn't built it.</sub>
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: Count MAUI packages (1), winapp unregister . - 'No manifest found', count still 1](https://github.com/microsoft/winappCli/blob/9b493fe7130db4555129913351ba1ffe4387cf94/pr-1463/7f259bd-52408421993/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/9b493fe7130db4555129913351ba1ffe4387cf94/pr-1463/7f259bd-52408421993/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 23 s)](https://github.com/microsoft/winappCli/blob/9b493fe7130db4555129913351ba1ffe4387cf94/pr-1463/7f259bd-52408421993/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Count MAUI packages (1), winapp unregister . - 'Unregistered com.contoso.mauidemo_…', count 0](https://github.com/microsoft/winappCli/blob/9b493fe7130db4555129913351ba1ffe4387cf94/pr-1463/7f259bd-52408421993/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/9b493fe7130db4555129913351ba1ffe4387cf94/pr-1463/7f259bd-52408421993/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 23 s)](https://github.com/microsoft/winappCli/blob/9b493fe7130db4555129913351ba1ffe4387cf94/pr-1463/7f259bd-52408421993/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same steps via the MSIX alias: 'No manifest found', count still 1](https://github.com/microsoft/winappCli/blob/9b493fe7130db4555129913351ba1ffe4387cf94/pr-1463/7f259bd-52408421993/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/9b493fe7130db4555129913351ba1ffe4387cf94/pr-1463/7f259bd-52408421993/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 27 s)](https://github.com/microsoft/winappCli/blob/9b493fe7130db4555129913351ba1ffe4387cf94/pr-1463/7f259bd-52408421993/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same steps via the MSIX alias: the PR resolves com.contoso.mauidemo_1.0.0.0_x64__4r9bfdnpw0066, then Windows' remove fails with 0x80073D19 (same failure on main's MSIX with --manifest; environment), count still 1](https://github.com/microsoft/winappCli/blob/9b493fe7130db4555129913351ba1ffe4387cf94/pr-1463/7f259bd-52408421993/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/9b493fe7130db4555129913351ba1ffe4387cf94/pr-1463/7f259bd-52408421993/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 28 s)](https://github.com/microsoft/winappCli/blob/9b493fe7130db4555129913351ba1ffe4387cf94/pr-1463/7f259bd-52408421993/r1-after-msix.mp4?raw=true)</sub>

</details>

<sub>With the MSIX install, the PR finds the right package, but Windows' remove step fails with 0x80073D19 on this test machine. main's MSIX fails the same way with `--manifest`, so this comes from the test environment, not the PR.</sub>

#### Tested live (things CI doesn't check)
<sub>Tested on `7f259bd` · Tested on 7f259bd; the --unique-identity row predates the fix and was not re-run because CI hasn't built this head.</sub>
| | Portable exe | MSIX install |
|---|---|---|
| `winapp unregister .` in a built MAUI project finds the app (main: "No manifest found") | ✅ | ✅ |
| The app is actually removed afterwards | ✅ | ❌ same failure on main (test machine) |
| `winapp unregister .\MauiApp.csproj --json` (main: "No manifest found") | ✅ | – |
| Unbuilt MAUI project says "Build the project first" | ✅ | – |
| `winapp unregister .` after `winapp run --unique-identity` | ❌ F1 | – |

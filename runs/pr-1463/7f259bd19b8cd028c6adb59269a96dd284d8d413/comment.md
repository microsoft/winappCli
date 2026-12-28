<!-- winapp-reviewer v1 -->
### 🤖 AI review · ⚠️ 1 blocking finding
**Next →** @pcbeingused33 fix 1 finding, then update the branch from main so the failed samples jobs re-run. Maintainers: if the samples jobs still fail after that, the unpinned `actions/cache@v5` needs a fix on main (see F6).

<sub>Reviewed `7f259bd` · tested with CI run 47853656751 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

**🟠 Blocking** · `winapp unregister .` still fails on a MAUI app that was run with `--unique-identity` · [`UnregisterCommand.cs:279`](https://github.com/microsoft/winappCli/blob/7f259bd19b8cd028c6adb59269a96dd284d8d413/src/winapp-CLI/WinApp.Cli/Commands/UnregisterCommand.cs#L279) <!-- finding F1 -->
<details><summary>Show me · why it matters · smallest fix</summary>

![On the PR build, after winapp run --unique-identity, winapp unregister . reports two packages and the app stays installed](https://github.com/microsoft/winappCli/blob/9b493fe7130db4555129913351ba1ffe4387cf94/pr-1463/7f259bd-52408421993/r1-finding-1.png?raw=true)

```console
> winapp run bin\Debug\net10.0-windows10.0.19041.0\win-x64 --no-launch --unique-identity
> winapp unregister .
✗ The build output under '…\MauiApp' holds manifests for more than one package
  (com.contoso.mauidemo, com.contoso.mauidemo.wcb8938dcebf9d68278ddf201). Pass --manifest instead of an input.
exit 1, app still installed
expected: Unregistered com.contoso.mauidemo.wcb8938dcebf9d68278ddf201_…
```

The new search reads every `AppxManifest.xml` under `bin`. After `winapp run`, a MAUI build has two: the build's own `<output>\AppxManifest.xml`, and run's copy in `<output>\AppX\AppxManifest.xml`. With `--unique-identity`, run gives that copy a new name (`<name>.w<hash>`), so the search sees two packages and stops. `unregister` already works out unique-identity names from the base name ([line 472](https://github.com/microsoft/winappCli/blob/7f259bd19b8cd028c6adb59269a96dd284d8d413/src/winapp-CLI/WinApp.Cli/Commands/UnregisterCommand.cs#L472)), and the input argument's help says it "works whether or not the run used --unique-identity". `--unique-identity` is how developers run two checkouts of one app side by side.

**Smallest fix:** in `FindBuiltManifestsAsync`, skip an `AppxManifest.xml` in an `AppX` folder when its parent folder also has one (that's run's copy), or drop a name that is the unique-identity form of another name found. Add a test with both files present.
</details>

- [ ] 👍 useful <!-- wr-rate 1 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
- [ ] 😕 unsure <!-- wr-rate 1 unsure -->


<details><summary>⚪ 5 minor finding(s)</summary>

- The "not built" test also passes on main: it checks only exit code 1, so the new "Build the project first" message has no test. Assert that text. [`UnregisterCommandTests.cs:339`](https://github.com/microsoft/winappCli/blob/7f259bd19b8cd028c6adb59269a96dd284d8d413/src/winapp-CLI/WinApp.Cli.Tests/UnregisterCommandTests.cs#L339) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
- Bare `winapp unregister` (no input) in a MAUI folder still says "No manifest found", the same as on main, while `winapp unregister .` works. Possible follow-up: reuse the new lookup in the no-input branch. [`UnregisterCommand.cs:396`](https://github.com/microsoft/winappCli/blob/7f259bd19b8cd028c6adb59269a96dd284d8d413/src/winapp-CLI/WinApp.Cli/Commands/UnregisterCommand.cs#L396) <!-- finding F3 -->
  - [ ] 👍 useful <!-- wr-rate 3 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 3 down -->
  - [ ] 😕 unsure <!-- wr-rate 3 unsure -->
- A broken `AppxManifest.xml` anywhere under `bin` ends in "An unexpected error occurred: No Identity element found…" with no file path. Skip the file or name it. [`UnregisterCommand.cs:128`](https://github.com/microsoft/winappCli/blob/7f259bd19b8cd028c6adb59269a96dd284d8d413/src/winapp-CLI/WinApp.Cli/Commands/UnregisterCommand.cs#L128) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F4 -->
  - [ ] 👍 useful <!-- wr-rate 4 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 4 down -->
  - [ ] 😕 unsure <!-- wr-rate 4 unsure -->
- The "more than one package" error says to pass `--manifest` but lists only package names. Print `name (path)` from `built`, which already holds the paths. [`UnregisterCommand.cs:281`](https://github.com/microsoft/winappCli/blob/7f259bd19b8cd028c6adb59269a96dd284d8d413/src/winapp-CLI/WinApp.Cli/Commands/UnregisterCommand.cs#L281) <!-- finding F5 -->
  - [ ] 👍 useful <!-- wr-rate 5 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 5 down -->
  - [ ] 😕 unsure <!-- wr-rate 5 unsure -->
- CI: all 15 `samples / *` jobs (and so `test-samples-result` and `build-and-package`) failed before running any step: "actions/cache@v5 is not allowed … must be pinned to a full-length commit SHA". It comes from `subosito/flutter-action` in `test-samples.yml`; this PR changes no workflow. Build, unit, UI E2E and docs jobs passed. The runs disagree on the fix: one says main no longer uses that action so updating the branch fixes it, the other says it needs a fix on main. [`test-samples.yml:159`](https://github.com/microsoft/winappCli/blob/7f259bd19b8cd028c6adb59269a96dd284d8d413/.github/workflows/test-samples.yml#L159) <!-- finding F6 -->
  - [ ] 👍 useful <!-- wr-rate 6 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 6 down -->
  - [ ] 😕 unsure <!-- wr-rate 6 unsure -->
</details>

#### What changed, for the user
![In a built .NET MAUI project, winapp unregister . now removes the app instead of saying no manifest was found](https://github.com/microsoft/winappCli/blob/9b493fe7130db4555129913351ba1ffe4387cf94/pr-1463/7f259bd-52408421993/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: winapp unregister . says No manifest found and the app stays installed](https://github.com/microsoft/winappCli/blob/9b493fe7130db4555129913351ba1ffe4387cf94/pr-1463/7f259bd-52408421993/r1-before-term.png?raw=true)

**After · this PR**

![PR: winapp unregister . prints Unregistered and the app is removed](https://github.com/microsoft/winappCli/blob/9b493fe7130db4555129913351ba1ffe4387cf94/pr-1463/7f259bd-52408421993/r1-after-term.png?raw=true)
</details>

#### What changed in the code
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
| | Portable exe | MSIX install |
|---|---|---|
| `winapp unregister .` in a built MAUI project finds the app (main: "No manifest found") | ✅ | ✅ |
| The app is actually removed afterwards | ✅ | ❌ same failure on main (test machine) |
| `winapp unregister .\MauiApp.csproj --json` (main: "No manifest found") | ✅ | – |
| Unbuilt MAUI project says "Build the project first" | ✅ | – |
| `winapp unregister .` after `winapp run --unique-identity` | ❌ F1 | – |

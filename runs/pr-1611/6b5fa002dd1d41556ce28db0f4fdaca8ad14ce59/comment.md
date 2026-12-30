<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `6b5fa00` · re-checked the changes since `f2a19d7` · AI-generated, maintainers decide</sub>

This PR fixes `winapp create-debug-identity` failing with `0x80073B17 NamedResource Not Found` when `Package.appxmanifest` uses `ms-resource:` strings (for example `DisplayName="ms-resource:AppName"`). winapp now compiles `Strings\**\*.resw` into `resources.pri` (the app's compiled resource index) and puts it in both `bin\` and `.winapp\debug\`. The earlier blocking problem is fixed: on `6b5fa00`, the PR build registered the identity for a project that still had the `bin\resources.pri` left behind by main's failed run. Five minor items remain, and none of them block.

<details><summary>Since the last review (`f2a19d7` → `6b5fa00`)</summary>

One commit was added. If `bin\resources.pri` has no winapp record, contains no string resources, and the manifest uses `ms-resource:` while `Strings\*.resw` files exist, winapp now rebuilds that file from scratch instead of reusing it. The commit adds a string-resource check to `PriService`, plus two tests.

| Earlier finding | Status |
|---|---|
| 🟠 Users who already hit #1505 still get the same error after upgrading | ✅ fixed: the leftover images-only PRI is now rebuilt with `Strings\`. Reproduced live on the PR build: no warning, and the identity registers. [`MsixService.Identity.cs:2352`](https://github.com/microsoft/winappCli/blob/6b5fa002dd1d41556ce28db0f4fdaca8ad14ce59/src/winapp-CLI/WinApp.Cli/Services/MsixService.Identity.cs#L2352)<br>![PR build: main's leftover 1056-byte resources.pri, then create-debug-identity succeeds and WinAppTest.debug is Ok](https://github.com/microsoft/winappCli/blob/05ba8169f04d7785db10020934ecc990773cbcc1/pr-1611/6b5fa00-52853250385/r1-finding-1.png?raw=true) |
| ⚪ "loose Strings/ files were not re-indexed" warning prints on every run for WinUI apps | still open: the warning condition is unchanged ([`:2411`](https://github.com/microsoft/winappCli/blob/6b5fa002dd1d41556ce28db0f4fdaca8ad14ce59/src/winapp-CLI/WinApp.Cli/Services/MsixService.Identity.cs#L2411)) |
| ⚪ No test replaces `<exeDir>\resources.pri` between runs | still open: both new tests run `create-debug-identity` only once |
| ⚪ Skill tip wording "re-run … (or rebuild first …)" | still open: [`SKILL.md:100`](https://github.com/microsoft/winappCli/blob/6b5fa002dd1d41556ce28db0f4fdaca8ad14ce59/plugins/winapp/skills/winapp-identity/SKILL.md#L100) is unchanged |
| ⚪ `winapp package .` also copies `.winapp\debug-base-resources.*` | still open: packaging is unchanged |
</details>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 5 minor findings</summary>

- The "loose Strings/ files were not re-indexed ... delete it and re-run" warning prints on every run for WinUI apps whose build already compiles `Strings\*.resw` into the PRI. That tells users to delete a build output they need. Warn only when a `.resw` file is newer than the PRI, or when the PRI has no string resources (the new check can already tell). [`MsixService.Identity.cs:2411`](https://github.com/microsoft/winappCli/blob/6b5fa002dd1d41556ce28db0f4fdaca8ad14ce59/src/winapp-CLI/WinApp.Cli/Services/MsixService.Identity.cs#L2411) <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
- No test replaces `<exeDir>\resources.pri` between runs. The rebuild tests only replace `<exe>.pri`, so removing the SHA-256 ownership check keeps every test green. [`MsixServiceIdentityTests.cs:3660`](https://github.com/microsoft/winappCli/blob/6b5fa002dd1d41556ce28db0f4fdaca8ad14ce59/src/winapp-CLI/WinApp.Cli.Tests/MsixServiceIdentityTests.cs#L3660) <!-- finding F3 -->
  - [ ] 👍 useful <!-- wr-rate 3 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 3 down -->
  - [ ] 😕 unsure <!-- wr-rate 3 unsure -->
- The skill tip "re-run `create-debug-identity` (or rebuild first ...)" reads as if rebuilding replaces re-running. Step 6 has it right. Say "rebuild first if your build generates `resources.pri`, then re-run". [`SKILL.md:100`](https://github.com/microsoft/winappCli/blob/6b5fa002dd1d41556ce28db0f4fdaca8ad14ce59/plugins/winapp/skills/winapp-identity/SKILL.md#L100) <!-- finding F4 -->
  - [ ] 👍 useful <!-- wr-rate 4 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 4 down -->
  - [ ] 😕 unsure <!-- wr-rate 4 unsure -->
- `winapp package .` run from the project root also copies the new `.winapp\debug-base-resources.*` files, which include a local absolute path. `main` already copied `.winapp\debug\`, so a follow-up could exclude `.winapp` from packaging. [`MsixService.cs:867`](https://github.com/microsoft/winappCli/blob/6b5fa002dd1d41556ce28db0f4fdaca8ad14ce59/src/winapp-CLI/WinApp.Cli/Services/MsixService.cs#L867) <!-- finding F5 -->
  - [ ] 👍 useful <!-- wr-rate 5 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 5 down -->
  - [ ] 😕 unsure <!-- wr-rate 5 unsure -->
- A build-generated `bin\resources.pri` with no string resources can now be replaced on the first run. This happens only when four things are all true: it has no winapp record, there is no `<exe>.pri`, the manifest uses `ms-resource:`, and loose `Strings\*.resw` files exist that the build didn't compile. For a WinUI app, the replaced file would lose its compiled XAML. `main` always overwrote this file, so this isn't a regression, and rebuilding restores it. A follow-up could merge the loose strings into the existing PRI instead of rebuilding it from scratch. [`MsixService.Identity.cs:2352`](https://github.com/microsoft/winappCli/blob/6b5fa002dd1d41556ce28db0f4fdaca8ad14ce59/src/winapp-CLI/WinApp.Cli/Services/MsixService.Identity.cs#L2352) <sub>New since `f2a19d7`.</sub> <!-- finding F6 -->
  - [ ] 👍 useful <!-- wr-rate 6 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 6 down -->
  - [ ] 😕 unsure <!-- wr-rate 6 unsure -->
</details>

#### What changed, for the user
<sub>From the review of `f2a19d7` · this PR's main user-visible fix is unchanged; the newly fixed upgrade case is shown in the earlier-findings table</sub>
![create-debug-identity with ms-resource: strings fails with NamedResource Not Found on main and registers on this PR](https://github.com/microsoft/winappCli/blob/d213c92cabcf65bc010f5da3fe0e5ac8b085936f/pr-1611/f2a19d7-52640441459/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: create-debug-identity fails with 0x80073B17 NamedResource Not Found](https://github.com/microsoft/winappCli/blob/d213c92cabcf65bc010f5da3fe0e5ac8b085936f/pr-1611/f2a19d7-52640441459/r1-before-term.png?raw=true)

**After · this PR**

![PR: Package identity created successfully](https://github.com/microsoft/winappCli/blob/d213c92cabcf65bc010f5da3fe0e5ac8b085936f/pr-1611/f2a19d7-52640441459/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["create-debug-identity"] --> b_msix["MsixService<br/>sparse package builder"]
    b_msix --> b_man[".winapp\debug\appxmanifest.xml"]
    b_msix --> b_pri["MakePri<br/>manifest images only"]
    b_pri --> b_bin["bin\resources.pri<br/>images only, overwritten"]
    b_man --> b_reg["Windows registration<br/>NamedResource Not Found"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["create-debug-identity"] --> a_msix["✏️ MsixService<br/>also stages Strings\*.resw + debug manifest"]
    a_msix --> a_man[".winapp\debug\appxmanifest.xml"]
    a_msix --> a_rec["🆕 .winapp\debug-base-resources.*<br/>record + cached build PRI"]
    a_msix --> a_chk["🆕 PriService string check<br/>rebuilds a leftover images-only PRI"]
    a_msix --> a_pri["✏️ MakePri<br/>new PRI, or build PRI re-indexed"]
    a_pri --> a_out["✏️ resources.pri in bin\ and .winapp\debug\"]
    a_out --> a_reg["Windows registration<br/>succeeds"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
  class a_msix,a_pri,a_out chg
  class a_rec,a_chk new
```

<details><summary><b>How it flows</b> · 🆕 checks whether an existing resources.pri is the build's or a leftover · ✏️ MakePri indexes Strings\*.resw with the debug manifest · ✏️ resources.pri goes to .winapp\debug\ too</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant W as winapp
  participant M as MakePri
  participant B as bin\
  participant OS as Windows
  U->>W: create-debug-identity .\bin\App.exe
  W->>W: write .winapp\debug\appxmanifest.xml
  W->>M: index manifest images only
  M-->>B: resources.pri (images, default map name)
  W->>OS: register sparse package
  OS-->>U: 0x80073B17 NamedResource Not Found
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant W as winapp
  participant M as MakePri
  participant B as bin\
  participant OS as Windows
  U->>W: create-debug-identity .\bin\App.exe
  W->>W: write .winapp\debug\appxmanifest.xml
  W->>B: 🆕 existing resources.pri? check record, or ask MakePri if it has strings
  W->>M: ✏️ index images + Strings\*.resw + debug manifest (or re-index build PRI)
  M-->>B: ✏️ resources.pri named <Package>.debug
  W->>W: 🆕 copy it to .winapp\debug\resources.pri, save record
  W->>OS: register sparse package
  OS-->>U: ✏️ Package identity created successfully
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

When an app's manifest says "use the string named AppName as my display name", Windows looks that name up in `resources.pri` while it registers the app. Before this PR, winapp built that file from images only and didn't put it where Windows looks, so registration failed. Now winapp adds the `Strings\` files, writes the file next to the debug manifest too, and keeps a PRI that the app's own build produced. It also spots the images-only file that older winapp versions left behind and rebuilds it, so people who already hit this bug don't stay stuck.
</details>

#### Before → after · recorded live
<sub>PR build only (portable exe, `6b5fa00`), following the earlier blocking finding's steps: a project that still has the `bin\resources.pri` left by main's failed run. `main` hasn't changed, so its recording stays in the earlier review below.</sub>

**After · this PR · portable exe**

[![After · this PR · portable exe: Project with main's leftover 1056-byte bin\resources.pri; PR build runs winapp create-debug-identity .\bin\App.exe --manifest .\Package.appxmanifest - 'Package identity created successfully', Get-AppxPackage WinAppTest.debug - Status Ok](https://github.com/microsoft/winappCli/blob/05ba8169f04d7785db10020934ecc990773cbcc1/pr-1611/6b5fa00-52853250385/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/05ba8169f04d7785db10020934ecc990773cbcc1/pr-1611/6b5fa00-52853250385/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 43 s)](https://github.com/microsoft/winappCli/blob/05ba8169f04d7785db10020934ecc990773cbcc1/pr-1611/6b5fa00-52853250385/r1-after.mp4?raw=true)</sub>

<details><summary>Earlier: Before → after · recorded live · `f2a19d7` (full review)</summary>

<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: winapp create-debug-identity .\bin\App.exe --manifest .\Package.appxmanifest with ms-resource: strings fails with 0x80073B17 NamedResource Not Found](https://github.com/microsoft/winappCli/blob/d213c92cabcf65bc010f5da3fe0e5ac8b085936f/pr-1611/f2a19d7-52640441459/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/d213c92cabcf65bc010f5da3fe0e5ac8b085936f/pr-1611/f2a19d7-52640441459/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 39 s)](https://github.com/microsoft/winappCli/blob/d213c92cabcf65bc010f5da3fe0e5ac8b085936f/pr-1611/f2a19d7-52640441459/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: The same command on the PR build prints 'Package identity created successfully'](https://github.com/microsoft/winappCli/blob/d213c92cabcf65bc010f5da3fe0e5ac8b085936f/pr-1611/f2a19d7-52640441459/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/d213c92cabcf65bc010f5da3fe0e5ac8b085936f/pr-1611/f2a19d7-52640441459/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 26 s)](https://github.com/microsoft/winappCli/blob/d213c92cabcf65bc010f5da3fe0e5ac8b085936f/pr-1611/f2a19d7-52640441459/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: The same command through the MSIX winapp alias; registration fails with 0x80073D19 (runner limit)](https://github.com/microsoft/winappCli/blob/d213c92cabcf65bc010f5da3fe0e5ac8b085936f/pr-1611/f2a19d7-52640441459/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/d213c92cabcf65bc010f5da3fe0e5ac8b085936f/pr-1611/f2a19d7-52640441459/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 28 s)](https://github.com/microsoft/winappCli/blob/d213c92cabcf65bc010f5da3fe0e5ac8b085936f/pr-1611/f2a19d7-52640441459/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: The same command through the PR's MSIX winapp alias; registration fails with 0x80073D19 (runner limit, same with a plain manifest)](https://github.com/microsoft/winappCli/blob/d213c92cabcf65bc010f5da3fe0e5ac8b085936f/pr-1611/f2a19d7-52640441459/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/d213c92cabcf65bc010f5da3fe0e5ac8b085936f/pr-1611/f2a19d7-52640441459/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 28 s)](https://github.com/microsoft/winappCli/blob/d213c92cabcf65bc010f5da3fe0e5ac8b085936f/pr-1611/f2a19d7-52640441459/r1-after-msix.mp4?raw=true)</sub>

</details>
</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| Leftover `bin\resources.pri` from main's failed run, then the PR build runs `create-debug-identity` → registers, no warning | ✅ | – |
| Rebuilt `resources.pri` contains `AppName` as a string under `WinAppTest.debug` | ✅ | – |
| Re-running `create-debug-identity` on the same folder | ✅ | – |
| A `resources.pri` that already has strings and no winapp record is still kept as the build's PRI | ✅ | – |

<details><summary>Earlier: Tested live (things CI doesn't check) · `f2a19d7` (full review)</summary>

| | Portable exe | MSIX install |
|---|---|---|
| Manifest with `ms-resource:` strings and `Strings\en-US\Resources.resw` registers (main: 0x80073B17) | ✅ | – |
| MSIX build writes `resources.pri` with the `Strings\` resources before registration | – | ✅ |
| Re-run on the same folder | ✅ | – |
| Edit the `.resw`, re-run → new DisplayName shows | ✅ | – |
| Bare exe name (`cd bin; create-debug-identity App.exe ...`) | ✅ | – |
| Upgrade: `bin\resources.pri` left by main's failed run, then re-run | ❌ | – |
| `winapp package .\bin` afterwards → installed package resolves the name | ✅ | – |
| `create-debug-identity` from the MSIX alias (fails with 0x80073D19 on both builds, even with a plain manifest; this runner can't do it) | – | ❌ |
</details>

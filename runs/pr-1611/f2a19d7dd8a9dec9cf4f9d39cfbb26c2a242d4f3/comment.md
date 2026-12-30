<!-- winapp-reviewer v1 -->
### 🤖 AI review · ⚠️ 1 blocking finding
**Next →** @zateutsch fix 1 finding. Maintainers: nothing yet.

<sub>Reviewed `f2a19d7` · tested with CI run 52421034117 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

**🟠 Blocking** · Users who already hit #1505 still get the same error after upgrading · [`MsixService.Identity.cs:2268`](https://github.com/microsoft/winappCli/blob/f2a19d7dd8a9dec9cf4f9d39cfbb26c2a242d4f3/src/winapp-CLI/WinApp.Cli/Services/MsixService.Identity.cs#L2268) <!-- finding F1 -->
<details><summary>Show me · why it matters · smallest fix</summary>

![The PR build reuses the leftover resources.pri, skips Strings/, and fails with NamedResource Not Found](https://github.com/microsoft/winappCli/blob/d213c92cabcf65bc010f5da3fe0e5ac8b085936f/pr-1611/f2a19d7-52640441459/r1-finding-1.png?raw=true)

Before this PR, a failed `create-debug-identity` left an images-only `bin\resources.pri` behind. With no record that winapp wrote it, the PR treats that file as the app's build PRI. It adds only the image assets and skips `Strings\*.resw`:

```console
> winapp create-debug-identity .\bin\App.exe --manifest .\Package.appxmanifest
⚠ Using existing '...\bin\resources.pri'; loose Strings/ files were not re-indexed. If your build does not generate 'resources.pri', delete it and re-run.
✗ Failed to add package identity ... error 0x80073B17 ... ms-resource:AppName ... NamedResource Not Found
```

Expected: it succeeds, because `Strings\en-US\Resources.resw` defines `AppName`. Reproduced on the PR build in both review runs, on every re-run. Deleting `bin\resources.pri` and re-running fixes it.

**Why it matters:** the people who try this fix first are the ones who hit #1505, and for them nothing changes. The warning asks them to guess whether their build creates that file.

**Smallest fix:** when an unrecorded `resources.pri` has no string resources while the manifest uses `ms-resource:` and `Strings\*.resw` files exist, build from scratch instead of using it as the base. Add a test that seeds an asset-only `resources.pri` with no record.
</details>

- [ ] 👍 useful <!-- wr-rate 1 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
- [ ] 😕 unsure <!-- wr-rate 1 unsure -->


<details><summary>⚪ 4 minor findings</summary>

- The "loose Strings/ files were not re-indexed ... delete it and re-run" warning prints on every run for WinUI apps whose build already compiles `Strings\*.resw` into the PRI, telling users to delete a build output. Warn only when a `.resw` is newer than the PRI, or skip it when the base is `<exe>.pri`. [`MsixService.Identity.cs:2393`](https://github.com/microsoft/winappCli/blob/f2a19d7dd8a9dec9cf4f9d39cfbb26c2a242d4f3/src/winapp-CLI/WinApp.Cli/Services/MsixService.Identity.cs#L2393) <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
- No test replaces `<exeDir>\resources.pri` between runs; the rebuild tests only replace `<exe>.pri`. Removing the SHA-256 ownership check keeps every test green. [`MsixServiceIdentityTests.cs:3660`](https://github.com/microsoft/winappCli/blob/f2a19d7dd8a9dec9cf4f9d39cfbb26c2a242d4f3/src/winapp-CLI/WinApp.Cli.Tests/MsixServiceIdentityTests.cs#L3660) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F3 -->
  - [ ] 👍 useful <!-- wr-rate 3 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 3 down -->
  - [ ] 😕 unsure <!-- wr-rate 3 unsure -->
- Skill tip "re-run `create-debug-identity` (or rebuild first ...)" reads as rebuild *instead of* re-run. Step 6 has it right; say "rebuild first if your build generates `resources.pri`, then re-run". [`SKILL.md:100`](https://github.com/microsoft/winappCli/blob/f2a19d7dd8a9dec9cf4f9d39cfbb26c2a242d4f3/plugins/winapp/skills/winapp-identity/SKILL.md#L100) <!-- finding F4 -->
  - [ ] 👍 useful <!-- wr-rate 4 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 4 down -->
  - [ ] 😕 unsure <!-- wr-rate 4 unsure -->
- `winapp package .` from the project root also copies the new `.winapp\debug-base-resources.*` files, which include a local absolute path. `.winapp\debug\` was already copied on main; a follow-up could exclude `.winapp`. [`MsixService.cs:867`](https://github.com/microsoft/winappCli/blob/f2a19d7dd8a9dec9cf4f9d39cfbb26c2a242d4f3/src/winapp-CLI/WinApp.Cli/Services/MsixService.cs#L867) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F5 -->
  - [ ] 👍 useful <!-- wr-rate 5 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 5 down -->
  - [ ] 😕 unsure <!-- wr-rate 5 unsure -->
</details>

#### What changed, for the user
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
    b_cmd["create-debug-identity"] --> b_gen["Sparse package builder"]
    b_gen --> b_dbg[".winapp\debug\appxmanifest.xml"]
    b_gen --> b_mk["MakePri<br/>image assets only"]
    b_mk --> b_pri["exe folder resources.pri<br/>skipped for bare App.exe"]
    b_dbg --> b_reg["Windows sparse registration"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["✏️ create-debug-identity<br/>help mentions Strings/"] --> a_gen["✏️ Sparse package builder<br/>also works for bare App.exe"]
    a_gen --> a_dbg[".winapp\debug\appxmanifest.xml"]
    a_gen --> a_own["🆕 Ownership check<br/>debug-base-resources.key.pri/.json"]
    a_own --> a_mk["✏️ MakePri<br/>assets + Strings\*.resw + manifest,<br/>or re-index the build's PRI"]
    a_mk --> a_dpri["🆕 .winapp\debug\resources.pri"]
    a_mk --> a_pri["✏️ exe folder resources.pri"]
    a_dpri --> a_reg["Windows sparse registration"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
  class a_own,a_dpri new
  class a_cmd,a_gen,a_mk,a_pri chg
```

<details><summary><b>How it flows</b> · 🆕 checks whether winapp wrote the existing resources.pri · ✏️ MakePri indexes Strings\*.resw and the manifest · 🆕 copies the PRI into .winapp\debug · ✏️ registration succeeds</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant W as winapp
  participant M as MakePri
  participant Win as Windows
  U->>W: create-debug-identity .\bin\App.exe
  W->>W: write .winapp\debug\appxmanifest.xml
  W->>M: index image assets only
  M-->>W: resources.pri (no strings)
  W->>W: copy resources.pri to bin\
  W->>Win: register sparse package from .winapp\debug
  Win-->>U: 0x80073B17 NamedResource Not Found
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant W as winapp
  participant M as MakePri
  participant Win as Windows
  U->>W: create-debug-identity .\bin\App.exe
  W->>W: 🆕 check bin\resources.pri against the ownership record
  W->>M: ✏️ assets + Strings\*.resw + debug manifest (or re-index the build's PRI)
  M-->>W: ✏️ resources.pri with strings, map named Package.debug
  W->>W: 🆕 copy to .winapp\debug\ and ✏️ bin\, write record
  W->>Win: register sparse package from .winapp\debug
  Win-->>U: ✏️ Package identity created
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

An app's manifest can say "look up my name in my string table" (`ms-resource:AppName`) instead of spelling the name out. Windows finds those strings in a compiled file called `resources.pri`. On main, `create-debug-identity` built that file from the images only, so Windows couldn't find the name and registration failed. This PR also compiles the app's `Strings\*.resw` files into it and puts a copy next to the debug manifest. If the app's own build already made a `resources.pri`, winapp keeps it and only adds what's missing. The catch: a `resources.pri` left by an older winapp's failed run looks like the build's own file, so that case still fails.
</details>

#### Before → after · recorded live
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

#### Tested live (things CI doesn't check)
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

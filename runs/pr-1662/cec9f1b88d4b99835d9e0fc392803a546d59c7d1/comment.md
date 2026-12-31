<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `cec9f1b` · re-checked the changes since `17750ef` · AI-generated, maintainers decide</sub>

This PR makes a failed `winapp run` say when the previously installed version of the app was already removed, so the developer knows to fix the error and run again. The one earlier blocking finding (the line was missing after the package name changed) is fixed, and the fix was confirmed live on this PR's portable exe at `cec9f1b`. No findings are open.

<details><summary>Since the last review (`17750ef` → `cec9f1b`)</summary>

The removal of the app registered under its old package name now counts as "the previous version was removed", for both manifest kinds. The unit test gains two "installed under another name" cases.

| Earlier finding | Status |
|---|---|
| The new line is missing when the app's package name changed since the last run | ✅ fixed: [`RemoveRegistrationOfAnotherIdentityAsync`](https://github.com/microsoft/winappCli/blob/cec9f1b88d4b99835d9e0fc392803a546d59c7d1/src/winapp-CLI/WinApp.Cli/Services/MsixService.Identity.cs#L1557) now reports whether it removed something, and the error adds the line when either removal happened ([L2908](https://github.com/microsoft/winappCli/blob/cec9f1b88d4b99835d9e0fc392803a546d59c7d1/src/winapp-CLI/WinApp.Cli/Services/MsixService.Identity.cs#L2908)). Same steps as before now show the line. |

![PR build: after renaming the package from RvDemoApp to RvDemoApp2, the failed run ends with the line saying the previous version was removed](https://github.com/microsoft/winappCli/blob/8552e71475d2d8d87330a4cb53a04acea3ab8ad6/pr-1662/cec9f1b-52892771740/r1-finding-1.png?raw=true)
</details>

#### Findings
None blocking ✅

#### What changed, for the user
<sub>From the review of `17750ef` · This push didn't change what users see in the main flow; it adds the same line in the rename case.</sub>
![winapp run: when Windows rejects the new build, the error now ends with a line saying the old app was removed](https://github.com/microsoft/winappCli/blob/c212099c47026534964d0afc13f85d499a9a0f68/pr-1662/17750ef-52873440650/r2-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: winapp run fails with the Windows error only, and the app is no longer installed](https://github.com/microsoft/winappCli/blob/c212099c47026534964d0afc13f85d499a9a0f68/pr-1662/17750ef-52873440650/r2-before-term.png?raw=true)

**After · this PR**

![PR: the same error, followed by "The previous version of the app was removed before this failed"](https://github.com/microsoft/winappCli/blob/c212099c47026534964d0afc13f85d499a9a0f68/pr-1662/17750ef-52873440650/r2-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>From the review of `17750ef` · Same components and flow; only the old-name removal now feeds the existing error line.</sub>
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["winapp run"] --> b_layout["Loose layout builder<br/>(MsixService)"]
    b_layout --> b_other["Remove registration<br/>under old package name"]
    b_layout --> b_unreg["Remove installed version"]
    b_layout --> b_reg["Register new layout"]
    b_reg --> b_err["Error message<br/>(Windows text only)"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["winapp run"] --> a_layout["Loose layout builder<br/>(MsixService)"]
    a_layout --> a_other["Remove registration<br/>under old package name"]
    a_layout --> a_replace["🆕 Replace registration<br/>remove, then register"]:::new
    a_replace --> a_unreg["Remove installed version"]
    a_replace --> a_reg["Register new layout"]
    a_reg --> a_err["✏️ Error message<br/>+ 'previous version was removed'"]:::chg
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · ✏️ winapp keeps whether it removed the installed version · 🆕 a failed registration adds "the previous version was removed"</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as Developer
  participant R as winapp run
  participant W as Windows
  U->>R: winapp run .\app
  R->>W: remove installed version
  W-->>R: removed
  R->>W: register new layout
  W-->>R: fails (missing framework)
  R-->>U: Windows error only, exit 1
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as Developer
  participant R as winapp run
  participant W as Windows
  U->>R: winapp run .\app
  R->>W: remove installed version
  W-->>R: removed (✏️ result now kept)
  R->>W: register new layout
  W-->>R: fails (missing framework)
  R-->>U: Windows error + 🆕 "previous version was removed", exit 1
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

`winapp run` installs your app for testing by first removing the copy that is already installed and then registering the new build. If Windows rejects the new build, for example because the manifest asks for a framework that isn't installed, the old copy is already gone. Before this PR the error only showed Windows' reason, so it looked like nothing had changed. Now, when winapp did remove the old copy, the error adds one line saying so and telling you to fix the error and run again. App data is still kept, the same as before.
</details>

#### Before → after · recorded live
<sub>The earlier finding's exact steps on this PR's portable exe: register RvDemoApp, rename it to RvDemoApp2 and add a framework dependency that isn't installed, run `winapp run .\app --no-launch`, then list installed packages</sub>

**After · this PR · portable exe**

[![After · this PR · portable exe: PR portable exe: Get-AppxPackage shows RvDemoApp; manifest swapped to Identity Name RvDemoApp2 with a missing framework dependency; winapp run .\app --no-launch fails with 0x80073D19 and ends with 'The previous version of the app was removed before this failed...'; Get-AppxPackage then lists nothing](https://github.com/microsoft/winappCli/blob/8552e71475d2d8d87330a4cb53a04acea3ab8ad6/pr-1662/cec9f1b-52892771740/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/8552e71475d2d8d87330a4cb53a04acea3ab8ad6/pr-1662/cec9f1b-52892771740/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 30 s)](https://github.com/microsoft/winappCli/blob/8552e71475d2d8d87330a4cb53a04acea3ab8ad6/pr-1662/cec9f1b-52892771740/r1-after.mp4?raw=true)</sub>

<details><summary>Earlier: Before → after · recorded live · `17750ef` (full review)</summary>

<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: RvDemoApp installed: True - winapp run .\app --no-launch fails with the missing-framework error and no extra line - RvDemoApp installed: False](https://github.com/microsoft/winappCli/blob/c212099c47026534964d0afc13f85d499a9a0f68/pr-1662/17750ef-52873440650/r2-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/c212099c47026534964d0afc13f85d499a9a0f68/pr-1662/17750ef-52873440650/r2-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 23 s)](https://github.com/microsoft/winappCli/blob/c212099c47026534964d0afc13f85d499a9a0f68/pr-1662/17750ef-52873440650/r2-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: RvDemoApp installed: True - winapp run .\app --no-launch fails with the same error plus 'The previous version of the app was removed before this failed...' - RvDemoApp installed: False](https://github.com/microsoft/winappCli/blob/c212099c47026534964d0afc13f85d499a9a0f68/pr-1662/17750ef-52873440650/r2-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/c212099c47026534964d0afc13f85d499a9a0f68/pr-1662/17750ef-52873440650/r2-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 31 s)](https://github.com/microsoft/winappCli/blob/c212099c47026534964d0afc13f85d499a9a0f68/pr-1662/17750ef-52873440650/r2-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: MSIX alias: removal refused (0x80073D19), registration fails, no extra line, RvDemoApp installed: True](https://github.com/microsoft/winappCli/blob/c212099c47026534964d0afc13f85d499a9a0f68/pr-1662/17750ef-52873440650/r2-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/c212099c47026534964d0afc13f85d499a9a0f68/pr-1662/17750ef-52873440650/r2-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 26 s)](https://github.com/microsoft/winappCli/blob/c212099c47026534964d0afc13f85d499a9a0f68/pr-1662/17750ef-52873440650/r2-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: MSIX alias: same as main by design: removal refused, registration fails, no extra line (correct since nothing was removed), RvDemoApp installed: True](https://github.com/microsoft/winappCli/blob/c212099c47026534964d0afc13f85d499a9a0f68/pr-1662/17750ef-52873440650/r2-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/c212099c47026534964d0afc13f85d499a9a0f68/pr-1662/17750ef-52873440650/r2-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 25 s)](https://github.com/microsoft/winappCli/blob/c212099c47026534964d0afc13f85d499a9a0f68/pr-1662/17750ef-52873440650/r2-after-msix.mp4?raw=true)</sub>


On this test machine, the MSIX-installed winapp can't remove or register any package (Windows returns 0x80073D19 on main and on the PR). The old app stays installed, so both builds correctly leave out the new line.
</details>
</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| Package name changed since the last run, then registration fails: the "previous version was removed" line is shown | ✅ | – |
| A good manifest still registers (no regression) | ✅ | – |

<details><summary>Earlier: Tested live (things CI doesn't check) · `17750ef` (full review)</summary>

| | Portable exe | MSIX install |
|---|---|---|
| Failed registration after a working install: error says the previous version was removed (main: no line) | ✅ | – |
| `--json`: the line is in the `Error` string | ✅ | – |
| Nothing installed or removed before: no extra line | ✅ | ✅ |
| Exit code unchanged (1) | ✅ | ✅ |
| Removal refused: no misleading line, app still installed | – | ✅ |
| Valid manifest still registers | ✅ | – |
| Package name changed + failed registration: line shown | ❌ | – |
</details>

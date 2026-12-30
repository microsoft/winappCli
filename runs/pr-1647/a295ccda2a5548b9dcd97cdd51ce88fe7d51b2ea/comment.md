<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `a295ccd` · tested with CI run 52829089608 · AI-generated, maintainers decide</sub>

#### Findings
None blocking ✅

No other findings. The publisher that winapp passes to the Sandbox comes from the same manifest that Windows registers, and Windows reports it unchanged, even for a publisher with commas like `CN=Contoso, O=Contoso Ltd, C=US`. So the new check can't refuse an app that launched before.

#### What changed, for the user
![On main, a second app with the same name from another publisher blocks the launch. On this PR, the check passes and winapp goes on to start the app.](https://github.com/microsoft/winappCli/blob/a786772caa1a3fcf14f47df403949263ad3ceee4/pr-1647/a295ccd-52844217693/r2-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: 2 development-mode packages named 'RvDupApp' are registered](https://github.com/microsoft/winappCli/blob/a786772caa1a3fcf14f47df403949263ad3ceee4/pr-1647/a295ccd-52844217693/r2-before-term.png?raw=true)

**After · this PR**

![PR: the check passes and winapp tries to start the app](https://github.com/microsoft/winappCli/blob/a786772caa1a3fcf14f47df403949263ad3ceee4/pr-1647/a295ccd-52844217693/r2-after-term.png?raw=true)
</details>

<sub>Windows Sandbox isn't available on the test machine. These runs call `winapp guest-launch` directly with two real packages named `RvDupApp`, one from `CN=PublisherA` and one from `CN=PublisherB`. That is the command `--on sandbox` runs inside the Sandbox. On this PR, the last step shows "Failed to launch application" only because the test accounts have no desktop shell to start apps. A single-package app fails the same way on main.</sub>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_run["winapp run --on sandbox<br/>(host)"] --> b_guest["guest-launch<br/>(inside Sandbox)"]
    b_dt["guest DevTools launch<br/>(--devtools on)"] --> b_check
    b_guest --> b_check["Registration check<br/>matches by name only"]
    b_check --> b_reg["Registered dev packages"]
    b_check --> b_launch["Launch by AUMID"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_run["winapp run --on sandbox<br/>(host)"] --> a_guest["✏️ guest-launch<br/>passes publisher"]:::chg
    a_dt["✏️ guest DevTools launch<br/>passes publisher"]:::chg --> a_check
    a_guest --> a_check["✏️ Registration check<br/>matches name + publisher"]:::chg
    a_check --> a_reg["Registered dev packages"]
    a_check --> a_launch["Launch by AUMID"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · ✏️ the check keeps only packages from your publisher · 🆕 so it goes on to launch instead of refusing</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant H as winapp (host)
  participant G as winapp guest-launch (Sandbox)
  participant W as Windows package list
  H->>G: launch RvDupApp, publisher CN=PublisherB, layout B
  G->>W: find dev packages named RvDupApp
  W-->>G: PublisherA (folder A), PublisherB (folder B)
  G-->>H: ✏️ refuse: 2 packages named RvDupApp
```

**After · this PR**

```mermaid
sequenceDiagram
  participant H as winapp (host)
  participant G as winapp guest-launch (Sandbox)
  participant W as Windows package list
  H->>G: launch RvDupApp, publisher CN=PublisherB, layout B
  G->>W: find dev packages named RvDupApp
  W-->>G: PublisherA (folder A), PublisherB (folder B)
  G->>G: ✏️ keep only publisher CN=PublisherB (1 match, folder B)
  G->>W: 🆕 launch RvDupApp_ntzkq7n8dfcx0!App
  G-->>H: started (PID)
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

`winapp run --on sandbox` installs your app in Windows Sandbox. Before it starts the app, it checks that exactly one copy of the app is installed, and that this copy came from your build folder. Windows treats two apps with the same name but different publishers as two separate apps, and keeps both. winapp compared only the name, so it counted two copies and refused to start yours. Now it compares both the name and the publisher, so only your app counts and it starts. The same check protects `--devtools on`, so that is fixed too.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: Portable exe on main: winapp guest-launch for RvDupApp publisher CN=PublisherB while CN=PublisherA's RvDupApp is also registered - refused: 2 development-mode packages named 'RvDupApp' are registered](https://github.com/microsoft/winappCli/blob/a786772caa1a3fcf14f47df403949263ad3ceee4/pr-1647/a295ccd-52844217693/r2-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/a786772caa1a3fcf14f47df403949263ad3ceee4/pr-1647/a295ccd-52844217693/r2-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 20 s)](https://github.com/microsoft/winappCli/blob/a786772caa1a3fcf14f47df403949263ad3ceee4/pr-1647/a295ccd-52844217693/r2-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Portable exe on PR: same command - registration check passes and winapp goes on to activate the app (activation fails only because the test user has no Explorer shell)](https://github.com/microsoft/winappCli/blob/a786772caa1a3fcf14f47df403949263ad3ceee4/pr-1647/a295ccd-52844217693/r2-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/a786772caa1a3fcf14f47df403949263ad3ceee4/pr-1647/a295ccd-52844217693/r2-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 24 s)](https://github.com/microsoft/winappCli/blob/a786772caa1a3fcf14f47df403949263ad3ceee4/pr-1647/a295ccd-52844217693/r2-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: MSIX alias on main: same command - refused with '2 development-mode packages'](https://github.com/microsoft/winappCli/blob/a786772caa1a3fcf14f47df403949263ad3ceee4/pr-1647/a295ccd-52844217693/r2-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/a786772caa1a3fcf14f47df403949263ad3ceee4/pr-1647/a295ccd-52844217693/r2-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 19 s)](https://github.com/microsoft/winappCli/blob/a786772caa1a3fcf14f47df403949263ad3ceee4/pr-1647/a295ccd-52844217693/r2-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: MSIX alias on PR: same command - check passes, reaches activation](https://github.com/microsoft/winappCli/blob/a786772caa1a3fcf14f47df403949263ad3ceee4/pr-1647/a295ccd-52844217693/r2-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/a786772caa1a3fcf14f47df403949263ad3ceee4/pr-1647/a295ccd-52844217693/r2-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 17 s)](https://github.com/microsoft/winappCli/blob/a786772caa1a3fcf14f47df403949263ad3ceee4/pr-1647/a295ccd-52844217693/r2-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| Another publisher's app with the same name is installed: main refuses, this PR passes the check and starts the launch | ✅ | ✅ |
| A publisher with commas and spaces (`CN=Contoso, O=Contoso Ltd, C=US`) still passes the check | ✅ | – |
| Still refuses when no app from your publisher is installed, and the message names the publisher | ✅ | – |
| Still refuses when your app is installed from a different folder | ✅ | – |
| App actually starts in a real `winapp run --on sandbox` (no Sandbox on the test machine; it also blocks app start) | – | – |

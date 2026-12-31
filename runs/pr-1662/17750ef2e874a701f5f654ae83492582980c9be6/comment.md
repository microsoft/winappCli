<!-- winapp-reviewer v1 -->
### 🤖 AI review · ⚠️ 1 blocking finding
**Next →** @nmetulev fix 1 finding. Maintainers: nothing yet.

<sub>Reviewed `17750ef` · tested with CI run 52868162126 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

**🟠 Blocking** · The new line is missing when the app's package name changed since the last run · [`MsixService.Identity.cs:305`](https://github.com/microsoft/winappCli/blob/17750ef2e874a701f5f654ae83492582980c9be6/src/winapp-CLI/WinApp.Cli/Services/MsixService.Identity.cs#L305) <!-- finding F1 -->
<details><summary>Show me · why it matters · smallest fix</summary>

![PR build: after renaming the package, the old app is removed but the error has no line saying so](https://github.com/microsoft/winappCli/blob/c212099c47026534964d0afc13f85d499a9a0f68/pr-1662/17750ef-52873440650/r2-finding-1.png?raw=true)

Reproduced on this PR's portable exe:

```console
> winapp run .\app --no-launch          # registers RvDemoApp
  (change <Identity Name="RvDemoApp"> to "RvDemoApp2" and add a framework dependency that isn't installed)
> winapp run .\app --no-launch
❌ Failed to launch application: Failed to register package: ...
Windows cannot install package RvDemoApp2_1.0.0.0_x64__... because this package depends on a framework that could not be found. ... (0x80073D19)
> Get-AppxPackage RvDemoApp             # nothing: the old app is gone
```

Expected: the error ends with "The previous version of the app was removed before this failed. Fix the error above and run again to reinstall it."

**Why it matters:** when the package name changed (a rename, or turning on `--unique-identity` for the first time), `winapp run` first removes the app registered under the old name ([`RemoveRegistrationOfAnotherIdentityAsync`](https://github.com/microsoft/winappCli/blob/17750ef2e874a701f5f654ae83492582980c9be6/src/winapp-CLI/WinApp.Cli/Services/MsixService.Identity.cs#L1556)). The new check only looks at whether removing the *new* name removed something, which is false here. So the developer loses the app without the line this PR adds.

**Smallest fix:** make `RemoveRegistrationOfAnotherIdentityAsync` return whether it removed anything. Pass that into `ReplaceRegistrationAsync` from both call sites ([L305](https://github.com/microsoft/winappCli/blob/17750ef2e874a701f5f654ae83492582980c9be6/src/winapp-CLI/WinApp.Cli/Services/MsixService.Identity.cs#L305), [L486](https://github.com/microsoft/winappCli/blob/17750ef2e874a701f5f654ae83492582980c9be6/src/winapp-CLI/WinApp.Cli/Services/MsixService.Identity.cs#L486)) and use `when (removedExisting || removedOtherIdentity)` at [L2904](https://github.com/microsoft/winappCli/blob/17750ef2e874a701f5f654ae83492582980c9be6/src/winapp-CLI/WinApp.Cli/Services/MsixService.Identity.cs#L2904). Add one case to the existing DataRow test.
</details>

- [ ] 👍 useful <!-- wr-rate 1 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
- [ ] 😕 unsure <!-- wr-rate 1 unsure -->

#### What changed, for the user
![winapp run: when Windows rejects the new build, the error now ends with a line saying the old app was removed](https://github.com/microsoft/winappCli/blob/c212099c47026534964d0afc13f85d499a9a0f68/pr-1662/17750ef-52873440650/r2-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: winapp run fails with the Windows error only, and the app is no longer installed](https://github.com/microsoft/winappCli/blob/c212099c47026534964d0afc13f85d499a9a0f68/pr-1662/17750ef-52873440650/r2-before-term.png?raw=true)

**After · this PR**

![PR: the same error, followed by "The previous version of the app was removed before this failed"](https://github.com/microsoft/winappCli/blob/c212099c47026534964d0afc13f85d499a9a0f68/pr-1662/17750ef-52873440650/r2-after-term.png?raw=true)
</details>

#### What changed in the code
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

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| Failed registration after a working install: error says the previous version was removed (main: no line) | ✅ | – |
| `--json`: the line is in the `Error` string | ✅ | – |
| Nothing installed or removed before: no extra line | ✅ | ✅ |
| Exit code unchanged (1) | ✅ | ✅ |
| Removal refused: no misleading line, app still installed | – | ✅ |
| Valid manifest still registers | ✅ | – |
| Package name changed + failed registration: line shown | ❌ | – |

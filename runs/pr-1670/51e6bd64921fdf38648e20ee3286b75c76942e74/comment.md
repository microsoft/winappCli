<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `51e6bd6` · tested with CI run 52900894520 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 2 minor finding(s)</summary>

- When both attempts fail, the new hint suggests `--property WindowsPackageType=None`. That doesn't fit `create-debug-identity` (no `--property`), folder-mode `winapp run` (ignored there) or runtime installs. Seen live: a manifest needing OS 10.0.65000 printed the real cause ("not compatible with the device") and then blamed the logon session. Optional fix: show the hint only for a project run, or use wording that applies to every command, such as "run winapp from your own sign-in" · [`PackageRegistrationService.cs:656`](https://github.com/microsoft/winappCli/blob/51e6bd64921fdf38648e20ee3286b75c76942e74/src/winapp-CLI/WinApp.Cli/Services/PackageRegistrationService.cs#L656-L663) <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
- The PowerShell retry starts its own process (about 100 lines) instead of using the existing `IProcessRunner`. The copy also doesn't wait for its output reads to finish after Ctrl+C. Optional cleanup · [`PackageRegistrationService.cs:893`](https://github.com/microsoft/winappCli/blob/51e6bd64921fdf38648e20ee3286b75c76942e74/src/winapp-CLI/WinApp.Cli/Services/PackageRegistrationService.cs#L893-L995) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
</details>

#### What changed, for the user
![On a logon where Windows blocks in-process package registration (0x80073D19), winapp run and unregister now succeed through PowerShell](https://github.com/microsoft/winappCli/blob/fcf8f805b86e9cbc6a85b49a4e358e296640547e/pr-1670/51e6bd6-53009043528/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main build's MSIX: winapp run fails with 0x80073D19, unregister finds nothing](https://github.com/microsoft/winappCli/blob/fcf8f805b86e9cbc6a85b49a4e358e296640547e/pr-1670/51e6bd6-53009043528/r1-before-msix-term.png?raw=true)

**After · this PR**

![PR build's MSIX: winapp run registers the app, unregister removes it](https://github.com/microsoft/winappCli/blob/fcf8f805b86e9cbc6a85b49a4e358e296640547e/pr-1670/51e6bd6-53009043528/r1-after-msix-term.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["winapp run / unregister /<br/>runtime install"] --> b_svc["PackageRegistrationService"]
    b_svc --> b_pm["WinRT PackageManager"]
    b_pm --> b_err["Error message<br/>0x80073D19, no retry"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["winapp run / unregister /<br/>runtime install"] --> a_svc["✏️ PackageRegistrationService<br/>checks for 0x80073D19"]:::chg
    a_svc --> a_pm["WinRT PackageManager"]
    a_svc --> a_ps["🆕 powershell.exe<br/>Add-AppxPackage / Remove-AppxPackage"]:::new
    a_svc --> a_err["✏️ Error message<br/>both errors + unpackaged-run hint"]:::chg
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🆕 on 0x80073D19 winapp retries with Add-AppxPackage / Remove-AppxPackage · ✏️ success is reported as before · 🆕 if both fail, both errors and a hint are shown</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant W as winapp
  participant PM as WinRT PackageManager
  U->>W: winapp run app1 --no-launch
  W->>PM: RegisterPackageAsync(AppxManifest.xml)
  PM-->>W: fails with 0x80073D19
  W-->>U: Failed to register package (0x80073D19)
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant W as winapp
  participant PM as WinRT PackageManager
  participant PS as powershell.exe
  U->>W: winapp run app1 --no-launch
  W->>PM: RegisterPackageAsync(AppxManifest.xml)
  PM-->>W: fails with 0x80073D19
  W->>PS: 🆕 Add-AppxPackage -Register (path in env var)
  PS-->>W: 🆕 exit 0
  W-->>U: ✏️ registered (AUMID ...)
  Note over W,U: 🆕 if PowerShell also fails: both errors + hint
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

winapp installs and registers app packages by calling a Windows API directly. In some sessions, for example when winapp was started with `runas` as another user, that API refuses with error 0x80073D19 ("a user was logged off"). The same install works when you run `Add-AppxPackage` in PowerShell. Now, only when winapp sees that specific error, it runs the same step through Windows PowerShell and continues. If that also fails, you see both error messages.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: Portable exe on main: winapp run app1 --no-launch registers, winapp unregister app1 removes (normal logon; no 0x80073D19)](https://github.com/microsoft/winappCli/blob/fcf8f805b86e9cbc6a85b49a4e358e296640547e/pr-1670/51e6bd6-53009043528/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/fcf8f805b86e9cbc6a85b49a4e358e296640547e/pr-1670/51e6bd6-53009043528/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 42 s)](https://github.com/microsoft/winappCli/blob/fcf8f805b86e9cbc6a85b49a4e358e296640547e/pr-1670/51e6bd6-53009043528/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Portable exe on PR: same steps, same output (no regression; fallback not triggered)](https://github.com/microsoft/winappCli/blob/fcf8f805b86e9cbc6a85b49a4e358e296640547e/pr-1670/51e6bd6-53009043528/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/fcf8f805b86e9cbc6a85b49a4e358e296640547e/pr-1670/51e6bd6-53009043528/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 40 s)](https://github.com/microsoft/winappCli/blob/fcf8f805b86e9cbc6a85b49a4e358e296640547e/pr-1670/51e6bd6-53009043528/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: MSIX alias on main: winapp run app1 --no-launch fails with 0x80073D19 'a user was logged off'; unregister finds nothing](https://github.com/microsoft/winappCli/blob/fcf8f805b86e9cbc6a85b49a4e358e296640547e/pr-1670/51e6bd6-53009043528/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/fcf8f805b86e9cbc6a85b49a4e358e296640547e/pr-1670/51e6bd6-53009043528/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 38 s)](https://github.com/microsoft/winappCli/blob/fcf8f805b86e9cbc6a85b49a4e358e296640547e/pr-1670/51e6bd6-53009043528/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: MSIX alias on PR: same steps; registers via the Add-AppxPackage fallback and unregisters via Remove-AppxPackage](https://github.com/microsoft/winappCli/blob/fcf8f805b86e9cbc6a85b49a4e358e296640547e/pr-1670/51e6bd6-53009043528/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/fcf8f805b86e9cbc6a85b49a4e358e296640547e/pr-1670/51e6bd6-53009043528/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 39 s)](https://github.com/microsoft/winappCli/blob/fcf8f805b86e9cbc6a85b49a4e358e296640547e/pr-1670/51e6bd6-53009043528/r1-after-msix.mp4?raw=true)</sub>

</details>

The portable exe didn't hit 0x80073D19 on the test machine, so those two clips look the same. They show that a normal logon works as before. The MSIX build did hit the error, so the MSIX clips show the fix.

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `winapp run <folder> --no-launch` and `winapp unregister` still work on a normal logon, no PowerShell retry | ✅ | – |
| `winapp run <folder> --no-launch` after 0x80073D19: main fails (exit 1), PR registers through `Add-AppxPackage` | – | ✅ |
| `winapp unregister` after 0x80073D19: main finds nothing or crashes with an unhandled `COMException` and leaves the package installed, PR removes it through `Remove-AppxPackage` | – | ✅ |
| The PR's `Add-AppxPackage` / `Remove-AppxPackage` commands work on a `[bracket]` path and fail with a non-zero exit on a bad path | ✅ | – |
| Both attempts fail: the error shows both messages (the hint is off, see F1) | – | ✅ |
| Real `runas` / `Start-Process -Credential` session, sparse registration, runtime `.msix` install | – | – |

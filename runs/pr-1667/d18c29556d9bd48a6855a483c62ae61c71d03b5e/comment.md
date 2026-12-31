<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `d18c295` · tested with CI run 52902404203 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 1 minor finding(s)</summary>

- Two other UI Automation actions still run on the caller's thread: `ScrollItemPattern.ScrollIntoView()` (the first try of `scroll-into-view`) and the `LegacyIAccessible` `SetValue` fallback aren't wrapped in `FocusingCall.Run`. They could hang the same way only if UI Automation also focuses the element for these two. Microsoft's docs name Invoke and SetValue, not these, so this is uncertain. Either wrap both the same way or add a comment confirming they never focus. [`UiAutomationService.cs:1250`](https://github.com/microsoft/winappCli/blob/d18c29556d9bd48a6855a483c62ae61c71d03b5e/src/winapp-CLI/WinApp.UIAutomation/Services/UiAutomationService.cs#L1250), [`UiAutomationService.ValueSetStrategy.cs:79`](https://github.com/microsoft/winappCli/blob/d18c29556d9bd48a6855a483c62ae61c71d03b5e/src/winapp-CLI/WinApp.UIAutomation/Services/UiAutomationService.ValueSetStrategy.cs#L79) <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["winapp ui invoke / set-value /<br/>focus / scroll"] --> b_svc["UiAutomationService"]
    b_svc --> b_thr["Caller's thread<br/>(may own a hidden window)"]
    b_thr --> b_uia["UI Automation pattern call<br/>(focuses element first)"]
    b_uia --> b_app["Target app"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["winapp ui invoke / set-value /<br/>focus / scroll"] --> a_svc["✏️ UiAutomationService<br/>wraps focusing calls"]
    a_svc --> a_fc["🆕 FocusingCall<br/>new thread, waits for it"]
    a_fc --> a_uia["UI Automation pattern call<br/>(focuses element first)"]
    a_uia --> a_app["Target app"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
  class a_svc chg
  class a_fc new
```

<details><summary><b>How it flows</b> · 🆕 focusing calls run on a new thread · ✏️ Windows' focus wait happens on a thread that owns no window, so it ends</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant C as Caller thread
  participant U as UI Automation
  participant W as Windows
  C->>U: Invoke()
  U->>W: set focus on target
  W-->>U: focus change refused
  U->>W: fake hotkey, wait on caller thread
  W-->>C: message sent to caller's hidden window
  Note over C: wait never ends
```

**After · this PR**

```mermaid
sequenceDiagram
  participant C as Caller thread
  participant F as 🆕 FocusingCall thread
  participant U as UI Automation
  participant W as Windows
  C->>F: 🆕 FocusingCall.Run(Invoke), Join
  F->>U: Invoke()
  U->>W: set focus on target
  W-->>U: focus change refused
  U->>W: ✏️ fake hotkey, wait on new thread (owns no window)
  W-->>F: wait ends after about 2 s
  F-->>C: 🆕 done (or rethrows the error)
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

Before Windows presses a button for UI Automation, it tries to move focus to that button. If Windows refuses, it waits for a signal on the thread that asked for the press. That wait could last forever when the thread also owned a hidden window, which happens after taking a screenshot. This PR runs each press, toggle, set-value, scroll and focus call on a fresh thread that owns no window, and waits for that thread to finish, so the wait always ends. Nothing changes in what `winapp ui` prints; programs that use the UI Automation package no longer get stuck.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: main portable exe: terminal runs winapp ui invoke CounterButton, get-value, set-value TextInput hello, toggle-on FeatureToggle, focus/invoke SubmitButton, get-value ResultDisplay; app on the right updates to 'Submitted: hello (Feature: On)'. No visible difference from AFTER is expected (no output change).](https://github.com/microsoft/winappCli/blob/7a9d79cc9fec6d778e57cb1d81eedd51754f3222/pr-1667/d18c295-53009047411/r2-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/7a9d79cc9fec6d778e57cb1d81eedd51754f3222/pr-1667/d18c295-53009047411/r2-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 25 s)](https://github.com/microsoft/winappCli/blob/7a9d79cc9fec6d778e57cb1d81eedd51754f3222/pr-1667/d18c295-53009047411/r2-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: PR portable exe: same commands, same output and app state as main.](https://github.com/microsoft/winappCli/blob/7a9d79cc9fec6d778e57cb1d81eedd51754f3222/pr-1667/d18c295-53009047411/r2-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/7a9d79cc9fec6d778e57cb1d81eedd51754f3222/pr-1667/d18c295-53009047411/r2-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 28 s)](https://github.com/microsoft/winappCli/blob/7a9d79cc9fec6d778e57cb1d81eedd51754f3222/pr-1667/d18c295-53009047411/r2-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: main MSIX alias: same commands, same results.](https://github.com/microsoft/winappCli/blob/7a9d79cc9fec6d778e57cb1d81eedd51754f3222/pr-1667/d18c295-53009047411/r2-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/7a9d79cc9fec6d778e57cb1d81eedd51754f3222/pr-1667/d18c295-53009047411/r2-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 28 s)](https://github.com/microsoft/winappCli/blob/7a9d79cc9fec6d778e57cb1d81eedd51754f3222/pr-1667/d18c295-53009047411/r2-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: PR MSIX alias: same commands, same results as main.](https://github.com/microsoft/winappCli/blob/7a9d79cc9fec6d778e57cb1d81eedd51754f3222/pr-1667/d18c295-53009047411/r2-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/7a9d79cc9fec6d778e57cb1d81eedd51754f3222/pr-1667/d18c295-53009047411/r2-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 28 s)](https://github.com/microsoft/winappCli/blob/7a9d79cc9fec6d778e57cb1d81eedd51754f3222/pr-1667/d18c295-53009047411/r2-after-msix.mp4?raw=true)</sub>

</details>

The clips look the same on purpose: this PR changes no output. They show that pressing, toggling, setting a value and focusing still work. The hang itself needs a caller thread that owns a window, which `winapp.exe` doesn't create, so it can't be shown through the CLI.

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `winapp ui invoke CounterButton` presses the button (count goes to 1) | ✅ | ✅ |
| `winapp ui set-value TextInput "hello"` sets the text | ✅ | ✅ |
| `winapp ui invoke FeatureToggle --action toggle-on` checks the box | ✅ | ✅ |
| `winapp ui focus` on a TextBox and on SubmitButton | ✅ | ✅ |
| `invoke SubmitButton` -> app shows `Submitted: hello (Feature: On)` | ✅ | ✅ |
| Same messages and exit codes as `main` for every command above | ✅ | ✅ |
| `scroll-into-view` still works | ✅ | – |
| No slowdown from the extra thread (130–400 ms per command, same as `main`) | ✅ | – |
| MSIX installs and the `winapp` alias runs the PR build | – | ✅ |
| `winapp ui scroll --to bottom` (sample window wasn't scrollable, so both builds stopped with "cannot scroll vertically") | – | – |
| The #1665 hang itself (needs a program using the package with a window-owning thread; can't be set up through `winapp.exe`) | – | – |

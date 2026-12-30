<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `6dd7fce` · tested with CI run 52829696536 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

The PR body asks maintainers to agree to partly reversing #1543 and #877 (winapp now sends a zero-distance mouse move so Windows lets `ui focus` switch windows). That is a policy call for a maintainer, not a code defect.

<details><summary>⚪ 2 minor finding(s)</summary>

- **The new "covered" check still clicks through some overlays.** It treats any window owned by the target as the target's own menu, wherever it sits. A borderless owned window over the button gets the click (checked live: `ui click Go -w <main>` pressed the panel's "Danger" button and exited 0, the same as on `main`, so not a regression), and dialogs drawn inside the app's own window (WinUI ContentDialog, flyouts, web modals) aren't caught either. Smallest fix: list both cases in the PR's known gaps and file a follow-up to check the element under the point with UI Automation, or allow owned popups only when the clicked element is inside them. · [`UiInjectionReporting.cs:35`](https://github.com/microsoft/winappCli/blob/6dd7fceb920b1737f819f8e37438daea38f1ff99/src/winapp-CLI/WinApp.Cli/Helpers/UiInjectionReporting.cs#L35) <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
- **The foreground_not_target docs still describe only the focus case.** The docs for `click`, `drag`, `touch`, `pen`, `scroll` and the desktop note still say `foreground_not_target` only means "focus couldn't be moved". It now also means "the window is disabled by a dialog" or "another window covers the point". The printed error already gives the right next step, so update the sentences in place. · [`docs/ui-automation.md:861`](https://github.com/microsoft/winappCli/blob/6dd7fceb920b1737f819f8e37438daea38f1ff99/docs/ui-automation.md#L861) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
</details>

#### What changed, for the user
![ui focus now works while you use another app, and a click under a dialog is refused instead of pressing the dialog's button](https://github.com/microsoft/winappCli/blob/717877099eca68e84188b5713ee6a6ab9fe88c3a/pr-1648/6dd7fce-52845724025/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![On main, ui focus and ui click exit 1 from the background; with the dialog open, ui click GoButton exits 0 but DeleteAll is pressed](https://github.com/microsoft/winappCli/blob/717877099eca68e84188b5713ee6a6ab9fe88c3a/pr-1648/6dd7fce-52845724025/r1-before-flow.png?raw=true)

**After · this PR**

![On this PR, ui focus and the click work from the background; with the dialog open, ui click GoButton exits 1 and Go stays the last pressed button](https://github.com/microsoft/winappCli/blob/717877099eca68e84188b5713ee6a6ab9fe88c3a/pr-1648/6dd7fce-52845724025/r1-after-flow.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_focus["ui focus"] --> b_fg["Foreground service<br/>asks Windows once"]
    b_input["ui click / hover / drag<br/>touch / pen / scroll"] --> b_gate["Foreground check<br/>target window in front?"]
    b_gate --> b_send["SendInput<br/>at the element's point"]
    b_send --> b_win["Whatever window is<br/>at that point"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_focus["✏️ ui focus<br/>asks for a retry"] --> a_fg["✏️ Foreground service<br/>zero-distance mouse move, asks again"]:::chg
    a_input["✏️ ui click / hover / drag<br/>touch / pen / scroll / send-keys"]:::chg --> a_gate["Foreground check<br/>target window in front?"]
    a_gate --> a_reach["🆕 Reachability check<br/>not minimized, no window on top"]:::new
    a_reach --> a_send["SendInput<br/>only if reachable"]
    a_send --> a_win["Target window<br/>or its own popup"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
  class a_focus chg
```

<details><summary><b>How it flows</b> · 🆕 ui focus retries with a zero-distance mouse move · 🆕 input commands check which window is at the point and send nothing if another window is on top</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant S as Background script
  participant W as winapp
  participant OS as Windows
  participant D as Dialog over Go
  S->>W: ui focus -w <app>
  W->>OS: SetForegroundWindow(app)
  OS-->>W: refused (another app is in use)
  W-->>S: exit 1 "not in the foreground"
  S->>W: ui click GoButton (dialog open)
  W->>OS: SendInput click at Go's point
  OS->>D: click lands on DeleteAll
  W-->>S: exit 0 "click on GoButton"
```

**After · this PR**

```mermaid
sequenceDiagram
  participant S as Background script
  participant W as winapp
  participant OS as Windows
  S->>W: ui focus -w <app>
  W->>OS: SetForegroundWindow(app)
  OS-->>W: refused
  W->>OS: 🆕 zero-distance mouse move, then ask again
  OS-->>W: ✏️ app is in front, exit 0
  S->>W: ui click GoButton (dialog open)
  W->>OS: 🆕 which window is at Go's point?
  W-->>S: 🆕 exit 1 "Another window is over the target", nothing sent
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

winapp clicks buttons by moving the real mouse, so the app has to be in front. When a script or agent ran winapp while you were typing in another app, Windows refused to bring the app forward, so `ui focus` failed and every click after it failed too. Now `ui focus` sends a mouse move of zero distance (the pointer doesn't move), which Windows counts as fresh input, and asks again; that works. Separately, if a dialog sat on top of the button you asked for, winapp used to click the dialog instead and say it worked. Now it checks which window is under that point first, and if it's a different window it sends nothing and tells you what's in the way.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: Notepad in front; a background script runs ui focus (exit 1) and ui click GoButton (exit 1); then opens the dialog and clicks GoButton: exit 0 but 'Last pressed: DeleteAll'](https://github.com/microsoft/winappCli/blob/717877099eca68e84188b5713ee6a6ab9fe88c3a/pr-1648/6dd7fce-52845724025/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/717877099eca68e84188b5713ee6a6ab9fe88c3a/pr-1648/6dd7fce-52845724025/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 30 s)](https://github.com/microsoft/winappCli/blob/717877099eca68e84188b5713ee6a6ab9fe88c3a/pr-1648/6dd7fce-52845724025/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same steps: ui focus exit 0, click Go lands; with the dialog open, click GoButton exits 1 'Another window is over the target', Status stays 'Last pressed: Go'](https://github.com/microsoft/winappCli/blob/717877099eca68e84188b5713ee6a6ab9fe88c3a/pr-1648/6dd7fce-52845724025/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/717877099eca68e84188b5713ee6a6ab9fe88c3a/pr-1648/6dd7fce-52845724025/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 28 s)](https://github.com/microsoft/winappCli/blob/717877099eca68e84188b5713ee6a6ab9fe88c3a/pr-1648/6dd7fce-52845724025/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same steps with the MSIX winapp alias on main: focus and click exit 1; covered click presses DeleteAll](https://github.com/microsoft/winappCli/blob/717877099eca68e84188b5713ee6a6ab9fe88c3a/pr-1648/6dd7fce-52845724025/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/717877099eca68e84188b5713ee6a6ab9fe88c3a/pr-1648/6dd7fce-52845724025/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 29 s)](https://github.com/microsoft/winappCli/blob/717877099eca68e84188b5713ee6a6ab9fe88c3a/pr-1648/6dd7fce-52845724025/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same steps with the MSIX winapp alias on the PR: focus and click work; covered click refused, Go stays last pressed](https://github.com/microsoft/winappCli/blob/717877099eca68e84188b5713ee6a6ab9fe88c3a/pr-1648/6dd7fce-52845724025/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/717877099eca68e84188b5713ee6a6ab9fe88c3a/pr-1648/6dd7fce-52845724025/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 28 s)](https://github.com/microsoft/winappCli/blob/717877099eca68e84188b5713ee6a6ab9fe88c3a/pr-1648/6dd7fce-52845724025/r1-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `ui focus` from a background process while Notepad is in front brings the app forward | ✅ | ✅ |
| `ui click Go` right after that focus presses Go | ✅ | ✅ |
| `ui click Go` with a dialog covering it (owned dialog and modal dialog): refused, DeleteAll not pressed | ✅ | ✅ |
| Covered click with `--json` returns `foreground_not_target`, exit 1 | – | ✅ |
| Click on a minimized window refused; `ui focus` restores it | – | ✅ |
| Click on an uncovered button still works | ✅ | ✅ |
| `ui click Go -w <main>` with a borderless owned panel over Go (minor finding F1; same as main) | ❌ | – |

<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `c8c514e` · re-checked the changes since `5c07ec1` · AI-generated, maintainers decide</sub>

This PR makes `winapp ui` screen-input commands (click, hover, drag, scroll, send-keys via send-input, touch, pen) refuse a minimized window. Before, they reported success while the input landed at the screen edge. Now they exit 1 and tell you to run `winapp ui focus -w <hwnd>` first. `ui drag` now also refuses when the window it would drop onto is minimized. Nothing blocks. Two minor findings from the last review are still open. The PR build was tested live on `c8c514e`, and the earlier review tested `main` and the MSIX on `5c07ec1`.

<details><summary>Since the last review (`5c07ec1` → `c8c514e`)</summary>

The new commit makes `ui drag` also check the window it drops onto. If that window is minimized, the drag is refused and the message names that window. Two unit tests cover the case.

| Earlier finding | Status |
|---|---|
| Unit tests can fail on a busy dev desktop | Still open: the minimized-window check is still stubbed only inside the new minimized-window tests, not in the shared test setup ([`UiInjectionReporting.cs:37`](https://github.com/microsoft/winappCli/blob/c8c514e8402323ef6bf5bd07332d7ac9897865ee/src/winapp-CLI/WinApp.Cli/Helpers/UiInjectionReporting.cs#L37)) |
| The restore command can name a window `ui focus` won't restore | Still open: the advice still prints the raw handle, which can now also be the drop window's ([`UiInjectionReporting.cs:65`](https://github.com/microsoft/winappCli/blob/c8c514e8402323ef6bf5bd07332d7ac9897865ee/src/winapp-CLI/WinApp.Cli/Helpers/UiInjectionReporting.cs#L65)) |
</details>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 2 minor finding(s)</summary>

- Unit tests can fail on a busy dev desktop: the input-command tests pass made-up window handles (like 4242) to the gate, which asks the real Windows API whether the window is minimized. To fix it, stub `UiErrors.s_isWindowMinimized = _ => false` in the `UiCommandTests` and `UiInjectionReportingTests` setup. [`UiInjectionReporting.cs:37`](https://github.com/microsoft/winappCli/blob/c8c514e8402323ef6bf5bd07332d7ac9897865ee/src/winapp-CLI/WinApp.Cli/Helpers/UiInjectionReporting.cs#L37) <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
- The restore command can name a window `ui focus` won't restore. When the minimized handle is a child window owned by another process, the printed `winapp ui focus -w <child>` refuses the host window. This is rare, and `main` already prints the same handle for an inactive window. A follow-up could print the top-level handle (`GetAncestor(hwnd, GA_ROOT)`) and fix both messages. [`UiInjectionReporting.cs:65`](https://github.com/microsoft/winappCli/blob/c8c514e8402323ef6bf5bd07332d7ac9897865ee/src/winapp-CLI/WinApp.Cli/Helpers/UiInjectionReporting.cs#L65) <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
</details>

#### What changed, for the user
<sub>From the review of `5c07ec1` · the main user-visible change (refusing input to a minimized window) is unchanged; the new drag case is shown in the recorded clip</sub>
![On a minimized window, main reports a click that never reaches the app; this PR refuses and tells you to run winapp ui focus](https://github.com/microsoft/winappCli/blob/8418ffa13a65f563f423b77f8781eec8b7e5fa5f/pr-1638/5c07ec1-52827515868/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: winapp ui click Go reports a click at (-31910, -31955) and the app still shows Clicks: 0](https://github.com/microsoft/winappCli/blob/8418ffa13a65f563f423b77f8781eec8b7e5fa5f/pr-1638/5c07ec1-52827515868/r1-before-term.png?raw=true)

**After · this PR**

![PR: winapp ui click Go says the window is minimized, no input was sent, run winapp ui focus -w](https://github.com/microsoft/winappCli/blob/8418ffa13a65f563f423b77f8781eec8b7e5fa5f/pr-1638/5c07ec1-52827515868/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>From the review of `5c07ec1` · same components; drag now also passes its drop window to the existing check</sub>
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["ui click / hover / drag / touch / pen<br/>scroll --wheel / send-keys --via send-input"] --> b_gate["Foreground gate<br/>(TryEnsureForeground)"]
    b_gate --> b_guard["Foreground guard<br/>(is the window in front?)"]
    b_gate --> b_send["SendInput<br/>mouse / keyboard"]
    b_adv["search / inspect advice"] --> b_min["Minimized check<br/>(the window itself)"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["ui click / hover / drag / touch / pen<br/>scroll --wheel / send-keys --via send-input"] --> a_gate["✏️ Foreground gate<br/>also refuses a minimized window"]
    a_gate --> a_guard["Foreground guard<br/>(is the window in front?)"]
    a_gate --> a_min["✏️ Minimized check<br/>now checks the top-level window"]:::chg
    a_gate --> a_send["SendInput<br/>only when not minimized"]
    a_adv["search / inspect advice"] --> a_min
  end
  BEFORE ~~~ AFTER
  class a_gate chg
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🆕 the gate asks whether the top-level window is minimized · ✏️ refuses with exit 1 and a ui focus hint instead of sending input off screen</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant C as winapp ui click
  participant G as Foreground gate
  participant A as Minimized app
  U->>C: winapp ui click Go -a myapp
  C->>A: bring window forward (stays minimized)
  C->>G: is the window in front?
  G-->>C: yes, proceed
  C->>A: SendInput at (-31910, -31955), off screen
  C-->>U: "click on btn-..." exit 0, app got nothing
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant C as winapp ui click
  participant G as Foreground gate
  participant A as Minimized app
  U->>C: winapp ui click Go -a myapp
  C->>A: bring window forward (stays minimized)
  C->>G: is the window in front?
  G->>A: 🆕 is its top-level window minimized?
  G-->>C: ✏️ refuse: minimized
  C-->>U: ✏️ "is minimized ... run winapp ui focus -w <hwnd>" exit 1, no input sent
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

Windows moves a minimized window far off screen, to about (-32000, -32000). Before this PR, `winapp ui click` on a minimized app aimed the mouse there, said the click worked, and exited 0, but the app got nothing. Now every command that sends real mouse, touch, pen or keyboard input first checks whether the app's window is minimized. If it is, the command sends nothing, exits 1, and prints the `winapp ui focus -w <hwnd>` command that brings the window back. Commands that don't need the window on screen, like `ui invoke`, keep working.
</details>

#### Before → after · recorded live
<sub>PR build on `c8c514e`, portable exe. A test app has two windows, and the "Bin window" starts minimized. The clip runs `winapp ui drag DragItem DropBin -a <pid>` and gets a refusal that names the Bin window. It then runs the suggested `winapp ui focus -w <hwnd>`, which restores the window, and the same drag succeeds.</sub>

**After · this PR · portable exe**

[![After · this PR · portable exe: Two-window WinForms app, Bin window minimized: winapp ui drag DragItem DropBin is refused naming the Bin window (exit 1); winapp ui focus -w hwnd restores it; the same drag then succeeds with the cursor on DropBin](https://github.com/microsoft/winappCli/blob/3010d56afafa5f6fda761b29a2dde631d89d32ae/pr-1638/c8c514e-52871191214/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/3010d56afafa5f6fda761b29a2dde631d89d32ae/pr-1638/c8c514e-52871191214/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 36 s)](https://github.com/microsoft/winappCli/blob/3010d56afafa5f6fda761b29a2dde631d89d32ae/pr-1638/c8c514e-52871191214/r1-after.mp4?raw=true)</sub>

<details><summary>Earlier: Before → after · recorded live · `5c07ec1` (full review)</summary>

<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: App minimized; winapp ui click Go reports a click at (-31910,-31955), exit 0; search shows Clicks: 0; ui focus restores it; click then lands (Clicks: 1)](https://github.com/microsoft/winappCli/blob/8418ffa13a65f563f423b77f8781eec8b7e5fa5f/pr-1638/5c07ec1-52827515868/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/8418ffa13a65f563f423b77f8781eec8b7e5fa5f/pr-1638/5c07ec1-52827515868/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 39 s)](https://github.com/microsoft/winappCli/blob/8418ffa13a65f563f423b77f8781eec8b7e5fa5f/pr-1638/5c07ec1-52827515868/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same steps; winapp ui click Go refuses: window is minimized, no input sent, run winapp ui focus -w hwnd; after ui focus the click lands (Clicks: 1)](https://github.com/microsoft/winappCli/blob/8418ffa13a65f563f423b77f8781eec8b7e5fa5f/pr-1638/5c07ec1-52827515868/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/8418ffa13a65f563f423b77f8781eec8b7e5fa5f/pr-1638/5c07ec1-52827515868/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 42 s)](https://github.com/microsoft/winappCli/blob/8418ffa13a65f563f423b77f8781eec8b7e5fa5f/pr-1638/5c07ec1-52827515868/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same steps with the MSIX winapp alias on main: false click success, Clicks: 0, then focus + click = 1](https://github.com/microsoft/winappCli/blob/8418ffa13a65f563f423b77f8781eec8b7e5fa5f/pr-1638/5c07ec1-52827515868/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/8418ffa13a65f563f423b77f8781eec8b7e5fa5f/pr-1638/5c07ec1-52827515868/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 46 s)](https://github.com/microsoft/winappCli/blob/8418ffa13a65f563f423b77f8781eec8b7e5fa5f/pr-1638/5c07ec1-52827515868/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same steps with the MSIX winapp alias on the PR: minimized refusal with ui focus hint, then focus + click = 1](https://github.com/microsoft/winappCli/blob/8418ffa13a65f563f423b77f8781eec8b7e5fa5f/pr-1638/5c07ec1-52827515868/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/8418ffa13a65f563f423b77f8781eec8b7e5fa5f/pr-1638/5c07ec1-52827515868/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 40 s)](https://github.com/microsoft/winappCli/blob/8418ffa13a65f563f423b77f8781eec8b7e5fa5f/pr-1638/5c07ec1-52827515868/r1-after-msix.mp4?raw=true)</sub>

</details>
</details>

#### Tested live
| | Portable exe | MSIX install |
|---|---|---|
| `ui drag` onto a button in a minimized second window: refused, the message names that window, exit 1 | ✅ | – |
| The same drag with `--json`: error code `foreground_not_target`, exit 1 | ✅ | – |
| The suggested `ui focus -w <hwnd>`, then the same drag: succeeds | ✅ | – |
| `ui drag` with the source window minimized: still refused | ✅ | – |
| No regression: a drag between two visible windows, a drag to a coordinate, and `ui click` all still work | ✅ | – |

<sub>MSIX not re-tested: the new commit doesn't change packaging. It passed on `5c07ec1`.</sub>

<details><summary>Earlier: Tested live (things CI doesn't check) · `5c07ec1` (full review)</summary>

| | Portable exe | MSIX install |
|---|---|---|
| `ui click Go` on a minimized app: main says it clicked (exit 0, app shows 0 clicks); PR refuses with a `ui focus` hint (exit 1) | ✅ | ✅ |
| The suggested `ui focus` restores the window, then the click lands | ✅ | ✅ |
| PR: hover, scroll --wheel, drag, click --at, send-keys --via send-input, touch, pen all refuse a minimized window with the same message | ✅ | – |
| PR: `ui invoke` and default `ui send-keys` still work on a minimized window | ✅ | – |
| PR: `--json` gives `foreground_not_target` with the new message, exit 1 | ✅ | – |
| MSIX installs and its `winapp` alias runs the PR build | – | ✅ |
</details>

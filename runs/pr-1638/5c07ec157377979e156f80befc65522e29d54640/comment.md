<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `5c07ec1` · tested with CI run 52813834327 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 2 minor finding(s)</summary>

- Unit tests can fail on a busy dev desktop: the input-command tests pass made-up window handles (like 4242) to the gate, which now asks real Windows "is this minimized?". Stub `UiErrors.s_isWindowMinimized = _ => false` in `UiCommandTests` and `UiInjectionReportingTests` setup. [`UiInjectionReporting.cs:36`](https://github.com/microsoft/winappCli/blob/5c07ec157377979e156f80befc65522e29d54640/src/winapp-CLI/WinApp.Cli/Helpers/UiInjectionReporting.cs#L36) <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
- The restore command can name a window `ui focus` won't restore: when `-w` points at a child window owned by another process and its host is minimized, the printed `winapp ui focus -w <child>` refuses the host. Rare, and `main` already prints the same handle for an inactive window; printing the top-level handle (`GetAncestor(hwnd, GA_ROOT)`) in a follow-up would fix both messages. [`UiInjectionReporting.cs:61`](https://github.com/microsoft/winappCli/blob/5c07ec157377979e156f80befc65522e29d54640/src/winapp-CLI/WinApp.Cli/Helpers/UiInjectionReporting.cs#L61) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
</details>

#### What changed, for the user
![On a minimized window, main reports a click that never reaches the app; this PR refuses and tells you to run winapp ui focus](https://github.com/microsoft/winappCli/blob/8418ffa13a65f563f423b77f8781eec8b7e5fa5f/pr-1638/5c07ec1-52827515868/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: winapp ui click Go reports a click at (-31910, -31955) and the app still shows Clicks: 0](https://github.com/microsoft/winappCli/blob/8418ffa13a65f563f423b77f8781eec8b7e5fa5f/pr-1638/5c07ec1-52827515868/r1-before-term.png?raw=true)

**After · this PR**

![PR: winapp ui click Go says the window is minimized, no input was sent, run winapp ui focus -w](https://github.com/microsoft/winappCli/blob/8418ffa13a65f563f423b77f8781eec8b7e5fa5f/pr-1638/5c07ec1-52827515868/r1-after-term.png?raw=true)
</details>

#### What changed in the code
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

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `ui click Go` on a minimized app: main says it clicked (exit 0, app shows 0 clicks); PR refuses with a `ui focus` hint (exit 1) | ✅ | ✅ |
| The suggested `ui focus` restores the window, then the click lands | ✅ | ✅ |
| PR: hover, scroll --wheel, drag, click --at, send-keys --via send-input, touch, pen all refuse a minimized window with the same message | ✅ | – |
| PR: `ui invoke` and default `ui send-keys` still work on a minimized window | ✅ | – |
| PR: `--json` gives `foreground_not_target` with the new message, exit 1 | ✅ | – |
| MSIX installs and its `winapp` alias runs the PR build | – | ✅ |

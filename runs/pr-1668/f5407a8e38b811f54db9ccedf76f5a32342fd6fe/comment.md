<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `f5407a8` · tested with CI run 52900889189 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 2 minor finding(s)</summary>

- A real line break and a typed `\n` look the same in the new message. Notepad text `one`↵`two` with `--value 'one\ntwo'` prints `its value was "one\ntwo" (expected "one\ntwo")` (reproduced live). Optional fix: escape `\` as `\\` before escaping line breaks · [`UiWaitForCommand.cs:346`](https://github.com/microsoft/winappCli/blob/f5407a8e38b811f54db9ccedf76f5a32342fd6fe/src/winapp-CLI/WinApp.Cli/Commands/UiWaitForCommand.cs#L346) <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
- If every lookup until the timeout fails with "element not available", the message shows the value from the last poll that completed (about 100 ms old) instead of "not found". This needs a rare race, so a follow-up at most · [`UiWaitForCommand.cs:152`](https://github.com/microsoft/winappCli/blob/f5407a8e38b811f54db9ccedf76f5a32342fd6fe/src/winapp-CLI/WinApp.Cli/Commands/UiWaitForCommand.cs#L152) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
</details>

#### What changed, for the user
![When wait-for --value times out on an element that exists, the error now shows its actual value instead of "not found"](https://github.com/microsoft/winappCli/blob/1eee85394b9e73a1a28b167cc46c914a3f1bf356/pr-1668/f5407a8-53009039775/r2-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main build: every wait-for timeout says "not found"](https://github.com/microsoft/winappCli/blob/1eee85394b9e73a1a28b167cc46c914a3f1bf356/pr-1668/f5407a8-53009039775/r2-before-term.png?raw=true)

**After · this PR**

![PR build: timeouts on an existing element show its actual value](https://github.com/microsoft/winappCli/blob/1eee85394b9e73a1a28b167cc46c914a3f1bf356/pr-1668/f5407a8-53009039775/r2-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["winapp ui wait-for --value"] --> b_loop["Poll loop<br/>find element, read value"]
    b_loop --> b_uia["UI Automation<br/>target app"]
    b_loop --> b_err["Timeout error<br/>'not found' for every miss"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["winapp ui wait-for --value"] --> a_loop["✏️ Poll loop<br/>remembers last value it read"]
    a_loop --> a_uia["UI Automation<br/>target app"]
    a_loop --> a_err["✏️ Timeout error<br/>'found, but its value was …' or 'not found'"]
    a_err --> a_fmt["🆕 Value formatter<br/>one line, max 200 chars"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
  class a_loop,a_err chg
  class a_fmt new
```

<details><summary><b>How it flows</b> · 🆕 each poll remembers the value it read · ✏️ the timeout error reports that value instead of "not found"</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant W as wait-for
  participant A as App (UI Automation)
  U->>W: wait-for "Text Editor" --value "status=ready"
  loop every 100 ms until timeout
    W->>A: find element
    A-->>W: element
    W->>A: read value
    A-->>W: "status=loading" (no match)
  end
  W-->>U: 'Text Editor' not found after 1500ms
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant W as wait-for
  participant A as App (UI Automation)
  U->>W: wait-for "Text Editor" --value "status=ready"
  loop every 100 ms until timeout
    W->>A: find element
    A-->>W: element (🆕 or none: forget last value)
    W->>A: read value
    A-->>W: "status=loading" (🆕 remembered as last value)
  end
  W-->>U: ✏️ 'Text Editor' found, but its value was "status=loading" (expected "status=ready")
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

`winapp ui wait-for --value` waits until a control in an app shows a certain value, for example a status label that says "ready". Before this PR, it printed "not found" when it timed out, even when the control was right there and only showed a different value. You couldn't tell a wrong selector from a wrong value. Now the command remembers the last value it read. If the control was still there at the end, the error shows that value and what you expected. If the control was missing, the error still says "not found".
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: Terminal next to Notepad (status=loading): four wait-for commands (value mismatch, --contains, --property IsEnabled, missing element) all print 'not found'](https://github.com/microsoft/winappCli/blob/1eee85394b9e73a1a28b167cc46c914a3f1bf356/pr-1668/f5407a8-53009039775/r2-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/1eee85394b9e73a1a28b167cc46c914a3f1bf356/pr-1668/f5407a8-53009039775/r2-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 35 s)](https://github.com/microsoft/winappCli/blob/1eee85394b9e73a1a28b167cc46c914a3f1bf356/pr-1668/f5407a8-53009039775/r2-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same four commands: the first three print 'found, but its value/IsEnabled was ... (expected ...)'; the missing element still prints 'not found'](https://github.com/microsoft/winappCli/blob/1eee85394b9e73a1a28b167cc46c914a3f1bf356/pr-1668/f5407a8-53009039775/r2-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/1eee85394b9e73a1a28b167cc46c914a3f1bf356/pr-1668/f5407a8-53009039775/r2-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 32 s)](https://github.com/microsoft/winappCli/blob/1eee85394b9e73a1a28b167cc46c914a3f1bf356/pr-1668/f5407a8-53009039775/r2-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same four commands through the MSIX winapp alias on main: all print 'not found'](https://github.com/microsoft/winappCli/blob/1eee85394b9e73a1a28b167cc46c914a3f1bf356/pr-1668/f5407a8-53009039775/r2-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/1eee85394b9e73a1a28b167cc46c914a3f1bf356/pr-1668/f5407a8-53009039775/r2-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 36 s)](https://github.com/microsoft/winappCli/blob/1eee85394b9e73a1a28b167cc46c914a3f1bf356/pr-1668/f5407a8-53009039775/r2-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same four commands through the MSIX winapp alias on the PR build: the new 'found, but its value was' messages](https://github.com/microsoft/winappCli/blob/1eee85394b9e73a1a28b167cc46c914a3f1bf356/pr-1668/f5407a8-53009039775/r2-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/1eee85394b9e73a1a28b167cc46c914a3f1bf356/pr-1668/f5407a8-53009039775/r2-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 29 s)](https://github.com/microsoft/winappCli/blob/1eee85394b9e73a1a28b167cc46c914a3f1bf356/pr-1668/f5407a8-53009039775/r2-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| Value differs: shows actual and expected value (main said "not found") | ✅ | ✅ |
| `--contains` says "expected to contain" | ✅ | ✅ |
| `--property IsEnabled` names the property and its value | ✅ | ✅ |
| Missing element still says "not found" | ✅ | ✅ |
| Matching value still succeeds | ✅ | ✅ |
| `--json` timeout output unchanged | ✅ | – |
| Property with no value prints `(none)` | ✅ | – |
| Constrained selector (`--type Document`) uses the same message | ✅ | – |
| MSIX `winapp` alias runs the expected build | – | ✅ |
| Multi-line value vs typed `\n` prints distinguishably (minor finding) | ❌ | – |

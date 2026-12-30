<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `82e8035` · tested with CI run 52825083828 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 1 minor finding(s)</summary>

- `ui inspect` could hang if an app reports its controls' siblings in a loop (A → B → A). The new child listing (`ReadChildren`) follows "next sibling" to the end with no repeat check or cap; on `main` a loop through windowed controls ended when the walk reached a window it had seen. It needs a broken app (a loop of non-window controls already hangs on `main`), so a follow-up issue is enough: stop when a child repeats, or cap the count. [`UiAutomationService.cs:2915`](https://github.com/microsoft/winappCli/blob/82e803539ff463ccaed43fb5c0007d2961d1342c/src/winapp-CLI/WinApp.UIAutomation/Services/UiAutomationService.cs#L2915) <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
</details>

#### What changed, for the user
![On main, 20 runs of ui inspect miss the After button 9 times; on this PR, 0 times](https://github.com/microsoft/winappCli/blob/d67c4d10d23cd62037c04c53c0b95a92cc687231/pr-1628/82e8035-52841222874/r2-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main build: After button missing in 9 of 20 runs](https://github.com/microsoft/winappCli/blob/d67c4d10d23cd62037c04c53c0b95a92cc687231/pr-1628/82e8035-52841222874/r2-before-term.png?raw=true)

**After · this PR**

![PR build: After button missing in 0 of 20 runs](https://github.com/microsoft/winappCli/blob/d67c4d10d23cd62037c04c53c0b95a92cc687231/pr-1628/82e8035-52841222874/r2-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["winapp ui inspect -w"] --> b_walk["WalkTree<br/>reads one child, then asks for the next"]
    b_walk --> b_next["next-sibling step<br/>removed control: no next, rest lost"]:::del
    b_walk --> b_err["any vanished control<br/>fails the whole inspect"]:::del
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["winapp ui inspect -w"] --> a_walk["✏️ WalkTree<br/>drops only the subtree that vanished"]:::chg
    a_walk --> a_read["🆕 ReadChildren<br/>lists all children first"]:::new
    a_read --> a_last["🆕 IsLastChild<br/>re-lists up to 3 times if cut short"]:::new
    a_walk --> a_err["inspected element gone<br/>still fails with the same error"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🆕 children are listed before any is read · 🆕 a cut-short list is read again · ✏️ a vanished control drops only its own part · 🗑️ no more "next sibling" after the slow read</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant W as WalkTree
  participant A as App (UI Automation)
  W->>A: first child of window
  A-->>W: Before button
  W->>A: read Before, then next sibling
  A-->>W: Panel
  W->>A: read Panel's rows (slow)
  Note over A: Panel closes meanwhile
  W->>A: 🗑️ next sibling of Panel
  A-->>W: none, so After is lost (or a read fails and inspect errors)
```

**After · this PR**

```mermaid
sequenceDiagram
  participant W as WalkTree
  participant A as App (UI Automation)
  W->>A: 🆕 list all children of window first
  A-->>W: Before, Panel, After
  W->>A: 🆕 last child of window? (re-list if the list was cut short)
  W->>A: read Before, then Panel's rows
  Note over A: Panel closes meanwhile
  A-->>W: element not available
  W->>A: ✏️ is the window still there? yes, so drop only Panel
  W->>A: read After (still listed)
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

`winapp ui inspect` reads an app's window control by control. Before, it read one control, then asked "what comes next?". If that control had closed in the meantime (a panel that opens and closes, for example), Windows answered "nothing", so every control after it was silently left out, or a read failed and the whole command stopped with "Element is no longer accessible". Now it writes down the full list of controls first, then reads each one. If one disappears while it is being read, only that one is left out and the rest are still listed. If the window you asked for is itself gone, you still get the error.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: main portable exe: one inspect, then 20 runs of ui inspect -w hwnd --depth 40 against the flicker window; result: After button missing in 12 of 20 runs](https://github.com/microsoft/winappCli/blob/d67c4d10d23cd62037c04c53c0b95a92cc687231/pr-1628/82e8035-52841222874/r2-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/d67c4d10d23cd62037c04c53c0b95a92cc687231/pr-1628/82e8035-52841222874/r2-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 20 s)](https://github.com/microsoft/winappCli/blob/d67c4d10d23cd62037c04c53c0b95a92cc687231/pr-1628/82e8035-52841222874/r2-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: PR portable exe: same steps; After button missing in 0 of 20 runs](https://github.com/microsoft/winappCli/blob/d67c4d10d23cd62037c04c53c0b95a92cc687231/pr-1628/82e8035-52841222874/r2-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/d67c4d10d23cd62037c04c53c0b95a92cc687231/pr-1628/82e8035-52841222874/r2-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 20 s)](https://github.com/microsoft/winappCli/blob/d67c4d10d23cd62037c04c53c0b95a92cc687231/pr-1628/82e8035-52841222874/r2-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: main MSIX alias: same steps; After button missing in 13 of 20 runs](https://github.com/microsoft/winappCli/blob/d67c4d10d23cd62037c04c53c0b95a92cc687231/pr-1628/82e8035-52841222874/r2-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/d67c4d10d23cd62037c04c53c0b95a92cc687231/pr-1628/82e8035-52841222874/r2-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 20 s)](https://github.com/microsoft/winappCli/blob/d67c4d10d23cd62037c04c53c0b95a92cc687231/pr-1628/82e8035-52841222874/r2-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: PR MSIX alias: same steps; After button missing in 0 of 20 runs](https://github.com/microsoft/winappCli/blob/d67c4d10d23cd62037c04c53c0b95a92cc687231/pr-1628/82e8035-52841222874/r2-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/d67c4d10d23cd62037c04c53c0b95a92cc687231/pr-1628/82e8035-52841222874/r2-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 19 s)](https://github.com/microsoft/winappCli/blob/d67c4d10d23cd62037c04c53c0b95a92cc687231/pr-1628/82e8035-52841222874/r2-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| A panel (150 rows) that closes every 200 ms: the "After" button below it is always listed (main misses it in 9–13 of 20 runs and 5–6 of 12; PR in 0) | ✅ | ✅ |
| Panel with 60 rows, 80 runs: After button still listed (main left it out in 3) | ✅ | – |
| Same window: inspect never fails (0 failures on both builds; WPF keeps removed controls readable, so main's "Element is no longer accessible" failure did not reproduce and is covered only by unit tests) | ✅ | ✅ |
| Runs with the panel closed: output same as main | ✅ | – |
| A static window (Notepad) gives the same tree as `main` (27 elements) | ✅ | – |
| The MSIX alias runs the PR build | – | ✅ |

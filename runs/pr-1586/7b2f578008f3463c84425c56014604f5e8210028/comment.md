<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve. @azchohfi nothing required; optional minor follow-ups below.

<sub>Reviewed `7b2f578` · tested with this head's CI build · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 4 minor finding(s)</summary>

- Opening an element (from a comment, or by reopening the inspector) in the short window after a Hot Reload, before the next tree refresh, can move the selection off it. The snapshot taken on open marks the window's stale rows as current, so the next refresh may follow the wrong element. Fix: read `TapReactorRowsCurrent()` before taking the snapshot. Needs unusual timing, so it's a follow-up · [`DevToolsTap.Route1Read.inc:659`](https://github.com/microsoft/winappCli/blob/7b2f578008f3463c84425c56014604f5e8210028/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsTap.Route1Read.inc#L659) · [`DevToolsTap.Reactor.inc:294`](https://github.com/microsoft/winappCli/blob/7b2f578008f3463c84425c56014604f5e8210028/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsTap.Reactor.inc#L294) <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
- Removing the control before the selected one drops the selection instead of following it. Seen live: select `#addButton`, delete `resetButton` from `VStack(...)`, save → "The selected element is gone" while `#addButton` is still in the tree. main does the same, so not a regression · [`DevToolsWindow.PaneRows.inc:655`](https://github.com/microsoft/winappCli/blob/7b2f578008f3463c84425c56014604f5e8210028/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsWindow.PaneRows.inc#L655) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
- An unsaved comment draft for an element that was removed by the edit is restored into the control that now shows a different element. The same thing happens on `main`; this PR doesn't add a new way to hit it · [`DevToolsWindow.PaneRows.inc:452`](https://github.com/microsoft/winappCli/blob/7b2f578008f3463c84425c56014604f5e8210028/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsWindow.PaneRows.inc#L452) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F3 -->
  - [ ] 👍 useful <!-- wr-rate 3 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 3 down -->
  - [ ] 😕 unsure <!-- wr-rate 3 unsure -->
- A named element inside an *unnamed* container that moved isn't followed. The selection stays put and the footer explains why, as the PR describes · [`DevToolsTreeLayout.cpp:403`](https://github.com/microsoft/winappCli/blob/7b2f578008f3463c84425c56014604f5e8210028/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsTreeLayout.cpp#L403) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F4 -->
  - [ ] 👍 useful <!-- wr-rate 4 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 4 down -->
  - [ ] 😕 unsure <!-- wr-rate 4 unsure -->
</details>

#### What changed, for the user
![After a Hot Reload swaps two Reactor buttons, the #addButton row keeps its "+5" label and stays selected](https://github.com/microsoft/winappCli/blob/45c52cf32f68fa4c9ed9369e72e96381ca890994/pr-1586/7b2f578-52584072619/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: the selected #addButton row reads "Reset" and two rows say Reset](https://github.com/microsoft/winappCli/blob/45c52cf32f68fa4c9ed9369e72e96381ca890994/pr-1586/7b2f578-52584072619/r1-before-inspector.png?raw=true)

**After · this PR**

![PR: rows read #resetButton "Reset" then #addButton "+5", and the selection is on +5](https://github.com/microsoft/winappCli/blob/45c52cf32f68fa4c9ed9369e72e96381ca890994/pr-1586/7b2f578-52584072619/r1-after-inspector.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_hr["Hot Reload event"] --> b_tap["Reactor label cache"]
    b_tap --> b_ver["Relabel trigger<br/>only when the element set changes"]
    b_ver --> b_tree["Inspector tree rows"]
    b_tree --> b_sel["Selection<br/>kept on the old control"]
    b_sel --> b_pane["Details pane + comment drafts<br/>keyed by control"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_hr["Hot Reload event"] --> a_tap["Reactor label cache"]
    a_tap --> a_ver["✏️ Relabel trigger<br/>also when what a control shows changes"]
    a_ver --> a_tree["✏️ Inspector tree rows<br/>re-read rows that changed"]
    a_tree --> a_id["🆕 Element identity path<br/>keys, C# names, components"]
    a_id --> a_sel["✏️ Selection<br/>follows the element to its new control"]
    a_sel --> a_pane["✏️ Details pane + comment drafts<br/>move with the element"]
    a_sel --> a_rpc["🆕 Selection.picked event<br/>when the pick moves"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
  class a_id,a_rpc new
  class a_ver,a_tree,a_sel,a_pane chg
```

<details><summary><b>How it flows</b> · ✏️ a Hot Reload that changes what a control shows now relabels the rows · 🆕 the selection finds its element by identity and moves with it · 🆕 clients get Selection.picked when it moves</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant Dev as Developer
  participant App as Reactor app
  participant Tap as DevTools in the app
  participant Win as Inspector window
  Dev->>App: Save App.cs (swap +5 and Reset)
  App->>App: Reuse control A for Reset, control B for +5
  App->>Tap: hotReload event
  Tap->>Tap: Same element set, so no relabel
  Tap->>Win: Tree refresh by control
  Win->>Win: Row A keeps "#addButton", shows "Reset"
  Win->>Win: Selection stays on control A (now Reset)
```

**After · this PR**

```mermaid
sequenceDiagram
  participant Dev as Developer
  participant App as Reactor app
  participant Tap as DevTools in the app
  participant Win as Inspector window
  Dev->>App: Save App.cs (swap +5 and Reset)
  App->>App: Reuse control A for Reset, control B for +5
  App->>Tap: hotReload event
  Tap->>Win: ✏️ What A and B show changed, so relabel
  Win->>Win: ✏️ Re-read rows A and B: "#resetButton", "#addButton"
  Win->>Win: 🆕 Find #addButton by its identity path: now control B
  Win->>Win: ✏️ Move the selection and comment draft to B
  Win->>Tap: 🆕 Selection moved, so publish Selection.picked
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

Reactor (a C# UI library) reuses on-screen controls when you edit your code. If you swap two buttons and Hot Reload the change, Reactor keeps both controls and only changes what each one shows. The inspector labelled rows by control, so after the swap the `#addButton` row still sat on the first control, which now said "Reset". Your selection stayed on the wrong button too. With this PR, a change in what a control shows triggers a relabel. Each element also gets an identity built from its keys and C# names, so the selection moves with the element you picked.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: winapp run . --watch on a Reactor counter app. Click the #addButton row in the inspector, then Hot Reload an edit that swaps +5 and Reset. The #addButton row then reads "Reset", and the pane shows Reset's handler (App.cs:17).](https://github.com/microsoft/winappCli/blob/45c52cf32f68fa4c9ed9369e72e96381ca890994/pr-1586/7b2f578-52584072619/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/45c52cf32f68fa4c9ed9369e72e96381ca890994/pr-1586/7b2f578-52584072619/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 29 s)](https://github.com/microsoft/winappCli/blob/45c52cf32f68fa4c9ed9369e72e96381ca890994/pr-1586/7b2f578-52584072619/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same steps. Rows read #resetButton "Reset" then #addButton "+5". The selection, the pane (App.cs:16) and the in-app highlight follow +5.](https://github.com/microsoft/winappCli/blob/45c52cf32f68fa4c9ed9369e72e96381ca890994/pr-1586/7b2f578-52584072619/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/45c52cf32f68fa4c9ed9369e72e96381ca890994/pr-1586/7b2f578-52584072619/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 29 s)](https://github.com/microsoft/winappCli/blob/45c52cf32f68fa4c9ed9369e72e96381ca890994/pr-1586/7b2f578-52584072619/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same steps with the MSIX winapp alias on main: the #addButton row reads "Reset".](https://github.com/microsoft/winappCli/blob/45c52cf32f68fa4c9ed9369e72e96381ca890994/pr-1586/7b2f578-52584072619/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/45c52cf32f68fa4c9ed9369e72e96381ca890994/pr-1586/7b2f578-52584072619/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 30 s)](https://github.com/microsoft/winappCli/blob/45c52cf32f68fa4c9ed9369e72e96381ca890994/pr-1586/7b2f578-52584072619/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same steps with the MSIX winapp alias on the PR: the rows relabel, and the selection follows +5.](https://github.com/microsoft/winappCli/blob/45c52cf32f68fa4c9ed9369e72e96381ca890994/pr-1586/7b2f578-52584072619/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/45c52cf32f68fa4c9ed9369e72e96381ca890994/pr-1586/7b2f578-52584072619/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 30 s)](https://github.com/microsoft/winappCli/blob/45c52cf32f68fa4c9ed9369e72e96381ca890994/pr-1586/7b2f578-52584072619/r1-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| Swap two Reactor buttons with Hot Reload: rows keep their own labels (main: both read "Reset") | ✅ | ✅ |
| Same swap: selection, details pane and highlight follow the selected button | ✅ | ✅ |
| Swap back: selection follows #addButton back | – | ✅ |
| Swap with nothing selected: rows relabel | ✅ | – |
| `winapp run --watch --devtools on` attaches DevTools to a Reactor app | ✅ | ✅ |
| Delete the control before the selected one: selection follows (minor finding, same as main) | ❌ | – |

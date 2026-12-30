<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `1f3daf2` · re-checked the changes since `7b2f578` · AI-generated, maintainers decide</sub>

This PR makes the DevTools inspector keep up with Hot Reload in Reactor apps (Reactor: C#-only WinUI apps): row names refresh after every reload, and the selection follows the element you picked when Reactor shows it in a different WinUI control. It now also keeps the selection when you delete the control above the selected one. Nothing blocks. Three minor items remain; the delete case and the property filter were tested live on the PR build at `1f3daf2`, and the swap flows were tested live on `7b2f578`.

<details><summary>Since the last review (`7b2f578` → `1f3daf2`)</summary>

The new commits merge #1627 into this PR (keep the selection when the control before it is deleted; "Open in DevTools" right after a swap no longer jumps), and merge `main` while keeping the property filter when the selection follows its element.

| Earlier finding | Status |
|---|---|
| Opening an element right after a Hot Reload can move the selection off it | ✅ fixed: an open inspector no longer takes the snapshot that marked its stale rows current ([`DevToolsTap.Route1Read.inc:597`](https://github.com/microsoft/winappCli/blob/1f3daf2d86776bb74ea8641ea8b12e1a9d497ccf/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsTap.Route1Read.inc#L597)); checked in code, not live |
| Removing the control before the selected one drops the selection | ✅ fixed: seen live, `#addButton` is selected again after deleting `resetButton` ([`DevToolsWindow.PaneRows.inc:690`](https://github.com/microsoft/winappCli/blob/1f3daf2d86776bb74ea8641ea8b12e1a9d497ccf/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsWindow.PaneRows.inc#L690)) |
| An unsaved comment for a removed element comes back in the control that now shows another element | still open: `MoveCommentDrafts` is unchanged for this case ([`DevToolsWindow.PaneRows.inc:466`](https://github.com/microsoft/winappCli/blob/1f3daf2d86776bb74ea8641ea8b12e1a9d497ccf/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsWindow.PaneRows.inc#L466)) |
| A named element inside an unnamed container that moved isn't followed | still open, by design ([`DevToolsTreeLayout.cpp:403`](https://github.com/microsoft/winappCli/blob/1f3daf2d86776bb74ea8641ea8b12e1a9d497ccf/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsTreeLayout.cpp#L403)) |

![Seen live on the PR build: after deleting resetButton, Button #addButton is selected again in the inspector](https://github.com/microsoft/winappCli/blob/6e6fa56e42479714d136213bacfc52b710c3eaba/pr-1586/1f3daf2-52855185332/r1-after-f2.png?raw=true)
</details>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 3 minor finding(s)</summary>

- An unsaved comment draft for an element that was removed by the edit is restored into the control that now shows a different element. The same thing happens on `main`; this PR doesn't add a new way to hit it · [`DevToolsWindow.PaneRows.inc:466`](https://github.com/microsoft/winappCli/blob/1f3daf2d86776bb74ea8641ea8b12e1a9d497ccf/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsWindow.PaneRows.inc#L466) <!-- finding F3 -->
  - [ ] 👍 useful <!-- wr-rate 3 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 3 down -->
  - [ ] 😕 unsure <!-- wr-rate 3 unsure -->
- A named element inside an *unnamed* container that moved isn't followed. The selection stays put and the footer explains why, as the PR describes · [`DevToolsTreeLayout.cpp:403`](https://github.com/microsoft/winappCli/blob/1f3daf2d86776bb74ea8641ea8b12e1a9d497ccf/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsTreeLayout.cpp#L403) <!-- finding F4 -->
  - [ ] 👍 useful <!-- wr-rate 4 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 4 down -->
  - [ ] 😕 unsure <!-- wr-rate 4 unsure -->
- After you delete the control above the selected one, the selection comes back but the property filter you typed is cleared. Seen live: filter `Height` on `#addButton`, delete `resetButton` → `#addButton` is selected again with an empty filter box. After a swap the filter stays, as the PR body says. Fix: keep `g_propFilterRaw` in the removed-selection record before `ClearPropFilter()` and restore it when the selection is followed · [`DevToolsWindow.PaneRows.inc:696`](https://github.com/microsoft/winappCli/blob/1f3daf2d86776bb74ea8641ea8b12e1a9d497ccf/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsWindow.PaneRows.inc#L696) <sub>New since `7b2f578`.</sub> <!-- finding F5 -->
  - [ ] 👍 useful <!-- wr-rate 5 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 5 down -->
  - [ ] 😕 unsure <!-- wr-rate 5 unsure -->
</details>

#### What changed, for the user
<sub>From the review of `7b2f578` · The swap behavior users see is unchanged since this was recorded; the new delete fix is shown under Before → after</sub>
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
    b_hr["Hot Reload edit"] --> b_tap["DevTools engine<br/>reads Reactor names"]
    b_tap --> b_tree["Inspector tree rows<br/>redrawn only when controls are added or removed"]
    b_tree --> b_sel["Selection<br/>stays on the WinUI control"]
    b_sel --> b_gone["'Selected element is gone' notice"]
    b_sel --> b_props["Details pane + property filter"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_hr["Hot Reload edit"] --> a_tap["✏️ DevTools engine<br/>reads names, tells the inspector after every reload"]:::chg
    a_tap --> a_tree["✏️ Inspector tree rows<br/>relabeled after every reload"]:::chg
    a_tree --> a_id["🆕 Element identity<br/>path of keys, C# names, components"]:::new
    a_id --> a_sel["✏️ Selection<br/>follows its element to another control"]:::chg
    a_rm["🆕 Removed-selection memory<br/>waits for fresh names after a delete"]:::new --> a_sel
    a_sel --> a_props["✏️ Details pane<br/>filter and unsaved comment move along"]:::chg
    a_sel --> a_foot["🆕 Footer: 'It now shows …'"]:::new
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · deleting the control above the selected one: 🆕 the inspector remembers the element · ✏️ waits for names read after the delete · 🆕 selects the element in its new control</summary>

**Before · main**

```mermaid
sequenceDiagram
  actor Dev as Developer
  participant App as Reactor app
  participant Eng as DevTools engine
  participant Win as Inspector window
  Dev->>App: Save App.cs (delete resetButton above selected addButton)
  App->>App: Hot Reload removes the 2nd button, shows addButton in the 1st
  App->>Eng: Selected control left the tree
  Eng->>Win: Control gone
  Win->>Win: Clear selection, show "The selected element is gone"
  Eng->>Eng: Read new names
  Win-->>Dev: addButton still on screen, nothing selected
```

**After · this PR**

```mermaid
sequenceDiagram
  actor Dev as Developer
  participant App as Reactor app
  participant Eng as DevTools engine
  participant Win as Inspector window
  Dev->>App: Save App.cs (delete resetButton above selected addButton)
  App->>App: Hot Reload removes the 2nd button, shows addButton in the 1st
  App->>Eng: Selected control left the tree
  Eng->>Win: Control gone
  Win->>Win: 🆕 Remember the element's identity, show "gone" for now
  Eng->>Eng: ✏️ Read new names, note the tree epoch they describe
  Eng->>Win: ✏️ Names current (read after the removal)
  Win->>Win: 🆕 Find addButton in the other control and select it (comment draft moves too)
  Win-->>Dev: ✏️ addButton selected again
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

Reactor reuses WinUI controls: when you reorder or delete elements in C#, it often keeps the same buttons on screen and changes what they show. The inspector used to track the control, so after a reload it could show stale names or select the wrong thing. Now each element is identified by its path of keys and C# names, and the inspector moves the selection to whichever control shows that element. When the selected control is deleted, the inspector remembers the element and selects it again as soon as it has read names from after the delete.
</details>

#### Before → after · recorded live
<sub>PR build only, portable exe: select `#addButton`, filter properties by `Height`, delete `resetButton` from `VStack(...)`, save. The selection comes back to `#addButton` (on `main` and on `7b2f578` it was dropped).</sub>

**After · this PR · portable exe**

[![After · this PR · portable exe: Reactor app with the inspector open, #addButton selected and property filter 'Height' typed; App.cs edited to remove resetButton from VStack(...); after Hot Reload the tree shows only #addButton, still selected (filter box cleared)](https://github.com/microsoft/winappCli/blob/6e6fa56e42479714d136213bacfc52b710c3eaba/pr-1586/1f3daf2-52855185332/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/6e6fa56e42479714d136213bacfc52b710c3eaba/pr-1586/1f3daf2-52855185332/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 22 s)](https://github.com/microsoft/winappCli/blob/6e6fa56e42479714d136213bacfc52b710c3eaba/pr-1586/1f3daf2-52855185332/r1-after.mp4?raw=true)</sub>

<details><summary>Earlier: Before → after · recorded live · `7b2f578` (full review)</summary>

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
</details>

#### Tested live
| | Portable exe | MSIX install |
|---|---|---|
| Delete the control before the selected one (select `#addButton`, remove `resetButton`): selection follows the surviving button | ✅ | – |
| Same delete with a property filter typed: filter kept | ❌ filter cleared (minor) | – |
| Add `resetButton` back above `#addButton`: selection stays on `#addButton` | ✅ | – |
| Swap `#addButton` and `resetButton` with filter `Height` typed: selection follows `#addButton`, filter kept | ✅ | – |

<details><summary>Earlier: Tested live (things CI doesn't check) · `7b2f578` (full review)</summary>

| | Portable exe | MSIX install |
|---|---|---|
| Swap two Reactor buttons with Hot Reload: rows keep their own labels (main: both read "Reset") | ✅ | ✅ |
| Same swap: selection, details pane and highlight follow the selected button | ✅ | ✅ |
| Swap back: selection follows #addButton back | – | ✅ |
| Swap with nothing selected: rows relabel | ✅ | – |
| `winapp run --watch --devtools on` attaches DevTools to a Reactor app | ✅ | ✅ |
| Delete the control before the selected one: selection follows (minor finding, same as main) | ❌ | – |
</details>

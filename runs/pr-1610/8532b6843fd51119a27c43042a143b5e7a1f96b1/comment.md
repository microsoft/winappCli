<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve. @azchohfi nothing required.

<sub>Reviewed `8532b68` · tested with CI run 52421051292 · AI-generated, maintainers decide</sub>

#### Findings
None blocking ✅

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_win["DevTools window<br/>inspector show / hide"] --> b_sec["Component section"]
    b_sec --> b_poll["Render poll<br/>every 1 s"]
    b_sec --> b_cache["Last-shown copy<br/>kept from the last full read"]
    b_poll --> b_lines["Renders lines on screen"]
    b_cache --> b_lines
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_win["✏️ DevTools window<br/>hiding calls Hide, not Clear"] --> a_sec["✏️ Component section<br/>🆕 Hide resets the count"]
    a_sec --> a_poll["✏️ Render poll<br/>also updates the copy"]
    a_sec --> a_cache["🆕 DevToolsComponentShown<br/>last-shown copy with the latest count"]:::new
    a_poll --> a_cache
    a_poll --> a_lines["Renders lines on screen"]
    a_cache --> a_lines
  end
  BEFORE ~~~ AFTER
  class a_win,a_sec,a_poll chg
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · ✏️ each poll also updates the last-shown copy · ✏️ a same-element redraw shows the latest count · 🆕 hiding the inspector resets the count to 0</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant S as Component section
  participant C as Last-shown copy
  participant A as App (Reactor)
  S->>A: full read
  A-->>S: 1 render
  S->>C: save view (1 render)
  S->>A: poll every 1 s
  A-->>S: 3 renders (screen shows 3, copy still says 1)
  U->>S: pane rebuilt for the same element
  C-->>S: redraw copy: 1 render (count goes backwards)
  S->>A: full read, then shows 3 again
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant S as Component section
  participant C as Last-shown copy
  participant A as App (Reactor)
  S->>A: full read
  A-->>S: 1 render
  S->>C: save view (1 render)
  S->>A: poll every 1 s
  A-->>S: 3 renders
  S->>C: ✏️ poll also stores 3 renders in the copy
  U->>S: pane rebuilt for the same element
  C-->>S: ✏️ redraw copy: 3 renders (never older)
  U->>S: 🆕 inspector hidden: Hide resets copy and lines to 0
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

In a Reactor app, the DevTools inspector shows how many times a component has rendered since you opened it, and it refreshes that number every second. It also keeps a copy of what it last showed, so it can redraw right away when the pane is rebuilt. On `main`, that copy was only updated by a full read, not by the every-second refresh, so a redraw could briefly show an older, smaller number. A copy left over from before you closed the inspector could also briefly show the old session's count after you reopened it. Now the refresh also updates the copy, and closing the inspector resets it to zero, so the number never goes backwards.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: Open DevTools, select App, Plus one x3 (count 1 - 3), re-select App, close and reopen the inspector, select App (No renders), Plus one (1 render)](https://github.com/microsoft/winappCli/blob/6bfdfb5688712cb25e31451eee5b9d5fde2dcc56/pr-1610/8532b68-52640445632/r2-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/6bfdfb5688712cb25e31451eee5b9d5fde2dcc56/pr-1610/8532b68-52640445632/r2-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 70 s)](https://github.com/microsoft/winappCli/blob/6bfdfb5688712cb25e31451eee5b9d5fde2dcc56/pr-1610/8532b68-52640445632/r2-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same steps as before.mp4 on the PR build](https://github.com/microsoft/winappCli/blob/6bfdfb5688712cb25e31451eee5b9d5fde2dcc56/pr-1610/8532b68-52640445632/r2-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/6bfdfb5688712cb25e31451eee5b9d5fde2dcc56/pr-1610/8532b68-52640445632/r2-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 68 s)](https://github.com/microsoft/winappCli/blob/6bfdfb5688712cb25e31451eee5b9d5fde2dcc56/pr-1610/8532b68-52640445632/r2-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: MSIX winapp alias: open DevTools, select App, Plus one x2, close and reopen the inspector, select App, Plus one (1 render)](https://github.com/microsoft/winappCli/blob/6bfdfb5688712cb25e31451eee5b9d5fde2dcc56/pr-1610/8532b68-52640445632/r2-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/6bfdfb5688712cb25e31451eee5b9d5fde2dcc56/pr-1610/8532b68-52640445632/r2-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 60 s)](https://github.com/microsoft/winappCli/blob/6bfdfb5688712cb25e31451eee5b9d5fde2dcc56/pr-1610/8532b68-52640445632/r2-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same steps as before-msix.mp4 on the PR build](https://github.com/microsoft/winappCli/blob/6bfdfb5688712cb25e31451eee5b9d5fde2dcc56/pr-1610/8532b68-52640445632/r2-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/6bfdfb5688712cb25e31451eee5b9d5fde2dcc56/pr-1610/8532b68-52640445632/r2-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 56 s)](https://github.com/microsoft/winappCli/blob/6bfdfb5688712cb25e31451eee5b9d5fde2dcc56/pr-1610/8532b68-52640445632/r2-after-msix.mp4?raw=true)</sub>

</details>

<sub>Both builds look the same in these clips: on `main` the older count is replaced by the fresh read in less than one frame, so it can't be caught on video. Blocking the app to hold it on screen also freezes the inspector, because the inspector runs on the app's UI thread. The PR's unit test covers that exact difference.</sub>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| Reactor app: select a component, click 3 times; the Renders count only goes up (1 → 2 → 3) | ✅ | ✅ |
| Re-select the same `<App>` row: the count shown is the current one | ✅ | – |
| Editing a hook value never shows a lower count | ✅ | – |
| Hide and reopen the inspector: selection kept, count starts again at "No renders", then "1 render" after one click | ✅ | ✅ |
| Show `main`'s older count live (UIA sampling, 15 fps video, or blocking the UI thread) | – | – |

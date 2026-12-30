<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve. @azchohfi nothing required.

<sub>Reviewed `fb6ff67` · tested with this PR's CI build · AI-generated, maintainers decide</sub>

#### Findings
None blocking ✅

#### What changed, for the user
![The inspector keeps &lt;Target>'s render count after 2,100 other components render](https://github.com/microsoft/winappCli/blob/e9b546c513d5cac935e1d6d8396e143b2d6564f2/pr-1609/fb6ff67-52637512148/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: after 2,100 rows render, the selected Target shows "No renders since the inspector opened."](https://github.com/microsoft/winappCli/blob/e9b546c513d5cac935e1d6d8396e143b2d6564f2/pr-1609/fb6ff67-52637512148/r1-before-renders.png?raw=true)

**After · this PR**

![PR: after 2,100 rows render, the selected Target still shows "1 render since the inspector opened"](https://github.com/microsoft/winappCli/blob/e9b546c513d5cac935e1d6d8396e143b2d6564f2/pr-1609/fb6ff67-52637512148/r1-after-renders.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_ev["Reactor render event"] --> b_rc["Render count table"]
    b_rc --> b_cap["🗑️ 2048-component cap<br/>drops least recently rendered,<br/>even if still on screen"]:::del
    b_un["Reactor unmount event"] --> b_pr["Prune: drop components<br/>whose control is gone"]
    b_pr --> b_rc
    b_ins["Inspector closes"] --> b_clr["Clear table"]
    b_clr --> b_rc
    b_rc --> b_ui["Inspector Renders block"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_ev["Reactor render event"] --> a_rc["✏️ Render count table<br/>one entry per mounted component, no cap"]:::chg
    a_un["Reactor unmount event"] --> a_pr["Prune: drop components<br/>whose control is gone"]
    a_pr --> a_rc
    a_ins["Inspector closes"] --> a_clr["Clear table"]
    a_clr --> a_rc
    a_rc --> a_ui["Inspector Renders block"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🗑️ a full table no longer drops the component rendered longest ago · ✏️ every mounted component keeps its count until it unmounts</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant R as Reactor
  participant T as Render count table
  participant I as Inspector
  R->>T: ComponentRendered (component 2049)
  T->>T: 🗑️ table full: scan 2048 entries, drop the one rendered longest ago
  T->>T: add component 2049
  I->>T: renders of the selected component?
  T-->>I: 🗑️ dropped: "No renders since the inspector opened."
```

**After · this PR**

```mermaid
sequenceDiagram
  participant R as Reactor
  participant T as Render count table
  participant I as Inspector
  R->>T: ComponentRendered (component 2049)
  T->>T: ✏️ add component 2049, keep every other entry
  R->>T: ComponentUnmount
  T->>T: prune components whose control is gone
  I->>T: renders of the selected component?
  T-->>I: ✏️ its real count and last renders
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

When you select a Reactor component in the DevTools inspector, the Renders block tells you how often it re-rendered. To save memory, winapp kept counts for at most 2,048 components. In a big app (a list with a few thousand rows, say), a component that was still on screen but hadn't rendered for a while got pushed out, and the inspector wrongly said it never rendered. Now winapp keeps a count for every component that's on screen and drops it only when the component goes away or the inspector closes. Memory now grows with the number of components on screen, not with how long the app runs.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: Inspector on Target; click Target (1 render), then Render 2100 rows: Renders changes to 'No renders since the inspector opened.'](https://github.com/microsoft/winappCli/blob/e9b546c513d5cac935e1d6d8396e143b2d6564f2/pr-1609/fb6ff67-52637512148/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/e9b546c513d5cac935e1d6d8396e143b2d6564f2/pr-1609/fb6ff67-52637512148/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 20 s)](https://github.com/microsoft/winappCli/blob/e9b546c513d5cac935e1d6d8396e143b2d6564f2/pr-1609/fb6ff67-52637512148/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same steps: Renders keeps '1 render since the inspector opened' after 2,100 rows render](https://github.com/microsoft/winappCli/blob/e9b546c513d5cac935e1d6d8396e143b2d6564f2/pr-1609/fb6ff67-52637512148/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/e9b546c513d5cac935e1d6d8396e143b2d6564f2/pr-1609/fb6ff67-52637512148/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 19 s)](https://github.com/microsoft/winappCli/blob/e9b546c513d5cac935e1d6d8396e143b2d6564f2/pr-1609/fb6ff67-52637512148/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same steps with the MSIX winapp alias: 'No renders since the inspector opened.'](https://github.com/microsoft/winappCli/blob/e9b546c513d5cac935e1d6d8396e143b2d6564f2/pr-1609/fb6ff67-52637512148/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/e9b546c513d5cac935e1d6d8396e143b2d6564f2/pr-1609/fb6ff67-52637512148/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 21 s)](https://github.com/microsoft/winappCli/blob/e9b546c513d5cac935e1d6d8396e143b2d6564f2/pr-1609/fb6ff67-52637512148/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same steps with the MSIX winapp alias: keeps '1 render since the inspector opened'](https://github.com/microsoft/winappCli/blob/e9b546c513d5cac935e1d6d8396e143b2d6564f2/pr-1609/fb6ff67-52637512148/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/e9b546c513d5cac935e1d6d8396e143b2d6564f2/pr-1609/fb6ff67-52637512148/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 23 s)](https://github.com/microsoft/winappCli/blob/e9b546c513d5cac935e1d6d8396e143b2d6564f2/pr-1609/fb6ff67-52637512148/r1-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `winapp run` starts a Reactor app with DevTools connected | ✅ | ✅ |
| `winapp run` starts the sample app (non-Reactor) unpackaged and DevTools connects | ✅ | ✅ |
| DevTools window opens from the toolbar and loads the element tree | ✅ | ✅ |
| Selecting `<Target>` and clicking it shows "1 render since the inspector opened" | ✅ | ✅ |
| After 2,100 more components render, `<Target>` keeps "1 render" (main: "No renders since the inspector opened.") | ✅ | ✅ |
| Inspector stays responsive with 4,258 nodes | ✅ | ✅ |

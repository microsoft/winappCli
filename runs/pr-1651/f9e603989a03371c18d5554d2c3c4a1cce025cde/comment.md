<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `f9e6039` · tested with CI run 52833862778 · AI-generated, maintainers decide</sub>

#### Findings
None blocking ✅

#### What changed, for the user
![On main, collapsing the open ComboBox fails with "Selector matched 2 elements" and the list stays open; on this PR it collapses](https://github.com/microsoft/winappCli/blob/4004da82600dda8821b73a2e51656e2d36da8c81/pr-1651/f9e6039-52847339798/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: collapse lists the same ComboBox twice and fails; state stays Expanded](https://github.com/microsoft/winappCli/blob/4004da82600dda8821b73a2e51656e2d36da8c81/pr-1651/f9e6039-52847339798/r1-before-term.png?raw=true)

**After · this PR**

![PR: collapse runs; state is Collapsed](https://github.com/microsoft/winappCli/blob/4004da82600dda8821b73a2e51656e2d36da8c81/pr-1651/f9e6039-52847339798/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["winapp ui invoke ThemeBox<br/>--action collapse"] --> b_find["Explicit selector match<br/>(walks each app window)"]
    b_find --> b_tree["Window UI tree<br/>ComboBox in page + under popup"]
    b_find --> b_dedupe["Duplicate check<br/>only across different windows"]
    b_dedupe --> b_out["'Selector matched 2 elements'<br/>same ComboBox twice"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["winapp ui invoke ThemeBox<br/>--action collapse"] --> a_find["Explicit selector match<br/>(walks each app window)"]
    a_find --> a_tree["Window UI tree<br/>ComboBox in page + under popup"]
    a_find --> a_ids["🆕 Seen runtime IDs<br/>same element counted once"]:::new
    a_ids --> a_dedupe["Duplicate check<br/>across different windows"]
    a_dedupe --> a_out["✏️ One match<br/>collapse runs"]:::chg
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🆕 matching skips an element whose runtime ID it already saw · ✏️ one match, so collapse runs</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant W as winapp ui invoke
  participant M as Selector matching
  participant A as WinUI app
  U->>W: ThemeBox --action collapse
  W->>M: find unique match for ThemeBox
  M->>A: walk the window's UI tree
  A-->>M: ComboBox (page) and same ComboBox (popup)
  M-->>W: 2 matches (same window, not merged)
  W-->>U: Selector matched 2 elements (exit 1)
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant W as winapp ui invoke
  participant M as Selector matching
  participant A as WinUI app
  U->>W: ThemeBox --action collapse
  W->>M: find unique match for ThemeBox
  M->>A: walk the window's UI tree
  A-->>M: ComboBox (page) and same ComboBox (popup)
  M->>M: 🆕 skip a match whose runtime ID was already seen
  M-->>W: ✏️ 1 match
  W->>A: ✏️ collapse via ExpandCollapsePattern
  W-->>U: ✏️ performed collapse (exit 0)
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

`winapp ui` acts on a control only when your selector matches exactly one element. When a WinUI ComboBox is open, Windows lists that same ComboBox twice in the app's UI tree: once on the page and once under its drop-down list. winapp counted it twice, so `--action collapse` stopped with "Selector matched 2 elements" and you couldn't close the list by its ID. Now winapp remembers the runtime ID (the ID Windows gives each UI element) of every match and skips a repeat, so the open ComboBox counts once and collapse works. Two different controls still have different runtime IDs, so winapp still stops and lists both.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: main portable exe: winapp ui invoke ThemeBox --action expand opens the list; --action collapse fails with 'Selector matched 2 elements' (same ComboBox twice); get-property shows Expanded and the list stays open](https://github.com/microsoft/winappCli/blob/4004da82600dda8821b73a2e51656e2d36da8c81/pr-1651/f9e6039-52847339798/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/4004da82600dda8821b73a2e51656e2d36da8c81/pr-1651/f9e6039-52847339798/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 36 s)](https://github.com/microsoft/winappCli/blob/4004da82600dda8821b73a2e51656e2d36da8c81/pr-1651/f9e6039-52847339798/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: PR portable exe: same three commands; collapse performs via ExpandCollapsePattern and get-property shows Collapsed](https://github.com/microsoft/winappCli/blob/4004da82600dda8821b73a2e51656e2d36da8c81/pr-1651/f9e6039-52847339798/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/4004da82600dda8821b73a2e51656e2d36da8c81/pr-1651/f9e6039-52847339798/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 28 s)](https://github.com/microsoft/winappCli/blob/4004da82600dda8821b73a2e51656e2d36da8c81/pr-1651/f9e6039-52847339798/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: main MSIX alias: same three commands; collapse fails with 'Selector matched 2 elements', state Expanded, list open](https://github.com/microsoft/winappCli/blob/4004da82600dda8821b73a2e51656e2d36da8c81/pr-1651/f9e6039-52847339798/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/4004da82600dda8821b73a2e51656e2d36da8c81/pr-1651/f9e6039-52847339798/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 28 s)](https://github.com/microsoft/winappCli/blob/4004da82600dda8821b73a2e51656e2d36da8c81/pr-1651/f9e6039-52847339798/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: PR MSIX alias: same three commands; collapse works, state Collapsed](https://github.com/microsoft/winappCli/blob/4004da82600dda8821b73a2e51656e2d36da8c81/pr-1651/f9e6039-52847339798/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/4004da82600dda8821b73a2e51656e2d36da8c81/pr-1651/f9e6039-52847339798/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 34 s)](https://github.com/microsoft/winappCli/blob/4004da82600dda8821b73a2e51656e2d36da8c81/pr-1651/f9e6039-52847339798/r1-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `winapp ui invoke ThemeBox --action expand` opens the ComboBox (both builds) | ✅ | ✅ |
| `--action collapse` on the open ComboBox: fails on main ("matched 2 elements"), works on this PR | ✅ | ✅ |
| `ExpandCollapseState` afterwards: `Expanded` on main, `Collapsed` on this PR | ✅ | ✅ |
| Two different buttons matching `Button` (Counter Button, Submit Button) are still reported as ambiguous, and nothing is clicked | ✅ | ✅ |
| The MSIX installs and its `winapp` alias runs the PR build | – | ✅ |

<sub>The sample WinUI app has no ComboBox, so one was added to the local test copy of the app. The app ran unpackaged.</sub>

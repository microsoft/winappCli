<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve. @zateutsch nothing required.

<sub>Reviewed `daa4ff08` · tested with CI run 49699869949 · AI-generated, maintainers decide</sub>

#### Findings
None blocking ✅

#### What changed, for the user
![After typing "Width" in the property filter and selecting another element, main keeps the filter; this PR empties it and shows every property](https://github.com/microsoft/winappCli/blob/cf5a3366ae0194a388aede03ae40387a9ea91a74/pr-1562/daa4ff0-52411896182/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: TextBox selected, filter box still says Width, only Width properties shown](https://github.com/microsoft/winappCli/blob/cf5a3366ae0194a388aede03ae40387a9ea91a74/pr-1562/daa4ff0-52411896182/r1-before-filter.png?raw=true)

**After · this PR**

![this PR: TextBox selected, filter box empty, all properties shown](https://github.com/microsoft/winappCli/blob/cf5a3366ae0194a388aede03ae40387a9ea91a74/pr-1562/daa4ff0-52411896182/r1-after-filter.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_tree["Visual tree<br/>(select element)"] --> b_show["ShowPropsForNode<br/>(load properties)"]
    b_show --> b_state["Filter state<br/>(query text)"]
    b_box["Filter properties box"] --> b_sink["PropFilterSink<br/>(TextChanged)"]
    b_sink --> b_state
    b_state --> b_rows["Property rows"]
    b_gone["OnAppTreeChanged<br/>(selected element removed)"] --> b_show
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_tree["Visual tree<br/>(select element)"] --> a_show["✏️ ShowPropsForNode<br/>clears filter on a different element"]:::chg
    a_show --> a_clear["🆕 ClearPropFilter<br/>empties state and box"]:::new
    a_clear --> a_state["Filter state<br/>(query text)"]
    a_box["Filter properties box"] --> a_sink["✏️ PropFilterSink<br/>ignores echo of the clear"]:::chg
    a_sink --> a_state
    a_state --> a_rows["Property rows"]
    a_gone["✏️ OnAppTreeChanged<br/>also clears filter"]:::chg --> a_clear
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🆕 picking a different element runs ClearPropFilter · ✏️ the new element shows all properties · ✏️ the same element keeps the filter as typed</summary>

**Before · main**

```mermaid
sequenceDiagram
  actor User
  participant Box as Filter box
  participant Tree as Visual tree
  participant Pane as Properties pane
  User->>Box: type "Width"
  Box->>Pane: filter rows to "width"
  User->>Tree: select a different element
  Tree->>Pane: ShowPropsForNode(new element)
  Pane->>Pane: re-apply old filter "width"
  Pane-->>User: new element shows only Width rows, box still "Width"
```

**After · this PR**

```mermaid
sequenceDiagram
  actor User
  participant Box as Filter box
  participant Tree as Visual tree
  participant Pane as Properties pane
  User->>Box: type "Width"
  Box->>Pane: filter rows to "width"
  User->>Tree: select a different element
  Tree->>Pane: ShowPropsForNode(new element)
  Pane->>Box: 🆕 ClearPropFilter empties the box (its TextChanged is ignored)
  Pane-->>User: ✏️ new element shows all properties, box empty
  User->>Pane: ✏️ re-read same element (Set/Computed) keeps "Width" as typed
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

The DevTools window lists an element's properties and has a box to filter them. Before, if you filtered by "Width" and then clicked another element, the filter stayed on, so the new element looked like it had only a few properties. Now picking a different element empties the box and shows everything. Switching views on the same element (Computed ↔ Set) still keeps your filter, so you don't lose it while looking at one element.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: Open DevTools window, select Button #CounterButton, filter 'Width', select TextBox #InputTextBox: filter stays 'Width'](https://github.com/microsoft/winappCli/blob/cf5a3366ae0194a388aede03ae40387a9ea91a74/pr-1562/daa4ff0-52411896182/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/cf5a3366ae0194a388aede03ae40387a9ea91a74/pr-1562/daa4ff0-52411896182/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 21 s)](https://github.com/microsoft/winappCli/blob/cf5a3366ae0194a388aede03ae40387a9ea91a74/pr-1562/daa4ff0-52411896182/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same steps: selecting TextBox empties the filter and shows all properties](https://github.com/microsoft/winappCli/blob/cf5a3366ae0194a388aede03ae40387a9ea91a74/pr-1562/daa4ff0-52411896182/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/cf5a3366ae0194a388aede03ae40387a9ea91a74/pr-1562/daa4ff0-52411896182/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 9 s)](https://github.com/microsoft/winappCli/blob/cf5a3366ae0194a388aede03ae40387a9ea91a74/pr-1562/daa4ff0-52411896182/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same steps with the MSIX install: filter stays 'Width'](https://github.com/microsoft/winappCli/blob/cf5a3366ae0194a388aede03ae40387a9ea91a74/pr-1562/daa4ff0-52411896182/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/cf5a3366ae0194a388aede03ae40387a9ea91a74/pr-1562/daa4ff0-52411896182/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 10 s)](https://github.com/microsoft/winappCli/blob/cf5a3366ae0194a388aede03ae40387a9ea91a74/pr-1562/daa4ff0-52411896182/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same steps with the MSIX install: filter emptied, all properties shown](https://github.com/microsoft/winappCli/blob/cf5a3366ae0194a388aede03ae40387a9ea91a74/pr-1562/daa4ff0-52411896182/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/cf5a3366ae0194a388aede03ae40387a9ea91a74/pr-1562/daa4ff0-52411896182/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 8 s)](https://github.com/microsoft/winappCli/blob/cf5a3366ae0194a388aede03ae40387a9ea91a74/pr-1562/daa4ff0-52411896182/r1-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| Filter "Width" on a Button, then select another element: main keeps the filter (bug reproduced) | ✅ | ✅ |
| Same steps on this PR: box empties, all properties show | ✅ | ✅ |
| Same element, Computed → Set: filter kept with the typed casing | ✅ | – |
| New filter typed after the automatic clear still works | ✅ | ✅ |
| MSIX installs and the `winapp` alias runs the PR build | – | ✅ |
| Selected element removed from the app: filter cleared (sample can't remove elements) | – | – |

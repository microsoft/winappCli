<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve. @zateutsch nothing required (3 minor follow-ups below are optional).

<sub>Reviewed `17e631d` · tested with CI run 50863762479 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 3 minor finding(s)</summary>

- Restore can drop DevTools provenance after an `{x:Bind}` that can't be rebound. `captureoriginal` still records a held-original entry when `restoreKind` is `none`, so a later `Binding.restore` forgets the DevTools binding and `get-property` goes back to `Binding` with the old origin. Fix: record it only for `binding`/`rebind`. [`DevToolsTap.ElementCommands.inc:105`](https://github.com/microsoft/winappCli/blob/17e631dd2d24f36f17c02659d1e30c848fbd3d3f/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsTap.ElementCommands.inc#L98-L110) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
- An app's own binding can be credited to DevTools. Install records whatever binding is on the property after the write, so if an app's change callback rebinds the property right away, `get-property` labels the app's binding `DevTools`. Fix: record it only if it is the binding DevTools set. [`DevToolsTap.ElementCommands.inc:232`](https://github.com/microsoft/winappCli/blob/17e631dd2d24f36f17c02659d1e30c848fbd3d3f/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsTap.ElementCommands.inc#L231-L232) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
- A window-scoped `Binding.restore` can lose the DevTools label: when the restore replaces part of the tree (for example a binding on `ContentControl.Content`), the window-snapshot check skips the bookkeeping step, so `get-property` says `Binding` instead of `DevTools`. Only the label is wrong. Optional fix: skip the snapshot check for that step, or file a follow-up · [`DevToolsTap.ElementCommands.inc:129`](https://github.com/microsoft/winappCli/blob/17e631dd2d24f36f17c02659d1e30c848fbd3d3f/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsTap.ElementCommands.inc#L129) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F3 -->
  - [ ] 👍 useful <!-- wr-rate 3 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 3 down -->
  - [ ] 😕 unsure <!-- wr-rate 3 unsure -->
</details>

#### What changed, for the user
![After Binding.install, get-property shows DevTools as the source instead of the old XAML binding at MainWindow.xaml:47](https://github.com/microsoft/winappCli/blob/03c15214f197833fe1a272868a96c2fc2eb6ee9a/pr-1561/17e631d-52413595377/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: valueSource Binding, file=MainWindow.xaml line=47](https://github.com/microsoft/winappCli/blob/03c15214f197833fe1a272868a96c2fc2eb6ee9a/pr-1561/17e631d-52413595377/r1-before-term.png?raw=true)

**After · this PR**

![PR: valueSource DevTools, no file or line](https://github.com/microsoft/winappCli/blob/03c15214f197833fe1a272868a96c2fc2eb6ee9a/pr-1561/17e631d-52413595377/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cli["winapp devtools<br/>Binding.install / get-property"] --> b_tap["DevTools engine in the app"]
    b_tap --> b_inst["Binding install<br/>(SetBinding)"]
    b_tap --> b_read["Property reader"]
    b_read --> b_xaml["App's .xaml file<br/>(file and line)"]
    b_read --> b_out["get-property output<br/>valueSource: Binding"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cli["winapp devtools<br/>Binding.install / get-property"] --> a_tap["DevTools engine in the app"]
    a_tap --> a_inst["✏️ Binding install<br/>records the new binding"]:::chg
    a_inst --> a_reg["🆕 Installed-binding list<br/>(plus capture / restore notes)"]:::new
    a_tap --> a_read["✏️ Property reader<br/>checks the list"]:::chg
    a_reg --> a_read
    a_read --> a_xaml["App's .xaml file<br/>(skipped for DevTools bindings)"]
    a_read --> a_out["✏️ get-property output<br/>valueSource: DevTools"]:::chg
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🆕 install records the binding it set · 🆕 get-property checks that record · ✏️ output says DevTools with no file or line</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant C as winapp devtools
  participant E as DevTools engine
  participant X as App .xaml
  U->>C: call Binding.install prop=Text path=Vm.NewTitle
  C->>E: install binding
  E-->>C: state: bound
  U->>C: get-property CounterText Text
  C->>E: Property.get
  E->>X: look up file and line for the binding
  E-->>C: valueSource Binding, MainWindow.xaml:47
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant C as winapp devtools
  participant E as DevTools engine
  participant L as Installed-binding list
  U->>C: call Binding.install prop=Text path=Vm.NewTitle
  C->>E: install binding
  E->>L: 🆕 record element, property and binding handle
  E-->>C: state: bound
  U->>C: get-property CounterText Text
  C->>E: Property.get
  E->>L: 🆕 is this binding handle one DevTools installed?
  E-->>C: ✏️ valueSource DevTools, origin DevTools {Binding ...}, no file or line
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

DevTools can put a new data binding on a live control (`Binding.install`). Before this PR, `get-property` reported that binding as if it came from the app's XAML and pointed at a XAML file and line that never contained it, which sent people to the wrong place. Now DevTools records each binding it installs. When it reads the property back, it labels those bindings `DevTools` and leaves out the XAML location. Clearing the property, setting a literal, or capturing and restoring a binding updates that record.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: get-property, Binding.install, get-property, then --json fields: valueSource Binding and stale MainWindow.xaml:47](https://github.com/microsoft/winappCli/blob/03c15214f197833fe1a272868a96c2fc2eb6ee9a/pr-1561/17e631d-52413595377/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/03c15214f197833fe1a272868a96c2fc2eb6ee9a/pr-1561/17e631d-52413595377/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 33 s)](https://github.com/microsoft/winappCli/blob/03c15214f197833fe1a272868a96c2fc2eb6ee9a/pr-1561/17e631d-52413595377/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: same steps: valueSource DevTools, no file or line](https://github.com/microsoft/winappCli/blob/03c15214f197833fe1a272868a96c2fc2eb6ee9a/pr-1561/17e631d-52413595377/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/03c15214f197833fe1a272868a96c2fc2eb6ee9a/pr-1561/17e631d-52413595377/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 34 s)](https://github.com/microsoft/winappCli/blob/03c15214f197833fe1a272868a96c2fc2eb6ee9a/pr-1561/17e631d-52413595377/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: same steps through the MSIX alias: valueSource Binding, MainWindow.xaml:47](https://github.com/microsoft/winappCli/blob/03c15214f197833fe1a272868a96c2fc2eb6ee9a/pr-1561/17e631d-52413595377/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/03c15214f197833fe1a272868a96c2fc2eb6ee9a/pr-1561/17e631d-52413595377/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 34 s)](https://github.com/microsoft/winappCli/blob/03c15214f197833fe1a272868a96c2fc2eb6ee9a/pr-1561/17e631d-52413595377/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: same steps through the MSIX alias: valueSource DevTools, no file or line](https://github.com/microsoft/winappCli/blob/03c15214f197833fe1a272868a96c2fc2eb6ee9a/pr-1561/17e631d-52413595377/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/03c15214f197833fe1a272868a96c2fc2eb6ee9a/pr-1561/17e631d-52413595377/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 35 s)](https://github.com/microsoft/winappCli/blob/03c15214f197833fe1a272868a96c2fc2eb6ee9a/pr-1561/17e631d-52413595377/r1-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| After `Binding.install`, the `get-property` Text row shows `DevTools {Binding …}` (main shows a plain `{Binding …}`) | ✅ | ✅ |
| `get-property --json` shows `valueSource: DevTools` and no stale `MainWindow.xaml:47` | ✅ | ✅ |
| `HotReload.clearProperty` resets the row to `[Default]` | ✅ | ✅ |
| `set-property` with a literal over an installed binding shows `Literal [DevTools]` | – | ✅ |
| A second `Binding.install` shows the new path as DevTools | ✅ | – |
| The `winapp` alias runs the installed build | – | ✅ |
| Capture/restore with `{x:Bind}` (minor finding 1) | – | – |

<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `d801930` · tested with CI run 52836537757 · AI-generated, maintainers decide</sub>

#### Findings
None blocking ✅

#### What changed, for the user
![winapp devtools get-state now reports the real line of each Reactor hook instead of 0](https://github.com/microsoft/winappCli/blob/c14a697279282ef56aed7d0d6975ffc6e1b6d08d/pr-1654/d801930-52858224452/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![get-state on main: every hook has line 0 and the [?] hook has no line](media/r1-before-term.png)

**After · this PR**

![get-state on this PR: hooks on lines 16 and 17, and "[?] filter line 18"](media/r1-after-term.png)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cli["winapp devtools get-state"] --> b_tap["DevTools engine in the app<br/>(Reactor tap)"]
    b_tap --> b_named["Named hook builder<br/>sets line number only"]
    b_tap --> b_unidx["Unindexed hook builder<br/>sets line number only"]
    b_named --> b_json["JSON writer<br/>writes a number's text, 0 if empty"]
    b_unidx --> b_json
    b_json --> b_out["get-state output<br/>line: 0 for every hook"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cli["winapp devtools get-state"] --> a_tap["DevTools engine in the app<br/>(Reactor tap)"]
    a_tap --> a_named["✏️ Named hook builder"]:::chg
    a_tap --> a_unidx["✏️ Unindexed hook builder"]:::chg
    a_named --> a_helper["🆕 TapReactorSetHookLine<br/>sets number and text, skips 0"]:::new
    a_unidx --> a_helper
    a_helper --> a_json["JSON writer"]
    a_json --> a_out["✏️ get-state output<br/>real line, or no line field"]:::chg
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · ✏️ hook line is set as number and text · ✏️ output shows the real line, or leaves it out when unknown</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant C as winapp CLI
  participant T as DevTools engine (in app)
  participant W as JSON writer
  U->>C: winapp devtools get-state "#lt;Counter#gt;" --json
  C->>T: Reactor.component request
  T->>T: name hooks from Reactor's published names and lines
  T->>T: set hook "line" as a number only (no text)
  T->>W: serialize answer
  W-->>C: "line":0 (number text was empty)
  C-->>U: every hook on line 0, [?] hook with no line
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant C as winapp CLI
  participant T as DevTools engine (in app)
  participant W as JSON writer
  U->>C: winapp devtools get-state "#lt;Counter#gt;" --json
  C->>T: Reactor.component request
  T->>T: name hooks from Reactor's published names and lines
  T->>T: ✏️ TapReactorSetHookLine sets number and text, skips line 0
  T->>W: serialize answer
  W-->>C: ✏️ "line":16 (or no line field when unknown)
  C-->>U: ✏️ real hook lines, "[?] filter line 18"
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

`winapp devtools get-state` lists a Reactor component's hooks (its `UseState`, `UseRef` and similar calls). Reactor already tells DevTools which source line each hook is on, but the JSON said `"line": 0` for every hook, so a tool reading it couldn't jump to the code. The cause: the DevTools JSON writer prints a number from its saved text, and the hook code only saved the numeric value, so the text was empty and came out as `0`. This PR adds one small helper that saves both, and leaves `line` out when it isn't known. Now `--json` shows the real line, and the text output shows it for hooks listed as `[?]`.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: Reactor app running under `winapp run`; terminal runs get-state "Counter" (text) and --json: every hook line is 0, ? filter has no line](https://github.com/microsoft/winappCli/blob/c14a697279282ef56aed7d0d6975ffc6e1b6d08d/pr-1654/d801930-52858224452/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/c14a697279282ef56aed7d0d6975ffc6e1b6d08d/pr-1654/d801930-52858224452/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 26 s)](https://github.com/microsoft/winappCli/blob/c14a697279282ef56aed7d0d6975ffc6e1b6d08d/pr-1654/d801930-52858224452/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same steps: hooks on lines 16 and 17, unindexed hook on line 18, text shows "? filter line 18"](https://github.com/microsoft/winappCli/blob/c14a697279282ef56aed7d0d6975ffc6e1b6d08d/pr-1654/d801930-52858224452/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/c14a697279282ef56aed7d0d6975ffc6e1b6d08d/pr-1654/d801930-52858224452/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 29 s)](https://github.com/microsoft/winappCli/blob/c14a697279282ef56aed7d0d6975ffc6e1b6d08d/pr-1654/d801930-52858224452/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same steps with the MSIX winapp alias (app launched by the MSIX winapp): lines are 0](https://github.com/microsoft/winappCli/blob/c14a697279282ef56aed7d0d6975ffc6e1b6d08d/pr-1654/d801930-52858224452/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/c14a697279282ef56aed7d0d6975ffc6e1b6d08d/pr-1654/d801930-52858224452/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 30 s)](https://github.com/microsoft/winappCli/blob/c14a697279282ef56aed7d0d6975ffc6e1b6d08d/pr-1654/d801930-52858224452/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same steps with the MSIX winapp alias: lines 16, 17, 18](https://github.com/microsoft/winappCli/blob/c14a697279282ef56aed7d0d6975ffc6e1b6d08d/pr-1654/d801930-52858224452/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/c14a697279282ef56aed7d0d6975ffc6e1b6d08d/pr-1654/d801930-52858224452/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 30 s)](https://github.com/microsoft/winappCli/blob/c14a697279282ef56aed7d0d6975ffc6e1b6d08d/pr-1654/d801930-52858224452/r1-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| main: `get-state --json` shows `"line": 0` for every hook, and `[?] filter` has no line (bug reproduced) | ✅ | ✅ |
| PR: `--json` gives each named hook the line of its `UseState` call (app A: 16, 17; app B: 11, 14) | ✅ | ✅ |
| PR: `unindexedHooks` gives the `[?]` hook its line, and the text output prints `[?] filter line N (its index is not known statically)` (app A: 18; app B: 16) | ✅ | ✅ |
| PR: a hook with no name still has no `line`; the rest of the output is unchanged | ✅ | ✅ |
| The `winapp new -t reactor` app builds and runs unpackaged under `winapp run` with DevTools on both builds | ✅ | ✅ |
| Line left out after Hot Reload | – | – |

<sub>Test apps: `winapp new -t reactor` (Reactor 0.1.0-preview.17), run unpackaged with `winapp run`. Each puts one hook inside an `if` so that a `[?]` hook appears. App A, shown in the clips, has its hooks on lines 16–18. App B has `UseState` calls on lines 11, 14 and 16. In app A, on both builds, DevTools names one hook `extra` even though it holds `filter`'s value. This PR doesn't cause that; the PR body links the same kind of mislabel (#1653).</sub>

<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve. @azchohfi nothing required.

<sub>Reviewed `9f10b17` · tested with CI run 51236667936 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 2 minor finding(s)</summary>

- A password box in a parent component can hide a child's unrelated state. This happens only when DevTools attaches to an already running app and the child is written inline in the parent's `Render`. The child's harmless hook shows `<redacted>` and can't be set by index. Fix: limit the password scan to the child expression, the same way hook naming already is. [`DevToolsCSharpSource.h:679`](https://github.com/microsoft/winappCli/blob/9f10b17198def983393fd09453706a7cd18a387c/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsCSharpSource.h#L679) <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
  <sub>Found by 1 of 2 review runs.</sub>
- A file saved with old Mac (CR-only) line endings can report the wrong line with no warning · [`DevToolsAuthored.cpp:227`](https://github.com/microsoft/winappCli/blob/9f10b17198def983393fd09453706a7cd18a387c/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsAuthored.cpp#L227) <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
  `ReadLines` turns a CR-only file into one long line, but the hash still matches, so get-state says `Counter.cs:1`. Treating a lone `\r` as a line break fixes it. The splitting predates this PR and editors rarely write such files, so a follow-up is enough.
  <sub>Found by 1 of 2 review runs.</sub>
</details>

#### What changed, for the user
![After a Hot Reload edit, get-state shows the new line, no stale warning, and keeps the hook name](https://github.com/microsoft/winappCli/blob/2a36d20d4c056f94292d26afd6672b5a73a540bd/pr-1585/9f10b17-52637502615/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: get-state shows the old line 8, the stale warning, and an unnamed hook](https://github.com/microsoft/winappCli/blob/2a36d20d4c056f94292d26afd6672b5a73a540bd/pr-1585/9f10b17-52637502615/r1-before-term.png?raw=true)

**After · this PR**

![PR: get-state shows line 10, no warning, and the hook named count](https://github.com/microsoft/winappCli/blob/2a36d20d4c056f94292d26afd6672b5a73a540bd/pr-1585/9f10b17-52637502615/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cli["winapp devtools get-state"] --> b_eng["DevTools engine in the app"]
    b_eng --> b_pdb["Managed agent<br/>PDB: line + file checksum"]
    b_eng --> b_src["Source reader<br/>hook names"]
    b_eng --> b_hr["Hot Reload listener<br/>ignored by stale check"]
    b_cli --> b_out["Component state output<br/>caution when checksum differs"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cli["winapp devtools get-state"] --> a_eng["✏️ DevTools engine in the app<br/>follows applied Hot Reload edits"]
    a_eng --> a_pdb["✏️ Managed agent<br/>also reads compiled hashes"]
    a_eng --> a_hash["🆕 Content hash<br/>XXH3-128 of the file"]
    a_eng --> a_src["✏️ Source reader<br/>finds Render in the new text"]
    a_eng --> a_hr["✏️ Hot Reload listener<br/>updates line and stale flag"]
    a_cli --> a_out["✏️ Component state output<br/>caution only when stale"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
  class a_eng,a_pdb,a_src,a_hr,a_out chg
  class a_hash new
```

<details><summary><b>How it flows</b> · 🆕 the engine follows applied Hot Reload edits · 🆕 hashes the file to see if it matches the running code · ✏️ finds the new line and keeps hook names</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant Dev as Developer
  participant HR as Hot Reload
  participant App as App + DevTools engine
  participant CLI as winapp get-state
  Dev->>HR: Save Counter.cs (2 lines added)
  HR->>App: Apply edit, UI shows "Clicks: 0"
  CLI->>App: Get <Counter> state
  App->>App: Compare file checksum with PDB checksum
  App-->>CLI: Line 8 (old), stale = true, no hook names
  CLI-->>Dev: "Counter.cs changed since the app was built"
```

**After · this PR**

```mermaid
sequenceDiagram
  participant Dev as Developer
  participant HR as Hot Reload
  participant App as App + DevTools engine
  participant CLI as winapp get-state
  Dev->>HR: Save Counter.cs (2 lines added)
  HR->>App: Apply edit, UI shows "Clicks: 0"
  App->>App: 🆕 Follow the applied edit
  CLI->>App: Get <Counter> state
  App->>App: 🆕 Hash the file (XXH3): matches the running code
  App->>App: ✏️ Find Render in the current text, line 10
  App-->>CLI: ✏️ Line 10, stale = false, hook name "count"
  CLI-->>Dev: ✏️ No caution line
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

DevTools tells you where each Reactor component is defined in your code. It does this by comparing your source file with what was compiled. On `main`, any edit made the file look "changed since the app was built", even after Hot Reload had already applied that edit to the running app. So you saw an old line number, a warning, and hooks with no names. With this PR, DevTools follows the edits Hot Reload applies and checks whether the file still matches the running code. After a Hot Reload edit you now get the right line and hook names, and the warning only shows when the file really differs from what's running.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: Running Reactor app; edit Counter.cs (2 comment lines added, Count - Clicks), Hot Reload applies it; get-state shows old line 8, the stale warning, and an unnamed hook](https://github.com/microsoft/winappCli/blob/2a36d20d4c056f94292d26afd6672b5a73a540bd/pr-1585/9f10b17-52637502615/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/2a36d20d4c056f94292d26afd6672b5a73a540bd/pr-1585/9f10b17-52637502615/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 48 s)](https://github.com/microsoft/winappCli/blob/2a36d20d4c056f94292d26afd6672b5a73a540bd/pr-1585/9f10b17-52637502615/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same edit; get-state shows line 10, no warning, and the hook named count](https://github.com/microsoft/winappCli/blob/2a36d20d4c056f94292d26afd6672b5a73a540bd/pr-1585/9f10b17-52637502615/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/2a36d20d4c056f94292d26afd6672b5a73a540bd/pr-1585/9f10b17-52637502615/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 50 s)](https://github.com/microsoft/winappCli/blob/2a36d20d4c056f94292d26afd6672b5a73a540bd/pr-1585/9f10b17-52637502615/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same steps with the MSIX winapp alias on main: old line 8 and the stale warning](https://github.com/microsoft/winappCli/blob/2a36d20d4c056f94292d26afd6672b5a73a540bd/pr-1585/9f10b17-52637502615/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/2a36d20d4c056f94292d26afd6672b5a73a540bd/pr-1585/9f10b17-52637502615/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 44 s)](https://github.com/microsoft/winappCli/blob/2a36d20d4c056f94292d26afd6672b5a73a540bd/pr-1585/9f10b17-52637502615/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same steps with the MSIX winapp alias on the PR: line 10, no warning, hook named count](https://github.com/microsoft/winappCli/blob/2a36d20d4c056f94292d26afd6672b5a73a540bd/pr-1585/9f10b17-52637502615/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/2a36d20d4c056f94292d26afd6672b5a73a540bd/pr-1585/9f10b17-52637502615/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 44 s)](https://github.com/microsoft/winappCli/blob/2a36d20d4c056f94292d26afd6672b5a73a540bd/pr-1585/9f10b17-52637502615/r1-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| After a Hot Reload edit, get-state shows the new line (`Counter.cs:10`) and no stale warning | ✅ | ✅ |
| After the same edit, hooks keep their names (`[0] count`) and set-state offers `<name\|index>` | ✅ | ✅ |
| After an edit that doesn't compile, the stale warning still appears | ✅ | – |
| Before any edit, get-state output matches `main` | ✅ | – |
| `get-property --json` leaves out a handler's `line` once the file changed | ✅ | – |
| PR's MSIX installs and runs `winapp run --watch --devtools on` | – | ✅ |

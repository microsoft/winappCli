<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve. @azchohfi nothing required (4 optional fixes below).

<sub>Reviewed `f90e20b` · tested with CI run 51198298158 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 4 minor finding(s)</summary>

- A requester whose passes contain no renders of their own gets no `wastedRenders` in `--json`, which the skill says means "not recorded", instead of `0`. This is rare because a component normally re-renders in the pass it asked for, and `renders: 0` already means nothing was wasted. A follow-up is fine. [`PerfQuery.cs:1219`](https://github.com/microsoft/winappCli/blob/f90e20b5f9a0eb91a554074a49e1a693e176bffc/src/winapp-CLI/WinApp.Cli/Services/Performance/PerfQuery.cs#L1219) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
- The agent skill doesn't say a batched pass counts only toward its first requester. The guide explains it, but an agent reading only the skill may think a component with few passes never re-rendered. One sentence in the skill fixes it. [`plugins/winapp/skills/winapp-performance/SKILL.md:48`](https://github.com/microsoft/winappCli/blob/f90e20b5f9a0eb91a554074a49e1a693e176bffc/plugins/winapp/skills/winapp-performance/SKILL.md#L48) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
- The guide's example says "each time" for what is an average. `2 renders per pass (1 wasted)` is total renders divided by passes, but the guide reads it as "each time `Board` set state, one other component rendered too", which can be wrong for a given pass. Say "on average" there too. [`docs/guides/winui-performance.md:329`](https://github.com/microsoft/winappCli/blob/f90e20b5f9a0eb91a554074a49e1a693e176bffc/docs/guides/winui-performance.md#L329) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F3 -->
  - [ ] 👍 useful <!-- wr-rate 3 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 3 down -->
  - [ ] 😕 unsure <!-- wr-rate 3 unsure -->
- "1 renders per pass" in the new output. Seen live: `Toolbar: 3 passes (0.042 ms), 1 renders per pass (0 wasted)`. Use "render" when the value is 1. [`src/winapp-CLI/WinApp.Cli/Commands/PerfCommand.cs:236`](https://github.com/microsoft/winappCli/blob/f90e20b5f9a0eb91a554074a49e1a693e176bffc/src/winapp-CLI/WinApp.Cli/Commands/PerfCommand.cs#L236) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F4 -->
  - [ ] 👍 useful <!-- wr-rate 4 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 4 down -->
  - [ ] 😕 unsure <!-- wr-rate 4 unsure -->
</details>

#### What changed, for the user
![winapp perf analyze --view components now shows renders per pass and wasted renders for each requester, and --json gains renders and wastedRenders](https://github.com/microsoft/winappCli/blob/77d8511291eaa8bafdf69fb2367edb5299e8ca01/pr-1584/f90e20b-52584058867/r2-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: one "Passes requested by" line, and --json requesters with only name, passes and totalMs](https://github.com/microsoft/winappCli/blob/77d8511291eaa8bafdf69fb2367edb5299e8ca01/pr-1584/f90e20b-52584058867/r2-before-term.png?raw=true)

**After · this PR**

![PR: one line per requester with renders per pass, and --json requesters with renders and wastedRenders](https://github.com/microsoft/winappCli/blob/77d8511291eaa8bafdf69fb2367edb5299e8ca01/pr-1584/f90e20b-52584058867/r2-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["perf analyze --view components"] --> b_q["PerfQuery<br/>components view"]
    b_q --> b_req["Requester summary<br/>name, passes, totalMs"]
    b_req --> b_txt["Text output<br/>one 'Passes requested by' line"]
    b_req --> b_json["--json reactorPasses.requesters"]
    b_docs["Performance guide + agent skill"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["perf analyze --view components"] --> a_q["✏️ PerfQuery<br/>counts renders inside each pass"]:::chg
    a_q --> a_req["✏️ Requester summary<br/>🆕 renders, wastedRenders"]:::chg
    a_req --> a_txt["✏️ Text output<br/>one line per requester"]:::chg
    a_req --> a_json["✏️ --json requesters<br/>🆕 renders, wastedRenders"]:::chg
    a_docs["✏️ Performance guide + agent skill<br/>how to read the new line"]:::chg
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🆕 PerfQuery counts renders and wasted renders inside each pass · ✏️ each requester gets its own output line · ✏️ --json requesters gain renders and wastedRenders</summary>

**Before · main**

```mermaid
sequenceDiagram
  actor Dev as Developer
  participant CLI as winapp perf analyze
  participant Q as PerfQuery
  Dev->>CLI: --view components
  CLI->>Q: read Reactor events from the trace
  Q->>Q: group render passes by requesting component
  Q-->>CLI: requesters (name, passes, totalMs)
  CLI-->>Dev: Passes requested by: Board 100 (… ms), Toolbar 3 (… ms), not requested by a component: 1
```

**After · this PR**

```mermaid
sequenceDiagram
  actor Dev as Developer
  participant CLI as winapp perf analyze
  participant Q as PerfQuery
  Dev->>CLI: --view components
  CLI->>Q: read Reactor events from the trace
  Q->>Q: group render passes by requesting component
  Q->>Q: 🆕 count renders and wasted renders inside each pass
  Q-->>CLI: ✏️ requesters (name, passes, totalMs, 🆕 renders, wastedRenders)
  CLI-->>Dev: ✏️ Board: 100 passes (… ms), 2 renders per pass (1 wasted)
  CLI-->>Dev: ✏️ not requested by a component: 1 pass
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

Reactor (the UI framework that re-renders components when their state changes) records each "render pass" and the component whose state change asked for it. Before, `winapp perf analyze --view components` only told you how many passes each component asked for, so you couldn't see how much work each pass did. Now each component gets its own line with the average number of components rendered per pass and how many of those renders changed nothing ("wasted"). For example, `Board: 100 passes, 2 renders per pass (1 wasted)` means half the work after each Board update was unnecessary. The same two numbers are in `--json` as `renders` and `wastedRenders`.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: winapp perf analyze .\board-trace --view components (single 'Passes requested by' line), then the --json requesters as a table (name, passes, totalMs)](https://github.com/microsoft/winappCli/blob/77d8511291eaa8bafdf69fb2367edb5299e8ca01/pr-1584/f90e20b-52584058867/r2-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/77d8511291eaa8bafdf69fb2367edb5299e8ca01/pr-1584/f90e20b-52584058867/r2-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 12 s)](https://github.com/microsoft/winappCli/blob/77d8511291eaa8bafdf69fb2367edb5299e8ca01/pr-1584/f90e20b-52584058867/r2-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same commands: one line per requester with renders per pass and wasted renders, then the --json requesters table with renders and wastedRenders](https://github.com/microsoft/winappCli/blob/77d8511291eaa8bafdf69fb2367edb5299e8ca01/pr-1584/f90e20b-52584058867/r2-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/77d8511291eaa8bafdf69fb2367edb5299e8ca01/pr-1584/f90e20b-52584058867/r2-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 44 s)](https://github.com/microsoft/winappCli/blob/77d8511291eaa8bafdf69fb2367edb5299e8ca01/pr-1584/f90e20b-52584058867/r2-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same commands through the main MSIX winapp alias (0.10.0-prerelease.9)](https://github.com/microsoft/winappCli/blob/77d8511291eaa8bafdf69fb2367edb5299e8ca01/pr-1584/f90e20b-52584058867/r2-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/77d8511291eaa8bafdf69fb2367edb5299e8ca01/pr-1584/f90e20b-52584058867/r2-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 50 s)](https://github.com/microsoft/winappCli/blob/77d8511291eaa8bafdf69fb2367edb5299e8ca01/pr-1584/f90e20b-52584058867/r2-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same commands through the PR MSIX winapp alias (0.10.0-alzollin-microsoft-perf-state-change-cos.4)](https://github.com/microsoft/winappCli/blob/77d8511291eaa8bafdf69fb2367edb5299e8ca01/pr-1584/f90e20b-52584058867/r2-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/77d8511291eaa8bafdf69fb2367edb5299e8ca01/pr-1584/f90e20b-52584058867/r2-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 44 s)](https://github.com/microsoft/winappCli/blob/77d8511291eaa8bafdf69fb2367edb5299e8ca01/pr-1584/f90e20b-52584058867/r2-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `main` prints the old single "Passes requested by" line | ✅ | ✅ |
| PR prints one line per requester with renders per pass and wasted renders | ✅ | ✅ |
| PR prints "not requested by a component: 1 pass" on its own line | ✅ | ✅ |
| `--json` requesters gain `renders` / `wastedRenders` with the right values (Board 200/100, Toolbar 3/0) | ✅ | ✅ |
| Pass counts and requester names are unchanged from `main` | ✅ | ✅ |
| Same recording analyzed by both builds: "Board 41 (740.009 ms)" becomes "Board: 41 passes (740.009 ms), 2 renders per pass (1 wasted)" | ✅ | ✅ |
| Numbers match the recorded work (41 passes × Board + Card; Card's 41 renders changed nothing) | ✅ | ✅ |
| `winapp perf start --app <pid>` records Reactor events as a standard user | ✅ | – |

<sub>The recordings came from small processes that write the same Reactor trace events as the repo's tests, not from a real Reactor app.</sub>

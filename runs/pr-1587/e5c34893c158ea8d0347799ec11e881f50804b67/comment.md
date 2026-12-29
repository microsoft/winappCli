<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve. @azchohfi nothing required.

<sub>Reviewed `e5c3489` · tested with CI run 51208988417 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 2 minor findings</summary>

- Render tracing can stay on after a write times out on a busy app. If the app's UI thread stays full past the request timeout (10 s), the CLI reports a timeout, but Reactor keeps sending per-render events until the queue drains. This costs performance only and fixes itself. Fix: pass the `After(element)` fallback to the inner `WhenIdle` calls (lines 407, 471, 537). Not reproduced live. [`ReactorComponentOps.cs:407`](https://github.com/microsoft/winappCli/blob/e5c34893c158ea8d0347799ec11e881f50804b67/src/winapp-devtools/agent/WinApp.DevTools.Managed/ReactorComponentOps.cs#L407) <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
- After a handler that awaits, `Re-rendered: nothing` reads as "nothing rendered", but renders after the `await` aren't recorded. Consider wording it `nothing yet (renders after an await are not listed)` · [`DevToolsSetStateCommand.cs:171`](https://github.com/microsoft/winappCli/blob/e5c34893c158ea8d0347799ec11e881f50804b67/src/winapp-CLI/WinApp.Cli/Commands/DevToolsSetStateCommand.cs#L171) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
</details>

#### What changed, for the user
![set-state and invoke-handler now print which Reactor components re-rendered, and "Re-rendered: nothing" when the value didn't change](https://github.com/microsoft/winappCli/blob/2e018139bc00748a98dbb3a149a06241fb563425/pr-1587/e5c3489-52584066509/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: set-state, invoke-handler and set-state print only their success lines](https://github.com/microsoft/winappCli/blob/2e018139bc00748a98dbb3a149a06241fb563425/pr-1587/e5c3489-52584066509/r1-before-term.png?raw=true)

**After · this PR**

![PR: each command adds a Re-rendered: line](https://github.com/microsoft/winappCli/blob/2e018139bc00748a98dbb3a149a06241fb563425/pr-1587/e5c3489-52584066509/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cli["winapp devtools<br/>set-state · invoke-handler · rerender"] --> b_relay["DevTools native relay<br/>(64 KiB reply limit)"]
    b_relay --> b_ops["ReactorComponentOps<br/>in the app"]
    b_ops --> b_idle["Wait until the host is idle"]
    b_ev["ReactorEvents listener<br/>(inspector highlights)"] --> b_src["Reactor event source"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cli["✏️ winapp devtools<br/>prints Re-rendered: line"]:::chg --> a_relay["✏️ DevTools native relay<br/>schema adds renders"]:::chg
    a_relay --> a_ops["✏️ ReactorComponentOps<br/>in the app"]:::chg
    a_ops --> a_rec["🆕 ReactorRenderRecording<br/>listens only during the action"]:::new
    a_ops --> a_idle["✏️ Wait until every host is idle<br/>(up to 1 s more)"]:::chg
    a_rec --> a_src["Reactor event source"]
    a_ev["✏️ ReactorEvents listener<br/>turns render events off again"]:::chg --> a_src
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🆕 listen for renders during the write · ✏️ wait until every host is idle · 🆕 stop listening · ✏️ reply and output list the renders</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as You
  participant C as winapp CLI
  participant A as DevTools agent (in app)
  participant R as Reactor
  U->>C: winapp devtools set-state "<Counter>" 0 42
  C->>A: Reactor.setState
  A->>R: write hook 0
  R-->>R: render
  A->>A: wait until the host is idle
  A-->>C: ok, 3 -> 42, rendered
  C-->>U: ✅ <Counter> hook [0]: 3 -> 42
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as You
  participant C as winapp CLI
  participant A as DevTools agent (in app)
  participant R as Reactor
  U->>C: winapp devtools set-state "<Counter>" 0 42
  C->>A: Reactor.setState
  A->>R: 🆕 start listening for ComponentRendered
  A->>R: write hook 0
  R-->>A: 🆕 ComponentRendered (Counter state, Badge props ...)
  A->>A: ✏️ wait until the host, then every host, is idle
  A->>R: 🆕 stop listening, turn render events off again
  A-->>C: ✏️ ok, 3 -> 42, renders [...]
  C-->>U: ✏️ ✅ 3 -> 42 · Re-rendered: <Counter> state, <Badge> props ×2
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

Before, changing a Reactor component's state from the CLI told you only that the write worked. You couldn't see which parts of the UI redrew because of it. Now winapp listens for render events only while your command runs. When it finishes, it prints each component that re-rendered and why: its own state changed, or its parent passed new props. For example: `Re-rendered: <Counter> state, <Badge> props ×2`. If nothing redrew, it says `Re-rendered: nothing`. With `--json`, the same list is in a `renders` field.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: Reactor Counter app behind a terminal; set-state Counter 0 42, invoke-handler Counter/Button OnClick, set-state Counter 0 43 print only the success lines](https://github.com/microsoft/winappCli/blob/2e018139bc00748a98dbb3a149a06241fb563425/pr-1587/e5c3489-52584066509/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/2e018139bc00748a98dbb3a149a06241fb563425/pr-1587/e5c3489-52584066509/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 31 s)](https://github.com/microsoft/winappCli/blob/2e018139bc00748a98dbb3a149a06241fb563425/pr-1587/e5c3489-52584066509/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same three commands; each prints a Re-rendered: line (App state, Counter state, Badge props ×2, then nothing for the unchanged write)](https://github.com/microsoft/winappCli/blob/2e018139bc00748a98dbb3a149a06241fb563425/pr-1587/e5c3489-52584066509/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/2e018139bc00748a98dbb3a149a06241fb563425/pr-1587/e5c3489-52584066509/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 36 s)](https://github.com/microsoft/winappCli/blob/2e018139bc00748a98dbb3a149a06241fb563425/pr-1587/e5c3489-52584066509/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same three commands through the MSIX winapp alias on main: no render list](https://github.com/microsoft/winappCli/blob/2e018139bc00748a98dbb3a149a06241fb563425/pr-1587/e5c3489-52584066509/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/2e018139bc00748a98dbb3a149a06241fb563425/pr-1587/e5c3489-52584066509/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 33 s)](https://github.com/microsoft/winappCli/blob/2e018139bc00748a98dbb3a149a06241fb563425/pr-1587/e5c3489-52584066509/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same three commands through the MSIX winapp alias on the PR: Re-rendered: lines](https://github.com/microsoft/winappCli/blob/2e018139bc00748a98dbb3a149a06241fb563425/pr-1587/e5c3489-52584066509/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/2e018139bc00748a98dbb3a149a06241fb563425/pr-1587/e5c3489-52584066509/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 33 s)](https://github.com/microsoft/winappCli/blob/2e018139bc00748a98dbb3a149a06241fb563425/pr-1587/e5c3489-52584066509/r1-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `set-state` on a Reactor app lists what re-rendered | ✅ | ✅ |
| `invoke-handler` (button click) lists the same renders | ✅ | ✅ |
| Writing the value the hook already has prints `Re-rendered: nothing` | ✅ | ✅ |
| `rerender` lists what re-rendered | ✅ | ✅ |
| `--json` includes `renders` (component, reason, count) | ✅ | ✅ |
| Commands stay fast on an idle app (~108 ms for `invoke-handler`) | – | ✅ |
| `main`: same commands work, with no render line | ✅ | ✅ |
| The PR's MSIX installs and its `winapp` alias runs the PR build | – | ✅ |

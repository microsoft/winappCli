<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve. @azchohfi nothing required.

<sub>Reviewed `86ade96` · re-checked the changes since `e5c3489` · AI-generated, maintainers decide</sub>

This PR makes `winapp devtools set-state`, `invoke-handler` and `rerender` list which components of a Reactor app rendered because of the command, and why (`Re-rendered: <Counter> state, <Badge> props ×2`, plus `renders` in `--json`). Nothing blocks. On `86ade96` I ran a Reactor app whose UI thread was kept busy for 20 s. `set-state` and `rerender` answered in about 3 s with the render list, where they used to time out after 10 s.

<details><summary>Since the last review (`e5c3489` → `86ade96`)</summary>

One commit, "Answer in time when the clicked window itself is busy". Each wait inside these commands now gives up on time when the app's UI thread is busy, and a request that already failed can't run its action later.

| Earlier finding | Status |
|---|---|
| Render tracing can stay on after a write times out on a busy app | ✅ fixed: every wait now has the timed fallback ([`ReactorComponentOps.cs:203`](https://github.com/microsoft/winappCli/blob/86ade96014f0a0af7e5f0f94da1b4f3615f44ced/src/winapp-devtools/agent/WinApp.DevTools.Managed/ReactorComponentOps.cs#L203)). Live: with the app busy for 20 s, `set-state` answered in 3.3 s instead of timing out<br>![PR build: set-state answers in 3.3 s while the app's UI thread is busy](https://github.com/microsoft/winappCli/blob/06a661b2c68cb4123a38abab495eac5ff403dcbf/pr-1587/86ade96-52669720741/r1-finding-1.png?raw=true) |
| After a handler that awaits, `Re-rendered: nothing` reads as "nothing rendered" | still open: this push didn't touch that output ([`DevToolsSetStateCommand.cs:180`](https://github.com/microsoft/winappCli/blob/86ade96014f0a0af7e5f0f94da1b4f3615f44ced/src/winapp-CLI/WinApp.Cli/Commands/DevToolsSetStateCommand.cs#L180)) |
</details>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 2 minor findings</summary>

- After a handler that awaits, `Re-rendered: nothing` reads as "nothing rendered", but renders after the `await` aren't recorded. Consider wording it `nothing yet (renders after an await are not listed)` · [`DevToolsSetStateCommand.cs:180`](https://github.com/microsoft/winappCli/blob/86ade96014f0a0af7e5f0f94da1b4f3615f44ced/src/winapp-CLI/WinApp.Cli/Commands/DevToolsSetStateCommand.cs#L180) <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
- On a busy app, a finished render is reported as "still rendering". When the wait runs out of time, the fallback answers "not idle" without asking Reactor. Live: `set-state "<Counter>" count 44` printed `The component was still rendering when this was read back`, and `--json` had `"rendered": false`. But the hook already read `44`, and `<Counter> state` was in the render list. The app's window also kept showing the old count until the busy work ended, so the hint isn't harmful. Optional fix: answer with `isIdle() is not false` in the fallback instead of `false`. [`ReactorComponentOps.cs:199`](https://github.com/microsoft/winappCli/blob/86ade96014f0a0af7e5f0f94da1b4f3615f44ced/src/winapp-devtools/agent/WinApp.DevTools.Managed/ReactorComponentOps.cs#L199) <sub>New since `e5c3489`.</sub> <!-- finding F3 -->
  - [ ] 👍 useful <!-- wr-rate 3 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 3 down -->
  - [ ] 😕 unsure <!-- wr-rate 3 unsure -->
</details>

#### What changed, for the user
<sub>From the review of `e5c3489` · This push didn't change what users see on a normal (idle) app.</sub>
![set-state and invoke-handler now print which Reactor components re-rendered, and "Re-rendered: nothing" when the value didn't change](https://github.com/microsoft/winappCli/blob/2e018139bc00748a98dbb3a149a06241fb563425/pr-1587/e5c3489-52584066509/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: set-state, invoke-handler and set-state print only their success lines](https://github.com/microsoft/winappCli/blob/2e018139bc00748a98dbb3a149a06241fb563425/pr-1587/e5c3489-52584066509/r1-before-term.png?raw=true)

**After · this PR**

![PR: each command adds a Re-rendered: line](https://github.com/microsoft/winappCli/blob/2e018139bc00748a98dbb3a149a06241fb563425/pr-1587/e5c3489-52584066509/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>From the review of `e5c3489` · This push only changes how long internal waits last; components and flow are unchanged.</sub>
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
<sub>AFTER only (`main` is unchanged since the last review). PR build, portable exe, Reactor app with its UI thread kept busy for 20 s</sub>

**After · this PR · portable exe**

[![After · this PR · portable exe: PR portable exe: invoke the app's 'Keep UI thread busy for 20 s' button, then set-state Counter count 9 answers in 3.3 s with the render list; the app window keeps showing the old count until the busy work ends.](https://github.com/microsoft/winappCli/blob/06a661b2c68cb4123a38abab495eac5ff403dcbf/pr-1587/86ade96-52669720741/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/06a661b2c68cb4123a38abab495eac5ff403dcbf/pr-1587/86ade96-52669720741/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 25 s)](https://github.com/microsoft/winappCli/blob/06a661b2c68cb4123a38abab495eac5ff403dcbf/pr-1587/86ade96-52669720741/r1-after.mp4?raw=true)</sub>

<details><summary>Earlier: Before → after · recorded live · `e5c3489` (full review)</summary>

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
</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| Busy app (UI thread full for 20 s): `set-state` answers in about 3 s with the render list, instead of timing out at 10 s | ✅ | – |
| Busy app: `rerender` answers in about 3 s and says some renders may be missing | ✅ | – |
| Busy app: the written value is applied (`get-state` reads it back after the busy work ends) | ✅ | – |
| Idle app: `set-state` still answers at once with `Re-rendered: <App> state, <Counter> state` | ✅ | – |

<details><summary>Earlier: Tested live (things CI doesn't check) · `e5c3489` (full review)</summary>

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
</details>

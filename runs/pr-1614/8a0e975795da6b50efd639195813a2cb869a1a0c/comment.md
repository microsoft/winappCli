<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve. @azchohfi nothing required; the 2 minor findings are optional.

<sub>Reviewed `8a0e975` · re-checked the changes since `8a71fa5` · AI-generated, maintainers decide</sub>

This PR makes `winapp ui` and `winapp devtools` commands with `-w <window>` work in apps with more than 20,000 elements. It also makes `wait-for --gone` say it can't tell instead of wrongly reporting that an element is gone. The earlier blocking finding is fixed: a `--root` request in a Reactor app (a WinUI app written in C# without XAML) now reads the C# names under that element instead of erasing them. That fix was checked in the code only, because no Reactor app was available to run it. The large-app `-w` behavior was recorded live in an earlier review on `91fd193`.

<details><summary>Since the last review (`8a71fa5` → `8a0e975`)</summary>

One commit, [`8a0e975`](https://github.com/microsoft/winappCli/commit/8a0e975795da6b50efd639195813a2cb869a1a0c). When a request is scoped with `--root`, the Reactor scan now starts at that element. Before, it started at the app's top-level windows, which are all outside a nested root. A native test now checks that `VisualTree.find`, `VisualTree.enumerate` and `Reactor.describe` with `--root` all scan the root's subtree.

| Earlier finding | Status |
|---|---|
| In a Reactor app, a `--root` request erases the Reactor names under that root | ✅ fixed: the scan now starts at the `--root` element, so only names under it are replaced ([`DevToolsTap.Reactor.inc:1071`](https://github.com/microsoft/winappCli/blob/8a0e975795da6b50efd639195813a2cb869a1a0c/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsTap.Reactor.inc#L1071)). `-w` requests are unchanged. Checked in the code, not run live. |
| `wait-for` can report success after `-t` has passed | still open (minor): this push did not touch [`UiWaitForCommand.cs`](https://github.com/microsoft/winappCli/blob/8a0e975795da6b50efd639195813a2cb869a1a0c/src/winapp-CLI/WinApp.Cli/Commands/UiWaitForCommand.cs#L137) |
| `winapp ui <DevTools selector> -w` shows "No element found" instead of the "too many elements" message | still open (minor): this push did not touch [`DevToolsSelectorUiAutomation.cs`](https://github.com/microsoft/winappCli/blob/8a0e975795da6b50efd639195813a2cb869a1a0c/src/winapp-CLI/WinApp.Cli/Services/DevTools/DevToolsSelectorUiAutomation.cs#L252) |
</details>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 2 minor finding(s)</summary>

- `wait-for` can report success after `-t` has passed: it checks its deadline only before each poll, and one find can now take up to 30 s (8–12 s on main). Optional fix: re-check the deadline after the poll returns. [`UiWaitForCommand.cs:137`](https://github.com/microsoft/winappCli/blob/8a0e975795da6b50efd639195813a2cb869a1a0c/src/winapp-CLI/WinApp.Cli/Commands/UiWaitForCommand.cs#L137) · [`VisualTreeTap.cs:420`](https://github.com/microsoft/winappCli/blob/8a0e975795da6b50efd639195813a2cb869a1a0c/src/winapp-CLI/WinApp.Cli/Services/DevTools/VisualTreeTap.cs#L420) <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
- `winapp ui <DevTools selector> -w` (such as `button-e1479e806c`) shows "No element found matching …" instead of the new "too many elements" message when the 2 s window capture runs out. `winapp devtools` shows it correctly; main drops its old message the same way (seen live). Optional fix: pass the remote message through for errors that don't mean "absent" (for example, mark `window-scope-unavailable` as `Incomplete` in `DevToolsSelector.Resolve`). [`DevToolsSelectorUiAutomation.cs:252`](https://github.com/microsoft/winappCli/blob/8a0e975795da6b50efd639195813a2cb869a1a0c/src/winapp-CLI/WinApp.Cli/Services/DevTools/DevToolsSelectorUiAutomation.cs#L252) <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
</details>

#### What changed, for the user
<sub>From the review of `91fd193` · this push changes only Reactor --root behavior, not what the recorded large-app -w flow shows</sub>
![In an app with 21,000 elements, devtools search -w and ui invoke &lt;slug> -w now work instead of failing](https://github.com/microsoft/winappCli/blob/7f4b01fcd51a16e8db68e40fac1235e205ba2040/pr-1614/91fd193-52581106458/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: devtools search -w fails with a XAML scope error, ui invoke slug -w says no element found](https://github.com/microsoft/winappCli/blob/7f4b01fcd51a16e8db68e40fac1235e205ba2040/pr-1614/91fd193-52581106458/r1-before-term.png?raw=true)

**After · this PR**

![PR: devtools search -w finds the Start button, ui invoke slug -w clicks it, the counter reads side starts 1](https://github.com/microsoft/winappCli/blob/7f4b01fcd51a16e8db68e40fac1235e205ba2040/pr-1614/91fd193-52581106458/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>From the review of `91fd193` · this push changes one line inside the Reactor scan; the components and flow are unchanged</sub>
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cli["winapp ui / devtools<br/>-w, --root, slugs"] --> b_sel["DevTools selector resolver"]
    b_sel --> b_tap["VisualTreeTap<br/>find timeout 8–12 s"]
    b_tap --> b_rpc["DevTools engine RPC<br/>(inside the app)"]
    b_rpc --> b_cap["Window-scope capture<br/>🗑️ refuses apps over 20,000 elements"]:::del
    b_rpc --> b_chk["Per-request window re-check<br/>re-reads every member"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cli["winapp ui / devtools<br/>-w, --root, slugs"] --> a_sel["✏️ DevTools selector resolver<br/>truncated find → 'can't tell'"]:::chg
    a_sel --> a_tap["✏️ VisualTreeTap<br/>find timeout 30 s"]:::chg
    a_tap --> a_rpc["✏️ DevTools engine RPC<br/>new too-many-elements message"]:::chg
    a_rpc --> a_cap["✏️ Window-scope capture<br/>reads all elements, 2 s budget"]:::chg
    a_rpc --> a_chk["🆕 Fast re-check<br/>one element per root while tree unchanged"]:::new
    a_rpc --> a_gain["🆕 New-root detector<br/>marks exact queries tree-changed"]:::new
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · ✏️ window capture reads every element (2 s budget) instead of stopping at 20,000 · 🆕 later requests re-check one element per root · ✏️ an incomplete find says "could not tell"</summary>

**Before · main**

```mermaid
sequenceDiagram
  actor U as User
  participant C as winapp CLI
  participant E as DevTools engine (in app)
  U->>C: winapp devtools search Start -w <window>
  C->>E: find, scoped to window (timeout 8–12 s)
  E->>E: walk the window's XAML tree
  E-->>E: stop at 20,000 elements
  E-->>C: window scope unavailable
  C-->>U: Error: Could not establish the selected window/root's live XAML scope
```

**After · this PR**

```mermaid
sequenceDiagram
  actor U as User
  participant C as winapp CLI
  participant E as DevTools engine (in app)
  U->>C: winapp devtools search Start -w <window>
  C->>E: ✏️ find, scoped to window (timeout 30 s)
  E->>E: ✏️ read every element, look up each root's window once (2 s budget)
  E->>E: 🆕 later requests: re-check one element per root while the tree is unchanged
  E-->>C: matches in that window only
  C-->>U: Found 4 match(es)
  Note over E,C: 🆕 over 2 s → "too many elements" message; ✏️ truncated selector find → "could not tell" instead of stale/gone
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

`-w <window>` tells winapp to look only inside one window of an app. To do that, the DevTools engine inside the app has to work out which window each UI element belongs to. On main it gave up once the app had more than 20,000 elements. In a big app, `winapp devtools … -w` then failed with a "could not establish … XAML scope" error, and `winapp ui invoke <element-id> -w` said the element didn't exist. This PR replaces the element count limit with a 2-second time limit and makes the work fast enough to read every element. Repeat requests re-check only a few elements while nothing has changed. If an app is so big that 2 seconds isn't enough, winapp now says the app has too many elements and what to pass instead.
</details>

#### Before → after · recorded live
<sub>Recorded on `91fd193` · this push didn't change the recorded -w flow</sub>
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: Against the side window of a 21,000-element app: devtools search Start -w → XAML scope error; ui invoke button-e1479e806c -w → No element found; ui search starts -w → 'side starts 0'](https://github.com/microsoft/winappCli/blob/7f4b01fcd51a16e8db68e40fac1235e205ba2040/pr-1614/91fd193-52581106458/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/7f4b01fcd51a16e8db68e40fac1235e205ba2040/pr-1614/91fd193-52581106458/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 25 s)](https://github.com/microsoft/winappCli/blob/7f4b01fcd51a16e8db68e40fac1235e205ba2040/pr-1614/91fd193-52581106458/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same 3 commands: devtools search finds 4 matches incl. the Start button; ui invoke clicks it; ui search shows 'side starts 1' and the side window updates](https://github.com/microsoft/winappCli/blob/7f4b01fcd51a16e8db68e40fac1235e205ba2040/pr-1614/91fd193-52581106458/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/7f4b01fcd51a16e8db68e40fac1235e205ba2040/pr-1614/91fd193-52581106458/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 27 s)](https://github.com/microsoft/winappCli/blob/7f4b01fcd51a16e8db68e40fac1235e205ba2040/pr-1614/91fd193-52581106458/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same 3 commands via the MSIX winapp alias (0.10.0-prerelease.9): same errors as the portable exe](https://github.com/microsoft/winappCli/blob/7f4b01fcd51a16e8db68e40fac1235e205ba2040/pr-1614/91fd193-52581106458/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/7f4b01fcd51a16e8db68e40fac1235e205ba2040/pr-1614/91fd193-52581106458/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 24 s)](https://github.com/microsoft/winappCli/blob/7f4b01fcd51a16e8db68e40fac1235e205ba2040/pr-1614/91fd193-52581106458/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same 3 commands via the MSIX winapp alias (PR 0.10.0.13): 4 matches, Invoked btn-start, 'side starts 1'](https://github.com/microsoft/winappCli/blob/7f4b01fcd51a16e8db68e40fac1235e205ba2040/pr-1614/91fd193-52581106458/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/7f4b01fcd51a16e8db68e40fac1235e205ba2040/pr-1614/91fd193-52581106458/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 25 s)](https://github.com/microsoft/winappCli/blob/7f4b01fcd51a16e8db68e40fac1235e205ba2040/pr-1614/91fd193-52581106458/r1-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
<sub>Tested on `91fd193` · this push didn't change any check tested live earlier</sub>
<sub>Test app: the WinUI sample with 21,000 extra elements and a second window with a Start button and a counter</sub>

| | Portable exe | MSIX install |
|---|---|---|
| `winapp devtools search Start -w <window>` finds the window's Start button (main: XAML scope error) | ✅ | ✅ |
| `winapp ui invoke <element-id> -w <window>` clicks it and the counter shows 1 (main: "No element found") | ✅ | ✅ |
| `-w` returns only the chosen window's elements (main window vs second window) | – | ✅ |
| `-w` invoke presses only the chosen window's button, not the main window's | ✅ | – |
| `winapp devtools inspect --root <panel>` lists the 21,000-child panel (main: scope error) | ✅ | – |
| `wait-for <element-id> --gone` on a visible element past the old limit says "could not tell" (main: wrongly said "stale") | ✅ | ✅ |
| Plain-name `winapp ui search` with `-w` and `-a` still work | ✅ | – |
| MSIX `winapp` alias runs the PR build | – | ✅ |

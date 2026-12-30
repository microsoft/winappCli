<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `bf5737b` · re-checked the changes since `8a0e975` · AI-generated, maintainers decide</sub>

This PR makes `winapp ui` commands with `-w <window>` work in apps with more than 20,000 elements. It also stops `winapp ui wait-for <selector> --gone` from saying an element is gone when DevTools couldn't check the whole app. Nothing blocks it. One earlier minor finding is still open. On `bf5737b`, `-w` with `invoke`, `search` and `wait-for` worked live with the PR's portable exe.

<details><summary>Since the last review (`8a0e975` → `bf5737b`)</summary>

The only new commit merges `main` into the branch, including #1629 (Reactor element names are read again before every name search). One file conflicted, and the merge keeps both its checks: a popup that opens in the window, and a window that didn't answer, each mark the search as incomplete. The PR's own Reactor edits that `main` had already made were dropped in favor of `main`'s code.

| Earlier finding | Status |
|---|---|
| `wait-for` can report success after `-t` has passed | Still open: the polling loop is unchanged ([`UiWaitForCommand.cs:137`](https://github.com/microsoft/winappCli/blob/bf5737b36b84211084e04ac541b0c870f2239ee7/src/winapp-CLI/WinApp.Cli/Commands/UiWaitForCommand.cs#L137)) |
| `winapp ui <DevTools selector> -w` shows "No element found" instead of the real reason | ✅ Fixed: code merged from `main` now shows DevTools' own error as "DevTools could not look up '…': …" and treats the result as unknown, not as missing ([`DevToolsSelectorUiAutomation.cs:250`](https://github.com/microsoft/winappCli/blob/bf5737b36b84211084e04ac541b0c870f2239ee7/src/winapp-CLI/WinApp.Cli/Services/DevTools/DevToolsSelectorUiAutomation.cs#L250)) |
</details>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 1 minor finding</summary>

- `wait-for` can report success after `-t` has passed. It checks the deadline only before each lookup, and one lookup can take up to 30 s (8–12 s on main). Optional fix: check the deadline again after the lookup returns. [`UiWaitForCommand.cs:137`](https://github.com/microsoft/winappCli/blob/bf5737b36b84211084e04ac541b0c870f2239ee7/src/winapp-CLI/WinApp.Cli/Commands/UiWaitForCommand.cs#L137) · [`VisualTreeTap.cs:420`](https://github.com/microsoft/winappCli/blob/bf5737b36b84211084e04ac541b0c870f2239ee7/src/winapp-CLI/WinApp.Cli/Services/DevTools/VisualTreeTap.cs#L420) <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
</details>

#### What changed, for the user
<sub>From the review of `91fd193` · This PR's merge of main didn't change what users see.</sub>
![In an app with 21,000 elements, devtools search -w and ui invoke &lt;slug> -w now work instead of failing](https://github.com/microsoft/winappCli/blob/7f4b01fcd51a16e8db68e40fac1235e205ba2040/pr-1614/91fd193-52581106458/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: devtools search -w fails with a XAML scope error, ui invoke slug -w says no element found](https://github.com/microsoft/winappCli/blob/7f4b01fcd51a16e8db68e40fac1235e205ba2040/pr-1614/91fd193-52581106458/r1-before-term.png?raw=true)

**After · this PR**

![PR: devtools search -w finds the Start button, ui invoke slug -w clicks it, the counter reads side starts 1](https://github.com/microsoft/winappCli/blob/7f4b01fcd51a16e8db68e40fac1235e205ba2040/pr-1614/91fd193-52581106458/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>From the review of `91fd193` · The merge kept the same components and flow; only main's code moved underneath.</sub>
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
<sub>`bf5737b`, PR build only (portable exe), sample WinUI app: `-w` with `invoke`, `search` and `wait-for` after the merge</sub>

**After · this PR · portable exe**

[![After · this PR · portable exe: PR build at bf5737b, sample WinUI app: ui invoke CounterButton -w (count 2 - 3), ui search Counter -w (2 matches), wait-for a DevTools selector -w (found), wait-for --gone -w (times out, so a visible element isn't reported gone)](https://github.com/microsoft/winappCli/blob/df04a5c78d39d0a48f88d1ee6c1749d27258f00d/pr-1614/bf5737b-52855193568/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/df04a5c78d39d0a48f88d1ee6c1749d27258f00d/pr-1614/bf5737b-52855193568/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 33 s)](https://github.com/microsoft/winappCli/blob/df04a5c78d39d0a48f88d1ee6c1749d27258f00d/pr-1614/bf5737b-52855193568/r1-after.mp4?raw=true)</sub>

<details><summary>Earlier: Before → after · recorded live · `91fd193` (full review)</summary>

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
</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `winapp ui invoke CounterButton -w <hwnd>` clicks the button (count 2 → 3) | ✅ | – |
| `winapp ui search Counter -w <hwnd>` lists the window's 2 matches | ✅ | – |
| `winapp ui wait-for <DevTools selector> -w <hwnd>` finds the visible button | ✅ | – |
| `wait-for <DevTools selector> --gone -w <hwnd>` doesn't call the visible button gone (times out, exit 1) | ✅ | – |

<details><summary>Earlier: Tested live (things CI doesn't check) · `91fd193` (full review)</summary>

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
</details>

<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `712f2e1` · re-checked the changes since `4ca9f67` · AI-generated, maintainers decide</sub>

This PR stops `winapp devtools get-state` from showing a Reactor hook under another hook's name, so `set-state` by name can no longer change the wrong value. Names DevTools can't place are listed as `[?]`, and a password hook is hidden even when it sits behind a helper or a branch. Nothing blocks. The earlier password-leak case is now fixed and was checked live on the PR build at `712f2e1`. One minor follow-up remains, and it fails safe.

<details><summary>Since the last review (`4ca9f67` → `712f2e1`)</summary>

`main` was merged in. One new commit hides every text value when Reactor names no hook and the component uses a password control. It also refuses `set-state` by a name that appears both as a placed hook and as a `[?]` hook.

| Earlier finding | Status |
|---|---|
| Password hidden less often in a CLI fallback case | ✅ fixed: when no hook has a name, the body-wide password check runs again ([`ReactorHookSource.cs:414`](https://github.com/microsoft/winappCli/blob/712f2e176f2411a10f9686bf960a7be302d2ecd6/src/winapp-CLI/WinApp.Cli/Services/DevTools/ReactorHookSource.cs#L414)). Checked live: the value shows as `<redacted>` (screenshot below). |
| A password-named helper with no state hides and locks every text hook | still open: the commit doesn't touch the native engine ([`DevToolsTap.Reactor.inc:2024`](https://github.com/microsoft/winappCli/blob/712f2e176f2411a10f9686bf960a7be302d2ecd6/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsTap.Reactor.inc#L2024)) |

![PR build: with no placeable hook names, the pwd value shows as redacted and set-state pwd is refused](https://github.com/microsoft/winappCli/blob/e06df0c497c14a97ae9fcd19572560b392ae6a7e/pr-1655/712f2e1-52933379501/r1-finding-1.png?raw=true)
</details>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 1 minor finding</summary>

- A password-named helper with no state hides and locks every text hook. Reactor publishes it as `0:password;0:title;1:filter`, `password` becomes `[?]`, and `set-state ... filter` is refused, though it worked on `main`. This fails safe. Follow-up: treat an entry followed by the same index as holding no hook. [`DevToolsTap.Reactor.inc:2024`](https://github.com/microsoft/winappCli/blob/712f2e176f2411a10f9686bf960a7be302d2ecd6/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsTap.Reactor.inc#L2024) <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
</details>

#### What changed, for the user
<sub>From the review of `4ca9f67` · This PR's newest commit doesn't change the get-state/set-state output shown there.</sub>
![get-state no longer labels hook 2 as dark, set-state refuses the name dark, and the password is redacted](https://github.com/microsoft/winappCli/blob/6d71794c3e00275547c5d38be03993f37367f1e8/pr-1655/4ca9f67-52862603462/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: hook 2 labeled dark, set-state dark changed filter, password shown as hunter2](https://github.com/microsoft/winappCli/blob/6d71794c3e00275547c5d38be03993f37367f1e8/pr-1655/4ca9f67-52862603462/r1-before-term.png?raw=true)

**After · this PR**

![PR: hook 2 unnamed, dark and filter listed as [?], set-state dark refused, password redacted](media/r1-after-term.png)
</details>

#### What changed in the code
<sub>From the review of `4ca9f67` · The newest commit changes two conditions in existing services; no component or flow changed.</sub>
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_r["Reactor app<br/>publishes hooks=0:count;1:title;2:dark;?:filter"] --> b_p["ParseHooks<br/>🗑️ drops repeated indexes"]:::del
    b_p --> b_t["Engine: name live hooks<br/>trusts every published index"]
    b_t --> b_c["CLI get-state / set-state"]
    b_c --> b_s["CLI source fallback<br/>(ReactorHookSource)"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_r["Reactor app<br/>publishes hooks=0:count;1:title;2:dark;?:filter"] --> a_p["✏️ ParseHooks<br/>keeps repeated indexes"]:::chg
    a_p --> a_d["🆕 DropUncertainIndexes<br/>untrusted index becomes [?]"]:::new
    a_x["✏️ C# source reader<br/>confirms names up to the first unknown hook"]:::chg --> a_d
    a_d --> a_t["✏️ Engine: name live hooks<br/>hides a dropped password's value"]:::chg
    a_t --> a_c["✏️ CLI set-state<br/>refuses a [?] name, new error"]:::chg
    a_c --> a_s["✏️ CLI source fallback<br/>hides text when an unplaced hook is a password"]:::chg
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🆕 the engine drops an index it can't trust · ✏️ get-state shows dark and filter as [?] · ✏️ set-state by that name stops with an error</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant C as winapp CLI
  participant E as DevTools engine (in app)
  participant R as Reactor
  U->>C: devtools get-state "<Counter>"
  C->>E: Reactor.component
  E->>R: published hooks
  R-->>E: 0:count;1:title;2:dark;?:filter
  E-->>C: live hook 2 named "dark" (it is really filter)
  C-->>U: [2] dark state string = "all"
  U->>C: set-state "<Counter>" dark changed
  C->>E: Reactor.setState hook 2 (changes filter, reports success)
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant C as winapp CLI
  participant E as DevTools engine (in app)
  participant R as Reactor
  U->>C: devtools get-state "<Counter>"
  C->>E: Reactor.component
  E->>R: published hooks
  R-->>E: 0:count;1:title;2:dark;?:filter
  E->>E: 🆕 drop index 2 (followed by ?), check against C# source
  E-->>C: ✏️ live hook 2 unnamed; dark and filter listed as [?]
  C-->>U: ✏️ [2] state string = "all", [?] dark, [?] filter
  U->>C: set-state "<Counter>" dark changed
  C-->>U: ✏️ Error: DevTools can't tell which hook 'dark' is
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

A Reactor component's state lives in "hooks", numbered in the order the code calls them. Reactor tells DevTools each hook's name and number, but the number is wrong when a hook comes after a branch, a loop, or a hook that calls other hooks, like `UseIsDarkTheme()`. On `main`, DevTools believed it: `get-state` showed the `filter` value under the name `dark`, `set-state ... dark` quietly changed `filter`, and a password could show up in plain text under another hook's name. Now DevTools drops any number it can't trust and checks the names against the component's C# source. Names it can't place are listed as `[?]`, `set-state` by such a name stops with an error telling you to use the index, and a password stays hidden.
</details>

#### Before → after · recorded live
<sub>PR build at `712f2e1`, portable exe. A Reactor component whose first hook is in a branch, so Reactor can place no hook name, followed by `pwd` used as `PasswordBox(pwd.Trim(), setPwd)`. The earlier review recorded `main`.</sub>

**After · this PR · portable exe**

[![After · this PR · portable exe: PR build: winapp devtools get-state "Login" shows 1 state string = redacted with tries/pwd as ?; set-state "Login" pwd changed is refused](https://github.com/microsoft/winappCli/blob/e06df0c497c14a97ae9fcd19572560b392ae6a7e/pr-1655/712f2e1-52933379501/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/e06df0c497c14a97ae9fcd19572560b392ae6a7e/pr-1655/712f2e1-52933379501/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 34 s)](https://github.com/microsoft/winappCli/blob/e06df0c497c14a97ae9fcd19572560b392ae6a7e/pr-1655/712f2e1-52933379501/r1-after.mp4?raw=true)</sub>

<details><summary>Earlier: Before → after · recorded live · `4ca9f67` (full review)</summary>

<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: Reactor app running; terminal runs get-state Counter (hook 2 labeled dark), set-state Counter dark changed (succeeds, changes filter), get-state Login (password shown as "hunter2" under compact)](https://github.com/microsoft/winappCli/blob/6d71794c3e00275547c5d38be03993f37367f1e8/pr-1655/4ca9f67-52862603462/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/6d71794c3e00275547c5d38be03993f37367f1e8/pr-1655/4ca9f67-52862603462/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 34 s)](https://github.com/microsoft/winappCli/blob/6d71794c3e00275547c5d38be03993f37367f1e8/pr-1655/4ca9f67-52862603462/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same commands: hook 2 unnamed with dark and filter as ?, set-state dark refused with the new error, password redacted](https://github.com/microsoft/winappCli/blob/6d71794c3e00275547c5d38be03993f37367f1e8/pr-1655/4ca9f67-52862603462/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/6d71794c3e00275547c5d38be03993f37367f1e8/pr-1655/4ca9f67-52862603462/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 33 s)](https://github.com/microsoft/winappCli/blob/6d71794c3e00275547c5d38be03993f37367f1e8/pr-1655/4ca9f67-52862603462/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same commands through the MSIX winapp alias on main: same wrong name, set-state changes filter, password shown](https://github.com/microsoft/winappCli/blob/6d71794c3e00275547c5d38be03993f37367f1e8/pr-1655/4ca9f67-52862603462/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/6d71794c3e00275547c5d38be03993f37367f1e8/pr-1655/4ca9f67-52862603462/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 33 s)](https://github.com/microsoft/winappCli/blob/6d71794c3e00275547c5d38be03993f37367f1e8/pr-1655/4ca9f67-52862603462/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same commands through the MSIX winapp alias on the PR: ? dark/filter, set-state error, password redacted](https://github.com/microsoft/winappCli/blob/6d71794c3e00275547c5d38be03993f37367f1e8/pr-1655/4ca9f67-52862603462/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/6d71794c3e00275547c5d38be03993f37367f1e8/pr-1655/4ca9f67-52862603462/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 29 s)](https://github.com/microsoft/winappCli/blob/6d71794c3e00275547c5d38be03993f37367f1e8/pr-1655/4ca9f67-52862603462/r1-after-msix.mp4?raw=true)</sub>

</details>
</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| No hook placeable, password used as `PasswordBox(pwd.Trim(), …)`: `get-state` shows `<redacted>` | ✅ | – |
| Same component, `get-state --json`: no password value, hook not editable | ✅ | – |
| `set-state "<Login>" pwd changed` is refused with "can't tell which hook" | ✅ | – |

<details><summary>Earlier: Tested live (things CI doesn't check) · `4ca9f67` (full review)</summary>

| | Portable exe | MSIX install |
|---|---|---|
| `get-state` no longer labels the hook after `UseIsDarkTheme()` as `dark`; `dark` and `filter` show as `[?]` | ✅ | ✅ |
| `set-state "<Counter>" dark changed` stops with an error instead of changing `filter`; the app's value stays the same | ✅ | ✅ |
| `set-state "<Counter>" 2 some` still works | ✅ | – |
| A password after a helper hook (`UseCompact()`) gets its own name and shows as `<redacted>`, not `"hunter2"` under `compact` | ✅ | ✅ |
| `get-state --json` marks that password `"redacted": true` | ✅ | – |
</details>

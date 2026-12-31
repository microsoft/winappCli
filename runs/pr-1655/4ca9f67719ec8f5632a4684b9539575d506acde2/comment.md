<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `4ca9f67` · tested with CI run 52848132212 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 2 minor finding(s)</summary>

- Password hidden less often in a CLI fallback case: when the engine names no hooks and a password hook sits after a branch with a plain name (for example `pwd`, shown as `PasswordBox(pwd.Trim(), ...)`), `get-state --json` now shows its value; `main` hid all text because the body mentions `PasswordBox`. Follow-up: keep the old body-wide check when names can't be placed. [`ReactorHookSource.cs:412`](https://github.com/microsoft/winappCli/blob/4ca9f67719ec8f5632a4684b9539575d506acde2/src/winapp-CLI/WinApp.Cli/Services/DevTools/ReactorHookSource.cs#L412) <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
- A password-named helper with no state hides and locks every text hook: Reactor publishes it as `0:password;0:title;1:filter`, `password` becomes `[?]`, and `set-state ... filter` is refused (it worked on `main`). It fails closed. Follow-up: treat an entry followed by the same index as holding no hook. [`DevToolsTap.Reactor.inc:1948`](https://github.com/microsoft/winappCli/blob/4ca9f67719ec8f5632a4684b9539575d506acde2/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsTap.Reactor.inc#L1948) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
</details>

#### What changed, for the user
![get-state no longer labels hook 2 as dark, set-state refuses the name dark, and the password is redacted](https://github.com/microsoft/winappCli/blob/6d71794c3e00275547c5d38be03993f37367f1e8/pr-1655/4ca9f67-52862603462/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: hook 2 labeled dark, set-state dark changed filter, password shown as hunter2](https://github.com/microsoft/winappCli/blob/6d71794c3e00275547c5d38be03993f37367f1e8/pr-1655/4ca9f67-52862603462/r1-before-term.png?raw=true)

**After · this PR**

![PR: hook 2 unnamed, dark and filter listed as [?], set-state dark refused, password redacted](media/r1-after-term.png)
</details>

#### What changed in the code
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

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `get-state` no longer labels the hook after `UseIsDarkTheme()` as `dark`; `dark` and `filter` show as `[?]` | ✅ | ✅ |
| `set-state "<Counter>" dark changed` stops with an error instead of changing `filter`; the app's value stays the same | ✅ | ✅ |
| `set-state "<Counter>" 2 some` still works | ✅ | – |
| A password after a helper hook (`UseCompact()`) gets its own name and shows as `<redacted>`, not `"hunter2"` under `compact` | ✅ | ✅ |
| `get-state --json` marks that password `"redacted": true` | ✅ | – |

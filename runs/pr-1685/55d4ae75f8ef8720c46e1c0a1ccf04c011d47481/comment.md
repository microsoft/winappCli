<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `55d4ae7` · tested with CI run 53037268498 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 1 minor finding</summary>

- Focus check can stop typing when reading focus is denied. If an elevated window or the secure desktop keeps focus, UI Automation can return "access denied". `IsFocusWithin` doesn't catch that error (`UnauthorizedAccessException`), so `send-keys` exits 1 instead of typing as it did on main. This needs two unusual conditions at once and was not reproduced live. Smallest fix: add the exception to the catch filter, or file a follow-up issue. [`UiAutomationService.cs:1182`](https://github.com/microsoft/winappCli/blob/55d4ae75f8ef8720c46e1c0a1ccf04c011d47481/src/winapp-CLI/WinApp.UIAutomation/Services/UiAutomationService.cs#L1182) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
</details>

#### Public surface
| | What | Breaking? |
|---|---|---|
| ✏️ Changed | `winapp ui send-keys --target` (post-message): when another control in the window keeps focus for 500 ms, exit 0 (keys typed into that control) → exit 1, nothing typed, `--json` error code `focus_not_acquired` (the code `ui focus` already uses) | ⚠️ yes: scripts that got exit 0 when focus never reached the target now stop |
| 🆕 Added | `IUiAutomation.IsFocusWithin(uiTarget, element, ct)` in the WinApp.UIAutomation NuGet package: is keyboard focus on the element or inside it (true / false / null = can't tell) | no: it has a default body, so existing implementations still compile |

#### What changed, for the user
![ui send-keys --target now types into the named box, or types nothing and says why](https://github.com/microsoft/winappCli/blob/983d9eb6d9fbf43fbd129dba624b2bd0738adc50/pr-1685/55d4ae7-53041651663/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: MainBox empty after the first send-keys; the TrapBox command typed hi into MainBox](https://github.com/microsoft/winappCli/blob/983d9eb6d9fbf43fbd129dba624b2bd0738adc50/pr-1685/55d4ae7-53041651663/r1-before-app.png?raw=true)

**After · this PR**

![PR: MainBox gets hi; the TrapBox command types nothing and exits 1](https://github.com/microsoft/winappCli/blob/983d9eb6d9fbf43fbd129dba624b2bd0738adc50/pr-1685/55d4ae7-53041651663/r1-after-app.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["ui send-keys --target"] --> b_focus["UiAutomationService<br/>FocusAsync"]
    b_cmd --> b_query["SystemUiQuery<br/>focused window right away"]
    b_query --> b_post["PostMessage<br/>to that window"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["✏️ ui send-keys --target<br/>waits up to 500 ms for focus"] --> a_focus["UiAutomationService<br/>FocusAsync"]
    a_cmd --> a_within["🆕 IUiAutomation.IsFocusWithin<br/>yes / no / can't tell"]:::new
    a_within --> a_err["🆕 focus_not_acquired<br/>exit 1, nothing typed"]:::new
    a_cmd --> a_query["SystemUiQuery<br/>focused window after the wait"]
    a_query --> a_post["PostMessage<br/>to that window"]
  end
  BEFORE ~~~ AFTER
  class a_cmd chg
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

**How it works now**
- ✏️ `UiSendKeysCommand`: requested focus, then read the focused window right away → with `--target` and post-message, it polls focus every 50 ms for up to 500 ms before it picks the window to post to.
- 🆕 `UiAutomationService.IsFocusWithin`: walks up from the focused element. Focus on the target or inside it → yes. Another control in the same top-level window → no. Focus on a parent of the target, in another window, or unreadable (for example on a locked PC) → can't tell, and the command types anyway.
- 🆕 New exit-1 path: if the answer is still "no" after 500 ms, nothing is typed and the command reuses the existing `focus_not_acquired` JSON code from `ui focus`.
- ✏️ `DevToolsSelectorUiAutomation` and the test fake forward the new member. `--via send-input`, runs without `--target`, and `ui focus` are unchanged.

<details><summary><b>How it flows</b> · 🆕 wait for focus to reach the target · 🆕 fail with focus_not_acquired instead of typing into the wrong control</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant C as ui send-keys
  participant A as App window
  U->>C: send-keys text=hi --target MainBox
  C->>A: ask UIA to focus MainBox
  C->>A: which control has focus? (right away)
  A-->>C: the Go button (focus not moved yet)
  C->>A: post "hi" to the Go button
  C-->>U: Posted 1 key action(s), exit 0
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant C as ui send-keys
  participant A as App window
  U->>C: send-keys text=hi --target MainBox
  C->>A: ask UIA to focus MainBox
  loop 🆕 every 50 ms, up to 500 ms
    C->>A: 🆕 is focus inside MainBox?
  end
  alt focus arrived (or can't tell)
    C->>A: which control has focus? (after the wait)
    C->>A: post "hi" to MainBox
    C-->>U: Posted 1 key action(s), exit 0
  else 🆕 another control kept focus
    C-->>U: 🆕 Typed nothing ... exit 1 (focus_not_acquired)
  end
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

`winapp ui send-keys --target MainBox` first asks the app to put the cursor in MainBox, then types. Apps move the cursor a moment later, but winapp typed right away, so the text went to whatever had the cursor before, or was lost, while the command still reported success. Now winapp waits up to half a second for the cursor to reach MainBox before it types. If another control keeps the cursor, winapp types nothing and exits 1 with a message saying so.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: send-keys --target MainBox reports Posted, but get-value MainBox prints an empty line; send-keys --target TrapBox reports Posted and the text lands in MainBox](https://github.com/microsoft/winappCli/blob/983d9eb6d9fbf43fbd129dba624b2bd0738adc50/pr-1685/55d4ae7-53041651663/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/983d9eb6d9fbf43fbd129dba624b2bd0738adc50/pr-1685/55d4ae7-53041651663/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 36 s)](https://github.com/microsoft/winappCli/blob/983d9eb6d9fbf43fbd129dba624b2bd0738adc50/pr-1685/55d4ae7-53041651663/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: send-keys --target MainBox types hi (get-value prints hi); send-keys --target TrapBox types nothing and prints the 'Typed nothing' error](https://github.com/microsoft/winappCli/blob/983d9eb6d9fbf43fbd129dba624b2bd0738adc50/pr-1685/55d4ae7-53041651663/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/983d9eb6d9fbf43fbd129dba624b2bd0738adc50/pr-1685/55d4ae7-53041651663/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 30 s)](https://github.com/microsoft/winappCli/blob/983d9eb6d9fbf43fbd129dba624b2bd0738adc50/pr-1685/55d4ae7-53041651663/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same three commands with the main MSIX alias: same wrong-control behavior as portable](https://github.com/microsoft/winappCli/blob/983d9eb6d9fbf43fbd129dba624b2bd0738adc50/pr-1685/55d4ae7-53041651663/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/983d9eb6d9fbf43fbd129dba624b2bd0738adc50/pr-1685/55d4ae7-53041651663/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 21 s)](https://github.com/microsoft/winappCli/blob/983d9eb6d9fbf43fbd129dba624b2bd0738adc50/pr-1685/55d4ae7-53041651663/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same three commands with the PR MSIX alias: MainBox gets hi, TrapBox fails with the 'Typed nothing' message](https://github.com/microsoft/winappCli/blob/983d9eb6d9fbf43fbd129dba624b2bd0738adc50/pr-1685/55d4ae7-53041651663/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/983d9eb6d9fbf43fbd129dba624b2bd0738adc50/pr-1685/55d4ae7-53041651663/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 22 s)](https://github.com/microsoft/winappCli/blob/983d9eb6d9fbf43fbd129dba624b2bd0738adc50/pr-1685/55d4ae7-53041651663/r1-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| WinForms window, button focused: `send-keys text=hi --target MainBox` lands in MainBox (main lost it in 8 of 8 starts) | ✅ | ✅ |
| Box that hands focus back to the button: main typed into the previous box and exited 0; PR types nothing and exits 1 with `focus_not_acquired` | ✅ | ✅ |
| No `--target`: types right away (no wait); `--via send-input` unchanged | ✅ | – |
| WinUI sample TextBox: still types correctly (same as main) | ✅ | – |
| `main`: fresh Character Map, `send-keys text=hi --target 104`, `get-value 104` (the PR's repro) (1 of 2 runs) | ❌ 1 of 10 typed into the box; the other run saw 5 of 5 work on x64 | ❌ box empty |
| This PR: same Character Map steps | ✅ 10 of 10 (other run: 5 of 5) | ✅ 6 of 6 |
| No added delay in the normal case (main 247–279 ms, PR 271–304 ms per call) | ✅ | – |
| Targets that can't take focus (label, disabled button) behave as on `main` | ✅ | – |
| Elevated window keeping focus (minor finding) | – | – |

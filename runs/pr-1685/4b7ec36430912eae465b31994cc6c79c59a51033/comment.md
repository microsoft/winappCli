<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer checks the 🟡 item below, then can approve.

<sub>Reviewed `4b7ec36` · re-checked the changes since `55d4ae7` · AI-generated, maintainers decide</sub>

This PR fixes `winapp ui send-keys --target`, which typed into the control that had focus before. Now it waits up to 500 ms for focus to reach the target. If the old control still has focus after that, it types nothing and exits 1. Nothing blocks. One behavior needs a maintainer's call: when an app moves focus to a different control, the keys go there. The fix was tested live on `4b7ec36` with the portable exe: click-to-edit fields, the WinForms test window and Character Map.

<details><summary>Since the last review (`55d4ae7` → `4b7ec36`)</summary>

The new commits do two things. Click-to-edit fields (a control that swaps itself for a text box when it gets focus) now work: the command fails only when the control that had focus before still has it. Typing also continues when Windows denies reading keyboard focus.

| Earlier finding | Status |
|---|---|
| Focus check can stop typing when reading focus is denied | ✅ fixed: the "access denied" error is now caught and treated as "can't tell", and a new unit test covers it ([`UiAutomationService.cs:1182`](https://github.com/microsoft/winappCli/blob/4b7ec36430912eae465b31994cc6c79c59a51033/src/winapp-CLI/WinApp.UIAutomation/Services/UiAutomationService.cs#L1182)). Not run live, because it needs an elevated window. |
</details>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

**🟡 Needs a human check** · When the target hands focus to another control, the text goes there and the command succeeds · [`UiSendKeysCommand.cs:523`](https://github.com/microsoft/winappCli/blob/4b7ec36430912eae465b31994cc6c79c59a51033/src/winapp-CLI/WinApp.Cli/Commands/UiSendKeysCommand.cs#L523) <!-- finding F2 -->
<details><summary>Show me · why it matters · smallest fix</summary>

<sub>New since `55d4ae7`.</sub>

A WinForms field `RedirectBox` moves focus to `OtherBox` when it gets focus. On this PR's build:

```console
> winapp ui send-keys text=hi -a <pid> --target RedirectBox
✓ Posted 1 key action(s) via post-message        (exit 0)
> winapp ui get-value OtherBox -a <pid>
hi
> winapp ui get-value RedirectBox -a <pid>
                                                  (empty)
```

At `55d4ae7` this exited 1 and typed nothing. On `main` it also typed into the wrong control. Now the guard fails only when the control that had focus *before* still has it. Focus on any other control counts as success, because a click-to-edit field looks exactly the same to winapp.

**Why it matters:** a script asked for `RedirectBox`, got exit 0, and its text is in `OtherBox`. A real user clicking the field would see the same thing, so this may be the intended trade-off.

**Smallest fix, if it's not intended:** fail when focus ends on a different control that already existed before the request, and allow only a control that appeared after it (the click-to-edit editor). Otherwise, leave it as is.

Why it isn't marked blocking: reproduced live, but two of three reviewers judged it an intended trade-off that isn't worse than `main`. A maintainer should decide.
</details>

- [ ] 👍 useful <!-- wr-rate 2 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
- [ ] 😕 unsure <!-- wr-rate 2 unsure -->


<details><summary>⚪ 2 minor findings</summary>

- The "same control still has focus" check compares selector text, which includes the control's name when it has no AutomationId. If that name changes during the 500 ms wait (for example, a validation label), winapp types into it instead of exiting 1. This needs the target to refuse focus as well. Smallest fix: compare only the runtime-ID part, or use UI Automation's element comparison. [`UiSendKeysCommand.cs:523`](https://github.com/microsoft/winappCli/blob/4b7ec36430912eae465b31994cc6c79c59a51033/src/winapp-CLI/WinApp.Cli/Commands/UiSendKeysCommand.cs#L523) <sub>New since `55d4ae7`.</sub> <!-- finding F3 -->
  - [ ] 👍 useful <!-- wr-rate 3 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 3 down -->
  - [ ] 😕 unsure <!-- wr-rate 3 unsure -->
- If focus can't be read before the request, the guard is skipped and keys are typed as on `main`. For example, the foreground request was refused, or focus is inside a WebView2 child. This needs the target to refuse focus too. A follow-up issue is enough. [`UiSendKeysCommand.cs:331`](https://github.com/microsoft/winappCli/blob/4b7ec36430912eae465b31994cc6c79c59a51033/src/winapp-CLI/WinApp.Cli/Commands/UiSendKeysCommand.cs#L331) <sub>New since `55d4ae7`.</sub> <!-- finding F4 -->
  - [ ] 👍 useful <!-- wr-rate 4 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 4 down -->
  - [ ] 😕 unsure <!-- wr-rate 4 unsure -->
</details>

#### Public surface
<sub>From the review of `55d4ae7` · These commits add no command, option or public API; surface-diff.json shows no CLI changes.</sub>
| | What | Breaking? |
|---|---|---|
| ✏️ Changed | `winapp ui send-keys --target` (post-message): when another control in the window keeps focus for 500 ms, exit 0 (keys typed into that control) → exit 1, nothing typed, `--json` error code `focus_not_acquired` (the code `ui focus` already uses) | ⚠️ yes: scripts that got exit 0 when focus never reached the target now stop |
| 🆕 Added | `IUiAutomation.IsFocusWithin(uiTarget, element, ct)` in the WinApp.UIAutomation NuGet package: is keyboard focus on the element or inside it (true / false / null = can't tell) | no: it has a default body, so existing implementations still compile |

#### What changed, for the user
<sub>From the review of `55d4ae7` · What users see for the main fix is unchanged; click-to-edit behavior is shown in the new clip.</sub>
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
    b_cmd["winapp ui send-keys --target"] --> b_uia["UiAutomationService<br/>FocusAsync"]
    b_cmd --> b_hwnd["Focused window lookup<br/>(right after the focus request)"]
    b_hwnd --> b_post["PostMessage to the focused control"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["✏️ winapp ui send-keys --target<br/>reads focus before, waits up to 500 ms"]:::chg --> a_uia["UiAutomationService<br/>FocusAsync"]
    a_cmd --> a_within["🆕 IUiAutomation.IsFocusWithin<br/>yes / no / can't tell"]:::new
    a_cmd --> a_prev["🆕 Focused control before the request<br/>(its selector)"]:::new
    a_cmd --> a_err["🆕 focus_not_acquired error<br/>exit 1, nothing typed"]:::new
    a_cmd --> a_hwnd["Focused window lookup<br/>(after focus arrives)"]
    a_hwnd --> a_post["PostMessage to the focused control"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

**How it works now**
- ✏️ `UiSendKeysCommand` (post-message with `--target`): looked up the focused window right after asking for focus → reads which control has focus, asks for focus, then polls until focus is on the target or 500 ms pass.
- 🆕 `IUiAutomation.IsFocusWithin`: returns yes when focus is on the target or inside it. It returns no when another control in the same window has focus, and "can't tell" when focus can't be read (locked PC, access denied). It has a default body, so existing implementers still compile.
- 🆕 `FocusNeverMovedAsync`: after the wait, exits 1 with `focus_not_acquired` only when the control that had focus before still has it. Focus on a new control (a click-to-edit editor) or "can't tell" → types as before.
- ✏️ `UiAutomationService.IsFocusWithin`: also treats "access denied" as "can't tell" instead of failing the command.
- `--via send-input`, `ui focus` and `send-keys` without `--target` are unchanged.

<details><summary><b>How it flows</b> · 🆕 read focus before the request · 🆕 wait until focus arrives · 🆕 exit 1 if the old control kept focus</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant C as send-keys
  participant A as UI Automation
  participant App as App
  U->>C: send-keys text=hi --target MainBox
  C->>A: FocusAsync(MainBox)
  A->>App: SetFocus (app applies it a few ms later)
  C->>App: which control has focus? (still the old one)
  C->>App: PostMessage "hi" to the old control
  C-->>U: Posted, exit 0
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant C as send-keys
  participant A as UI Automation
  participant App as App
  U->>C: send-keys text=hi --target MainBox
  C->>A: 🆕 read the focused control (before)
  C->>A: FocusAsync(MainBox)
  A->>App: SetFocus
  loop 🆕 every few ms, up to 500 ms
    C->>A: IsFocusWithin(MainBox)?
  end
  alt ✏️ focus on MainBox, moved to another control, or can't tell
    C->>App: PostMessage "hi" to the focused control
    C-->>U: Posted, exit 0
  else 🆕 the control from before still has focus
    C-->>U: Typed nothing, exit 1 (focus_not_acquired)
  end
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

When you ask winapp to type into a box, it first asks the app to put the cursor in that box. Apps take a moment to do that, and winapp used to start typing before the cursor had moved, so the text landed in the wrong place or was lost. Now winapp waits until the cursor is in the box. If the cursor never leaves the old spot, winapp types nothing and says so. If the cursor jumps somewhere new, for example a field that turns into a text box when you click it, winapp types there.
</details>

#### Before → after · recorded live
<sub>This PR's portable exe on `4b7ec36`: click-to-edit field, a text box while a button has focus, and a field that hands focus back. `main` wasn't re-run; the earlier recording below shows it.</sub>

**After · this PR · portable exe**

[![After · this PR · portable exe: WinForms test window, Go button focused: send-keys --target EditMe (click-to-edit) types hi into EditorBox, exit 0; send-keys --target MainBox types hi; send-keys --target TrapBox (hands focus back) types nothing, exit 1.](https://github.com/microsoft/winappCli/blob/363f9d32acbde7437d43fcbaa5161f34436f6687/pr-1685/4b7ec36-53050124096/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/363f9d32acbde7437d43fcbaa5161f34436f6687/pr-1685/4b7ec36-53050124096/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 39 s)](https://github.com/microsoft/winappCli/blob/363f9d32acbde7437d43fcbaa5161f34436f6687/pr-1685/4b7ec36-53050124096/r1-after.mp4?raw=true)</sub>

<details><summary>Earlier: Before → after · recorded live · `55d4ae7` (full review)</summary>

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
</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| Click-to-edit field: `send-keys text=hi --target EditMe` → `EditorBox` = hi, exit 0 | ✅ | – |
| Go button focused: `send-keys text=hi --target MainBox` → `MainBox` = hi | ✅ | – |
| Field that hands focus back to `MainBox`: types nothing, exit 1 | ✅ | – |
| Fresh Character Map, `send-keys text=hi --target 104` (3 tries) | ✅ 3 of 3 | – |
| Field that hands focus to a third control: text goes there, exit 0 (see 🟡 above) | – | – |
| Reading focus denied by an elevated window (needs admin) | – | – |

<sub>MSIX not re-tested: these commits don't touch packaging or install.</sub>

<details><summary>Earlier: Tested live (things CI doesn't check) · `55d4ae7` (full review)</summary>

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
</details>

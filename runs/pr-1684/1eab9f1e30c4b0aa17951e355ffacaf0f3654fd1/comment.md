<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer checks the 🟡 item below, then can approve.

<sub>Reviewed `1eab9f1` · re-checked the changes since `dc873e7` · AI-generated, maintainers decide</sub>

This PR lets `winapp ui click`, `focus`, `send-keys --target` and related commands act on controls inside a web page shown in a WinUI 3 `WebView2` (or WPF `WebView2CompositionControl`), where `main` refuses them because the page's window belongs to the browser's process. The earlier blocking finding is fixed: on `1eab9f1`, `winapp ui send-keys hello --target Box` typed the text into the page in every live run (21 scripted runs plus the recorded one). One item is left for a maintainer to decide: `send-keys` still doesn't confirm the text arrived.

<details><summary>Since the last review (`dc873e7` → `1eab9f1`)</summary>

When winapp focuses a control on a web page, it now also asks the page itself to take focus, so the browser stops dropping the keys that follow. A unit test covers when this extra request is made.

| Earlier finding | Status |
|---|---|
| `ui send-keys --target` on a web-page input still says it worked when nothing was typed | ✅ fixed: the same steps typed the text every time on `1eab9f1` (before: 0 of 8), see the image below and the clip · [`UiAutomationService.cs:1154`](https://github.com/microsoft/winappCli/blob/1eab9f1e30c4b0aa17951e355ffacaf0f3654fd1/src/winapp-CLI/WinApp.UIAutomation/Services/UiAutomationService.cs#L1154) |

![PR build in a terminal: send-keys hello --target Box reports success and get-value Box right after shows starthello](https://github.com/microsoft/winappCli/blob/3fa76a2ffae7d901b12d53b6b0360e8f8fcb7a41/pr-1684/1eab9f1-53070904370/r1-finding-2.png?raw=true)
</details>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

**🟡 Needs a human check** · `send-keys --target` still reports success without checking that the text arrived · [`UiSendKeysCommand.cs:347`](https://github.com/microsoft/winappCli/blob/1eab9f1e30c4b0aa17951e355ffacaf0f3654fd1/src/winapp-CLI/WinApp.Cli/Commands/UiSendKeysCommand.cs#L347) <!-- finding F3 -->
<details><summary>Show me · why it matters · smallest fix</summary>

<sub>New since `dc873e7`.</sub>

**What is wrong:** the new commit fixes the cause of the dropped keys by asking the page to take focus. If the page ignores that request, winapp only writes it to the debug log ([`UiAutomationService.cs:1166`](https://github.com/microsoft/winappCli/blob/1eab9f1e30c4b0aa17951e355ffacaf0f3654fd1/src/winapp-CLI/WinApp.UIAutomation/Services/UiAutomationService.cs#L1166)). `send-keys` then only checks that *some* window of the browser has focus, not that the text box does, so it posts the keys and exits 0:
```
page ignores the focus request
> winapp ui send-keys hello -a myapp --target Box
☑ Posted 1 key action(s) via post-message        ← exit 0
> winapp ui get-value Box -a myapp
                                                  ← still empty (expected: the text, or a non-zero exit)
```
**Why it matters:** scripts and agents trust exit 0. This was the "why it matters" of the earlier finding, and its suggested fix (check the result) wasn't taken.

**Smallest fix:** when the element has a `KeyboardWindowHandle` and keys go by post-message, read the value before and after and fail with the existing `focus_not_acquired` error if it didn't change. Or, after `FocusAsync`, check `HasKeyboardFocus` on the element the way `ui focus` does.

**Why it isn't blocking:** all three review passes found this path in the code, but it needs the page to refuse focus, which never happened live: 22 of 22 runs on `1eab9f1` typed the text. Maintainers decide whether a follow-up issue is enough.
</details>

- [ ] 👍 useful <!-- wr-rate 5 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 5 down -->
- [ ] 😕 unsure <!-- wr-rate 5 unsure -->


<details><summary>⚪ 1 minor finding</summary>

- After `winapp ui focus Box`, the browser's own window (`Chrome_WidgetWin_1` in `msedgewebview2`) stays in front when winapp runs from a background script rather than a visible terminal. Later commands on the same app are then refused with "not in the foreground", including the suggested `winapp ui focus -w <hwnd>`, until someone clicks the app. In our runs, `focus Box` followed by `click CounterButton` was refused in 4 of 4 cycles. From a visible terminal every step worked. We couldn't tell whether this started with `1eab9f1`. Optional follow-up issue. [`UiFocusCommand.cs:197`](https://github.com/microsoft/winappCli/blob/1eab9f1e30c4b0aa17951e355ffacaf0f3654fd1/src/winapp-CLI/WinApp.Cli/Commands/UiFocusCommand.cs#L197) <!-- finding F4 -->
  - [ ] 👍 useful <!-- wr-rate 6 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 6 down -->
  - [ ] 😕 unsure <!-- wr-rate 6 unsure -->
</details>

#### Public surface
<sub>From the review of `8caaefc` · the latest commit changes no command, option, output field or other public surface (surface-diff has no changes)</sub>
| | What | Breaking? |
|---|---|---|
| 🆕 Added | NuGet `Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation`: `UiElement.KeyboardWindowHandle`, the browser window that takes keyboard input for web-page content | no |
| ✏️ Changed | `winapp ui` `--json` `hwnd` for elements inside a WebView2 page: the browser's window → the app's own window | no |
| ✏️ Changed | Skill `winapp-ui-automation` and `docs/guides/ui-automation.md`: no longer tell you to use `--at` coordinates for WebView2 content | no |

#### What changed, for the user
<sub>From the review of `8caaefc` · the latest commit makes typing into web-page inputs reliable but doesn't change which commands work on page content</sub>
![Click on a web-page button now works; focus and send-keys on the page input still don't](https://github.com/microsoft/winappCli/blob/ecfb43243cb561b072bf23e3813a638def9a98d0/pr-1684/8caaefc-53033891405/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: click, focus and send-keys on the page are all refused with "belongs to a different process"](https://github.com/microsoft/winappCli/blob/ecfb43243cb561b072bf23e3813a638def9a98d0/pr-1684/8caaefc-53033891405/r1-before-term.png?raw=true)

**After · this PR**

![PR: click works, focus fails with "No interactive desktop", send-keys says posted but types nothing](https://github.com/microsoft/winappCli/blob/ecfb43243cb561b072bf23e3813a638def9a98d0/pr-1684/8caaefc-53033891405/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["ui click / focus / send-keys"] --> b_svc["UiAutomationService<br/>finds the element"]
    b_svc --> b_win["Nearest window<br/>(browser's page window)"]
    b_win --> b_chk["Process check<br/>another process → refuse"]
    b_chk --> b_guard["ForegroundGuard<br/>only target or its root"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["✏️ ui focus / send-keys<br/>wait for and check the keyboard window"]:::chg --> a_svc["✏️ UiAutomationService<br/>walks up to the app window"]:::chg
    a_svc --> a_el["🆕 UiElement.KeyboardWindowHandle<br/>browser window that takes keys"]:::new
    a_svc --> a_focus["✏️ FocusAsync<br/>SetFocus + asks the page to take focus"]:::chg
    a_cmd --> a_err["🆕 focus_not_acquired error<br/>when no window holds focus"]:::new
    a_cmd --> a_guard["✏️ ForegroundGuard<br/>accepts windows under the same root"]:::chg
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

**How it works now**
- ✏️ `UiAutomationService` (window resolution): stopped at the first window, which belongs to the browser's process, and refused → keeps walking up to the app window that shows the page. It still refuses if no window on the way up belongs to the app.
- 🆕 `UiElement.KeyboardWindowHandle`: records the browser window that takes keyboard focus for such elements (not in `--json`; `hwnd` in `--json` is now the app's window).
- ✏️ `UiAutomationService.FocusAsync`: `SetFocus` only → `SetFocus`, then, for content that another process hosts, asks the page to take focus (`LegacyIAccessible` `Select(TAKEFOCUS)`). Failures are ignored.
- ✏️ `UiFocusCommand` / `UiSendKeysCommand`: checked the app window → wait up to 500 ms for the browser window to come forward and check that window. 🆕 `send-keys` fails with `focus_not_acquired` when no window holds focus.
- ✏️ `ForegroundGuard`: accepted only the target or its root → also accepts any window under the same root (a dialog is its own root, so it is still refused).

<details><summary><b>How it flows</b> · ✏️ the element resolves to the app window · 🆕 the page is asked to take focus · 🆕 winapp waits for the browser window and refuses when nothing has focus</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant W as winapp ui send-keys --target Box
  participant S as UiAutomationService
  participant P as Web page (browser process)
  U->>W: send-keys hello --target Box
  W->>S: find "Box"
  S->>S: nearest window belongs to the browser process
  S-->>W: refuse: window belongs to a different process
  W-->>U: ❌ error, nothing typed
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant W as winapp ui send-keys --target Box
  participant S as UiAutomationService
  participant P as Web page (browser process)
  U->>W: send-keys hello --target Box
  W->>S: find "Box"
  S->>S: ✏️ walk up to the app window, 🆕 remember the browser window as KeyboardWindowHandle
  W->>S: FocusAsync(Box)
  S->>P: SetFocus, then 🆕 ask the page to take focus
  W->>W: 🆕 wait for the browser window to come forward, refuse if no window has focus
  W->>P: post "hello" to the browser window
  W-->>U: ☑ Posted 1 key action(s)
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

A web page inside a WinUI app is drawn by a separate browser process, in a window that process owns. winapp saw that window, decided it belonged to some other app, and refused to click or type, which is a safety check. This PR teaches winapp to look further up and find the app window that shows the page, so the same commands now work. Typing needed one more step: the browser only accepts keys when the page itself has focus. So when winapp focuses a text box on the page, it now also asks the page to take focus.
</details>

#### Before → after · recorded live
<sub>The earlier finding's steps on this PR (`1eab9f1`), portable exe, in a visible terminal. `main` is unchanged since the last review, which recorded it.</sub>

**After · this PR · portable exe**

[![After · this PR · portable exe: Visible terminal on the PR build: ui focus Box, ui send-keys hello --target Box, ui get-value Box shows starthello (page box updates), then ui focus TextInput, ui click CounterButton, ui focus Box, ui click CounterButton all succeed](https://github.com/microsoft/winappCli/blob/3fa76a2ffae7d901b12d53b6b0360e8f8fcb7a41/pr-1684/1eab9f1-53070904370/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/3fa76a2ffae7d901b12d53b6b0360e8f8fcb7a41/pr-1684/1eab9f1-53070904370/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 53 s)](https://github.com/microsoft/winappCli/blob/3fa76a2ffae7d901b12d53b6b0360e8f8fcb7a41/pr-1684/1eab9f1-53070904370/r1-after.mp4?raw=true)</sub>

<details><summary>Earlier: Before → after · recorded live · `8caaefc` (full review)</summary>

<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: main portable exe from a terminal: ui click Go, ui focus Box, ui send-keys hello --target Box, ui get-value Box on the WebView2 page; click, focus and send-keys refused with 'belongs to a different process'](https://github.com/microsoft/winappCli/blob/ecfb43243cb561b072bf23e3813a638def9a98d0/pr-1684/8caaefc-53033891405/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/ecfb43243cb561b072bf23e3813a638def9a98d0/pr-1684/8caaefc-53033891405/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 44 s)](https://github.com/microsoft/winappCli/blob/ecfb43243cb561b072bf23e3813a638def9a98d0/pr-1684/8caaefc-53033891405/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: PR portable exe, same steps: click works (page logs 'clicked Go'), focus fails with 'No interactive desktop', send-keys says posted but the box stays empty](https://github.com/microsoft/winappCli/blob/ecfb43243cb561b072bf23e3813a638def9a98d0/pr-1684/8caaefc-53033891405/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/ecfb43243cb561b072bf23e3813a638def9a98d0/pr-1684/8caaefc-53033891405/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 41 s)](https://github.com/microsoft/winappCli/blob/ecfb43243cb561b072bf23e3813a638def9a98d0/pr-1684/8caaefc-53033891405/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: main MSIX alias, same steps: all three refused with 'belongs to a different process'](https://github.com/microsoft/winappCli/blob/ecfb43243cb561b072bf23e3813a638def9a98d0/pr-1684/8caaefc-53033891405/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/ecfb43243cb561b072bf23e3813a638def9a98d0/pr-1684/8caaefc-53033891405/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 41 s)](https://github.com/microsoft/winappCli/blob/ecfb43243cb561b072bf23e3813a638def9a98d0/pr-1684/8caaefc-53033891405/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: PR MSIX alias, same steps: click works, focus fails with 'No interactive desktop', send-keys says posted but the box stays empty](https://github.com/microsoft/winappCli/blob/ecfb43243cb561b072bf23e3813a638def9a98d0/pr-1684/8caaefc-53033891405/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/ecfb43243cb561b072bf23e3813a638def9a98d0/pr-1684/8caaefc-53033891405/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 44 s)](https://github.com/microsoft/winappCli/blob/ecfb43243cb561b072bf23e3813a638def9a98d0/pr-1684/8caaefc-53033891405/r1-after-msix.mp4?raw=true)</sub>

</details>
</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `ui focus Box`, then `ui send-keys hello --target Box` types into the web page input (earlier finding) | ✅ 9 of 9, plus the recorded run | – |
| `send-keys --target Box` after focus was first moved to a native control | ✅ 12 of 12 | – |
| Native WinUI controls still work after the page took focus (`ui focus TextInput`, `ui click CounterButton`) | ✅ from a visible terminal; ❌ refused in some runs from a background script (minor finding) | – |

<sub>The MSIX wasn't retested: this PR's latest commit doesn't touch packaging or install. The sample app ran unpackaged, with a `WebView2` page added for the test.</sub>

<details><summary>Earlier: Tested live (things CI doesn't check) · `8caaefc` (full review)</summary>

| | Portable exe | MSIX install |
|---|---|---|
| `main`: click, focus and send-keys on web-page content are refused ("different process") | ✅ | ✅ |
| PR: `ui click Go` clicks a button inside the WebView2 page | ✅ | ✅ |
| PR: `ui focus Box` focuses an input inside the page | ❌ | ❌ |
| PR: `ui send-keys hello --target Box` types into the page input | ❌ | ❌ |
| PR: native controls still work after the page took focus (`ui focus TextInput`, `ui click CounterButton`) | ✅ | – |
</details>

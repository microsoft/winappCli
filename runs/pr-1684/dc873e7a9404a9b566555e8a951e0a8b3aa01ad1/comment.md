<!-- winapp-reviewer v1 -->
### 🤖 AI review · ⚠️ 1 blocking finding
**Next →** @nmetulev fix 1 finding. Maintainers: nothing yet.

<sub>Reviewed `dc873e7` · re-checked the changes since `8caaefc` · AI-generated, maintainers decide</sub>

This PR lets `winapp ui click`, `focus`, `invoke` and the other input commands act on a web page shown inside a WinUI 3 `WebView2` (or WPF `WebView2CompositionControl`), which `main` refuses. CI is green now, and on `dc873e7` `ui focus` on a page input works every time in a live test. One problem is left: `ui send-keys --target` on a page input often types nothing but still says it worked.

<details><summary>Since the last review (`8caaefc` → `dc873e7`)</summary>

The new commits fix the test hooks that broke the UI Automation suite, add a short wait after focusing page content until the browser window is in front, make `send-keys` fail when no window holds keyboard focus, set the keyboard window for elements found on a second app window, and add a line to the skill.

| Earlier finding | Status |
|---|---|
| The UI Automation test suite fails, so CI is red | ✅ fixed: the window walk now uses the hooks the tests replace, and `validate-tests (UIAutomation)` passes · [`UiAutomationService.cs:3117`](https://github.com/microsoft/winappCli/blob/dc873e7a9404a9b566555e8a951e0a8b3aa01ad1/src/winapp-CLI/WinApp.UIAutomation/Services/UiAutomationService.cs#L3117) |
| `ui focus` and `ui send-keys --target` fail on a web-page input, and send-keys says it worked | still open, for `send-keys` only: `focus` now works (3 of 3 runs from a terminal, 10 of 10 in a loop), but `send-keys` still reports success while typing nothing · [`UiSendKeysCommand.cs:344`](https://github.com/microsoft/winappCli/blob/dc873e7a9404a9b566555e8a951e0a8b3aa01ad1/src/winapp-CLI/WinApp.Cli/Commands/UiSendKeysCommand.cs#L344) |
| Elements on a second app window never get the keyboard window | ✅ fixed: that search path now calls `SetResolvedWindowHandle` · [`UiAutomationService.cs:2050`](https://github.com/microsoft/winappCli/blob/dc873e7a9404a9b566555e8a951e0a8b3aa01ad1/src/winapp-CLI/WinApp.UIAutomation/Services/UiAutomationService.cs#L2050) |
| The skill still says `focus` then `send-keys` for web pages | ✅ fixed: it now says to use `set-value` or `send-keys --target`, then check with `get-value` · [`SKILL.md:381`](https://github.com/microsoft/winappCli/blob/dc873e7a9404a9b566555e8a951e0a8b3aa01ad1/plugins/winapp/skills/winapp-ui-automation/SKILL.md#L381) |
</details>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

**🟠 Blocking** · `ui send-keys --target` on a web-page input still says it worked when nothing was typed · [`UiSendKeysCommand.cs:344`](https://github.com/microsoft/winappCli/blob/dc873e7a9404a9b566555e8a951e0a8b3aa01ad1/src/winapp-CLI/WinApp.Cli/Commands/UiSendKeysCommand.cs#L344) <!-- finding F1 -->
<details><summary>Show me · why it matters · smallest fix</summary>

![PR build in a terminal: send-keys hello --target Box prints "Posted 1 key action(s)", and get-value Box right after shows the box is still empty](https://github.com/microsoft/winappCli/blob/a10269909ef720ea004d6ded7f194d53b945f6b7/pr-1684/dc873e7-53055906521/r1-finding-2.png?raw=true)

The WinUI sample with a WebView2 page (a "Go" button and an input labelled "Box"), PR build `dc873e7`, typed into a normal terminal:
```
> winapp ui click Go -a winui-app
☑ click on btn-go-4ad4 at (1335, 222)
> winapp ui focus Box -a winui-app
Focused txt-box-4ad5
> winapp ui send-keys hello -a winui-app --target Box
☑ Posted 1 key action(s) via post-message          ← exit 0
> winapp ui get-value Box -a winui-app
Box                                                 ← the element's name; the box is empty
```
The page logged "focused Box" but no input. In a loop of 8 runs (`click Go`, then `send-keys kN --target Box --json`, then `get-value Box`), nothing was typed in any run. 6 runs still exited 0, with `"hwnd"` set to the page's inner render window (`Chrome_RenderWidgetHostHWND` in `msedgewebview2`). The other 2 failed with the new "did not take keyboard focus" error. Earlier, one terminal run did type `hello`. Expected: the text appears, or the command fails.

**Why it matters:** scripts and agents trust exit 0 and move on, so a form gets submitted empty with no sign that anything went wrong. The new check fails only when no window holds keyboard focus. Here the browser reports its render window as focused, so the keys are posted there and dropped. The XAML "may not be delivered" warning doesn't fire for `Chrome_*` window classes either.

**Smallest fix:** when the element has a `KeyboardWindowHandle` (content that another process hosts) and the keys go by post-message, don't report success without checking. Either refuse with the existing `focus_not_acquired` error and point to `--via send-input` or `set-value`, or read the value before and after and fail if it didn't change.
</details>

- [ ] 👍 useful <!-- wr-rate 2 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
- [ ] 😕 unsure <!-- wr-rate 2 unsure -->

#### Public surface
<sub>From the review of `8caaefc` · This push adds no commands, options or JSON fields; focus_not_acquired already exists on main.</sub>
| | What | Breaking? |
|---|---|---|
| 🆕 Added | NuGet `Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation`: `UiElement.KeyboardWindowHandle`, the browser window that takes keyboard input for web-page content | no |
| ✏️ Changed | `winapp ui` `--json` `hwnd` for elements inside a WebView2 page: the browser's window → the app's own window | no |
| ✏️ Changed | Skill `winapp-ui-automation` and `docs/guides/ui-automation.md`: no longer tell you to use `--at` coordinates for WebView2 content | no |

#### What changed, for the user
<sub>From the review of `8caaefc` · This push didn't change what users see beyond the fixes shown in the findings table.</sub>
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
    b_cmd["ui click / focus / send-keys"] --> b_find["UiAutomationService<br/>finds the page element"]
    b_find --> b_res["ResolveTopLevelWindowHandle<br/>stops at the first window up"]
    b_res --> b_hwnd["Browser window<br/>(msedgewebview2 process)"]
    b_hwnd --> b_chk["Target check<br/>'belongs to a different process'"]
    b_chk --> b_out["Refused"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["✏️ ui click / focus / send-keys<br/>use the keyboard window for focus and keys"] --> a_find["UiAutomationService<br/>finds the page element"]
    a_find --> a_res["✏️ ResolveWindows + 🆕 SelectAppWindow<br/>keeps walking up to the app's window"]
    a_res --> a_el["✏️ UiElement<br/>WindowHandle = app window<br/>🆕 KeyboardWindowHandle = browser window"]
    a_el --> a_wait["🆕 WaitForForegroundAsync<br/>up to 500 ms for the browser window"]
    a_wait --> a_guard["✏️ ForegroundGuard<br/>also accepts a child of the same top-level window"]
    a_guard --> a_sk["✏️ send-keys post-message<br/>🆕 fails if no window has keyboard focus"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
  class a_wait new
  class a_cmd,a_res,a_el,a_guard,a_sk chg
```

**How it works now**
- ✏️ `UiAutomationService.ResolveWindows`: stopped at the first window above the element (the browser's) → keeps walking up until a window belongs to the app (or is owned by one), using 🆕 `SelectAppWindow`. If none does, it still returns the browser window, so the target check still refuses.
- 🆕 `UiElement.KeyboardWindowHandle`: the browser window that takes the keyboard when page content is focused. It is left out of `--json`. `hwnd` in `--json` is now the app window.
- ✏️ `ui focus` / `ui send-keys --target`: after focusing, 🆕 `WaitForForegroundAsync` waits up to 500 ms for the browser window to come to the front, then checks the foreground against that window instead of the app window.
- ✏️ `ForegroundGuard.ForegroundBelongsTo`: accepted only the target's top-level window → also accepts any window under that same top-level window. A dialog is its own top-level window, so it is still refused.
- 🆕 `ui send-keys` (post-message): fails with `focus_not_acquired` when the browser window has no focused child. It still posts and exits 0 when it finds one (see the finding).

<details><summary><b>How it flows</b> · ✏️ find walks up to the app window · 🆕 wait for the browser window · 🆕 fail when nothing is focused</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as winapp ui send-keys --target Box
  participant S as UiAutomationService
  participant W as Windows
  participant P as Browser window (msedgewebview2)
  U->>S: find "Box"
  S->>W: nearest window above the element
  W-->>S: browser window (other process)
  S-->>U: element, hwnd = browser window
  U->>U: target check: different process
  U-->>U: refused, exit 1
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as winapp ui send-keys --target Box
  participant S as UiAutomationService
  participant W as Windows
  participant P as Browser window (msedgewebview2)
  U->>S: find "Box"
  S->>W: ✏️ walk up until a window belongs to the app
  S-->>U: ✏️ hwnd = app window, 🆕 keyboard window = browser window
  U->>S: focus "Box"
  U->>W: 🆕 wait up to 500 ms for the browser window to be in front
  U->>W: ✏️ focused child of the browser window?
  alt 🆕 none
    U-->>U: 🆕 "did not take keyboard focus", exit 1
  else found
    U->>P: post the keys, exit 0 (page may still drop them)
  end
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

A WebView2 page inside a WinUI app is drawn by a separate browser process, in a window that belongs to that browser, not to the app. winapp used to find the button on the page, see that its window belonged to "someone else", and refuse to touch it. Now winapp keeps looking upward until it reaches the app's own window, so clicks go through. For typing, it also remembers the browser window, because that's the one that gets the keyboard. Clicking and focusing now work. Typing with `send-keys` still sometimes doesn't arrive, and the command doesn't always notice.
</details>

#### Before → after · recorded live
<sub>PR build `dc873e7`, portable exe, the previous finding's steps typed in a terminal: click Go, focus Box (works now), send-keys hello --target Box (says "Posted", box stays empty), get-value Box (empty)</sub>

**After · this PR · portable exe**

[![After · this PR · portable exe: PR build in a terminal: click Go, focus Box (works), send-keys hello --target Box prints Posted and exits 0, get-value Box shows the box is empty; repeated with 'world'.](https://github.com/microsoft/winappCli/blob/a10269909ef720ea004d6ded7f194d53b945f6b7/pr-1684/dc873e7-53055906521/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/a10269909ef720ea004d6ded7f194d53b945f6b7/pr-1684/dc873e7-53055906521/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 57 s)](https://github.com/microsoft/winappCli/blob/a10269909ef720ea004d6ded7f194d53b945f6b7/pr-1684/dc873e7-53055906521/r1-after.mp4?raw=true)</sub>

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
| PR build: `winapp ui focus Box -a winui-app` focuses an input inside the page | ✅ | – |
| PR build: `winapp ui send-keys hello --target Box -a winui-app` types into the page input, or fails | ❌ | – |
| PR build: native WinUI controls still work after the page took focus (`ui focus TextInput`, `ui click CounterButton`) | ✅ | – |

<sub>MSIX not re-tested: the new commits don't touch packaging or install. Unpackaged sample app (a side user can't deploy the packaged runtime).</sub>

<details><summary>Earlier: Tested live (things CI doesn't check) · `8caaefc` (full review)</summary>

| | Portable exe | MSIX install |
|---|---|---|
| `main`: click, focus and send-keys on web-page content are refused ("different process") | ✅ | ✅ |
| PR: `ui click Go` clicks a button inside the WebView2 page | ✅ | ✅ |
| PR: `ui focus Box` focuses an input inside the page | ❌ | ❌ |
| PR: `ui send-keys hello --target Box` types into the page input | ❌ | ❌ |
| PR: native controls still work after the page took focus (`ui focus TextInput`, `ui click CounterButton`) | ✅ | – |
</details>

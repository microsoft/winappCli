<!-- winapp-reviewer v1 -->
### 🤖 AI review · ⚠️ 2 blocking findings
**Next →** @nmetulev fix 2 findings: the red UI Automation tests, and `ui focus`/`send-keys` on web-page inputs. Maintainers: nothing yet.

<sub>Reviewed `8caaefc` · tested with CI run 53030203892 · AI-generated, maintainers decide</sub>

CI: `validate-tests (UIAutomation)` fails (12 tests), so `build-and-package` is red. All other checks pass.

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

**🟠 Blocking** · The UI Automation test suite fails, so CI is red · [`UiAutomationService.cs:3117`](https://github.com/microsoft/winappCli/blob/8caaefccb2afa7c1d64fc1e62f94e48ba0d32576/src/winapp-CLI/WinApp.UIAutomation/Services/UiAutomationService.cs#L3117) <!-- finding F1 -->
<details><summary>Show me · why it matters · smallest fix</summary>

```
validate-tests (UIAutomation) → failed: 12
RealUiAutomationTests.SlugCollision_WindowBoundsExcludeOtherWindow (and 11 more SlugCollision_* tests)
System.InvalidCastException: Unable to cast the provided managed object to a COM interface with ID '{d22108aa-...}'
  at UiAutomationService.EnumerateAncestorWindows(...) UiAutomationService.cs:3128
  at UiAutomationService.SelectAppWindow(...) → ResolveWindows(...) → SetResolvedWindowHandle(...)
```
Expected: the suite passes, as it does on `main`.

The new walk up the parent elements uses the real Windows tree walker (`_automation.get_ControlViewWalker()`), not the `s_getControlViewWalker` seam the tests replace. It also reads window process IDs through `RealOwnedWindowFinder.s_getWindowProcessId`, while the tests stub `SystemUiQuery.s_getProcessIdForWindow`. So in tests the walk never stops at the fake app window. It hands a fake element to the real COM walker, and that throws `InvalidCastException`, which the `catch (COMException)` doesn't catch. Real apps aren't affected, but the required check blocks the merge.

**Smallest fix:** use `s_getControlViewWalker(this)` in `EnumerateAncestorWindows`, and look up the process ID through the seam the tests already stub (or stub `RealOwnedWindowFinder.s_getWindowProcessId` in those tests).
</details>

- [ ] 👍 useful <!-- wr-rate 1 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
- [ ] 😕 unsure <!-- wr-rate 1 unsure -->


**🟠 Blocking** · `ui focus` and `ui send-keys --target` still fail on a web-page input, and send-keys says it worked · [`UiFocusCommand.cs:197`](https://github.com/microsoft/winappCli/blob/8caaefccb2afa7c1d64fc1e62f94e48ba0d32576/src/winapp-CLI/WinApp.Cli/Commands/UiFocusCommand.cs#L197) <!-- finding F2 -->
<details><summary>Show me · why it matters · smallest fix</summary>

![PR build run from a terminal: ui focus on the page input fails with a "session is locked" error, send-keys says it posted the keys, and the page box stays empty](https://github.com/microsoft/winappCli/blob/ecfb43243cb561b072bf23e3813a638def9a98d0/pr-1684/8caaefc-53033891405/r1-finding-2.png?raw=true)

The WinUI sample with a WebView2 page (a "Go" button and an input labelled "Box"), PR build, typed into a normal terminal:
```
> winapp ui click Go -a winui-app
☑ click on btn-go-5126 at (1344, 207)
> winapp ui focus Box -a winui-app
✗ No interactive desktop is available — the session is locked or on a secure desktop. Unlock the session and retry.
> winapp ui send-keys hello -a winui-app --target Box
☑ Posted 1 key action(s) via post-message
```
The page logs "focused Box", but "hello" never appears, and `send-keys` exits 0. `--json` shows `hwnd` = the browser's own top-level window (msedgewebview2). This happened on every terminal run, with both the portable exe and the MSIX. Expected: focus succeeds, and the text appears in the box, or `send-keys` fails.

**Why:** after focusing the element, both commands assume the browser window (the new `KeyboardWindowHandle`) is already in front. It isn't yet. `ui focus` checks right away. It fails with "not in the foreground", or, while Windows briefly has no foreground window during the switch, with the "session is locked" message. `send-keys` finds no focused child window, so it posts the keys to the browser's top-level window, which drops them. Clicking works, but focusing and typing into page fields is what this PR is for, and the false "success" misleads scripts and agents.

**Smallest fix:** after `FocusAsync`, wait briefly (reuse `ActivationSettleMs` polling, which focus already does before activating) until the keyboard window is in front, and treat "no foreground window" as "not yet" during that wait. In [`send-keys`](https://github.com/microsoft/winappCli/blob/8caaefccb2afa7c1d64fc1e62f94e48ba0d32576/src/winapp-CLI/WinApp.Cli/Commands/UiSendKeysCommand.cs#L325), wait the same way. If it can't find the page's focused child window, fail instead of posting to the browser's top-level window.
</details>

- [ ] 👍 useful <!-- wr-rate 2 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
- [ ] 😕 unsure <!-- wr-rate 2 unsure -->


<details><summary>⚪ 2 minor findings</summary>

- Elements found on a second app window never get `KeyboardWindowHandle`, so page content there still fails focus/send-keys. Call `SetResolvedWindowHandle` there too · [`UiAutomationService.cs:2045`](https://github.com/microsoft/winappCli/blob/8caaefccb2afa7c1d64fc1e62f94e48ba0d32576/src/winapp-CLI/WinApp.UIAutomation/Services/UiAutomationService.cs#L2045) <!-- finding F3 -->
  - [ ] 👍 useful <!-- wr-rate 3 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 3 down -->
  - [ ] 😕 unsure <!-- wr-rate 3 unsure -->
- The skill's "Set values" section still says `ui focus` then `send-keys`, which types nothing inside a web page. Add one line: use `set-value` or `send-keys --target`, then check with `get-value` · [`SKILL.md:372`](https://github.com/microsoft/winappCli/blob/8caaefccb2afa7c1d64fc1e62f94e48ba0d32576/plugins/winapp/skills/winapp-ui-automation/SKILL.md#L372) <!-- finding F4 -->
  - [ ] 👍 useful <!-- wr-rate 4 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 4 down -->
  - [ ] 😕 unsure <!-- wr-rate 4 unsure -->
</details>

#### Public surface
| | What | Breaking? |
|---|---|---|
| 🆕 Added | NuGet `Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation`: `UiElement.KeyboardWindowHandle`, the browser window that takes keyboard input for web-page content | no |
| ✏️ Changed | `winapp ui` `--json` `hwnd` for elements inside a WebView2 page: the browser's window → the app's own window | no |
| ✏️ Changed | Skill `winapp-ui-automation` and `docs/guides/ui-automation.md`: no longer tell you to use `--at` coordinates for WebView2 content | no |

#### What changed, for the user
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
    b_cmd["ui click / focus / send-keys"] --> b_svc["UiAutomationService"]
    b_svc --> b_el["UiElement<br/>WindowHandle"]
    b_el --> b_win["Nearest native window<br/>(the browser's window for page content)"]
    b_win --> b_guard["Target-window check<br/>refuses: different process"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["✏️ ui focus / send-keys<br/>check or send to KeyboardWindowHandle"]:::chg --> a_svc["✏️ UiAutomationService<br/>walks up to the app's own window"]:::chg
    a_svc --> a_el["✏️ UiElement<br/>WindowHandle = app window"]:::chg
    a_el --> a_kb["🆕 UiElement.KeyboardWindowHandle<br/>browser window that takes keys"]:::new
    a_el --> a_guard["Target-window check<br/>passes: app's process"]
    a_kb --> a_fg["Foreground check after focus"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

**How it works now**
- ✏️ `UiAutomationService.SetResolvedWindowHandle`: used the nearest native window under the element → walks up the parents (`EnumerateAncestorWindows`) and picks the first window owned by the app's process (`SelectAppWindow`).
- 🆕 `UiElement.KeyboardWindowHandle`: keeps the nearest window (for web pages, the msedgewebview2 window), which is the window that receives keys.
- ✏️ `UiElement.WindowHandle` / `--json hwnd`: now the app's window, so the "different process" check passes for click, focus and send-keys.
- ✏️ `UiFocusCommand`: after focusing, checks that `KeyboardWindowHandle` is in front (right away, with no wait).
- ✏️ `UiSendKeysCommand`: sends to `KeyboardWindowHandle` instead of the app window.
- ✏️ `ui-automation` skill and guide: drop the "use `--at` for WebView2" advice.

<details><summary><b>How it flows</b> · ✏️ the element resolves to the app's window · 🆕 focus then checks the browser window is in front</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant C as ui focus
  participant S as UiAutomationService
  participant G as Target-window check
  U->>C: winapp ui focus Box -a winui-app
  C->>S: find "Box"
  S-->>C: element, WindowHandle = nearest window (msedgewebview2)
  C->>G: does that window belong to winui-app?
  G-->>C: no, different process
  C-->>U: refusing to focus (exit 1)
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant C as ui focus
  participant S as UiAutomationService
  participant G as Foreground check
  U->>C: winapp ui focus Box -a winui-app
  C->>S: find "Box"
  S-->>C: ✏️ WindowHandle = app window, 🆕 KeyboardWindowHandle = browser window
  C->>G: ✏️ app window passes the target check, bring it forward
  C->>S: set focus on Box
  C->>G: 🆕 is the browser window in front right now?
  G-->>C: not yet (or no window in front for a moment)
  C-->>U: "not in the foreground" or "session is locked" (exit 1)
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

A WinUI app can show a web page inside it (WebView2). That page actually runs in a separate browser process with its own window. Before this PR, `winapp ui` saw that the page's buttons and fields belonged to the browser's window, not the app's, so for safety it refused to click or type there. Now winapp remembers two windows for each page element: the app's window (used for the safety check and clicking) and the browser's window (used for keyboard input). Clicking page buttons now works. Focusing and typing still trip over timing, because winapp checks the browser window before Windows has finished bringing it to the front.
</details>

#### Before → after · recorded live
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

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `main`: click, focus and send-keys on web-page content are refused ("different process") | ✅ | ✅ |
| PR: `ui click Go` clicks a button inside the WebView2 page | ✅ | ✅ |
| PR: `ui focus Box` focuses an input inside the page | ❌ | ❌ |
| PR: `ui send-keys hello --target Box` types into the page input | ❌ | ❌ |
| PR: native controls still work after the page took focus (`ui focus TextInput`, `ui click CounterButton`) | ✅ | – |

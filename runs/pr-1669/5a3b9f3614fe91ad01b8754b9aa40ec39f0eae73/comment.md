<!-- winapp-reviewer v1 -->
### 🤖 AI review · ⚠️ 4 blocking findings
**Next →** @zateutsch fix 4 findings (two are the CI failures). Maintainers: nothing yet.

<sub>Reviewed `5a3b9f3` · tested with CI run 52900889816 · AI-generated, maintainers decide</sub>

CI fails on this PR: `validate-tests (Cli-2)` and `lint-skills` fail because of this diff (findings F1 and F2), and `build-and-package` fails because it waits on `validate-tests`. Every other check passed, and the PR merges cleanly with `main`. The feature itself works: on a 200-item list, `ui search` now names the list and prints a `ui scroll` command that works.

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

**🟠 Blocking** · CI fails: the new public type `UiScrollableContainer` isn't in the public API list · [`src/winapp-CLI/WinApp.UIAutomation/Models/UiScrollableContainer.cs:11`](https://github.com/microsoft/winappCli/blob/5a3b9f3614fe91ad01b8754b9aa40ec39f0eae73/src/winapp-CLI/WinApp.UIAutomation/Models/UiScrollableContainer.cs#L11) <!-- finding F1 -->
<details><summary>Show me · why it matters · smallest fix</summary>

The PR adds `public sealed class UiScrollableContainer` to `WinApp.UIAutomation`, the library shipped as a NuGet package. `PublicApiSurfaceTests` lists every type that package may export, and the new type isn't on the list:

```console
validate-tests (Cli-2)
  PublicApiSurfaceTests.UiAutomationPackage_ExportsOnlyTheSupportedTypes  FAILED
  (PublicApiSurfaceTests.cs:120; unexpected exported type WinApp.UIAutomation.Models.UiScrollableContainer)
```

**Why it matters:** CI is red, so the PR can't merge. Each new public type is also a permanent NuGet contract.

**Smallest fix:** decide whether NuGet users need this type.
- Don't add a public type: return `UiElement[]`, which already has `Selector`, `Type`, `Name` and `ScrollDir`, and delete the new type.
- If the type is meant to ship, add it to `ExpectedUiAutomationTypes` in [`PublicApiSurfaceTests.cs`](https://github.com/microsoft/winappCli/blob/5a3b9f3614fe91ad01b8754b9aa40ec39f0eae73/src/winapp-CLI/WinApp.Cli.Tests/PublicApiSurfaceTests.cs#L120).

The runs disagree on making it `internal`: one suggests it, the other says it won't compile because `WinApp.Cli` can't see the package's internals.
</details>

- [ ] 👍 useful <!-- wr-rate 1 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
- [ ] 😕 unsure <!-- wr-rate 1 unsure -->


**🟠 Blocking** · CI fails: the ui-automation skill is now 501 lines (limit 500) · [`plugins/winapp/skills/winapp-ui-automation/SKILL.md:209`](https://github.com/microsoft/winappCli/blob/5a3b9f3614fe91ad01b8754b9aa40ec39f0eae73/plugins/winapp/skills/winapp-ui-automation/SKILL.md#L209) <!-- finding F2 -->
<details><summary>Show me · why it matters · smallest fix</summary>

```console
lint-skills (node scripts/vally/lint-skills.mjs)
  plugins/winapp/skills/winapp-ui-automation/SKILL.md: 501 lines (max 500)  FAILED
```

**Why it matters:** `Plugin Check` is red. Awesome Copilot runs the same check, so the plugin listing update would be rejected too.

**Smallest fix:** delete the added line 209. The note prints its own `winapp ui scroll` next step, and `references/ui-json-envelope.md` and `docs/ui-automation.md` already document `scrollableContainers`.
</details>

- [ ] 👍 useful <!-- wr-rate 2 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
- [ ] 😕 unsure <!-- wr-rate 2 unsure -->


**🟠 Blocking** · The "may be incomplete" note shows for containers that hide nothing (WinUI page `ScrollViewer`, non-virtualized lists) · [`src/winapp-CLI/WinApp.UIAutomation/Services/UiAutomationService.Query.cs:473`](https://github.com/microsoft/winappCli/blob/5a3b9f3614fe91ad01b8754b9aa40ec39f0eae73/src/winapp-CLI/WinApp.UIAutomation/Services/UiAutomationService.Query.cs#L473) <!-- finding F3 -->
<details><summary>Show me · why it matters · smallest fix</summary>

![PR build on samples/winui-app: ui search Minimize finds the on-screen button, then prints the incomplete-results note for the page's MainScroller](https://github.com/microsoft/winappCli/blob/0de9ea5cf153d50ad1f293b7dd6e6001792432b8/pr-1669/5a3b9f3-53009035905/r1-finding-3.png?raw=true)

On `samples\winui-app` (window 700x450), searches for buttons that are on screen still print the note:

```console
> winapp ui search Minimize -a winui-app
Minimize Button (1454,100 46x32)
Note: Results may be incomplete — scrollable container(s) in scope may hide off-screen items:
MainScroller Pane [scroll:v] (0% scrolled, ~85% visible) - run winapp ui scroll MainScroller --direction down -a winui-app
Found 1 matches
```

`MainScroller` is the page's `ScrollViewer`, and its content is already in the UI Automation tree. Both runs also saw the same thing with a WinForms `ListBox`: all 200 rows are in the tree (11 of 11 matches found), but the note still says results may be incomplete. The code reports any scrollable element with overflow and skips only text boxes (`Edit`).

**Why it matters:** most WinUI pages sit in a `ScrollViewer` that overflows in a small window, so the note appears on nearly every search. Agents then run scroll commands that change nothing, and the note stops being useful when a list really is virtualized.

**Smallest fix:** report only containers that can hide items. The runs disagree on how: one suggests reporting only list-like types (`List`, `DataGrid`, `Tree`, `Table`), which skips page `Pane`/`ScrollViewer`. The other warns that a type list could hide real virtualized lists, and a WinForms `ListBox` is a `List` anyway.
</details>

- [ ] 👍 useful <!-- wr-rate 3 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 3 down -->
- [ ] 😕 unsure <!-- wr-rate 3 unsure -->


**🟠 Blocking** · The suggested `ui scroll` command fails, or hits the wrong element, for a list in another window of the app · [`src/winapp-CLI/WinApp.Cli/Commands/UiSearchCommand.cs:144`](https://github.com/microsoft/winappCli/blob/5a3b9f3614fe91ad01b8754b9aa40ec39f0eae73/src/winapp-CLI/WinApp.Cli/Commands/UiSearchCommand.cs#L144) <!-- finding F4 -->
<details><summary>Show me · why it matters · smallest fix</summary>

![The second window's suggested scroll command fails with a RuntimeId hash error](https://github.com/microsoft/winappCli/blob/0de9ea5cf153d50ad1f293b7dd6e6001792432b8/pr-1669/5a3b9f3-53009035905/r2-finding-3.png?raw=true)

One app (PID 5112) with two windows, each with a list named `OrdersList`:

```console
> winapp ui search "Order #19" -a 5112
  lst-orderslist-4645 List [scroll:v] ... - run winapp ui scroll lst-orderslist-4645 --direction down -a 5112
  lst-orderslist-4667 List [scroll:v] ... - run winapp ui scroll lst-orderslist-4667 --direction down -a 5112
> winapp ui scroll lst-orderslist-4667 --direction down -a 5112
✗ Element with slug 'lst-orderslist-4667' found by name but RuntimeId hash doesn't match - the UI may have changed. Re-run 'inspect' to get updated selectors.
```

This reproduced in two separate launches (with `-a <window title>`, both commands worked). Lookup in `ui scroll` checks the auto-selected window first ([`UiAutomationService.cs:743`](https://github.com/microsoft/winappCli/blob/5a3b9f3614fe91ad01b8754b9aa40ec39f0eae73/src/winapp-CLI/WinApp.UIAutomation/Services/UiAutomationService.cs#L743)). From reading the code, the other run also found that an AutomationId hint for an owned window (for example, a dialog) can scroll a main-window element whose name or ID contains that AutomationId.

**Why it matters:** the note exists to give an agent a command it can run as-is. Here it fails with a misleading "UI may have changed" error, or scrolls the wrong element. The PR scans every app window on purpose, so multi-window apps are in scope. The lookup behaved the same on `main`, but this PR adds a new place that prints such commands.

**Smallest fix:** keep each container's window handle and print `-w <hwnd>` in the hint (and the JSON) when the container is in a different window from the one searched. Printing the slug instead, which one run suggested, isn't enough: the failing command above already uses a slug.
</details>

- [ ] 👍 useful <!-- wr-rate 4 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 4 down -->
- [ ] 😕 unsure <!-- wr-rate 4 unsure -->


<details><summary>⚪ 1 minor finding</summary>

- Every `ui search` now walks the tree again to find scrollable containers, plus one walk of every window per container to check its AutomationId is unique (`IsUniqueAutomationId`). It added about 130 ms (~12%) per search on a small app, and large apps pay more. Count the IDs once per window, as `PromoteUniqueAutomationIds` already does · [`UiAutomationService.Query.cs:548`](https://github.com/microsoft/winappCli/blob/5a3b9f3614fe91ad01b8754b9aa40ec39f0eae73/src/winapp-CLI/WinApp.UIAutomation/Services/UiAutomationService.Query.cs#L548) <!-- finding F5 -->
  - [ ] 👍 useful <!-- wr-rate 5 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 5 down -->
  - [ ] 😕 unsure <!-- wr-rate 5 unsure -->
</details>

#### What changed, for the user
![On a 200-item list, ui search now prints a note naming the list and the winapp ui scroll command to see more](https://github.com/microsoft/winappCli/blob/0de9ea5cf153d50ad1f293b7dd6e6001792432b8/pr-1669/5a3b9f3-53009035905/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: ui search "On hold" lists 5 matches with no note](https://github.com/microsoft/winappCli/blob/0de9ea5cf153d50ad1f293b7dd6e6001792432b8/pr-1669/5a3b9f3-53009035905/r1-before-term.png?raw=true)

**After · this PR**

![PR: the same search adds a note naming OrdersList and the scroll command; after scrolling it shows 20% scrolled](https://github.com/microsoft/winappCli/blob/0de9ea5cf153d50ad1f293b7dd6e6001792432b8/pr-1669/5a3b9f3-53009035905/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["winapp ui search"] --> b_svc["UiAutomationService<br/>search query"]
    b_svc --> b_app["Target app window<br/>(UI Automation tree)"]
    b_cmd --> b_out["Console / --json output<br/>matches only"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["✏️ winapp ui search<br/>also asks for scrollable containers"]:::chg --> a_svc["UiAutomationService<br/>search query"]
    a_cmd --> a_scan["🆕 FindScrollableContainersAsync"]:::new
    a_svc --> a_app["Target app window<br/>(UI Automation tree)"]
    a_scan --> a_app
    a_scan --> a_model["🆕 UiScrollableContainer<br/>public model"]:::new
    a_cmd --> a_out["✏️ Console / --json output<br/>+ Note and scrollableContainers"]:::chg
    a_skill["✏️ ui-automation skill + JSON docs"]:::chg
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🆕 search also scans its scope for scrollable containers · 🆕 prints a Note with a ui scroll command · ✏️ --json adds scrollableContainers</summary>

**Before · main**

```mermaid
sequenceDiagram
  actor User
  participant Search as winapp ui search
  participant Svc as UiAutomationService
  participant App as Target app (UIA tree)
  User->>Search: ui search "On hold" -a Orders
  Search->>Svc: find matching elements
  Svc->>App: walk the tree
  App-->>Svc: matches (only what UIA exposes)
  Svc-->>Search: matches
  Search-->>User: matches + "Found N matches"
```

**After · this PR**

```mermaid
sequenceDiagram
  actor User
  participant Search as winapp ui search
  participant Svc as UiAutomationService
  participant App as Target app (UIA tree)
  User->>Search: ui search "On hold" -a Orders
  Search->>Svc: find matching elements
  Svc->>App: walk the tree
  Search->>Svc: 🆕 FindScrollableContainersAsync (same scope)
  Svc->>App: 🆕 walk again for vertical/horizontal scrollers
  Svc-->>Search: 🆕 containers with selector and scroll %
  Search-->>User: ✏️ matches + 🆕 Note "may be incomplete" + ui scroll command
  Search-->>User: ✏️ --json adds 🆕 scrollableContainers
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

Long lists in WinUI apps only create the rows you can see. Rows further down don't exist yet, so `winapp ui search` couldn't find them and gave no sign that anything was missing. Now, after a search, winapp also looks for scrollable areas in the same part of the app that have more content than fits. For each one, it prints a note with how far it's scrolled and the exact `winapp ui scroll` command to see more. With `--json`, the same information comes back in a `scrollableContainers` field. Scripts and agents can then scroll and search again.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: ui search "On hold" on a 200-item list (no note), ui scroll OrdersList, search again](https://github.com/microsoft/winappCli/blob/0de9ea5cf153d50ad1f293b7dd6e6001792432b8/pr-1669/5a3b9f3-53009035905/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/0de9ea5cf153d50ad1f293b7dd6e6001792432b8/pr-1669/5a3b9f3-53009035905/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 29 s)](https://github.com/microsoft/winappCli/blob/0de9ea5cf153d50ad1f293b7dd6e6001792432b8/pr-1669/5a3b9f3-53009035905/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same steps; search prints the note naming OrdersList and the ui scroll command; after scrolling it shows 20% scrolled](https://github.com/microsoft/winappCli/blob/0de9ea5cf153d50ad1f293b7dd6e6001792432b8/pr-1669/5a3b9f3-53009035905/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/0de9ea5cf153d50ad1f293b7dd6e6001792432b8/pr-1669/5a3b9f3-53009035905/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 29 s)](https://github.com/microsoft/winappCli/blob/0de9ea5cf153d50ad1f293b7dd6e6001792432b8/pr-1669/5a3b9f3-53009035905/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same steps with the main MSIX winapp alias; no note](https://github.com/microsoft/winappCli/blob/0de9ea5cf153d50ad1f293b7dd6e6001792432b8/pr-1669/5a3b9f3-53009035905/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/0de9ea5cf153d50ad1f293b7dd6e6001792432b8/pr-1669/5a3b9f3-53009035905/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 27 s)](https://github.com/microsoft/winappCli/blob/0de9ea5cf153d50ad1f293b7dd6e6001792432b8/pr-1669/5a3b9f3-53009035905/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same steps with the PR MSIX winapp alias; note and scroll command shown](https://github.com/microsoft/winappCli/blob/0de9ea5cf153d50ad1f293b7dd6e6001792432b8/pr-1669/5a3b9f3-53009035905/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/0de9ea5cf153d50ad1f293b7dd6e6001792432b8/pr-1669/5a3b9f3-53009035905/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 29 s)](https://github.com/microsoft/winappCli/blob/0de9ea5cf153d50ad1f293b7dd6e6001792432b8/pr-1669/5a3b9f3-53009035905/r1-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| Search on a 200-item list prints a note naming the list and a `ui scroll` command | ✅ | ✅ |
| `main` prints no note for the same steps | ✅ | ✅ |
| The printed `ui scroll` command works (one window); the next search shows ~20% scrolled | ✅ | ✅ |
| `--json` adds `scrollableContainers` (selector, type, name, scroll direction, percentages) | ✅ | ✅ |
| No match: the note prints, then `Found 0 matches`, exit code 1 | ✅ | – |
| With `-w <hwnd>`, the hint uses `-w` | ✅ | – |
| `--root <list>` still reports the list | ✅ | – |
| Note stays quiet when the match is already on screen (`samples\winui-app`) (F3) | ❌ | – |
| Note is accurate for a list whose items are all in the tree (WinForms ListBox) (F3) | ❌ | – |
| The suggested `ui scroll` command works when the app has two windows with lists (F4) | ❌ | – |
| Search time on a small app: about +130 ms (~12%) | ✅ | – |
| MSIX installs and its `winapp` alias runs | – | ✅ |

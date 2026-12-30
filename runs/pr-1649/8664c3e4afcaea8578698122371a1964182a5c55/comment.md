<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `8664c3e` · tested with CI run 52838610203 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 3 minor finding(s)</summary>

- With two separate app windows, `search --type Window -a <pid>` lists only the first one. Reproduced live: main lists 0 windows, this PR lists 1 of 2. Optional: mention `winapp ui list-windows` in the docs, or keep searching the app's other windows for filter-only `search`. The "main window first" rule is older than this PR. [`UiAutomationService.Query.cs:152`](https://github.com/microsoft/winappCli/blob/8664c3e4afcaea8578698122371a1964182a5c55/src/winapp-CLI/WinApp.UIAutomation/Services/UiAutomationService.Query.cs#L152) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
- If an app's main window closes while another window stays open, a `wait-for ... --gone -a <pid>` could stop with an error. While the other window is open, the query reads the closed window again, and any error other than "element not available" ends the wait. Not reproduced live: the wait kept going and succeeded once the last window closed. The same path exists on `main`; worth a follow-up issue. [`UiAutomationService.Query.cs:28`](https://github.com/microsoft/winappCli/blob/8664c3e4afcaea8578698122371a1964182a5c55/src/winapp-CLI/WinApp.UIAutomation/Services/UiAutomationService.Query.cs#L28) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
- The new docs sentence says "name it instead" but not why `--type Window` can't wait for a dialog (it now matches the app window at once, and `--gone` waits for the app to close); the `wait-for SaveDialog --gone` example also leaves out `-a`. · [`docs/ui-automation.md:86`](https://github.com/microsoft/winappCli/blob/8664c3e4afcaea8578698122371a1964182a5c55/docs/ui-automation.md#L86) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F3 -->
  - [ ] 👍 useful <!-- wr-rate 3 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 3 down -->
  - [ ] 😕 unsure <!-- wr-rate 3 unsure -->
</details>

#### What changed, for the user
![search and wait-for with --type Window now find the app's own window instead of 0 matches and a timeout](https://github.com/microsoft/winappCli/blob/dec49a12cc4768766038ca0078d97e0537a6000d/pr-1649/8664c3e-52856745546/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main build: Found 0 matches, then wait-for times out](https://github.com/microsoft/winappCli/blob/dec49a12cc4768766038ca0078d97e0537a6000d/pr-1649/8664c3e-52856745546/r1-before-term.png?raw=true)

**After · this PR**

![PR build: the WinUI Sample window is listed, then wait-for finds it in 59 ms](https://github.com/microsoft/winappCli/blob/dec49a12cc4768766038ca0078d97e0537a6000d/pr-1649/8664c3e-52856745546/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["winapp ui search / wait-for<br/>--type or --class-name only"] --> b_q["UiAutomationService query"]
    b_q --> b_win["App window's children<br/>(window itself skipped)"]
    b_q --> b_other["Other app windows<br/>(only when nothing found)"]
    b_q --> b_closed["Closed check<br/>only for -w targets"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["winapp ui search / wait-for<br/>--type or --class-name only"] --> a_q["UiAutomationService query"]
    a_q --> a_win["✏️ App window and its children<br/>window can match"]:::chg
    a_q --> a_other["✏️ Other app windows<br/>owned windows listed once"]:::chg
    a_q --> a_closed["✏️ Closed check<br/>also -a when no window is left"]:::chg
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · ✏️ the search checks the window itself · ✏️ owned windows are listed once · ✏️ the result lists the app window</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant C as winapp ui
  participant Q as Query service
  participant A as App window
  U->>C: search --type Window -a app
  C->>Q: query (no text, type=Window)
  Q->>A: search children only
  A-->>Q: no Window inside
  Q->>Q: other app windows, children only
  Q-->>C: 0 matches
  C-->>U: Found 0 matches
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant C as winapp ui
  participant Q as Query service
  participant A as App window
  U->>C: search --type Window -a app
  C->>Q: query (no text, type=Window)
  Q->>A: ✏️ search the window itself and its children
  A-->>Q: the app window matches
  Q->>Q: ✏️ skip other windows (already found), dedupe owned windows
  Q-->>C: 1 match
  C-->>U: ✏️ win-... Window "WinUI Sample", Found 1 matches
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

`winapp ui search` and `wait-for` find UI elements by text or by filters such as `--type`. When you gave only a filter, winapp looked inside the app's window and never checked the window itself. So `--type Window` found nothing, even though `inspect` showed the window. Now the window counts as a possible match, so `search --type Window` lists it and `wait-for --type Window` returns at once. To wait for a popup or dialog, wait for it by name, for example `wait-for SaveDialog`. As a side effect, `wait-for <something> --gone -a <app>` now succeeds when the app closes, instead of failing after the timeout.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: With the WinUI sample open, a terminal runs `winapp ui search --type Window -a winui-app` (Found 0 matches), then `wait-for --type Window` (not found after 3000ms)](https://github.com/microsoft/winappCli/blob/dec49a12cc4768766038ca0078d97e0537a6000d/pr-1649/8664c3e-52856745546/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/dec49a12cc4768766038ca0078d97e0537a6000d/pr-1649/8664c3e-52856745546/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 27 s)](https://github.com/microsoft/winappCli/blob/dec49a12cc4768766038ca0078d97e0537a6000d/pr-1649/8664c3e-52856745546/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same commands: search lists Window "WinUI Sample" (Found 1 matches); wait-for finds it after 59ms](https://github.com/microsoft/winappCli/blob/dec49a12cc4768766038ca0078d97e0537a6000d/pr-1649/8664c3e-52856745546/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/dec49a12cc4768766038ca0078d97e0537a6000d/pr-1649/8664c3e-52856745546/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 23 s)](https://github.com/microsoft/winappCli/blob/dec49a12cc4768766038ca0078d97e0537a6000d/pr-1649/8664c3e-52856745546/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same commands through the MSIX winapp alias: Found 0 matches, then the wait-for timeout](https://github.com/microsoft/winappCli/blob/dec49a12cc4768766038ca0078d97e0537a6000d/pr-1649/8664c3e-52856745546/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/dec49a12cc4768766038ca0078d97e0537a6000d/pr-1649/8664c3e-52856745546/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 25 s)](https://github.com/microsoft/winappCli/blob/dec49a12cc4768766038ca0078d97e0537a6000d/pr-1649/8664c3e-52856745546/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same commands through the MSIX winapp alias: the window is listed; wait-for finds it after 62ms](https://github.com/microsoft/winappCli/blob/dec49a12cc4768766038ca0078d97e0537a6000d/pr-1649/8664c3e-52856745546/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/dec49a12cc4768766038ca0078d97e0537a6000d/pr-1649/8664c3e-52856745546/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 23 s)](https://github.com/microsoft/winappCli/blob/dec49a12cc4768766038ca0078d97e0537a6000d/pr-1649/8664c3e-52856745546/r1-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `search --type Window -a <app>` lists the app window, WinUI sample and Notepad (main: Found 0 matches) | ✅ | ✅ |
| `wait-for --type Window -a <app>` succeeds at once (main: times out) | ✅ | ✅ |
| `search --class-name Notepad` lists the window | ✅ | – |
| Text search `search Notepad` unchanged (0 matches on both builds) | ✅ | – |
| `wait-for --type TitleBar --gone -a <pid>` ends when Notepad closes (main: timed out in one run, also finished in the other) | ✅ | ✅ |
| `wait-for --type Window --gone` keeps waiting while the app is open, as documented | ✅ | – |
| Two-window app: `search --type Window` lists both windows | ❌ only the first (main: none) | – |
| Two-window app: close the main window during `wait-for --type Window --gone`, with no error | ✅ | – |

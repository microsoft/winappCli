<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `11fabebd` · tested with the PR's CI build · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 1 minor finding</summary>

- The UI automation skill tells agents to run `winapp ui focus -a <app>` for a minimized target. When only the drop window is minimized, that focuses the visible start window, so the retry fails again. Tested: the drag was still refused. Point agents at the `winapp ui focus -w <HWND>` command the error prints · [`plugins/winapp/skills/winapp-ui-automation/SKILL.md:375`](https://github.com/microsoft/winappCli/blob/11fabebd7c9e67d8fa84838478173afcd89eca12/plugins/winapp/skills/winapp-ui-automation/SKILL.md#L375) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
</details>

#### What changed, for the user
![winapp ui drag onto an element in a minimized window: false success before, refused with a fix after](https://github.com/microsoft/winappCli/blob/0231455812b9959d758853fc1819826193c8ca5e/pr-1645/11fabeb-52837607289/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![Drag to DropB in minimized window B reports left-dragged to (-31730, -31883)](https://github.com/microsoft/winappCli/blob/0231455812b9959d758853fc1819826193c8ca5e/pr-1645/11fabeb-52837607289/r1-before-term.png?raw=true)

**After · this PR**

![Same drag is refused: Target window HWND is minimized, run winapp ui focus -w to restore it](https://github.com/microsoft/winappCli/blob/0231455812b9959d758853fc1819826193c8ca5e/pr-1645/11fabeb-52837607289/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · #1638 base"]
    direction TB
    b_cmd["winapp ui drag"] --> b_res["Start and drop elements"]
    b_res --> b_gate["Foreground check"]
    b_gate --> b_min["Minimized check<br/>start window only"]
    b_min --> b_in["Mouse input"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["✏️ winapp ui drag<br/>passes the drop window"]:::chg --> a_res["Start and drop elements"]
    a_res --> a_gate["Foreground check"]
    a_gate --> a_min["✏️ Minimized check<br/>start window + drop window"]:::chg
    a_min --> a_in["Mouse input"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · ✏️ the minimized check also looks at the drop window · ✏️ a minimized drop window stops the drag with a "ui focus -w" fix</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant W as winapp ui drag
  participant A as App (window A visible, window B minimized)
  U->>W: ui drag SourceA DropB -a app
  W->>A: find SourceA (window A) and DropB (window B)
  W->>W: is window A minimized? no
  W->>A: press at SourceA, move to (-31730, -31883), release
  A-->>W: nothing dropped (B is off-screen)
  W-->>U: ☑ left-dragged … (exit 0)
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant W as winapp ui drag
  participant A as App (window A visible, window B minimized)
  U->>W: ui drag SourceA DropB -a app
  W->>A: find SourceA (window A) and DropB (window B)
  W->>W: ✏️ is window A or the drop window B minimized? B is
  W-->>U: ✏️ ✗ window B is minimized, no input sent, run ui focus -w B (exit 1)
  U->>W: ui focus -w B, then ui drag again
  W->>A: press at SourceA, move to DropB, release
  A-->>W: drop on DropB
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

An app can have more than one window. Before this change, if you dragged from a visible window into a window that was minimized, Windows had already moved that minimized window far off-screen. winapp pressed the mouse, moved it to that off-screen spot, and reported success, but nothing was dropped. Now winapp also checks the window you drop into. If it's minimized, winapp sends no input, exits with an error, and prints the `winapp ui focus -w <HWND>` command that restores it. Drags inside one visible window work as before, even when another of the app's windows is minimized.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: ui list-windows, then ui drag SourceA DropB with window B minimized: reports left-dragged to (-31730, -31883); app log shows no drop](https://github.com/microsoft/winappCli/blob/0231455812b9959d758853fc1819826193c8ca5e/pr-1645/11fabeb-52837607289/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/0231455812b9959d758853fc1819826193c8ca5e/pr-1645/11fabeb-52837607289/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 26 s)](https://github.com/microsoft/winappCli/blob/0231455812b9959d758853fc1819826193c8ca5e/pr-1645/11fabeb-52837607289/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same steps: drag refused, 'Target window HWND ... is minimized ... Run winapp ui focus -w ...'; app receives nothing](https://github.com/microsoft/winappCli/blob/0231455812b9959d758853fc1819826193c8ca5e/pr-1645/11fabeb-52837607289/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/0231455812b9959d758853fc1819826193c8ca5e/pr-1645/11fabeb-52837607289/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 21 s)](https://github.com/microsoft/winappCli/blob/0231455812b9959d758853fc1819826193c8ca5e/pr-1645/11fabeb-52837607289/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: winapp --version, ui list-windows, ui drag into minimized window: false success](https://github.com/microsoft/winappCli/blob/0231455812b9959d758853fc1819826193c8ca5e/pr-1645/11fabeb-52837607289/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/0231455812b9959d758853fc1819826193c8ca5e/pr-1645/11fabeb-52837607289/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 22 s)](https://github.com/microsoft/winappCli/blob/0231455812b9959d758853fc1819826193c8ca5e/pr-1645/11fabeb-52837607289/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: winapp --version, ui list-windows, ui drag into minimized window: refused with the focus -w fix](https://github.com/microsoft/winappCli/blob/0231455812b9959d758853fc1819826193c8ca5e/pr-1645/11fabeb-52837607289/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/0231455812b9959d758853fc1819826193c8ca5e/pr-1645/11fabeb-52837607289/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 23 s)](https://github.com/microsoft/winappCli/blob/0231455812b9959d758853fc1819826193c8ca5e/pr-1645/11fabeb-52837607289/r1-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| On `main`, dragging into a minimized second window reports success, but nothing is dropped (the bug) | ✅ reproduced | ✅ reproduced |
| Same drag on this PR is refused (exit 1), names the minimized window, and sends no input | ✅ | ✅ |
| `--json` returns error code `foreground_not_target` | ✅ | ✅ |
| Running the `ui focus -w <HWND>` the error suggests, then retrying, drops successfully | ✅ | ✅ |
| Running the skill's `ui focus -a <app>`, then retrying, succeeds (minor finding) | ❌ still refused | ❌ still refused |
| A drag inside the visible window still works while the other window is minimized | ✅ | ✅ |
| Drag to a typed `x,y` point still works | ✅ | – |

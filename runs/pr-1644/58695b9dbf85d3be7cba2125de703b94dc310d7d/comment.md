<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `58695b9` · re-checked the changes since `f4930d0` · AI-generated, maintainers decide</sub>

When winapp's output is piped or redirected, this PR keeps each message on one line instead of wrapping it at 80 columns. For example, `winapp ui list-windows | findstr Notepad` now returns the whole window entry with its HWND and PID. No findings are open. The PR was tested live on `f4930d0` with the portable exe and the MSIX. The later commit changes only a test helper, so it was not tested live again.

<details><summary>Since the last review (`f4930d0` → `58695b9`)</summary>

One commit changes the test helper so it reads winapp's output as UTF-8. No product code changed.

| Earlier finding | Status |
|---|---|
| New tests can fail when run from a console that uses a legacy code page | ✅ fixed: `RunProcessAsync` now sets `StandardOutputEncoding`/`StandardErrorEncoding = Encoding.UTF8`, so the `--help` line-length check no longer depends on the console's code page · [`UiCommandTests.Record.Integration.cs:98`](https://github.com/microsoft/winappCli/blob/58695b9dbf85d3be7cba2125de703b94dc310d7d/src/winapp-CLI/WinApp.Cli.Tests/UiCommandTests.Record.Integration.cs#L98) |
</details>

#### Findings
None blocking ✅

#### What changed, for the user
<sub>From the review of `f4930d0` · This PR's later commit changes only a test helper; what users see is unchanged.</sub>
![When piped, winapp ui list-windows keeps each window on one line instead of splitting it](https://github.com/microsoft/winappCli/blob/e1f0944d1ef47458f66a30528e9a3872ede2dfb9/pr-1644/f4930d0-52832837794/r2-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![winapp ui list-windows piped to findstr on main: the long Notepad entry is split over lines 5 and 6](https://github.com/microsoft/winappCli/blob/e1f0944d1ef47458f66a30528e9a3872ede2dfb9/pr-1644/f4930d0-52832837794/r2-before-term.png?raw=true)

**After · this PR**

![winapp ui list-windows piped to findstr on this PR: the Notepad entry is one line](https://github.com/microsoft/winappCli/blob/e1f0944d1ef47458f66a30528e9a3872ede2dfb9/pr-1644/f4930d0-52832837794/r2-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>From the review of `f4930d0` · No product code changed since the last review.</sub>
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["Commands<br/>(ui list-windows, logs, perf...)"] --> b_con["Shared console<br/>(AnsiConsole)"]
    b_con --> b_out["Piped stdout<br/>text wrapped at 80 columns"]
    b_con --> b_lay["Help, tables, panels, rules<br/>80 columns"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["Commands<br/>(ui list-windows, logs, perf...)"] --> a_con["✏️ Shared console<br/>hook attached when stdout is redirected"]:::chg
    a_con --> a_hook["🆕 RedirectedTextHook<br/>plain text has no width limit"]:::new
    a_hook --> a_out["✏️ Piped stdout<br/>one line per text line"]:::chg
    a_con --> a_lay["Help, tables, panels, rules<br/>80 columns"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🆕 a hook is attached when stdout is redirected · ✏️ plain text renders with no width limit · ✏️ one window is one line</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as Script or agent
  participant W as winapp
  participant C as Shared console
  participant P as Pipe or file
  U->>W: winapp ui list-windows | findstr ...
  W->>C: MarkupLine("HWND ... long title ...")
  C->>C: wrap at 80 columns (no terminal width)
  C->>P: one window as 2 lines
  P-->>U: line-by-line search sees half an entry
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as Script or agent
  participant W as winapp
  participant C as Shared console
  participant H as RedirectedTextHook
  participant P as Pipe or file
  U->>W: winapp ui list-windows | findstr ...
  W->>C: 🆕 stdout redirected: attach hook at startup
  W->>C: MarkupLine("HWND ... long title ...")
  C->>H: 🆕 plain text goes through the hook
  H->>C: ✏️ render with no width limit
  C->>P: ✏️ one window as 1 line
  P-->>U: line-by-line search sees the whole entry
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

When a script or an AI agent captured winapp's output, long lines were cut into 80-character pieces. For example, one window from `winapp ui list-windows` could take two lines. A search such as `findstr Notepad` then returned half an entry, without its window handle (HWND) or process ID. Now, when output goes to a pipe or a file, winapp writes each plain text line whole. Help screens, tables and boxed panels keep their 80-column layout, and output in a terminal doesn't change.
</details>

#### Before → after · recorded live
<sub>Recorded on `f4930d0` · No product code changed since the last review.</sub>
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: Terminal runs `winapp ui list-windows  findstr /n .` and ` findstr Notepad` on main: the long Notepad entry is split across numbered lines 5 and 6, and findstr Notepad returns two partial lines](https://github.com/microsoft/winappCli/blob/e1f0944d1ef47458f66a30528e9a3872ede2dfb9/pr-1644/f4930d0-52832837794/r2-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/e1f0944d1ef47458f66a30528e9a3872ede2dfb9/pr-1644/f4930d0-52832837794/r2-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 26 s)](https://github.com/microsoft/winappCli/blob/e1f0944d1ef47458f66a30528e9a3872ede2dfb9/pr-1644/f4930d0-52832837794/r2-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same commands on the PR: each window is one numbered line and findstr Notepad returns the whole entry](https://github.com/microsoft/winappCli/blob/e1f0944d1ef47458f66a30528e9a3872ede2dfb9/pr-1644/f4930d0-52832837794/r2-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/e1f0944d1ef47458f66a30528e9a3872ede2dfb9/pr-1644/f4930d0-52832837794/r2-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 23 s)](https://github.com/microsoft/winappCli/blob/e1f0944d1ef47458f66a30528e9a3872ede2dfb9/pr-1644/f4930d0-52832837794/r2-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same commands through the MSIX winapp alias on main: entry split over lines 5 and 6](https://github.com/microsoft/winappCli/blob/e1f0944d1ef47458f66a30528e9a3872ede2dfb9/pr-1644/f4930d0-52832837794/r2-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/e1f0944d1ef47458f66a30528e9a3872ede2dfb9/pr-1644/f4930d0-52832837794/r2-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 23 s)](https://github.com/microsoft/winappCli/blob/e1f0944d1ef47458f66a30528e9a3872ede2dfb9/pr-1644/f4930d0-52832837794/r2-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same commands through the MSIX winapp alias on the PR: each window on one line (first frame still shows the previous AFTER terminal closing)](https://github.com/microsoft/winappCli/blob/e1f0944d1ef47458f66a30528e9a3872ede2dfb9/pr-1644/f4930d0-52832837794/r2-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/e1f0944d1ef47458f66a30528e9a3872ede2dfb9/pr-1644/f4930d0-52832837794/r2-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 24 s)](https://github.com/microsoft/winappCli/blob/e1f0944d1ef47458f66a30528e9a3872ede2dfb9/pr-1644/f4930d0-52832837794/r2-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
<sub>Tested on `f4930d0` · No product code changed since the last review.</sub>
| | Portable exe | MSIX install |
|---|---|---|
| `winapp ui list-windows \| findstr /n .` keeps each window on one numbered line (main splits it) | ✅ | ✅ |
| `winapp ui list-windows \| findstr Notepad` returns the whole entry with HWND and PID | ✅ | ✅ |
| `winapp ui list-windows > file`: main writes 18 lines, PR writes 8, one per window | ✅ | ✅ |
| Piped `manifest generate` message with a long path stays on one line | ✅ | ✅ |
| `winapp --help` piped is byte-identical to main (still 80 columns) | ✅ | ✅ |
| `winapp ui list-windows --json` still parses, exit 0 | ✅ | ✅ |
| Piped error text unchanged | ✅ | – |
| First-run telemetry notice, piped, prints whole sentences | ✅ | – |

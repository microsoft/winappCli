<!-- winapp-reviewer v1 -->
### 🤖 AI review · ⚠️ 1 blocking finding
**Next →** @zateutsch fix 1 finding (a one-line text change). Maintainers: nothing yet.

<sub>Reviewed `beeb130` · tested with CI run 52416654690 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

**🟠 Blocking** · The new size-limit tip names a flag that `winapp run --profile` users can't pass · [`PerfCommand.cs:566`](https://github.com/microsoft/winappCli/blob/beeb1305dd44dcb0d5a8312e08f1bf8a9b45e75d/src/winapp-CLI/WinApp.Cli/Commands/PerfCommand.cs#L566) <!-- finding F1 -->
<details><summary>Show me · why it matters · smallest fix</summary>

![The Note printed on this PR's build ends with "raise --max-size-mib", without --profile-max-size-mib](https://github.com/microsoft/winappCli/blob/d2a5a0205c2943d74454a6166257539b51262b12/pr-1612/beeb130-52637516589/r1-finding-1.png?raw=true)

`perf start`, `perf status` and `perf stop` now print their own Note in place of the stored warning. On `main` that warning said "raise --max-size-mib **(or --profile-max-size-mib)**". The new Note drops the second flag. `perf status` and `perf stop` also print this Note for recordings started with `winapp run --profile`, and `winapp run` only accepts `--profile-max-size-mib`:

```console
> winapp run . --profile .\traces\startup --detach
> winapp perf status <id>
...
If the recording stops with size-limit, raise --max-size-mib or shorten the scenario.

> winapp run . --profile .\traces\startup --max-size-mib 1024
? Unrecognized argument: '--max-size-mib'. To pass arguments to the app, use -- ...
```

Expected: the tip names both flags, as it does on `main`.

**Why it matters:** In the documented `winapp run --profile` → `winapp perf status/stop` flow, the suggested fix fails, and the working flag the user needs is no longer mentioned.

**Smallest fix:** Keep both flag names in the last line of the Note, for example `raise --max-size-mib (or --profile-max-size-mib with winapp run --profile) or shorten the scenario.`, and update the two expected strings in `PerfCommandTests`.

<sub>Both parts were checked live on this PR's build: the Note text, and `winapp run` rejecting `--max-size-mib`. The full `run --profile` flow wasn't run because there was no packaged WinUI app on the test machine. Both review runs found this; one rated it minor.</sub>
</details>

- [ ] 👍 useful <!-- wr-rate 1 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
- [ ] 😕 unsure <!-- wr-rate 1 unsure -->


<details><summary>⚪ 1 minor finding</summary>

- Provider names in the Note lose their two-space indent in a real console window. They start in column 0, unlike the PR description's "After" example. Redirected output and the unit test's 200-column test console keep the indent, so the tests don't catch it. Fix: use a visible bullet such as `- {name}`, and check it in a terminal. [`PerfCommand.cs:564`](https://github.com/microsoft/winappCli/blob/beeb1305dd44dcb0d5a8312e08f1bf8a9b45e75d/src/winapp-CLI/WinApp.Cli/Commands/PerfCommand.cs#L564) <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
</details>

#### What changed, for the user
![winapp perf start now says the recording runs in the background, shows where it writes, and lists unfiltered providers one per line](https://github.com/microsoft/winappCli/blob/d2a5a0205c2943d74454a6166257539b51262b12/pr-1612/beeb130-52637516589/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![winapp perf start on main: Capture ID, Stop, and a one-sentence warning](https://github.com/microsoft/winappCli/blob/d2a5a0205c2943d74454a6166257539b51262b12/pr-1612/beeb130-52637516589/r1-before-term.png?raw=true)

**After · this PR**

![winapp perf start on this PR: started in the background, stop command, Recording to, and a Note block](https://github.com/microsoft/winappCli/blob/d2a5a0205c2943d74454a6166257539b51262b12/pr-1612/beeb130-52637516589/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["winapp perf start / status / stop"] --> b_print["PrintCapture<br/>console text"]
    b_worker["PerfCaptureWorker<br/>unfiltered-providers warning"] --> b_json["capture.json warnings"]
    b_json --> b_print
    b_print --> b_out["Console: Capture ID, Stop,<br/>one-sentence warning"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["winapp perf start / status / stop"] --> a_print["✏️ PrintCapture<br/>summary, stop command, folder"]
    a_worker["✏️ PerfCaptureWorker<br/>warning + provider-name list"] --> a_json["capture.json warnings<br/>(unchanged one line)"]
    a_json --> a_print
    a_worker --> a_note["🆕 Note writer<br/>one provider per line"]
    a_print --> a_note
    a_note --> a_out["✏️ Console: started in background,<br/>Recording to, Note block"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
  class a_print,a_worker,a_out chg
  class a_note new
```

<details><summary><b>How it flows</b> · ✏️ start says it runs in the background and how to stop it · 🆕 prints the output folder · ✏️ warning becomes a Note with one provider per line</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant C as winapp perf start
  participant W as Capture worker
  participant F as capture.json
  U->>C: winapp perf start -a app --output dir
  C->>W: start private ETW recording
  W->>F: save warnings (one sentence)
  C-->>U: Capture ID: id
  C-->>U: Stop: winapp perf stop id
  C-->>U: stored warning, one long sentence
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant C as winapp perf start
  participant W as Capture worker
  participant F as capture.json
  U->>C: winapp perf start -a app --output dir
  C->>W: start private ETW recording
  W->>F: save warnings (one sentence, unchanged)
  C-->>U: ✏️ Recording started in the background (capture ID id)
  C-->>U: ✏️ To stop it, run: winapp perf stop id
  C-->>U: 🆕 Recording to: dir
  C->>C: 🆕 stored warning matches? rebuild as Note
  C-->>U: ✏️ Note: one provider per line + size-limit tip
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

`winapp perf start` starts a performance recording that keeps running in the background after the command returns. Before, it printed only an ID and a stop command, followed by one long sentence of provider names. It didn't say that a recording was running or where the files were going. Now it says the recording is running in the background, shows the exact stop command and the output folder, and lists the providers Windows couldn't filter one per line. The saved `capture.json` and the `--json` output keep the original one-line warning, so scripts that read them see no change.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: winapp perf start -a notepad --output capture --duration-sec 30 with the main portable exe: Capture ID / Stop lines and a one-sentence warning](https://github.com/microsoft/winappCli/blob/d2a5a0205c2943d74454a6166257539b51262b12/pr-1612/beeb130-52637516589/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/d2a5a0205c2943d74454a6166257539b51262b12/pr-1612/beeb130-52637516589/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 40 s)](https://github.com/microsoft/winappCli/blob/d2a5a0205c2943d74454a6166257539b51262b12/pr-1612/beeb130-52637516589/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same command with the PR portable exe: 'started in the background', stop command, Recording to, Note with one provider per line](https://github.com/microsoft/winappCli/blob/d2a5a0205c2943d74454a6166257539b51262b12/pr-1612/beeb130-52637516589/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/d2a5a0205c2943d74454a6166257539b51262b12/pr-1612/beeb130-52637516589/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 24 s)](https://github.com/microsoft/winappCli/blob/d2a5a0205c2943d74454a6166257539b51262b12/pr-1612/beeb130-52637516589/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same command through the main MSIX winapp alias](https://github.com/microsoft/winappCli/blob/d2a5a0205c2943d74454a6166257539b51262b12/pr-1612/beeb130-52637516589/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/d2a5a0205c2943d74454a6166257539b51262b12/pr-1612/beeb130-52637516589/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 19 s)](https://github.com/microsoft/winappCli/blob/d2a5a0205c2943d74454a6166257539b51262b12/pr-1612/beeb130-52637516589/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same command through the PR MSIX winapp alias](https://github.com/microsoft/winappCli/blob/d2a5a0205c2943d74454a6166257539b51262b12/pr-1612/beeb130-52637516589/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/d2a5a0205c2943d74454a6166257539b51262b12/pr-1612/beeb130-52637516589/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 20 s)](https://github.com/microsoft/winappCli/blob/d2a5a0205c2943d74454a6166257539b51262b12/pr-1612/beeb130-52637516589/r1-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `perf start` on main prints `Capture ID:` / `Stop:` and one long warning | ✅ | ✅ |
| `perf start` says it runs in the background and shows the stop command and output folder | ✅ | ✅ |
| Unfiltered providers listed one per line in a Note (start, status, stop; indent missing in a console window) | ✅ | ✅ |
| `capture.json` warning stays one line and unchanged | ✅ | – |
| `perf start --json` keeps the single-line warning | ✅ | – |
| MSIX alias runs the installed build | – | ✅ |
| `perf stop` exit code with Notepad as target (same as main) | ✅ | – |
| Size-limit tip works for `winapp run --profile` users | – | ❌ |

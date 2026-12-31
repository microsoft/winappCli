<!-- winapp-reviewer v1 -->
### 🤖 AI review · ⚠️ 3 blocking findings
**Next →** @qiutongMS resolve the merge conflict with `main` and fix 2 findings. Maintainers: nothing yet.

<sub>Reviewed `52ceed3` · re-checked the changes since `c272611` · AI-generated, maintainers decide</sub>

This PR adds opt-in .NET stack sampling to `winapp perf`: `winapp perf start --stacks managed` (and `winapp run --profile-stacks managed`) records .NET call stacks, and `winapp perf analyze --view managed-cpu` ranks the functions that used the CPU. On a running app it works as described (tested live on `c272611`). Two gaps are still open: an app that exits or crashes during the capture, and an app the helper can't attach to. The PR also no longer merges cleanly with `main`.

<details><summary>Since the last review (`c272611` → `52ceed3`)</summary>

The only new commit merges `main` into this PR. Its conflict fix in `PerfCommand.cs` keeps both the PR's stack-report helpers and `main`'s Reactor per-pass helpers, so nothing is lost. The stack-sampling code itself didn't change. Since then, `main` has moved on and now conflicts with this PR in one test file (F9).

| Earlier finding | Status |
|---|---|
| F1 · Closing or crashing the app during a stack capture breaks the managed results | still open: [`ManagedCollector.cs`](https://github.com/microsoft/winappCli/blob/52ceed38d85eb8be90f7d602b6e9a638459ca43c/src/winapp-CLI/WinApp.PerfCollector/ManagedCollector.cs#L58) is unchanged |
| F2 · Analyze blames a damaged trace when the helper can't attach | still open: [`PerfStackQuery.cs`](https://github.com/microsoft/winappCli/blob/52ceed38d85eb8be90f7d602b6e9a638459ca43c/src/winapp-CLI/WinApp.Cli/Services/Performance/PerfStackQuery.cs#L35) is unchanged |
| F3 · Collector ships as a second NativeAOT exe | still open: `WinApp.Cli.csproj` is unchanged |
| F4 · Samples decoded at stop and again at analyze | still open: unchanged |
| F5 · Stack option errors point the wrong way | still open: `RunCommand.Performance.cs` and `PerfStackWorker.cs` are unchanged |
| F6 · A decode failure at stop resets EndQpc | still open: unchanged |
| F7 · Live method-load events dropped at Informational level | still open: unchanged |
| F8 · Collector LICENSE/NOTICE/runtimeconfig land next to winapp.exe | still open: `WinApp.Cli.csproj` is unchanged |
</details>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

**🟠 Blocking** · This PR no longer merges with `main`: there is a conflict in the perf command tests · [`PerfCommandTests.cs:35`](https://github.com/microsoft/winappCli/blob/52ceed38d85eb8be90f7d602b6e9a638459ca43c/src/winapp-CLI/WinApp.Cli.Tests/PerfCommandTests.cs#L35) <!-- finding F9 -->
<details><summary>Show me · why it matters · smallest fix</summary>

<sub>New since `c272611`.</sub>

```text
> git merge-tree --write-tree origin/main 52ceed38
CONFLICT (content): Merge conflict in src/winapp-CLI/WinApp.Cli.Tests/PerfCommandTests.cs   (exit 1)

<<<<<<< origin/main
    [DataRow("start", "recording", null, "Performance recording started in the background (capture ID capture-id).\nTo stop it, run: winapp perf stop capture-id\n\nRecording to: C:\\capture\n")]
=======
    public void RunCaptureShowsInitialAndFinalWarningsWithoutRepeatingThem() { ... }
    [TestMethod]
    [DataRow("start", "recording", null, "Capture ID: capture-id\nStop: winapp perf stop capture-id\n")]
>>>>>>> HEAD
```

**Why it matters:** GitHub marks the PR as conflicting, so it can't be merged. On `main`, #1612 changed what `winapp perf start` prints and updated this test row. This PR added a new test directly above the same row.

**Smallest fix:** merge `main` again. Keep `RunCaptureShowsInitialAndFinalWarningsWithoutRepeatingThem`, and take `main`'s version of the `"start"` row. The rest auto-merges: `PerfCommand.cs` and `PerfCaptureWorker.cs` merge cleanly. The PR's docs and skill don't quote the old `Capture ID:` / `Stop:` lines, so nothing else needs rewording.
</details>

- [ ] 👍 useful <!-- wr-rate 9 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 9 down -->
- [ ] 😕 unsure <!-- wr-rate 9 unsure -->


**🟠 Blocking** · Closing or crashing the app during a stack capture breaks the managed results · [`ManagedCollector.cs:58`](https://github.com/microsoft/winappCli/blob/52ceed38d85eb8be90f7d602b6e9a638459ca43c/src/winapp-CLI/WinApp.PerfCollector/ManagedCollector.cs#L58) <!-- finding F1 -->
<details><summary>Show me · why it matters · smallest fix</summary>

_(The app was closed normally during the capture; analyze reports coverage incomplete and a partial collector: image removed)_

```text
# WinUI sample closed with its Close button while `--stacks managed` was recording
> winapp perf stop <id>
Stack collection is partial. EventPipe shutdown did not complete. Could not send Stop command. The target process may have exited.
> winapp perf analyze closed-app --view managed-cpu
... coverage: incomplete.
Results may be incomplete:
- The managed collector is partial. ...                         (exit 1)

# .NET target ended with Stop-Process while recording
> winapp perf analyze killed --view managed-cpu
Could not rebuild managed samples from the retained trace. Read past end of stream.   (exit 1)
```

Expected: a normal exit ends the capture as complete, and a crash keeps the samples written before it.

**Why it matters:** "profile until the app exits" and "profile the crash" are normal flows. Right now a clean exit reports incomplete results with exit 1, and a crash leaves nothing to analyze. The helper sends EventPipe "Stop" to a process that has already exited and counts that failure as an error. The decoder then rejects the whole cut-off `managed.nettrace` instead of keeping the events it already read.

**Smallest fix:** skip the `StopAsync` error when `target.HasExited`, and let the decoder stop at end of stream and keep the events it already read. The test `ManagedSamplesRemainReadableWhenTargetExitsNormally` accepts `partial`, so tighten it to `completed`.

The other run also saw a mid-capture exit end as `partial`, with all function names resolved. It didn't check a crash.
<sub>Found by 1 of 2 review runs. Code unchanged since `c272611`; reproduced live there.</sub>
</details>

- [ ] 👍 useful <!-- wr-rate 1 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
- [ ] 😕 unsure <!-- wr-rate 1 unsure -->


**🟠 Blocking** · When the helper can't attach, analyze blames a damaged trace ("Read past end of stream") instead of giving the reason · [`PerfStackQuery.cs:35`](https://github.com/microsoft/winappCli/blob/52ceed38d85eb8be90f7d602b6e9a638459ca43c/src/winapp-CLI/WinApp.Cli/Services/Performance/PerfStackQuery.cs#L35) <!-- finding F2 -->
<details><summary>Show me · why it matters · smallest fix</summary>

_(A target with .NET diagnostics turned off: analyze shows a decode error instead of the stored reason: image removed)_

```text
# .NET target started with DOTNET_EnableDiagnostics=0 (same result with notepad as the target)
> winapp perf start --app <pid> --stacks managed
warning: Managed stack collection did not start: The operation was canceled.   (exit 0)
> winapp perf analyze nodiag --view managed-cpu
Could not rebuild managed samples from the retained trace. Read past end of stream.   (exit 1)
```

Expected: analyze says stack collection never started and repeats the reason saved in `stacks\capture.json`.

**Why it matters:** the same path runs for every app the helper can't attach to (.NET Framework, NativeAOT, C++, native apps, diagnostics off, wrong PID). The collector creates `managed.nettrace` [before it attaches](https://github.com/microsoft/winappCli/blob/52ceed38d85eb8be90f7d602b6e9a638459ca43c/src/winapp-CLI/WinApp.PerfCollector/ManagedCollector.cs#L27), so a failed attach leaves a 0-byte file. Analyze tries to rebuild from that file, and users are told their trace is broken. They record again instead of fixing the target.

**Smallest fix:** in `PerfStackQuery.Execute`, rebuild only when the collector attached (`status.StartQpc` / `AttachAfterQpc` set) and the nettrace isn't empty. Otherwise throw with `status.Error`. Add one test for a `failed` capture with an empty nettrace.

<sub>Code unchanged since `c272611`; reproduced live there.</sub>
</details>

- [ ] 👍 useful <!-- wr-rate 2 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
- [ ] 😕 unsure <!-- wr-rate 2 unsure -->


<details><summary>⚪ 6 minor findings</summary>

- For maintainers to decide (the PR asks this): the collector ships as a second ~3.8 MiB NativeAOT exe (`perf-collector\WinApp.PerfCollector.exe`), with its own build, copy and publish steps. A hidden verb on `winapp.exe` could host it, as `Program.cs` already does for `PerfCaptureWorker`. That avoids a second binary to package and sign, unless the dependency isolation is needed · [`WinApp.Cli.csproj:140`](https://github.com/microsoft/winappCli/blob/52ceed38d85eb8be90f7d602b6e9a638459ca43c/src/winapp-CLI/WinApp.Cli/WinApp.Cli.csproj#L140) <!-- finding F3 -->
  - [ ] 👍 useful <!-- wr-rate 3 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 3 down -->
  - [ ] 😕 unsure <!-- wr-rate 3 unsure -->
- Needs discussion: samples are decoded at stop and again at analyze time, with 75/80 s stop timeouts. One decode path would be simpler · [`PerfStackQuery.cs:35`](https://github.com/microsoft/winappCli/blob/52ceed38d85eb8be90f7d602b6e9a638459ca43c/src/winapp-CLI/WinApp.Cli/Services/Performance/PerfStackQuery.cs#L35) <!-- finding F4 -->
  - [ ] 👍 useful <!-- wr-rate 4 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 4 down -->
  - [ ] 😕 unsure <!-- wr-rate 4 unsure -->
- Stack option errors point the wrong way. In `winapp run` they print under "Invalid profile directory:" even though the folder is fine. For example, `winapp run .\app --profile prof1 --profile-mode elevated --profile-stacks managed` prints "Invalid profile directory: Stack collection runs without elevation…". `perf start` users are told to "Use --profile-mode attach", which is a `winapp run` option · [`RunCommand.Performance.cs:104`](https://github.com/microsoft/winappCli/blob/52ceed38d85eb8be90f7d602b6e9a638459ca43c/src/winapp-CLI/WinApp.Cli/Commands/RunCommand.Performance.cs#L104), [`PerfStackWorker.cs:64`](https://github.com/microsoft/winappCli/blob/52ceed38d85eb8be90f7d602b6e9a638459ca43c/src/winapp-CLI/WinApp.Cli/Services/Performance/PerfStackWorker.cs#L64) <!-- finding F5 -->
  - [ ] 👍 useful <!-- wr-rate 5 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 5 down -->
  - [ ] 😕 unsure <!-- wr-rate 5 unsure -->
- A decode failure at stop resets EndQpc, so coverage can extend past the real stop. Keep the existing value (`state.EndQpc ?? now`) · [`ManagedCollector.cs:102`](https://github.com/microsoft/winappCli/blob/52ceed38d85eb8be90f7d602b6e9a638459ca43c/src/winapp-CLI/WinApp.PerfCollector/ManagedCollector.cs#L102) <!-- finding F6 -->
  - [ ] 👍 useful <!-- wr-rate 6 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 6 down -->
  - [ ] 😕 unsure <!-- wr-rate 6 unsure -->
- Live method-load events are dropped: the runtime provider runs at `Informational`. Methods unloaded before the final rundown (unloaded plugins, crashes) can stay unresolved. Normal exits were fine live. Optional fix: `EventLevel.Verbose` · [`ManagedCollector.cs:37`](https://github.com/microsoft/winappCli/blob/52ceed38d85eb8be90f7d602b6e9a638459ca43c/src/winapp-CLI/WinApp.PerfCollector/ManagedCollector.cs#L37) <!-- finding F7 -->
  - [ ] 👍 useful <!-- wr-rate 7 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 7 down -->
  - [ ] 😕 unsure <!-- wr-rate 7 unsure -->
- The collector's `LICENSE.txt` and `NOTICE.txt` (PerfView's .NET Foundation license) and `WinApp.PerfCollector.runtimeconfig.json` also land next to `winapp.exe` in the portable zip and the MSIX. As a result, a root `LICENSE.txt` that isn't winapp's ships. Keep them only under `perf-collector\` · [`WinApp.Cli.csproj:140`](https://github.com/microsoft/winappCli/blob/52ceed38d85eb8be90f7d602b6e9a638459ca43c/src/winapp-CLI/WinApp.Cli/WinApp.Cli.csproj#L140) <!-- finding F8 -->
  - [ ] 👍 useful <!-- wr-rate 8 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 8 down -->
  - [ ] 😕 unsure <!-- wr-rate 8 unsure -->
</details>

#### What changed, for the user
<sub>From the review of `c272611` · This push only merges main; what users see from stack sampling didn't change.</sub>
![perf analyze --view managed-cpu now ranks .NET functions by sample count](https://github.com/microsoft/winappCli/blob/48aa824cbea369d77ea7bf915cc4746cd8ef2b30/pr-1563/c272611-52586024105/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: perf analyze --view managed-cpu is an invalid query](https://github.com/microsoft/winappCli/blob/48aa824cbea369d77ea7bf915cc4746cd8ef2b30/pr-1563/c272611-52586024105/r1-before-term.png?raw=true)

**After · this PR**

![PR: perf analyze --view managed-cpu lists .NET functions ranked by samples](https://github.com/microsoft/winappCli/blob/48aa824cbea369d77ea7bf915cc4746cd8ef2b30/pr-1563/c272611-52586024105/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>From the review of `c272611` · The stack-sampling components and flow are unchanged; the merge only kept both sides' helpers in PerfCommand.cs.</sub>
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["perf start / run --profile"] --> b_etw["ETW session<br/>(private, attach mode)"]
    b_etw --> b_store["capture folder<br/>trace.etl + capture.json"]
    b_store --> b_an["perf analyze<br/>summary, frames, hotspots, ..."]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["✏️ perf start / run --profile<br/>--stacks managed, --profile-stacks"] --> a_etw["ETW session<br/>(private, attach mode)"]
    a_cmd --> a_worker["🆕 PerfStackWorker<br/>launches the helper"]
    a_worker --> a_col["🆕 WinApp.PerfCollector.exe<br/>EventPipe sampler (NativeAOT)"]
    a_etw --> a_store["✏️ capture folder<br/>+ stacks/ (nettrace, samples, capture.json)"]
    a_col --> a_store
    a_store --> a_q["🆕 PerfStackQuery<br/>ranks functions, rebuilds if needed"]
    a_q --> a_an["✏️ perf analyze<br/>+ --view managed-cpu"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
  class a_worker,a_col,a_q new
  class a_cmd,a_store,a_an chg
```

<details><summary><b>How it flows</b> · ✏️ perf start takes --stacks managed · 🆕 a helper attaches EventPipe to the .NET app · 🆕 perf analyze ranks the sampled functions</summary>

**Before · main**

```mermaid
sequenceDiagram
  actor U as Developer
  participant W as winapp
  participant E as ETW session
  participant A as .NET app
  U->>W: perf start --app <pid>
  W->>E: start private session for the app
  A-->>E: runtime, XAML, composition events
  U->>W: perf stop <id>
  W->>E: stop, write trace.etl
  U->>W: perf analyze --view managed-cpu
  W-->>U: Invalid query (no such view)
```

**After · this PR**

```mermaid
sequenceDiagram
  actor U as Developer
  participant W as winapp
  participant C as PerfCollector helper
  participant A as .NET app
  U->>W: ✏️ perf start --app <pid> --stacks managed
  W->>C: 🆕 launch helper for the pid
  C->>A: 🆕 attach EventPipe sample profiler
  A-->>C: 🆕 stack samples (nettrace)
  U->>W: perf stop <id>
  W->>C: 🆕 stop, decode samples into stacks/
  U->>W: ✏️ perf analyze --view managed-cpu
  W-->>U: 🆕 functions ranked by self / inclusive samples
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

Before this PR, `winapp perf` could tell you that a .NET app was slow (long frames, layout, GC), but not which of your functions were using the time. This PR adds an opt-in `--stacks managed` switch. A small helper program attaches the .NET runtime's built-in sampler (EventPipe) to the app and records which function is running about every millisecond. `perf analyze --view managed-cpu` then lists the functions that appear most often in the samples, which shows where to look first. It only works for modern .NET apps that allow diagnostics, and it needs a normal (non-administrator) terminal.
</details>

#### Before → after · recorded live
<sub>Recorded on `c272611` · No re-recording needed: the push changes nothing the clips show.</sub>
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: main portable exe, busy PowerShell 7 (.NET 10) target: perf start --stacks managed - Unrecognized '--stacks'; perf stop has no capture; perf analyze --view managed-cpu - Invalid query](https://github.com/microsoft/winappCli/blob/48aa824cbea369d77ea7bf915cc4746cd8ef2b30/pr-1563/c272611-52586024105/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/48aa824cbea369d77ea7bf915cc4746cd8ef2b30/pr-1563/c272611-52586024105/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 39 s)](https://github.com/microsoft/winappCli/blob/48aa824cbea369d77ea7bf915cc4746cd8ef2b30/pr-1563/c272611-52586024105/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: PR portable exe, same target: perf start --stacks managed - perf stop - perf analyze --view managed-cpu lists LogMemberInvocation 71.8% self, AmsiUtils, Monitor.Enter_Slowpath, coverage complete](https://github.com/microsoft/winappCli/blob/48aa824cbea369d77ea7bf915cc4746cd8ef2b30/pr-1563/c272611-52586024105/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/48aa824cbea369d77ea7bf915cc4746cd8ef2b30/pr-1563/c272611-52586024105/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 33 s)](https://github.com/microsoft/winappCli/blob/48aa824cbea369d77ea7bf915cc4746cd8ef2b30/pr-1563/c272611-52586024105/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: main MSIX alias, same steps: Unrecognized '--stacks', then Invalid query for managed-cpu](https://github.com/microsoft/winappCli/blob/48aa824cbea369d77ea7bf915cc4746cd8ef2b30/pr-1563/c272611-52586024105/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/48aa824cbea369d77ea7bf915cc4746cd8ef2b30/pr-1563/c272611-52586024105/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 39 s)](https://github.com/microsoft/winappCli/blob/48aa824cbea369d77ea7bf915cc4746cd8ef2b30/pr-1563/c272611-52586024105/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: PR MSIX alias, same steps: managed-cpu table with 3186 ranked samples, coverage complete](https://github.com/microsoft/winappCli/blob/48aa824cbea369d77ea7bf915cc4746cd8ef2b30/pr-1563/c272611-52586024105/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/48aa824cbea369d77ea7bf915cc4746cd8ef2b30/pr-1563/c272611-52586024105/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 35 s)](https://github.com/microsoft/winappCli/blob/48aa824cbea369d77ea7bf915cc4746cd8ef2b30/pr-1563/c272611-52586024105/r1-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
<sub>Tested on `c272611` · No previous check's code changed, so no check was re-run.</sub>
| | Portable exe | MSIX install |
|---|---|---|
| `perf start --stacks managed` records .NET stacks (main: "Unrecognized '--stacks'") | ✅ | ✅ |
| `perf analyze --view managed-cpu` ranks named .NET functions (main: "Invalid query") | ✅ | ✅ |
| `--sort inclusive` / `--sort count` reorder the table | ✅ | – |
| `winapp run --profile-stacks managed` on the WinUI sample (unpackaged) | ✅ | – |
| Deleted or damaged `managed.ndjson` is rebuilt on analyze | ✅ | – |
| Package ships `perf-collector\WinApp.PerfCollector.exe` + LICENSE + NOTICE | ✅ | ✅ |
| Collector files ship only under `perf-collector\` | ❌ | ❌ |
| Target exits mid-capture: function names still resolved | ✅ | – |
| App closed normally during capture keeps a complete result | ❌ | – |
| App killed during capture keeps the samples recorded so far | ❌ | – |
| Target the helper can't attach to (diagnostics off, non-.NET): analyze shows the reason | ❌ | – |

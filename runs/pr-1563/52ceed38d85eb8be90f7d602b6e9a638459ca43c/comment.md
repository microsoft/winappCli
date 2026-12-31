<!-- winapp-reviewer v1 -->
### 🤖 AI review · ⚠️ 3 blocking findings
**Next →** @qiutongMS fix 3 findings (two capture-failure paths and the merge conflict with `main`). Maintainers: nothing yet.

<sub>Reviewed `52ceed3` · re-checked the changes since `c272611` · AI-generated, maintainers decide</sub>

This PR lets you record .NET function samples during a capture: `winapp perf start --stacks managed` or `winapp run --profile-stacks managed`. Then `winapp perf analyze --view managed-cpu` ranks the sampled functions. The main flow worked live on `c272611` with both the portable exe and the MSIX. Three problems are still open. When the app exits or crashes during a capture, the stack results are lost or reported as incomplete. When the helper can't attach, analyze reports a damaged trace instead of the real reason. The branch also conflicts with `main` again.

<details><summary>Since the last review (`c272611` → `52ceed3`)</summary>

The only new commit merges `main` (up to `0f04aa08`) into the branch. The PR's own stack-sampling code is unchanged. The conflict in `PerfCommand.cs` was resolved by keeping both sides. Since then, newer `main` commits have touched the same test file, so the PR conflicts again.

| Earlier finding | Status |
|---|---|
| Closing or crashing the app during a stack capture breaks the managed results | still open: [`ManagedCollector.cs`](https://github.com/microsoft/winappCli/blob/52ceed38d85eb8be90f7d602b6e9a638459ca43c/src/winapp-CLI/WinApp.PerfCollector/ManagedCollector.cs#L58) and the decoder are unchanged |
| When the helper can't attach, analyze blames a damaged trace | still open: [`PerfStackQuery.cs`](https://github.com/microsoft/winappCli/blob/52ceed38d85eb8be90f7d602b6e9a638459ca43c/src/winapp-CLI/WinApp.Cli/Services/Performance/PerfStackQuery.cs#L35) is unchanged |
| This PR no longer merges with `main` | still open: it conflicts again, now with `main` commit 23a0e871 in [`PerfCommandTests.cs`](https://github.com/microsoft/winappCli/blob/52ceed38d85eb8be90f7d602b6e9a638459ca43c/src/winapp-CLI/WinApp.Cli.Tests/PerfCommandTests.cs#L34) |
| 6 minor findings | still open: the code they point at is unchanged |
</details>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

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

Reproduced live on `c272611`. The code is unchanged in `52ceed3`.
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

Reproduced live on `c272611`. The code is unchanged in `52ceed3`.
</details>

- [ ] 👍 useful <!-- wr-rate 2 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
- [ ] 😕 unsure <!-- wr-rate 2 unsure -->


**🟠 Blocking** · This PR doesn't merge with `main`: there is a conflict in the perf command tests · [`PerfCommandTests.cs:34`](https://github.com/microsoft/winappCli/blob/52ceed38d85eb8be90f7d602b6e9a638459ca43c/src/winapp-CLI/WinApp.Cli.Tests/PerfCommandTests.cs#L34) <!-- finding F9 -->
<details><summary>Show me · why it matters · smallest fix</summary>

```text
> git merge-tree --write-tree --name-only origin/main 52ceed3
CONFLICT (content): Merge conflict in src/winapp-CLI/WinApp.Cli.Tests/PerfCommandTests.cs
```

GitHub also reports the PR as `CONFLICTING`. The earlier merge of `main` (up to `0f04aa08`) fixed the first conflict. Since then, `main` commit 23a0e871 ("Clarify `winapp perf start` output…") changed the expected `start` text in `[DataRow("start", "recording", …)]`. That line sits right below where this PR adds `RunCaptureShowsInitialAndFinalWarningsWithoutRepeatingThem`, so the two edits collide:

```text
<<<<<<< origin/main
    [DataRow("start", "recording", null, "Performance recording started in the background (capture ID capture-id).\nTo stop it, run: winapp perf stop capture-id\n\nRecording to: C:\\capture\n")]
=======
    public void RunCaptureShowsInitialAndFinalWarningsWithoutRepeatingThem() { ... }
    [TestMethod]
    [DataRow("start", "recording", null, "Capture ID: capture-id\nStop: winapp perf stop capture-id\n")]
>>>>>>> HEAD
```

**Why it matters:** the PR can't be merged until this is resolved.

**Smallest fix:** merge `main` again. Keep the PR's new warning test, and take `main`'s new `start` DataRow text plus the two new tests that follow it. The other `main` changes in this file merge without conflicts.
</details>

- [ ] 👍 useful <!-- wr-rate 9 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 9 down -->
- [ ] 😕 unsure <!-- wr-rate 9 unsure -->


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

#### Public surface
| | What | Breaking? |
|---|---|---|
| 🆕 Added | `winapp perf start --stacks <none\|managed>`: opt-in .NET function sampling during a capture (default `none`) | no |
| 🆕 Added | `winapp run --profile-stacks <none\|managed>`: the same for `winapp run --profile`, with `--profile-mode attach` only | no |
| 🆕 Added | `winapp perf analyze --view managed-cpu`: ranks sampled .NET functions by Self and Inclusive samples | no |
| ✏️ Changed | `winapp perf analyze --sort`: `self`, `inclusive` and `count` now also apply to `managed-cpu` (`count` ranks recorded call paths) | no |
| 🆕 Added | `--json` output of `perf analyze`: a `stackSamples` object (sample counts, coverage, loss) for `managed-cpu` | no |
| 🆕 Added | Capture folder: a `stacks\` folder (`capture.json`, `managed.nettrace`, `managed.ndjson`) when sampling is on | no |
| 🆕 Added | Shipped file `perf-collector\WinApp.PerfCollector.exe` in the portable zip, MSIX, npm and NuGet packages | no |
| ✏️ Changed | `winapp-performance` skill: tells agents when and how to use `--stacks managed` and `--view managed-cpu` | no |

#### What changed, for the user
<sub>From the review of `c272611` · This PR's changes since the last review didn't change what users see</sub>
![perf analyze --view managed-cpu now ranks .NET functions by sample count](https://github.com/microsoft/winappCli/blob/48aa824cbea369d77ea7bf915cc4746cd8ef2b30/pr-1563/c272611-52586024105/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: perf analyze --view managed-cpu is an invalid query](https://github.com/microsoft/winappCli/blob/48aa824cbea369d77ea7bf915cc4746cd8ef2b30/pr-1563/c272611-52586024105/r1-before-term.png?raw=true)

**After · this PR**

![PR: perf analyze --view managed-cpu lists .NET functions ranked by samples](https://github.com/microsoft/winappCli/blob/48aa824cbea369d77ea7bf915cc4746cd8ef2b30/pr-1563/c272611-52586024105/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["winapp perf start / run --profile"] --> b_worker["PerfCaptureWorker<br/>ETW recording"]
    b_worker --> b_etl["Capture folder<br/>capture.json + ETL"]
    b_analyze["winapp perf analyze"] --> b_query["PerfQuery<br/>views up to components"]
    b_query --> b_etl
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["✏️ winapp perf start / run --profile<br/>--stacks / --profile-stacks managed"] --> a_worker["✏️ PerfCaptureWorker<br/>also starts the stack worker"]
    a_worker --> a_etl["Capture folder<br/>capture.json + ETL"]
    a_worker --> a_sworker["🆕 PerfStackWorker"]:::new
    a_sworker --> a_collector["🆕 perf-collector\WinApp.PerfCollector.exe<br/>EventPipe attach + decode"]:::new
    a_collector --> a_stacks["🆕 stacks\ folder<br/>capture.json, managed.nettrace, managed.ndjson"]:::new
    a_analyze["✏️ winapp perf analyze<br/>--view managed-cpu"] --> a_squery["🆕 PerfStackQuery<br/>Self / Inclusive ranking"]:::new
    a_squery --> a_stacks
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
  class a_cmd,a_worker,a_analyze chg
```

**How it works now**
- ✏️ `PerfCommand` / `RunCommand`: only recorded ETW events → accept `--stacks managed` / `--profile-stacks managed` and pass the mode to `PerfCaptureService`, which rejects it outside attach mode.
- ✏️ `PerfCaptureWorker`: ran the ETW session only → also starts a `PerfStackWorker` and saves its status (`StackCapture`) and warnings into `capture.json` at stop.
- 🆕 `WinApp.PerfCollector.exe` (NativeAOT, under `perf-collector\`): attaches to the target over EventPipe (.NET's diagnostic stream), writes `managed.nettrace`, then decodes it with the adapted PerfView reader into `managed.ndjson` with resolved method names.
- 🆕 `PerfStackQuery`: `--view managed-cpu` reads `managed.ndjson`, filters by time range and thread, and ranks functions by Self or Inclusive samples, or call paths with `--sort count`. If the samples file is missing or damaged, it rebuilds it from `managed.nettrace` with the collector.
- ✏️ `PerfQuery.Validate` and the text renderer: accept the new view and print Self %/Inclusive % columns with shortened function names (`StackLabel`).
- ✏️ Packaging (`WinApp.Cli.csproj`, `package-msix.ps1`, `package-nuget.ps1`, npm `package.json`): copy the collector exe and its license and notice files next to `winapp.exe`.

<details><summary><b>💡 Explain it simply</b></summary>

Before, `winapp perf` could show which UI work was slow, but not which of your .NET functions were running. This PR adds an opt-in mode that samples the app's .NET call stacks while it records. A small helper program connects to the app through .NET's built-in diagnostics channel and saves the samples. Later, `winapp perf analyze --view managed-cpu` lists the functions that showed up most often, so you can see where time went. The counts are samples, not exact CPU time.
</details>

#### Before → after · recorded live
<sub>Recorded on `c272611` · the merge didn't change the recorded flow; managed-cpu code is byte-identical</sub>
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
<sub>Tested on `c272611` · no live re-test: the merge doesn't change any code a previous check exercised</sub>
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

---
name: winapp-performance
description: Investigate slow WinUI 3 layout, scrolling and virtualization using native ETW captures, timed operation trees and managed GC suspension context. Use bounded queries for runtime performance questions, not crash analysis or UI correctness.
---

## Workflow

1. Read the [WinUI performance guide](https://github.com/microsoft/WinAppCli/blob/main/docs/guides/winui-performance.md)
   for capture limits, query options, partial-result handling, privacy and interpretation.
2. Use the existing app PID when possible. Start with
   `winapp perf start --app <pid> --output <empty-directory> --json`.
   `--app` also accepts a process name or window title using the same matching
   rules as `winapp ui`. Use the returned `target.pid` for subsequent UI actions.
   For a new launch, use `winapp run <project> --profile <empty-directory> --detach --json`.
   This records after launch, which is enough for navigation, scrolling and other
   post-launch scenarios. For startup investigations only, add `--profile-mode elevated`
   (one UAC prompt for the recorder, which the user must approve) and check
   `Profile.StartupCoverage`; see the guide's
   [startup workflow](https://github.com/microsoft/WinAppCli/blob/main/docs/guides/winui-performance.md#record-startup-layout).
   Do not add startup delays or replace a generated `Main`.
3. Wait for successful recording readiness. Save the returned capture ID.
4. Mark the beginning with `winapp perf mark <id> --name scenario-start --json`,
   drive a short repeatable scenario with verified UI selectors, wait for its
   visible outcome, then run `winapp perf mark <id> --name scenario-end --json`.
5. Run `winapp perf stop <id> --json` before closing the app.
6. Start with
   `winapp perf analyze <directory> --from-marker scenario-start --to-marker scenario-end --json`
   to find observed response delays and compare primary-UI-thread activity, parsed resources and operation rankings. For a response-delay investigation, take `fromMs` and `toMs` from `windowExperience.responseDelays` and use `--from-ms`/`--to-ms` on subsequent summary, layout-call and GC queries. This narrows the investigation without assuming a root cause. The list previews the 10 longest intervals; check `responseDelaysOmitted`, narrow the range, and increase `--max-bytes` if `byteBudgetLimited`. Without observed delays, retain long-call candidates rather than declaring the app smooth. Use `--view parsing` over the same range when the parsing preview needs full paging. For scrolling or frame-work investigations, query
   `winapp perf analyze <directory> --view hotspots --from-marker scenario-start
   --to-marker scenario-end --json`; its default threshold is 16.67 ms and each
   row includes dominant direct child operations. Expand a
   returned operation with `--view call --id <call-id> --depth 2 --from-marker
   scenario-start --to-marker scenario-end --json`. Use `--view calls --family
   layout` with the same marker range when the hotspot evidence points to layout.
   Query `--view gc --sort duration` over the same marker range to find the longest
   collection and suspension intervals, then inspect referenced interval IDs. Use
   element and event views for source and evidence drill-down. Follow `nextOffset`;
   do not dump NDJSON or ETL into context.
   For overall resource cost, use `--view resources` over the same marker range;
   see the guide's
   [process counters](https://github.com/microsoft/WinAppCli/blob/main/docs/guides/winui-performance.md#compare-process-resource-cost).
   When .NET function evidence is needed, opt in before recording with `--stacks managed` (`run`: `--profile-stacks managed`). Query `--view managed-cpu` over the same marker range; add `--thread` to select one recorded thread. The default ranks Self samples; text shows both Self and Inclusive without automatically expanding callers. `--sort inclusive` ranks inclusive samples. To inspect recorded call paths, rerun with `--sort count` and the same range/thread filter; these are sampled paths, not reconstructed from adjacent ranking rows. An interval spent waiting or in native code can have no ranked managed observations; temporal overlap is not proof of cause. See [stack collection](https://github.com/microsoft/WinAppCli/blob/main/docs/guides/winui-performance.md#find-managed-execution-hotspots) for interpretation, endpoint requirements, overhead and limits.
   For app-side composition, query `--view calls --family composition` and
   `--view events --event DCompDeviceCommit` over the same marker range; see
   [composition submission](https://github.com/microsoft/WinAppCli/blob/main/docs/guides/winui-performance.md#separate-xaml-work-from-composition-submission).
   For Microsoft.UI.Reactor apps, the summary has a `Reactor` category; query
   `--view components` over the same marker range to rank components by exclusive
   time with render counts and reasons, and expect slow render passes in `hotspots`
   with the component that requested them. For the cost of a component's state
   changes, divide `renders` and `wastedRenders` by `passes` in
   `reactorPasses.requesters`. A pass that batches requests from several components
   counts only toward the first, so few or no `passes` doesn't mean a component
   never set state. To find wasted work, read
   `reactorPasses.wastedWork` (totals, and `insights` that name components using
   the same fields as rows) and each row's `wastedRenders` (updates after which
   nothing in the component's subtree changed), `memoHitRate`, `stateSets` (its
   own writes, not its children's) and `maxStateSets`. Renders that changed
   nothing after missing their memo point to unstable props (new lambdas, arrays
   or records). Many writes in one render or effects run already merge into one
   re-render; suggest combining them only when the passes that follow show
   several requests. See
   [Reactor components](https://github.com/microsoft/WinAppCli/blob/main/docs/guides/winui-performance.md#find-expensive-reactor-components).
7. Report the affected operation, observed response interval or elapsed-work candidate, supporting event IDs, coverage gaps, and one concrete next experiment. A proven cause or working fix is not required to report a supported performance concern. Preserve stdout when partial results accompany a nonzero exit code.

## Guardrails

- Use `--profile-mode elevated` only for startup, and tell the user to expect a UAC
  prompt. If they decline it, do not retry; fall back to the default attach mode and
  say that early startup may be missing. Otherwise never elevate, change tracing ACLs,
  or modify app code to make capture work.
- Recording is local only. Do not combine `run --profile` with `--on sandbox`;
  see the guide for the supported launch and recording commands.
- Readiness is not decoded coverage. Missing events are inconclusive.
- For WinUI operations, use elapsed-time terminology; do not claim CPU/GPU attribution, displayed FPS,
  proven input-to-display latency, or complete startup/visual-tree coverage.
- `Unclassified` includes idle, waits, and uninstrumented work. Do not describe it
  as app code or CPU use. Off-thread image decode is not UI-thread occupancy.
- A Reactor app with no `Reactor` category is using a Reactor version without
  perf spans; that is missing evidence, not zero Reactor cost.
- Reactor `created at` call sites appear only when source mapping is on
  (`REACTOR_SOURCEMAP=1`). It adds cost, so don't compare timings between
  recordings with and without it.
- Missing `wastedWork` or `wastedRenders` means the Reactor version doesn't
  record them, not zero waste. When they are present but a row has no
  `memoHitRate`, no memo check ran for that component (for example the root).
- Don't compare Reactor render counts between recordings made with Reactor
  0.1.0-preview.18 or earlier and later versions.
  Earlier versions also rendered every ancestor of the component that set state, so
  a drop after upgrading is not an app improvement. Compare pass times instead.
- Process CPU counters include all target threads but do not attribute functions,
  modules, or waits. Sampled memory/thread maxima can miss brief spikes; missing
  samples are not zero resource use.
- Trace-local element IDs are not UI Automation selectors.
- Stack collection is opt-in and non-elevated. Managed observations exclude external samples and do not cover C++ execution. Text Self/Inclusive percentages use all ranked managed samples in the selected range/thread, not process CPU usage; inclusive rows overlap. Never convert counts or counter deltas to function CPU milliseconds. Use JSON for full recorded function names and inspect `stackSamples` for unresolved frames, truncation, errors and loss. Keep the raw trace and stack metadata; rerunning `--view managed-cpu` rebuilds missing or damaged derived samples. See the guide's stack section for interpretation and retrying a failed decode.
- Composition calls are elapsed API scopes, not GPU work or display latency.
  DComp device commits are notifications, not timed or displayed frames; check
  `directCompositionProvider` before interpreting missing events.
- Call trees are instrumented operation scopes, not CPU stacks or visual trees.
  Keep exclusive scope time distinct from element self time.
- Window `response-delayed` means a visible window did not answer the sampled 100 ms `WM_NULL` probe, including a first probe. Interval bounds are sampled, not exact freeze or click-to-display times. `recovered` refers to a recorded successful response, not displayed pixels; `observedFromMs`/`observedToMs` preserve full boundaries when the selected range clips them. For `perf start`, first observed/visible/responsive values begin at attach readiness, not startup.
- GC is requested by default but may be unavailable. Check `gcCoverage` separately;
  missing events are not zero pauses. Background GC duration is not suspension time,
  and overlapping runtime suspension is not proof that GC blocked the native UI.
- Keep raw captures local unless the user has reviewed and authorized sharing them.
- Use the UI automation skill to interact with the app and troubleshooting/debug
  output workflows for crashes; neither replaces performance evidence.

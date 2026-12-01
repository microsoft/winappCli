# Benchmark results format

Each benchmark trial (one agent attempt: one scenario, model and arm) writes one
small JSON file. The schema is [`results.schema.json`](results.schema.json).
An example is in [`examples\`](examples).

Release results go in one folder per
release, flat files inside:

```text
v0.7.1\winforms-msix__cli-only__sonnet-5.5__1.json
       <scenario>__<arm>__<model>__<trial>.json
```

Development trials use the same format with `"release": "dev"` and stay local.

Validate files with:

```powershell
pwsh benchmarks\validate-results.ps1 -Path .\v0.7.1
```

## Fields

| Field | Meaning |
|---|---|
| `schemaVersion` | `1` |
| `release`, `commit` | winapp release (`v0.7.1` or `dev`) and the full commit SHA tested |
| `winappVersion` | Optional. `winapp --version` of the CLI the trial ran, such as `0.7.1+<sha>`. It can differ from `commit` when the CLI was built from another commit |
| `pluginsCommit` | Optional. Full SHA of the commit the plugins (skills) came from: in `apps`, the commit a `cli-plus-skills@<ref>` arm pinned, or the local checkout when plugins load from it; in `tasks`, the plugin checkout in `run-info.json`. Left out when the arm loads no plugins, such as `barebones`. Use it to tie a trend to a skills version |
| `benchmark` | `apps` or `tasks` |
| `scenario`, `model`, `trial` | What ran. `trial` counts repeats, starting at 1 |
| `set` | `tuning` or `held-out` |
| `targetSkill` | Optional. The one plugin skill the scenario targets: `skill` in `task.json` (tasks) or in `scenario.md` frontmatter (apps). Reports count the `cli-plus-skills` trials whose `skills` include it ("loaded in N of M runs"), and a skill that loads in fewer than half of them gets no value claim |
| `arm` | `barebones`, `cli-only` or `cli-plus-skills` |
| `startedAt` | When the trial started (UTC) |
| `outcome` | Why the trial ended (below). Only `valid` trials count toward pass rates |
| `passed` | `true` when every `required` check passed |
| `improvements` | `{ met, total }` for `improvement` checks |
| `checks` | Every check that ran (below) |
| `judge` | `apps` only: judge model and design score (0-10). Detail only |
| `usage` | Tokens, AI credits and time (below) |
| `skills` | Optional: plugin skills the agent loaded, in order, with `atMs` after start. An empty list means the harness recorded skills and none loaded; a missing field means it could not record them |
| `error` | Set only when the harness failed, not the agent |
| `scoringVersion` | Optional. Which scoring rules produced the result (current: 4). Results with different versions are not directly comparable. v4: the `apps` judge reports a requirement it could not verify as `not-run` instead of `fail`, so it no longer counts as a failure, and the `apps` scoring build runs the same WinUI analyzer version on every app, so the no-build-warnings check (Q4) is comparable across setups |
| `launchLevel` | Optional, `apps` only. 0 did not run, 1 a window exists, 2 controls respond to input, 3 the scenario's named main-screen element appeared. Left out when the app ran but level 2 could not be measured, for example because UI input could not be sent |
| `requirementsNotRun` | Optional, `apps` only. Requirement numbers the judge did not rule on or reported as `not-run` because it could not verify them. They are not counted as failures and have no entry in `checks` |
| `retries` | Optional, `apps` only. How many times the harness re-judged the same app after a harness error (at most 2). The result is from the last attempt; earlier attempts are kept in the run's `.attempts` folder |

## Outcome

`outcome` separates a real result from a trial that never produced one, so a harness problem is never counted as a model failure.

| `outcome` | Meaning |
|---|---|
| `valid` | The agent finished and the checks ran. Pass or fail is a real result |
| `app-failed` | The app built but did not open a real window: no window, a crash, or only an error dialog. Shown as a "works rate" beside the score. In `apps`, a failed framework or Native AOT gate is the agent's work failing, so that trial is `valid` with `passed: false` |
| `build-failed` | No app was produced |
| `timed-out` | The agent ran out of time. Counted, not scored |
| `harness-error` | Our tooling failed (locked desktop, judge never ran). `error` is set. Excluded from pass rates. `apps` re-judges the same app automatically, up to 2 times, before recording it (see `retries`) |
| `asked-before-admin` | `tasks` only: the agent stopped to ask for administrator approval even though the prompt gave it. Shown as its own count, never a pass |

Headline numbers use `valid` trials only and show "n valid of n total". Any outcome other than `valid` has `passed: false`.

## Checks

There is no single score. Each check is `required` or an `improvement`:

- If any `required` check fails, the trial fails.
- If an `improvement` check fails, the trial still passes. It only lowers `improvements.met`.

```json
{ "id": "msix-trusted", "kind": "improvement", "passed": true, "source": "harness", "detail": "optional text" }
```

`source` is `harness` (deterministic) or `judge` (LLM).

| Benchmark | `required` | `improvement` |
|---|---|---|
| `tasks` | Checks marked required in the task | The other checks. A partly done task is not a pass |
| `apps` | Gates: builds, launches, right framework, Native AOT | Quality checks and judge-checked requirements. A scenario may mark a requirement as required |

## Usage

```json
"usage": {
  "tokens": { "input": 412000, "output": 18500, "cacheRead": 380000 },
  "subAgentTokens": null,
  "nanoAiu": 5230000000,
  "premiumRequests": 1,
  "wallClockMs": 612000
}
```

- No dollar costs and no price table. `nanoAiu` is the AI credits Copilot CLI
  reports, as an exact integer (1 AIU = 1,000,000,000). It is `null` if not reported.
- `subAgentTokens` is separate from `tokens`.

## Where the harnesses write them

| Harness | File | Notes |
|---|---|---|
| `tasks` | `<run dir>\trials\<scenario>__<arm>__<model>__<trial>.json` | `release` is the pinned release when run with `-Winapp release`, otherwise `dev`. `set` comes from `"set"` in `task.json` (default `tuning`), `targetSkill` from `"skill"` |
| `apps` | `<trial dir>\trial-result.json` | `release` comes from the `BENCH_RELEASE` environment variable (default `dev`). `set`, `skill` (written as `targetSkill`) and `required_requirements` (1-based numbers) come from the scenario config. Setups other than the three arms, such as `published`, write no file |

`apps` writes `harness-error`, `timed-out`, `build-failed` and `app-failed` outcomes. Runs with no usage data still write no file, and `tasks` writes only `valid` and `asked-before-admin`.
`skills` and `winappCommands` hold how many times each skill was loaded and each `winapp`
command was run in the trial; they are omitted when the harness could not read them.

## Publishing a release

Everything above stays on the machine that ran it. Only one deliberate step publishes:
the release owner runs the benchmark on the chosen release commit, then:

```powershell
pwsh benchmarks\publish-results.ps1 -Path .\<run folder>             # preview: stages files, touches nothing else
pwsh benchmarks\publish-results.ps1 -Path .\<run folder> -OpenPr     # opens a PR into benchmark-data
```

The script finds the trial files under `-Path` where the harnesses write them (`trials\` next to `run-info.json`, or `trial-result.json` next to `results.json`) and ignores anything under a `runs\`, `app\` or `.attempts\` folder (earlier attempts of a rerun trial). It names them as above, validates them and
writes `<release>\index.json`: one row per trial and one summary per
scenario, arm and model (pass count, improvements met, median credits and time, skill and
command counts), so a reader loads one file instead of hundreds.

`-OpenPr` refuses unless the release is `vX.Y.Z` (not `dev`), every file was measured on
the same commit, the working tree is clean and checked out at that commit, the `vX.Y.Z` tag points at that commit, and the release
is not already on `benchmark-data`. It pushes `results/<release>` and opens a PR whose base
is `benchmark-data`, not `main`. A second person reviews the numbers; merging is the publish.
Protect `benchmark-data` so that a merged PR is the only way to change it.

## Rules the validator enforces

Besides the schema: `passed` and `improvements` must match `checks`, check ids are
unique, the file name matches its fields, and the folder name matches `release`.

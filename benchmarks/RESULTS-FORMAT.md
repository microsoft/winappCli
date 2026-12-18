# Benchmark results format

Each benchmark trial (one agent attempt: one scenario, model and setup) writes one small JSON file. Runs started with `benchmarks\run.ps1` write **schema 2** ([`trial.v2.schema.json`](trial.v2.schema.json)): every trial belongs to a written plan and records the versions and box it ran on. Earlier runs (runs 2 and 3) wrote **schema 1** ([`results.schema.json`](results.schema.json)), described further down; it stays readable but can't be published.

Validate files of either schema with:

```powershell
pwsh benchmarks\validate-results.ps1 -Path <folder>
```

## A run (schema 2)

`run.ps1` writes `plan.json` before the first trial: every planned trial, which box (shard) runs it, and in what order. A release folder, as `collect.ps1` writes it and `benchmark-data` stores it, looks like this:

```text
releases\v0.8.0\
  plan.json            every planned trial; planHash identifies the plan
  manifest.json        complete or incomplete, with the counts below, per box
                       and timing: when the run started and finished, and per box the minutes spent in setup, preflight, trials and paused, and minutes per trial
  index.json           one row per trial
  interventions.log    every pause, resume, restart and manual step, with time and reason
  trials\app-builds\calc__cli-plus-skills__claude-sonnet-5.5__2.json
  trials\app-builds\calc__cli-plus-skills__claude-sonnet-5.5__2__copy2.json     noise copy
  trials\skill-scenarios\sign-with-pfx__barebones__gpt-6.1-sol__1.json
         <track>\<scenario>__<setup>__<model>__<trial>[__copy<n>].json
```

A run is **complete** only when all of these hold; otherwise it is kept for debugging and never published:

- No planned trial is missing.
- At most 2% of planned trials ended in a harness error after retries.
- Every cell (one scenario, setup and model) has at least 2 measured trials. A failed build or crashed app counts: it is the agent's result. A harness error doesn't.
- Every trial has the same version fingerprint and comes from the same plan.
- Release runs: every trial ran in release mode, for this release, on a box that matches `runner-profile.json`.

The rules are in one file, [`runner\integrity.mjs`](runner/integrity.mjs), which `run.ps1`, `collect.ps1`, `publish-results.ps1` and the dashboard build all use.

### Fields added in schema 2

Schema 2 keeps the schema 1 fields below, except that `arm` is now `setup` and `benchmark` is now `track`.

| Field | Meaning |
|---|---|
| `methodVersion` | Method version from `dashboard\method-changes.json`. Results with different versions are compared only where that file says they are comparable |
| `mode` | `release` (the published CLI and the tag's plugins, an unchanged benchmark checkout shared by every box, the full plan, every check passed before the run) or `dev` |
| `runId`, `planHash`, `planRow` | The run, its plan, and the plan row this trial fills |
| `track` | `app-builds`, `skill-scenarios` or `skill-loading` |
| `scenarioVersion` | SHA-256 of the scenario's prompt, fixtures and checks |
| `setup` | `barebones`, `cli-only` or `cli-plus-skills` |
| `modelReported` | Model id Copilot CLI reported, or `null` when it reported none |
| `copy`, `noise` | `1` for a measured trial. `2` or more for an A/A noise copy of the same trial: `same-box` or `cross-box`. Copies never count toward a cell |
| `attempt`, `retryReasons` | `1` plus the number of retries, and why each earlier attempt was retried |
| `checks[].category` | `works`, `user-facing`, `technique` or `outcome-when-asked` (from `runner\check-categories.json`). Headlines use only `works`, `user-facing`, and `outcome-when-asked` (a technique the scenario's prompt asks for). `technique` checks are shown only as Modern WinUI practices. The asked-for gates `g4` to `g7` are `required`: a failed one fails the trial, and they are not in User-facing quality |
| `judge.promptHash` | SHA-256 of the judge prompt |
| `usage.judgeNanoAiu` | Credits the judge used, kept apart from the agent's |
| `fingerprint` | Every pinned version (the tested winapp commit and version, plugin commits, the harness commit that measured them, skill names and descriptions, Copilot CLI, harness, Windows, .NET SDK, MSBuild, and the box's managed policy limits: idle-lock minutes and whether update pausing is blocked) and a hash over them |
| `machine` | The box: id (`box-1`), shard, CPU model, cores, memory, Windows build, region, VM size, image and version, setup script hash, and whether it matched `runner-profile.json`. No host or account names |
| `machine.dotnetRuntimes`, `machine.dotnetCoreRuntimes` | The .NET desktop runtimes (`Microsoft.WindowsDesktop.App`) and base runtimes (`Microsoft.NETCore.App`) in the benchmark's own .NET install. `runner-profile.json` pins each version in `pins.dotnetRuntimes`, and a version counts only when both are there |
| `environment` | Optional, `tasks` only. `sandboxOsBuild` and `sandboxOsVersion`: the Windows build of the Windows Sandbox guest the task ran in, which `runner-profile.json` pins as `pins.sandboxWindowsBuild` |
| `app` | Optional, `apps` only. How the agent built the app: `targetFramework` (for example `net8.0-windows10.0.19041.0`), `selfContained` and `packaged`; each is `null` when the harness could not tell |

## Schema 1 (runs 2 and 3)

Development trials use `"release": "dev"` and stay local. Release folders held flat files:

```text
v0.7.1\winforms-msix__cli-only__sonnet-5.5__1.json
       <scenario>__<arm>__<model>__<trial>.json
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
| `environment` | `tasks` only: `sandboxOsBuild` (the Sandbox guest's Windows build, such as `26100.9974`) and `sandboxOsVersion` (such as `24H2`), each `null` when it couldn't be read. A release run stops before any agent starts when the build differs from `runner-profile.json`'s `pins.sandboxWindowsBuild`; a dev run warns |
| `scoringVersion` | Optional. Which scoring rules produced the result (current: 5). Results with different versions are not directly comparable. v5: the `apps` scorecard's Score counts the agent's own failures as 0 (see [Outcome](#outcome)); a trial's own score is unchanged. v4: the `apps` judge reports a requirement it could not verify as `not-run` instead of `fail`, so it no longer counts as a failure, and the `apps` scoring build runs the same WinUI analyzer version on every app, so the no-build-warnings check (Q4) is comparable across setups |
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
| `timed-out` | The agent ran out of time. Counted in the total, not in pass rates |
| `harness-error` | Our tooling failed (locked desktop, judge never ran). `error` is set. Excluded from pass rates. `apps` re-judges the same app automatically, up to 2 times, before recording it (see `retries`) |
| `asked-before-admin` | `tasks` only: the agent stopped to ask for administrator approval even though the prompt gave it. Shown as its own count, never a pass |

Headline numbers use `valid` trials only and show "n valid of n total". Any outcome other than `valid` has `passed: false`.

The `apps` scorecard's Score is the exception: it counts `build-failed`, `app-failed` and `timed-out` trials as 0, so a setup can't score higher by failing more often. It leaves out `harness-error` trials and trials with a required check marked `notMeasured`, and shows how many were not measured. Beside it, "Score when it builds and runs" averages `valid` trials only.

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
| `agents` (`skill-loading` track) | `<attempt dir>\trial-result.json`, written by `runner\lib\TrackRunners.psm1` from the agents `runs.jsonl` record | One check, `routing`: did a primary capability load with nothing forbidden. `passed` is that result only; the answer is not scored. `set` is `held-out` for the agents heldout prompts, otherwise `tuning`. A routing `n/a` is `valid` but not passed, with the check marked `notMeasured`; a timeout is `timed-out`; any other agents status is `harness-error`. No `targetSkill`, so no per-skill rate is computed |

`apps` writes `harness-error`, `timed-out`, `build-failed` and `app-failed` outcomes. Runs with no usage data still write no file, and `tasks` writes `valid`, `timed-out` (the agent hit its time limit; never a pass) and `asked-before-admin`.
`skills` and `winappCommands` hold how many times each skill was loaded and each `winapp`
command was run in the trial; they are omitted when the harness could not read them.

## Publishing a release

Trial files stay on the boxes until one deliberate step publishes a complete release run. After every box has finished its shard (see [RUNBOOK.md](RUNBOOK.md)):

```powershell
pwsh benchmarks\collect.ps1 -Release v0.8.0            # combine the shard zips and check the whole run
pwsh benchmarks\collect.ps1 -Release v0.8.0 -OpenPr    # also open the data pull request
```

`collect.ps1` refuses a run with a box's zip missing or boxes that ran different plans. `publish-results.ps1` (which `collect.ps1` calls) recomputes completeness from the trial files rather than trusting `manifest.json`, and refuses a dev run, an incomplete run, a manifest that disagrees with its files, files that fail the schema, and a method version that isn't in `method-changes.json`. With `-OpenPr` it also requires a clean checkout and the release tag pointing at the tested commit, then pushes `results/<release>` and opens a pull request into `benchmark-data` (never `main`). A second person who didn't run the benchmark reviews it; merging is the publish. A published release is never edited: a correction is a new folder such as `v0.8.0-r2`. The dashboard build refuses any `vX.Y.Z` folder that fails the same checks.
## Rules the validator enforces

Besides the schema: `passed` and `improvements` must match `checks`, check ids are unique, and the file name matches its fields. Schema 1 files sit in a folder named after `release`; schema 2 files sit in a folder named after `track`, `noise` is set exactly on copies, and `attempt` is one more than the number of `retryReasons`.

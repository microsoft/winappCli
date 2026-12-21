# Benchmark results dashboard

A static site that shows the `apps` and `tasks` benchmark results. Every page opens with **Measurement health**: per track, what ran, what failed for reasons that aren't the agent's, and whether the run tested the release it is shown as. Then six tabs: **Overview** (a labeled bottom line, one tile per headline measure with a row per model, and the biggest win and biggest loss), **By app** (each app with a row per model, largest change first, with caveats under the app), **Skills** (what changed per quality-check topic, then which skills loaded and each skill's label), **Trends**, **Cost** (credits and tokens per model and setup) and **Details** (outcomes, tasks, winapp commands and how we measured). Models are never added together into one number: every percentage on the page belongs to one model. It reads the per-run JSON files described in [RESULTS-FORMAT.md](../RESULTS-FORMAT.md) and needs only Node 20 or later. There are no packages to install.

## Build and preview

```powershell
node benchmarks\dashboard\build.mjs --data C:\path\to\trial-files --label "Run 2 (Nov 5-9)" --out $env:TEMP\winapp-dash
start $env:TEMP\winapp-dash\index.html
```

The build prints what it found:

```text
Run 2 (Nov 5-9): 495 trials (apps 243, tasks 252)
Wrote C:\Users\you\AppData\Local\Temp\winapp-dash\index.html
```

`index.html` opens straight from disk. To serve it over HTTP instead, run `npx serve $env:TEMP\winapp-dash`.

The page remembers the run and tab in the address, so `index.html#tab=details` opens the Details tab for the most recent run.

## What `--data` points at

`--data` takes a folder that contains release folders, found up to three levels down. Two kinds of folder count:

- **Runs started with `benchmarks\run.ps1` (schema 2):** any folder with `plan.json` and a `trials\` folder, whatever its name. That is a collected release (`releases\v0.9.0\`, as `collect.ps1` writes it) or one box's shard of a run (`runs\<run id>\shard-1\`). The release comes from `plan.json`.
- **Earlier runs (schema 1):** a folder named `dev` or `vX.Y.Z` that holds the per-run JSON files.

The benchmark (`apps` or `tasks`) comes from each file, so all of these layouts work:

```text
releases\                    runs\                          trial-files\        (schema 1)
  v0.9.0\plan.json             dev-20261209\shard-1\plan.json  apps\dev\*.json
  v0.9.0\manifest.json         dev-20261209\shard-1\trials\…   tasks\dev\*.json
  v0.9.0\trials\app-builds\…   dev-20261209\shard-2\…
```

A/A noise copies (`__copy2` files) never count toward a result. Files for the same release from different folders are combined. Pass `--data` more than once to combine several roots:

```powershell
node benchmarks\dashboard\build.mjs --data D:\runs\apps-results --data D:\runs\tasks-results --out .\artifacts\dash
```

## Several development runs: `--label`

Every development run has the release value `dev`, so without labels all of them merge into one "dev" entry in the Run menu. Put `--label <text>` after a `--data` folder to name the run it holds. Folders with the same label merge into one entry, so one run's `apps` and `tasks` results can come from different folders, and different commits:

```powershell
node benchmarks\dashboard\build.mjs `
  --data <run2>\trial-files --label "Run 2 (Nov 5-9)" `
  --data <run3>\apps --label "Run 3 (Nov 10-12)" `
  --data <run3>\tasks --label "Run 3 (Nov 10-12)" `
  --out $env:TEMP\winapp-dash
```

- `--label` applies to the `--data` just before it. A `--data` without a label is listed under its release folder name, as before.
- The Run menu lists the most recent run first (by the latest run start time) and opens on it.
- Under Details, "How we measured" lists each benchmark's commits, winapp versions and dates for the selected run, so a run that mixes commits shows them.

If a release folder has an `index.json` (written by `publish-results.ps1`), the build checks that its trial count matches the files it read. The numbers always come from the trial files, because `index.json` does not include the individual checks.

The build skips a file and lists it under "Data notes" in Details when the file is not valid JSON, is missing a required field, or repeats a run that was already read. Fields the dashboard doesn't know are ignored, so newer files still build.

Use `--raw-data-url` to change where the "raw data" link points (default: the `benchmark-data` branch on GitHub).

## Output

| File | Contents |
|---|---|
| `index.html`, `app.js`, `styles.css` | The page. Plain HTML, CSS and JavaScript, with charts drawn as inline SVG |
| `data.json` | Every number the page shows, per release |
| `data.js` | The same data, loaded by `index.html` so it works from disk, where browsers block `fetch()` |

## Measurement health

`lib\health.mjs` builds one line per track (app builds, skill scenarios, skill loading) for the selected run:

- valid of total trials, agent failures (they count against the setup), and harness errors with their share against the 2% limit (spec §3.1). Harness errors are left out of results.
- planned and missing trials, from `plan.json`. Without a plan it says missing trials can't be counted.
- A/A noise copies, and how many of them weren't valid. Copies never count toward a result, but they are always counted here.
- Freshness: for a release, whether every trial ran that release's winapp version (`fingerprint.winappVersion`, or `winappVersion` in schema 1). A development run is not compared with a release; it shows what it tested and how old its last trial is.
- One verdict: **Reliable** (a complete release run within the harness-error limit that tested this release), **Use with care** (a development run, no plan, or no recorded version), or **Not reliable** (harness errors over the limit, missing trials, or the wrong winapp version), with its reasons.

## Labels

All of this is in `lib\claims.mjs`, from spec §4.

- **Unit.** A cell is one app on one model; its change is `cli-plus-skills` minus `barebones` (for credits, the log of the ratio). Each app counts once: its change is the mean of its models' changes.
- **Test.** p is a two-sided sign-flip test over apps, computed exactly for up to 20 apps (every flip enumerated), so it uses the size of each change, not only how many apps won or lost. Won, tied and lost apps are shown beside it; a change under half a point is a tie.
- **Corrections.** Holm's method across the headline measures (built and launched, requirements met, user-facing quality), and Benjamini-Hochberg across skills.
- **Ranges.** 95% and 90% ranges from 5,000 bootstrap resamples of apps, with a fixed seed.
- **Labels.** Clearly better or worse (corrected p < 0.01, a 95% range that excludes no change, a change of at least the noise floor), Likely better or worse (corrected p < 0.05 and at least the noise floor), No meaningful difference (the 90% range inside the noise floor), and Not enough evidence yet. Every label but the last needs at least 12 apps, or 10 scenarios for a skill. The noise floor is 3 points until an A/A run measures one.
- **Sentence.** Each label comes with one generated sentence: how many apps, won, tied, lost and p, and what is missing for a stronger label, such as "only 9 apps compared; a label needs at least 12". It never carries a number pooled across models.
- **Development runs** get the same labels, marked "provisional". A release is always a complete run, because the build refuses any other.
- **Cost is not labeled yet.** The spec gives no noise floor for credits, so credits per attempt and credits per working app are shown per model as ratios with their 95% range, signed and styled like any change, under "Not labeled yet: no noise floor for cost until the A/A run". They stay out of the Holm family until they get labels.
- **Modern WinUI practices** and **Packaged app** are practices our tools teach that most app prompts don't ask for, so they are shown per model but never labeled or put in the bottom line.

## How the numbers are calculated

All of this is in `lib\aggregate.mjs`.

- **Setups.** `barebones` is shown as "No tools", `cli-only` as "CLI + template" (its agents start from `winapp new`, so it is not the CLI by itself), and `cli-plus-skills` as "CLI + skills", the spec's names, with the id underneath. Every "change" is `cli-plus-skills` minus `barebones`. The Skills tab shows only `cli-plus-skills`, because the other setups have no skills installed.
- **Overview.** The bottom line lists each headline measure with its label and sentence. Each tile shows the label row (label, won, tied and lost apps, and p) and then one row per model: the mean over apps without and with our tools, the change, and its 95% range (from 2 apps). Biggest win and biggest loss show the one app and model that changed most either way on a headline rate; when nothing got worse, the loss card says so.
- **Built and launched** (`apps`). Valid runs where both the `builds` and `launches` checks passed. Runs our harness failed aren't counted.

- **Valid runs only.** Pass rates and averages count `valid` runs. Every table says "n valid of n total", and Outcomes under Details lists every other run.
- **Debugging configurations.** The `tasks` configurations `winapp-skills`, `winui-skills` and `full-suite` are shown after the three setups and labeled as debugging.
- **Outcomes.** Only `valid` counts as valid. `harness-error` and every other outcome count in the total and are listed under Details.
- **Launch level** (`apps`). Counted per setup and model under Details. A file without `launchLevel` is shown as "not measured".
- **apps metrics.** Pass rate: every `required` check passed. Requirements: judge checks named `requirement-N`. Every other `improvement` check counts by its category in [`runner\check-categories.json`](../runner/check-categories.json) (`checkCategory` in `lib\aggregate.mjs`): the one the trial recorded, or the same lookup the runner uses for older trials. Whether a technique was asked for always follows the current `whenAsked` list, so a correction there also applies to trials recorded before it. User-facing quality, the headline: `user-facing` checks (`q0`, `q1`, `q4`, `q5`, `p6`, `v9`), plus `outcome-when-asked` improvement checks in the apps whose prompt asks for them, such as the custom title bar (`v1`) and backdrop (`v2`) in `photo-organizer`. The asked-for gates `g4` to `g7` are `required` checks: a failed one fails the trial and the app isn't working, but they are not in User-facing quality. Modern WinUI practices: `technique` checks (`v1`, `v2`, `v3`, `v5`, `q3`, `p2` and `p3`, where the prompt didn't ask for them), practices our tools teach that the user didn't ask for. Overview, By app, Trends and Skills all use these definitions. Packaged app: the packaging checks `p2` and `p3` in every app (`PACKAGING` in `lib\aggregate.mjs`). The build-warnings check `q4` counts C# warnings only (`checkPassed` in `lib\aggregate.mjs`): a failed `q4` whose detail, such as `WUI: 9` or `CS: 1, WUI: 9`, reports no `CS` warnings counts as passed, because the WinUI analyzer comes with the `winapp new` template and is in few projects without it. If the detail cannot be read, the recorded result stands. "All quality and practice checks" appears only in the Overview details. The per-model change in the details is the mean of paired per-app changes, with a 95% bootstrap interval over apps (5000 resamples, fixed seed). Design score: the judge's 0-10 score, shown as detail. Credits: `usage.nanoAiu / 1e9`. Minutes: `usage.wallClockMs`.
- **Confidence intervals.** Pass rates show a 95% Wilson interval.
- **Sanity checks.** A scenario or task that the `barebones` arm passes in 90% or more of valid runs is a sanity check (#1253). For tasks (under Details) these are left out of the headline pass rate, and the table shows both numbers. Apps scenarios are flagged but not removed, because in the first runs (November 2026) every apps scenario met the rule, and removing them would have left no headline.
- **By app.** One group per app, one row per model, ordered by the largest change in either direction, so a loss sorts as high as a win. Losses are red with ▼ and wins green with ▲. Flags and excluded runs are written under the app. Where a model's value with no tools is already 90% or more, the last column shows how much of the room left the skills closed. "Previously measured, not rerun" lists the apps and models an earlier run of the same kind (development or release) measured that this one didn't, with the run and date.
- **Flags.** A model is flagged on a scenario when its pass rate differs from the other models' by 50 points or more, or when it uses more than 1.5x the credits it used on the other arms of that scenario. A scenario no setup passes is flagged as a possible checker bug.
- **Cost.** For each benchmark, one row per model, one column per setup. Each cell is the mean credits per app (`apps`) or per run (`tasks`) over valid runs, with mean input and output tokens (`usage.tokens.input`, `usage.tokens.output`) under it and cache-read tokens in its tooltip. The last column is the cost ratio, `cli-plus-skills` credits divided by `barebones` credits (`costRatio` in `lib\aggregate.mjs`). A second table shows **credits per working app**: credits spent on every run except harness errors (crashed apps count) divided by the number of working apps, where a working app built, launched and passed every `requirement-*` check (a `tasks` run works when it fully passed); it shows "none worked" when there were none (`workingCost`). A **Bottom line** block at the top is made only of template sentences built from the data (`costBottomLine`): for each model, how much more or less the skills cost per attempt for a typical app (the geometric mean over app × model cells of skills credits ÷ `barebones` credits, `typicalCostRatio`, so the most expensive apps don't dominate it), next to the change in total spend, and per working app. The per-working-app clause is labeled "significant" only when its 95% bootstrap interval over app × model cells (5000 resamples, fixed seed; `workingCostInterval`) excludes no difference, and "not yet significant" otherwise. A fixed caveat says about 26 trials per model and setup make differences under about 10% noise. A sentence is skipped when its data is missing. No dollar prices are used: credits already reflect each model's price, and tokens don't, so tokens shouldn't be compared across models.
- **Skills.** Counted in all runs, whatever the outcome. Runs whose file has no `skills` field are reported as "not recorded" rather than "0".
- **Target runs that loaded it.** Most scenarios name the one skill they target: `targetSkill` in the trial file, or else the scenario's entry in `target-skills.json` in this folder, for runs recorded before trial files carried it. For each skill, the Skills tab counts the `cli-plus-skills` runs of its target scenarios (harness errors left out) and how many loaded it: "loaded in N of M target runs". A `tasks` file without `skills` counts as none loaded, because that harness always records them. When a skill loads in fewer than half of those runs, its Claim column shows **Skill didn't load**: its results measure the agent without the skill, so it gets no value claim. Add a scenario to `target-skills.json` only when it has no `skill` field of its own. A skill with fewer than 10 scenarios across all setups (`MIN_SCENARIOS_FOR_CLAIM`) shows **Not measured yet** and how many it has, instead of a claim.
- **What changed with skills.** For each quality-check topic (for example Packaging = checks `p2` and `p3`), marked as a Modern WinUI practice when every check counted for it in the shown setups is a `technique` check in its app, and each model, the pass rate in valid `apps` runs for `barebones` and `cli-plus-skills`, and the change. The topic list and related skills are `QUALITY_TOPICS` in `lib\aggregate.mjs`. This compares setups, not skills: a skill loading in a run is not evidence it helped.
- **Skill claims.** A skill with 10 scenarios that loaded in at least half its target runs gets a label (see [Labels](#labels)) from the pass rate of its scenarios, with its won, tied and lost scenarios and p.
- **Skill loading** (track `skill-loading`, the agents runner with both plugins installed). The Skills tab shows the routing pass rate per model, overall and per cohort (dev and held-out, from the trial's `set`), with a 95% Wilson range. Each trial has one `routing` check whose detail starts with the runner's status. Pass, partial and fail are scored (partial is scored, not passed); timeouts, harness errors and n/a runs are left out and counted. The track runs only the original wording of each held-out prompt (any paraphrase found is left out), so the held-out cohort doesn't weigh three times as much. Each skill shows "Not measured yet": routing is scored per capability, some capabilities are covered by several skills, prompt counts per skill are uneven, and `winapp-performance` has no prompt that should load it. The trial fields are read in one function, `routingOf` in `lib\aggregate.mjs`.

## Trends and method changes

The Trends tab plots one point per run, ordered by date. Development runs and releases are separate views; the release view uses releases only (#1182). With one run it says "One run so far; trends appear after the next run."

- **Gap chart.** `cli-plus-skills` minus `barebones` for user-facing quality and requirements met, with the number of valid runs per setup under each point. A model selector shows one model at a time.
- **Setups chart.** Each setup's own value for the chosen metric.
- **Method changes.** `method-changes.json` in this folder lists changes to how we measure. Each entry has `date` (YYYY-MM-DD), `id`, `title`, `affects` (`apps`, `tasks`), `comparable` and `detail`. `comparable` is `true`, `false`, or per setup, such as `{ "barebones": true, "cli-plus-skills": false }`. An optional `trendExcludeChecks` lists check ids, such as `["q1", "l2"]`, that the Trends tab leaves out of user-facing quality for every run in the series once the change falls between two of its runs, so runs are compared on the checks they all measured; the tab says which checks it left out, and other tabs still include them. An entry with `scoringVersion` applies where runs first reach that scoring version; otherwise it applies between two runs when its date is after the first run ended and no later than the day the second run started. A data folder may hold its own `method-changes.json`; entries with the same `id` replace the ones here. A change in `scoringVersion` with no entry still counts as not comparable.
- **Breaks.** Where a change is not comparable, a dashed "method changed" line sits between the two runs (hover for the change), and the line is not drawn across it. The gap breaks if either `barebones` or `cli-plus-skills` is not comparable.
- **Control.** `barebones` should not move between comparable runs. If, for the selected model, its user-facing quality, requirements or pass rate move more than 5 points, the tab says "No tools moved on <model>: something other than the skills changed (model, machine or harness)".
- **Per app.** `barebones` user-facing quality per app and run, for the selected model. An app is flagged "Getting easier" when that rises more than 12 points across comparable runs (`APP_SHIFT` in `lib\trends.mjs`). The threshold is above the 5 to 11 points single apps swung between run 2 and run 3 with 7 to 9 trials per app.
- **Run info.** Per run: dates, commits, plugins commit (`pluginsCommit` in the trial files, when present), winapp versions, models and scoring versions.

## Tests

```powershell
cd benchmarks\dashboard
npm test
```

The tests use the small synthetic files in `test\fixtures\data`. Real results are not committed to this repository. To also check the run 2 numbers against the reference values in the tests, set `WINAPP_DASH_RUN2` to the run 2 `trial-files` folder before `npm test`.

## Publishing to GitHub Pages

### Set up once (repository admin)

1. Copy `data-branch\.github\workflows\deploy-dashboard.yml` from this folder to `.github\workflows\deploy-dashboard.yml` on the `benchmark-data` branch.
2. In the repository's **Settings** > **Pages**, set **Source** to **GitHub Actions**.

Until both are done, merging into `benchmark-data` publishes nothing.

### Publish

Merging a results pull request into the `benchmark-data` branch publishes the site. The branch's trigger file, `.github\workflows\deploy-dashboard.yml` (its source is `data-branch\` in this folder), starts the `Benchmark dashboard` workflow on `main`. That workflow builds the site with `build.mjs` from `main`'s code and `benchmark-data`'s results, and deploys it. If the build refuses a release folder or fails, nothing is deployed and the live site keeps the last good build. To rebuild after a dashboard change on `main`, run the workflow by hand:

```powershell
gh workflow run benchmark-dashboard.yml --repo microsoft/winappCli --ref main
```

## Not done yet

- Tuning and held-out pass rates side by side (#1182). Every run so far is in the tuning set.
- The `agents` and `ui` benchmarks (#1251 comments). They use other setups and formats.

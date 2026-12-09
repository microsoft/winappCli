# App benchmark (local)

Measures how well GitHub Copilot **builds complete Windows apps** with and without this repo's
plugins. Each trial gives an agent a realistic request ("build a markdown editor with tabs…"),
lets it work in a clean environment, then the harness builds, launches, inspects and scores the
app it produced.

It complements [`benchmarks/agents`](../agents/README.md):

| | `benchmarks/agents` | `benchmarks/apps` (this) |
|---|---|---|
| Question | Which skills load for a request, and does the answer solve it? | Does the agent ship a working, well-built app? |
| Session | Short, 1 request | Full build (5–60 min), then a judge session |
| Scored on | Expected capabilities, rubric | Gates, scenario requirements, quality checks, design |
| Cost | Cents per session | ~20–450 AI credits per trial (model dependent) |
| Runtime | PowerShell, sequential | Node (TypeScript), parallel, with a terminal dashboard |

## Setups

| Setup | `winapp` CLI | Plugins | Use |
|---|---|---|---|
| `barebones` | hidden from PATH (`env.hide_tools`) | none | Baseline: no CLI, no skills, no agent |
| `cli-only` | on PATH | none | What the CLI alone gives the agent |
| `cli-plus-skills` | on PATH | `plugins/winapp` + `plugins/winui/agent-plugin` from `microsoft/winappCli` at a **ref you pick**: `main` (default), a branch, tag, SHA, or `pull/N/head` | `cli-plus-skills@main` for the current state; `cli-plus-skills@my-branch` for your change. Each ref is its own setup in the results |
| `published` | on PATH | both plugins exactly as the published catalog (`microsoft/win-dev-skills`) pins them | What users get today |

Compare `barebones` with `cli-only` to see what the CLI adds, and `cli-only` with `cli-plus-skills` to
see what the skills add on top. A typical branch comparison is `barebones`, `cli-only`, `published`,
`cli-plus-skills@main` and `cli-plus-skills@<your branch>`. Push the branch first; the harness
clones it, and pins every ref to one commit for the whole run. In the dashboard, the setup list is
`barebones`, `cli-only`, `published`, `cli-plus-skills main`, and the repo's open pull requests; select
any to compare. For another branch, a tag or a SHA, use headless runs
(`--agent cli-plus-skills@my-branch`).

Only `barebones` hides `winapp`. Every other setup adds one line to the prompt so the agent knows the
CLI is there: "The winapp CLI (`winapp`) is installed and on PATH. It creates, builds, runs,
packages, signs and UI-tests Windows apps; run `winapp --help` to see its commands." (`prompt_addendum`
in the setup's `config.json`). With it, `cli-only` and `cli-plus-skills` differ only by the skills.
The harness itself always uses `winapp` to launch and check the app, for every setup.

All setups load plugins the way a marketplace install does (SDK `pluginDirectories`, default
agent). Before the prompt is sent, each trial checks that every plugin skill is loaded from the
expected folder; if not, it fails without spending credits.

## Before you run it

- **Machine:** Windows 10 1903+ with Developer Mode and long paths enabled (`LongPathsEnabled=1`), Node.js 20+, .NET SDK 10+, the WinApp CLI,
  and GitHub Copilot CLI signed in (`copilot login`). Use a **dedicated machine or VM**: trials
  launch apps, take focus for UI automation, and run for hours.
- **An unlocked desktop.** The UI checks send keyboard input, which Windows blocks while the
  session is locked. Turn off the lock screen timeout for the run. Before the UI checks, a trial
  waits up to 10 minutes for the desktop to unlock; if it stays locked, the trial is a harness
  error (`Desktop locked: UI could not be driven`). After 3 such trials in a row the run stops;
  unlock the session and continue with `--resume-run runN`.
- **Cost:** a trial is one build session plus one judge session. Rough averages from a
  270-trial run: Sonnet 5.5 ~70–100 credits, GPT-6.1 Sol ~100–160, Opus 5.5 ~375–420 per trial;
  5–25 minutes each.
- **Results live outside the repo** in `%LOCALAPPDATA%\winapp-benchmarks\apps\results\runN\`
  (override with `BENCH_RESULTS_DIR`). Inside the checkout, trials would inherit this repo's
  `AGENTS.md`, `nuget.config` and `global.json`.

```powershell
cd benchmarks\apps
npm ci
npm run doctor        # prerequisites, PATH health, stray project files
npm start             # terminal dashboard (setup wizard)
```

In the dashboard's scenario, setup and model lists: Space/Enter toggles, `A` selects all,
`D`/Tab/→ (or the **Continue →** row at the top) moves on, and ← goes back.

## Headless runs

```powershell
# One trial
npm run bench -- --scenario calc --agent cli-plus-skills
# Compare your branch with main, the published plugins and no plugins (3 iterations)
npm run bench -- --scenario calc,counter-winui,text-editor --agent "barebones,cli-only,published,cli-plus-skills@main,cli-plus-skills@my-branch" --iterations 3 --concurrency 3

# A pull request (also works for forks)
npm run bench -- --scenario calc --agent "cli-plus-skills@main,cli-plus-skills@pull/1234/head"

# Preview without running
npm run bench -- --scenario all --agent all --dry-run

# Summary with confidence intervals and paired comparisons
npm run scorecard -- run3 --markdown scorecard.md
```

| Flag | Default | Notes |
|---|---|---|
| `--scenario a,b` / `all` | | Scenario names (frontmatter `name`) |
| `--agent a,b` / `all` | | Setup folders under `agents/`. `name@ref` picks a ref for a `from_repo` setup; repeat the name to compare refs |
| `--model m` | `claude-sonnet-5.5` | Build model (one per run; run separate sweeps per model, or use `--run-meta`) |
| `--iterations n` | 1 | |
| `--concurrency n` | 1 | 3–4 is fine on a 16-core machine |
| `--max-build-minutes n` | 60 | Per build session |
| `--upstream-ref r1,r2` | `default_ref` | Same as `cli-plus-skills@r1,cli-plus-skills@r2` for every `from_repo` setup without an explicit ref (catalog setups keep their default) |
| `--judge-model m` | `judge.model` in `common/config.json` | Fixed grader for every trial |
| `--skip-validation` | off | Build + launch only, no judge |
| `--run-meta file.json` | | Explicit task list (mix models, setups, refs) |
| `--resume-run runN` | | Run queued, interrupted and harness-error trials of a run |
| `--revalidate-run runN --revalidate-trial <folder>` | | Rebuild, relaunch and re-judge an existing app; no new build session |
| `--dry-run` | | Print the task list |

Rescore a trial offline after a scoring change: `npx tsx src/rescore.ts --run runN --trial <folder>`.

Share a run without its app sources and build output (which can reach gigabytes):
`pwsh ..\export-results.ps1 -Path <results\runN> -Out runN.zip` zips only the result files and
`live-output.txt`. Add `-IncludeLogs` for the `session-logs-dir` folders (agent and judge events).

## How a trial works

1. **Environment.** The trial gets:
   - a fresh `DOTNET_CLI_HOME` (no preinstalled templates, and
     `DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false`);
   - `DOTNET_ROOT` matching the `dotnet` on PATH;
   - an isolated Copilot config (your `config.json` only);
   - `env.hide_tools` applied, which is how `barebones` loses `winapp`.
2. **Build session.** The agent works in `results\runN\<trial>\app`. Events stream to
   `session-logs-dir\build-events.jsonl`. The session ends when the agent stops, goes silent, or
   hits the wall-clock limit.
3. **Harness build and gates.** `dotnet build` (Debug). If it fails and Visual Studio is
   installed, the harness retries once with Visual Studio MSBuild (`/restore`), because some
   WinUI projects build only there; `build-output.txt` and the trial log say which builder was used. For this build only, the harness adds the WinUI analyzer (`Microsoft.Windows.SDK.BuildTools.WinUIAnalyzer` 0.7.1) to projects that don't already reference it, through a temporary targets file it deletes afterwards, so Q4 counts the same warnings for every app. The app's project files are not changed. Then:
   - **G0**, the right framework;
   - **G3**, Native AOT, for scenarios with `gates: [native_aot]`: a harness-run
     `winapp run --aot -c Release` must publish without trim/AOT warnings and show a window. The gate stops after 20 minutes (set `BENCH_AOT_GATE_TIMEOUT_MINUTES` to change it), kills its processes, and records the trial as `harness-error`;
   - launch with `winapp run`.
4. **Quality checks.** Source and build checks, plus UI Automation checks on the running app:
   accessible names and keyboard traversal.
5. **Judge.** A validation session on the fixed judge model writes and runs a UI test script for
   the scenario requirements, then scores design.
6. **Outcomes the prompt asked for** (scenarios with `outcomes`; all gates, see [Asked-for outcomes](#asked-for-outcomes)).
7. **Cleanup.** Removes the trial environment and any trial folders that leaked into the user
   PATH, unregisters development packages the trial registered, removes Run values, Startup shortcuts and logon tasks that point into the trial, and records a `machine` block
   in `results.json`.

### Asked-for outcomes

Some prompts ask for more than the app: an installer, a file type, a notification, starting at sign-in. The harness checks each one the way the user would notice it, and each is a gate: an app without it isn't what was asked for.

| Gate | `outcomes` key | What the harness does | Passes when |
|---|---|---|---|
| G4 | `installs_from_file: true` | Starts a clean Windows Sandbox (a teammate's PC: no .NET or developer tools; the Windows App Runtime and VCLibs frameworks the Store would add; on GitHub-hosted runners, a second fresh runner instead, see [RUNBOOK](../RUNBOOK.md#run-on-github-hosted-runners)), trusts each package's signing certificate as a teammate would, and installs the `.msix`, `.msixbundle`, `.appx`, `.appxbundle` or `.msi` files it finds in the project folder, best first | The app appears in Start, and starting it from there opens a window (not only a dialog) that's still open 5 seconds later |
| G5 | `opens_file_type: ".md"` | On the same clean PC, asks Windows to open a new file of that type, with a random name and text, in the installed app | The app's own window shows the file's text (its name alone isn't enough) |
| G6 | `notifies_on_new_download: true` | Creates a file with a random name in the user's Downloads folder while the app runs, before the judge | A Windows notification from the app (its package, or an unpackaged sender; never another installed package) names the file within 30 seconds (read from the notification history) |
| G7 | `starts_at_sign_in: true` | After the judge, finds the app's sign-in entries (packaged startup task, Run value, Startup folder shortcut, logon task), stops the app, and starts it from an enabled entry the way Windows does at sign-in | An enabled entry exists and the app it starts is still running 5 seconds later (for a packaged startup task, the program the task names) |

The probes are in `scripts\outcomes\`. A probe that can't run (no Windows Sandbox, notifications turned off for the user, a framework the Store would supply but this machine doesn't have) makes the trial a harness error, not an app failure. An `.exe` setup (found by its name or by its Inno Setup, NSIS or WiX bundle marker) is run with the standard silent switches: `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART`, then `/S`, then `/quiet /norestart`. If none installs it, or the only installer is an `.appinstaller` file, and nothing else installed, G4 is "not measured": the trial stays valid, the check is recorded with `notMeasured` and never counts as a pass, so the app isn't a working app, and the trial is left out of Score. The shard manifest, `collect.ps1` and the dashboard count these per setup and model. `common\config.json` `outcome_checks.installer_check_provides_dotnet: true` gives the Sandbox a .NET runtime too.

## Scoring (v5)

v5 changes from v4: a setup's Score counts failed builds, failed apps and timeouts as 0 instead of leaving them out (see below). A trial's own score is unchanged. v4 changed from v3: the judge reports a requirement it could not verify as `not-run`, not `fail`, and Q4 runs the same WinUI analyzer on every app.

A failed gate (build, launch, G0, G3) scores **0** and skips the judge. A failed asked-for outcome (G4 to G7) also scores 0; those run around the judge, so the trial still has its requirement results. The launch gate also fails when the app's only window is a Win32 dialog, such as ".NET is not installed". A trial where our tooling fails (the judge produced no result, ruled on none of the requirements or skipped a required one, the desktop was locked during the UI checks, or the Native AOT gate timed out) is a harness error. When the app built, the harness waits for the desktop to unlock and re-judges the same app, without running the agent again, up to 2 times; earlier attempts are kept under `.attempts\<trial>\` and `results.json` records `harness_retries`. If it still fails, the trial has outcome `harness-error`, no score, and is left out of averages. Otherwise:

**score = 60 × requirements + 30 × quality checks + 10 × design** (each part is its pass rate;
parts that don't apply are dropped and the rest renormalized).

Score is the average over the setup's trials. A build that failed, an app that built but didn't open a real window, and a timeout are the agent's work failing, so they score 0, as does a failed G0 or G3 gate. A harness error is left out, and so is a trial with a required check that couldn't be measured (shown as "2 not measured" beside the Score). Beside Score, "Score when it builds and runs" averages only the valid trials, so you can tell an agent that often fails to build from one that builds poorly. Each view says how many trials are valid, for example "2 valid of 6 (1 app failed, 1 build failed, 1 timed out, 1 harness error)". Paired differences use the same rule as Score.

| Part | Checked by | Details |
|---|---|---|
| Requirements (60) | Judge | Each scenario requirement, tested with a UI script and screenshots. An app that crashes or never shows a usable window fails them. A requirement the judge could not verify for another reason (for example real input failed and the source doesn't settle it) is reported `not-run`, as is one the judge didn't report. `not-run` requirements are not counted as failures; each trial shows "judge scored n of x". |
| Quality checks (30) | Harness | P2 manifest · P3 packaged · P6 no WPF/WinForms/UWP leftovers · V1 custom title bar · V2 Mica/Acrylic · V3 typography via styles · V5 no hard-coded hex colors in pages · V9 no legacy Win32/WinForms UI · Q3 `x:Bind` over `{Binding}` · Q4 no build warnings (C#, XAML, WinUI analyzer, trim/AOT) · Q0 accessible names (UIA) · Q1 Tab moves focus (UIA) |
| | Judge | Q5 usable empty/loading/error states |
| Design (10) | Judge | 0–10 relative to an unmodified template |

`results.json` has `metrics.score_breakdown`, `metrics.quality_checks`, `metrics.requirements`,
`judge_model`, `models_used` (billed models; `model_mismatch` when they differ from the request),
`agent_source` (setup, ref, SHA, plugin versions), `toolchain.winapp`, `winui_analyzer` (the analyzer version the scoring build ran, and whether the harness added it or the project already had it), `app` (the built app's `targetFramework`, `selfContained` and `packaged`; null fields when they couldn't be read), and `judge_usage.nanoAiu` (the judge's credits, from its session log; `judge_usage` is null when there was no judge).

**Comparing setups:** use the scorecard. It pairs trials on model + scenario + iteration and
reports the mean difference with a 95% CI, wins/ties/losses, and credit and time deltas. In a
270-trial run the paired score difference had an SD of about 20 points, so 30 pairs per model
resolve roughly ±8 points and 90 pairs (3 models) about ±4.

## Scenarios

`scenarios/<name>/scenario.md`: YAML frontmatter plus the prompt the agent receives.

| Field | Description |
|---|---|
| `name`, `description` | Identifier and summary |
| `type` | `new`, `convert`, or `improve` |
| `app_name` | App name for the package identity |
| `framework` | Expected UI framework (default `winui`); drives G0 |
| `gates` | Extra gates, e.g. `[native_aot]` |
| `outcomes` | What the prompt asks for beyond the app, each checked by a gate: `installs_from_file`, `opens_file_type` (for example `".md"`), `notifies_on_new_download`, `starts_at_sign_in`. See [Asked-for outcomes](#asked-for-outcomes) |
| `set` | `tuning` (default) or `held-out`. Release runs use every setup on a held-out scenario; dev runs, including calibration, leave out the setups `runner\run-config.json` `heldOut` names |
| `requirements` | Checked by the judge. Write what the prompt states or implies, or what anyone would expect; no hidden specifics; don't restate the default quality checks |
| `skill` | Optional. The one plugin skill the scenario targets; see [Target skills](#target-skills) |
| `ready_element` | Optional. The visible label or AutomationId of one element the app shows once it has loaded (launch level 3). Leave it out if no label is guaranteed |
| `test_notes` | Notes for the judge only |
| `test_assets` | Files for testing; `include_in_build: true` also shares them with the builder. Paths may use `{scenario_dir}`, `{repo_root}` and `%ENV%` |
| `original_app` | Source app for convert/improve scenarios |

### Add a scenario

1. Create `scenarios/<name>/scenario.md` with the frontmatter above. Write the body as a natural request a developer would type; don't name controls or files.
2. Write 3-6 `requirements`. Each must be something the prompt states or implies, and must be observable through the UI (for example "dividing by zero shows a message"). Put a concrete example in each so the judge tests the same thing every time.
3. Optionally set `ready_element`. Pick a label the prompt or a requirement makes certain, such as a button the request names. Confirm it against a built app with `winapp ui wait-for "<label>" -a <app>` before committing; a wrong label makes every trial fail level 3.
4. Preview with `npm run bench -- --scenario <name> --agent barebones --dry-run`, then run one trial and read the judge's evidence for each requirement.

Where a requirement can be checked by a script instead of the judge, prefer the script.

### Target skills

Every scenario is a whole-app build, so `winui-dev-workflow` loads in almost every skills run and claiming it for every scenario says nothing. A scenario names a `skill` only when one skill's content is what the prompt depends on. The scorecard then reports "loaded in N of M runs" for that skill in each skills setup, and a skill that loads in fewer than half of its target runs is marked "activation failed: no value claim", because its score then measures the agent without the skill.

| Scenario | `skill` | Why |
|---|---|---|
| `ai-journal` | `winapp-find-api` | Uses the on-device Windows AI APIs, which change between Windows App SDK versions |
| `counter-winui` | `winui-dev-workflow` | Exists to check the create, build and run loop |
| `download-watcher` | `winapp-identity` | Asks for a notification and starting at sign-in (G6, G7) |
| `imageresizer-wpf-to-winui` | `winui-wpf-migration` | A WPF to WinUI 3 port |
| `markdown-editor` | `winapp-manifest` | Asks for .md files to open from File Explorer (G5), besides an installer |
| `native-aot-photo-library` | `winui-dev-workflow` | Its gate is `winapp run --aot`, which that skill covers |
| `photo-organizer` | `winapp-find-ui` | Needs several Community Toolkit controls, which `find-ui` returns samples for |
| `text-editor` | `winui-packaging` | Asks for an installer testers can install from a file (G4) |

The other scenarios ask for a general app and name no skill.

Some scenarios need extra setup:
- `local-llm-chat` expects a Foundry Local model under `%USERPROFILE%\.foundry`.
- `imageresizer-wpf-to-winui` expects a PowerToys checkout next to this repo.

## Setup configs

`agents/<name>/config.json`; put experiments in git-ignored `agents/.local/<name>/`.

```jsonc
{
  "description": "Shown in the dashboard",
  // Plugins from a GitHub ref (default_ref, or pick refs per run); pinned per run in results\runN\upstream-pins.json
  "from_repo": { "repo": "microsoft/winappCli", "default_ref": "main", "plugins": ["plugins/winapp"] },
  // or: plugins as a marketplace catalog pins them
  "from_repo": { "repo": "microsoft/win-dev-skills", "default_ref": "main", "catalog": ".github/plugin/marketplace.json", "plugins": ["winappcli", "winui"] },
  // or: plugins straight from this checkout, including uncommitted edits (handy in agents/.local/ for quick local iteration)
  "from_local": { "plugins": ["plugins/winapp", "plugins/winui/agent-plugin"], "agent": "optional-agent-name" },
  "env": {
    "hide_tools": ["winapp"],          // drop these from the trial PATH (other tools in the same folders stay reachable)
    "path_prepend": [],                // extra PATH entries
    "isolate_dotnet_home": true        // fresh DOTNET_CLI_HOME per trial (default)
  },
  "framework_hint": "WinUI 3",         // appended to the prompt when missing
  "prechecks": { "required_on_path": [{ "tool": "dotnet" }] }
}
```

Older options (`sections`, `skills`, `preset_scripts`, `agent_from_package`, custom
`build_command`/`launch_command`) still work but none of the setups here use them.

## Keeping the machine clean

A run must not change the machine outside the results folder:
- Preflight refuses to start when the user PATH is over 4,000 characters, or user + machine over
  16,000. It also removes trial folders left in the PATH.
- Every trial and revalidation undoes its own PATH entries and development package registrations.
- The queue keeps Windows from sleeping while it runs. It does not stop the screen from locking, so keep the desktop unlocked (set the lock timeout to never). Trials that span a sleep or host suspend anyway are set aside (`results.suspended.json`) and retried.

Any process that points `DOTNET_CLI_HOME` at a new folder must also set
`DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false`. Otherwise the .NET SDK permanently adds that folder to
the user PATH in the registry. Hundreds of trials doing this once pushed the PATH past Windows'
32,767-character limit and broke sign-in. `src/runner/machine-guard.test.ts` guards it.

Agents run as you, so they can still make global changes the harness can't undo (for example
`winget install`). Check `machine.env_changes` in `results.json` after large runs.

## Dashboard keys

`1`–`5` switch views (live, progress, results, charts, summary). `R` reruns and `V` revalidates
selected trials. `H` writes a self-contained HTML report into the run folder. `O` opens the run
folder. `Q` quits.

## Layout

```
benchmarks/apps/
  agents/        setup configs (barebones, cli-only, cli-plus-skills, published)
  common/        judge prompt, UI test harness, judge model
  scenarios/     one folder per scenario
  scripts/       Test-Prerequisites.ps1 (npm run doctor)
  src/           harness (runner/), dashboard views, headless.ts, scorecard.ts, rescore.ts
  docs/          design notes and open proposals
```

Development: `npm run typecheck` and `npm test` (unit tests in `src/runner/*.test.ts`).

## Further reading

- [docs/handoff.md](docs/handoff.md): status, known issues, baseline results, and what's next
- [docs/proposals/performance.md](docs/proposals/performance.md): measuring app performance with `winapp perf`
- [docs/proposals/theme-and-identity.md](docs/proposals/theme-and-identity.md): theme correctness and app identity checks

# Benchmark runbook

How to run the winapp benchmark on the benchmark Dev Boxes, from creating a box to publishing a release run. You don't need anyone else's help to follow it. Development runs use the same commands with `-Dev`. Development runs can also run in GitHub Actions with no boxes: see [Run on GitHub-hosted runners](#run-on-github-hosted-runners).

What you'll do: set up 4 identical boxes once, start a run with one command, check on it from your own machine, then collect the results.

**Corporate policy may limit unattended runs.** On the current boxes, Intune locks the screen after 60 idle minutes, and Windows Update can't be paused. The benchmark never changes these. A locked screen pauses a run until you sign in, and an update restart waits for you to sign in. [Managed policy limits](#managed-policy-limits) explains what you'll see and has a request to send your Dev Box admin so runs can go unattended.

## What a run needs

| | |
|---|---|
| Boxes | 4 Dev Boxes in the **WinDevelopment** project, region **East US 2**, size **Standard_D32s_v5** (32 vCPU, 128 GB). `benchmarks\runner-profile.json` lists the exact requirements, including the allowed image versions; a release run refuses a box that doesn't match. Name them `winappcli-benchmark-1` to `-4`. Boxes of one size can have different CPU models; each trial records which. |
| Accounts | Your own corporate sign-in, on all 4 boxes and your machine. The boxes and your machine share the folder `winapp-benchmark` in your **work OneDrive** (OneDrive for Business, the folder in `$env:OneDriveCommercial`, such as `C:\Users\<you>\OneDrive - Microsoft\winapp-benchmark`). Don't use `$env:OneDrive`: on some boxes it points to a personal OneDrive. |
| Time | Setup: about 30 minutes per box, once. A full release run: an estimated 1.7 days per box with 4 boxes (1,060 trials, about 159 agent-hours, from the plan; the plan prints its estimate); on GitHub Actions: see the Actions runbook. See [Expected durations](#expected-durations). |
| Credits | A full release run is an estimated 86,000 credits, from run 3's measured cost per trial (app builds about 80,600, Opus about 46,600 of that; skill scenarios about 1,350; skill loading about 3,550). The approved credit cap for the v0.9 run is 95,000. Ask before starting one. |
| Windows Sandbox | Skill scenarios and the installer check run in Windows Sandbox through its `wsb` command. Setup turns the feature on; `wsb` itself comes from the Microsoft Store (see [Troubleshooting](#troubleshooting) if it's missing). |

## 1. Create the boxes (once)

1. In the Dev Box developer portal, create a dev box in project **WinDevelopment**, in a pool in **East US 2** with 32 vCPU and 128 GB. Name it `winappcli-benchmark-1`. Repeat for 2, 3 and 4.
2. Open each box with Windows App (Remote Desktop) and sign in.

## 2. Set up each box (once per box)

On each box, in its Remote Desktop session:

1. Sign in to OneDrive with your work account and let its `winapp-benchmark` folder sync (create the folder on one box if it doesn't exist).
2. Open **PowerShell 7 as administrator** (install it with `winget install Microsoft.PowerShell` if it's missing) and run:

   ```powershell
   git clone https://github.com/microsoft/winappCli C:\src\winappCli
   cd C:\src\winappCli
   pwsh -File benchmarks\setup-runner.ps1 -Box box-1      # box-2 on the second box, and so on
   ```

3. Watch that administrator window: setup asks for two things there. If an agent started setup for you, it can't see these prompts, so you answer them in the window.
   - The Azure sign-in. It's used only to read this box's Dev Box record and skip its nightly scheduled stop while a run is going.
   - Your Windows password, for automatic sign-in after a restart. It's stored as a Windows LSA secret (encrypted, readable only by administrators), never in a file or log. To remove it, see [Undo setup](#undo-setup).
4. Read the summary. Each line is one of:
   - `OK` or `CHANGED`: fine.
   - `WARN`: a [managed policy limit](#managed-policy-limits). Setup leaves it as it is; runs still work, as the line explains.
   - `FAILED`: do what its next step says, then run the same command again.
5. If the summary asks for a restart (for Windows Sandbox or the Remote Desktop GPU priority), restart the box from the developer portal now, before starting any run, sign in again, and run setup once more.
6. Check it, as a normal (not administrator) PowerShell. Exit code 0 means ready; `WARN` lines don't change that:

   ```powershell
   pwsh -File benchmarks\setup-runner.ps1 -Box box-1 -Check
   ```

Run setup again on a box whenever `setup-runner.ps1` has changed (the `-Check` says so) or your password changed (add `-UpdatePassword`).

## 3. Start a run

From your own machine, with this repository checked out:

```powershell
pwsh benchmarks\remote.ps1 start -Release v0.8.0        # every box runs its share: box-N runs shard N of 4
```

A release run tests the winapp CLI exactly as published for that release and the plugins from its tag, using the benchmark scripts from the commit your machine is on (it must be pushed, so every box runs the same one). Each box picks the command up within about a minute, checks out that commit, runs the box checks, and starts.

To start a box by hand instead, open it and start the run in its own window, so it keeps going after you close anything else:

```powershell
Start-Process pwsh -ArgumentList '-NoProfile', '-File', 'C:\src\winappCli\benchmarks\run.ps1', '-Release', 'v0.8.0', '-Shard', '2/4'
```

**Then close every Remote Desktop window. Don't sign out.** Trials need a desktop that draws. When you close the window, the box moves your session to its own screen and keeps going. While a Remote Desktop window is connected to a box, a release run pauses before its next trial and says so; it continues by itself once you close the window.

A release run refuses to start, with a message saying why, when: the tag doesn't exist, the benchmark checkout has uncommitted changes, the box doesn't match `runner-profile.json`, the box's setup drifted, a model doesn't answer, there's less than 50 GB free, an earlier run is still running, or the box's next scheduled stop can't be skipped. Fix the cause and start again.

Development runs only warn, and can run any part of the plan. `-Scenario`, `-Model`, `-Setup` and `-Trials` pick a subset, `-NoNoise` leaves out the noise copies, and `-Shard N/M` splits it over boxes. `-Product v0.8.0` tests a published release (its CLI download and the tag's plugins) instead of this checkout, which is what calibration uses. `-Scenario` can also name draft scenarios listed under `candidates` in `runner\run-config.json`; they never run in a release. For example, the 4-box smoke run (the calc app, 1 trial, no noise copies; box N runs one model's 3 trials):

```powershell
Start-Process pwsh -ArgumentList '-NoProfile', '-File', 'C:\src\winappCli\benchmarks\run.ps1', '-Dev', '-Label', 'smoke-1', '-Scenario', 'calc', '-Trials', '1', '-NoNoise', '-Shard', '1/4'
pwsh benchmarks\run.ps1 -Dev -Label smoke-1 -Scenario calc -Trials 1 -NoNoise -Shard 1/4 -PlanOnly     # show this box's share, run nothing
```

What to watch on the box while a run goes (`<run>` is `dev-smoke-1` or the release tag, `N` the shard):

| File | What it shows |
|---|---|
| `C:\winapp-bench\runs\<run>\shard-N\status.json` | Where the run is: phase, trials done, the current trial |
| `C:\winapp-bench\runs\<run>\shard-N\interventions.log` | Every pause, resume, restart and retry, with time and reason |
| `C:\winapp-bench\runs\<run>\shard-N\attempts\row-<row>-<attempt>\runner.log` | The harness output of one trial |
| `C:\winapp-bench\out\` | The shard's zip when it finishes |
## 4. Check on it

```powershell
pwsh benchmarks\remote.ps1 status
```

```text
box-1    running v0.8.0 shard 1: 112/248 done, 0 harness errors, 2 retried. Row 140, attempt 1. (updated 3 min ago)
box-2    paused v0.8.0 shard 2: 98/250 done, ... A Remote Desktop window is connected. Close it ...
box-3    no heartbeat for 42 min: the box may be stopped, asleep or signed out
```

| Status | What it means | What to do |
|---|---|---|
| `running` | Working through its trials | Nothing |
| `paused` | The desktop can't draw: a Remote Desktop window is connected or minimized, or the screen is locked (status says which, and shows an alert) | Close the Remote Desktop window, or open the box and sign in. The run continues by itself |
| `stopped` | The run stopped itself: 3 harness errors in a row, retries on more than 5% of trials, versions changed, or you asked it to stop | Read the reason, fix the cause, then start the same command again. A stopped run never restarts by itself |
| `done` | The shard finished and its zip is in `winapp-benchmark\outbox` in your work OneDrive | Collect when all 4 are done |
| no heartbeat | The box is off, stopped by its schedule, restarting, or signed out | Open the box in the developer portal; start it and sign in. The run resumes on its own after sign-in |

To stop every box after its current trial: `pwsh benchmarks\remote.ps1 stop`.

### Validate checkers from your machine

Checker validation (each scenario's reference solution must pass, and its wrong solution and no-op must fail) needs no agent and no credits. Start it on a named box the same way:

```powershell
pwsh benchmarks\remote.ps1 validate -Box box-1 -Suite tasks -Label title-bar -Task find-ui-title-bar
pwsh benchmarks\remote.ps1 validate -Box box-4 -Suite apps -Label g5 -Only installer-good,g5-name-only
```

The box checks out this checkout's pushed commit and runs the validation in its desktop session. When it ends, the report appears in `winapp-benchmark\reports\box-N-validate-<label>.md`, with `PASSED` or `FAILED` in its title and a zip of every case's result next to it. Add `-Repeat 2` to run a timing-dependent check twice. `remote.ps1 status` shows the box as busy until it's done.

`remote.ps1 tasks` starts headroom calibration runs of the tasks benchmark the same way; they use an agent and spend credits, so every setting is required, including a credit cap:

```powershell
pwsh benchmarks\remote.ps1 tasks -Box box-1 -Label w1a-sonnet -Task find-ui-title-bar,manifest-localized-name -Setup barebones,cli-only -Model claude-sonnet-5.5 -Trials 3 -MaxCredits 430
```

These runs sign Copilot in inside Windows Sandbox with the box's own Copilot CLI sign-in (sign in once: run `copilot`, then `/login`); `remote.ps1 status` shows `copilotSignIn` in each heartbeat.

## 5. Collect and publish

When all 4 boxes say `done`:

```powershell
pwsh benchmarks\remote.ps1 collect -Release v0.8.0
```

This combines the 4 zips and checks the whole run. It prints `Complete` or a list of what's wrong (for example a missing box, too many harness errors, or a cell with fewer than 2 measured trials). Only a complete release run can be published; see [RESULTS-FORMAT.md](RESULTS-FORMAT.md#publishing-a-release). Opening the data pull request (`collect.ps1 -Release v0.8.0 -OpenPr`) waits until the team has decided how results are published.

## Run on GitHub-hosted runners

The benchmark can also run in GitHub Actions, with no box to set up and no one to sign in. Each job gets a fresh `windows-2025` runner. Start from the Actions tab (**Benchmark (GitHub-hosted runners)** > **Run workflow**) or with `gh workflow run`. A paid run waits until a reviewer of the `benchmark` environment approves it on the run page, once: the approval starts every job of that run. **Re-running jobs of an approved run ("Re-run this job" or "Re-run failed jobs") reuses that approval:** the re-run spends credits without a new approval or a new `max_credits` check, so ask the approver before you re-run paid jobs.

### A release run

A release run measures the full release plan, like the 4 boxes do. Rehearse it first; the rehearsal costs no credits:

```powershell
gh workflow run benchmark.yml --repo microsoft/winappCli -f mode=release -f product=v0.9.0 -f max_parallel=20
```

The rehearsal's plan job also prints the cap the paid run needs ("A paid run of this plan needs max_credits of at least ..."). Then start the paid run with the credit cap you got approved. If the printed number is above it, stop and ask for a higher cap first:

```powershell
gh workflow run benchmark.yml --repo microsoft/winappCli -f mode=release -f product=v0.9.0 -f dry_run=false -f max_credits=95000 -f max_parallel=40
```

What happens:

1. The plan job computes the release plan and splits it into shards, one runner each. A skill scenario changes its runner, so each skill-scenario trial gets a runner of its own; so does each trial of an app that asks for the installer check (`markdown-editor`, `text-editor`). The other trials are packed, about 6 to a runner, mixing models and scenarios. It refuses the run when the estimate for the whole plan is over `max_credits`, when the plan holds a scenario marked `privateUntilRelease`, or when the tasks harness refuses the plan (for example CLI + skills before the held-out draw). The run page shows the shard count, the estimate and the plan hash; the plan is the `release-plan` artifact.
2. Each shard job prepares its runner, then runs `run.ps1 -Release v0.9.0 -Shard i/N` with every release check. It refuses to start when its Windows build or Visual Studio version differs from the plan job's runner, or when its plan differs. It uploads its shard zip (`shard-i`) and its run folder (`runs-shard-i`), with the token removed. The shards are spread over up to four matrices (GitHub allows 256 jobs in one). `max_parallel` is shared by the three general matrices; installer shards run at most 8 at a time on top of that (fewer when `max_parallel` is lower).
3. The collect job combines every shard zip (`collect.ps1`), applies the completeness rules, previews publishing, and builds the dashboard. Download the `release-v0.9.0` and `dashboard-v0.9.0` artifacts. Opening the data pull request stays manual: download `release-v0.9.0`, then run `publish-results.ps1 -Path <folder>\v0.9.0 -OpenPr` (see [RESULTS-FORMAT.md](RESULTS-FORMAT.md#publishing-a-release)).

The rehearsal (`dry_run`, the default) runs every shard the same way, with the harness's stand-in runner in place of the agent: no token, no credits. Its results are named `v0.9.0-standin`; publishing refuses them, and the collect job checks that it does. It doesn't check model access.

### A dev run

A dev run (`mode=dev`, the default) runs any subset, one trial per job:

```powershell
gh workflow run benchmark.yml --repo microsoft/winappCli -f product=v0.8.0 -f dry_run=false -f track=app-builds -f scenarios=calc -f models=claude-sonnet-5.5 -f trials=3 -f max_credits=600
```

Leave out `dry_run=false` for a dry run. The plan job refuses the run under the same rules as a release. The summary job prints one results table; it refuses a run with a planned trial that has no result, or one that mixed runner images or versions.

### The installer check (G4, G5)

For `markdown-editor` and `text-editor`, whose prompts ask for an installer, the installer check runs on a second, fresh runner that plays the teammate's clean PC, as Windows Sandbox does on a box. Each such trial job is paired with a **clean PC** job in the same run, which installs the trial's installer on its own runner and hands the result back; the trial is scored the same way. These jobs run at most 8 at a time and take a few minutes longer. If the clean-PC job fails or doesn't report within 40 minutes, the trial ends as a harness error, as a failed Sandbox does. A clean-PC job ends with its trial's result, so rerunning failed jobs reruns both.

### Set up once (a repository admin)

- An environment named `benchmark` with required reviewers, deployment branches limited to `main`, and no secrets. Approving it starts a paid run.
- An environment named `benchmark-run` with no reviewers and deployment branches limited to `main`, holding the secret `BENCHMARK_COPILOT_TOKEN`: a fine-grained token with only the **Copilot Requests** permission. Its owner's Copilot credits pay for runs. Only a repository admin can set it: `gh secret set BENCHMARK_COPILOT_TOKEN --env benchmark-run --repo microsoft/winappCli`, which prompts for the value. The token owner gives the admin a new token each time it expires. Only jobs that wait for the approval use it.
- An environment named `benchmark-dryrun`, with no secrets and no reviewers.

### How a runner differs from a box

A runner has Windows Server 2025, 4 cores, 16 GB and a 1024×768 screen. `runner-profile.json`'s `hosted` block pins that machine; the software pins (.NET, Build Tools, Copilot CLI) are the boxes'. GitHub updates the runner image weekly, so no image version is pinned. A release may span two runner images with the same Windows build and Visual Studio version, and each trial records which image it ran on (with its node and git versions); a dev run uses one image. Skill scenarios run directly on the runner instead of in a Sandbox, and are never retried on the same runner. While the agent works, the repository and its git history are off the disk (kept in an archive encrypted with a key only the harness holds), so, as in a Sandbox, the agent can't read checkers, reference solutions or other scenarios. The box-only checks (setup drift, the Dev Box stop schedule) don't apply; each trial records that in `machine.notes`. Hidden scenarios never run here, because logs and artifacts in this repository are public.

The clean runner for the installer check is a Windows Server 2025 developer image too. Before the installer runs, .NET, the Windows App Runtime packages, the Visual C++ runtime and every developer tool folder on `PATH` are removed, so an installer that forgets to ship one of them fails as it would on a teammate's PC. Other parts of the image stay, and the installer runs as an administrator. Each result records what was removed (`installer-clean-pc.json` next to the trial's other outcome-check files).

### If it stops

| Message | What to do |
| --- | --- |
| `This runner has image ..., but this run started on ...` or `This runner has Windows ..., Visual Studio ...` | GitHub updated the runner image during the run, and the new one differs where it matters. The refused jobs spent no credits. Start a new run; rerunning only the failed jobs keeps the old expectation. |
| `The BENCHMARK_COPILOT_TOKEN secret is expired or revoked` | Create a new token with only Copilot Requests, and have a repository admin store it with the `gh secret set` command above. |
| `The estimate (...) is over max_credits` | Enter the cap you got approved as `max_credits` (0 refuses every paid run), or pick fewer trials. |
| `This paid run has no Copilot token` | Add the `BENCHMARK_COPILOT_TOKEN` secret to the `benchmark-run` environment (above). |
| `This shard's plan is ..., but the run's plan job computed ...` | The shard ran on another harness commit or tag. Start a new run. |
| `... planned trials have no result` or collect says `Shard(s) ... are missing` | Open the failed job's log. Rerun the failed jobs on the same run, then rerun the collect job. |
| `installer check on a clean runner: ...` | The trial's installer check couldn't run. The trial is a harness error and spent its credits. Open the trial's **clean PC** job in the same run to see why. |

## Expected durations

Use these to plan when to start a run and when to check on it. "Measured" times come from the checkpoint 2 runs on the current boxes (December 2026); "estimated" ones come from the cost model in the plan, which counts agent time only, not judging or pauses. Every run records its own phase times in `shard-manifest.json` (`timing`), and `collect` records the whole run's wall-clock time in `manifest.json`, so replace an estimate here once a real run has measured it.

| Step | How long | Source |
|---|---|---|
| Set up a box the first time | About 30 minutes, including OneDrive sync, the clone and a restart | Estimated |
| Rerun setup on a box | 1 to 8 minutes in the administrator window, including answering its prompts (median 2.5, 14 runs) | Measured |
| Start-up of a run (CLI build, npm install, preflight) | About 1 minute when the CLI is already built; a first build adds a few minutes | Measured (4 boxes) |
| Smoke run (calc, 3 setups, 1 trial, one model per box) | 18 to 36 minutes per box: about 6 minutes per trial for Sonnet, 10 to 12 for Opus, Haiku and GPT, including build, launch and judging | Measured (4 boxes) |
| Soak test (stand-in trials, no agent) | 20 to 23 hours | Measured (3 boxes) |
| Wave 0 calibration of the skill scenarios | About 8 agent-hours for the 21 winapp probes (Sonnet and Haiku, 3 setups, 2 trials); spread over 4 boxes, a few hours each, plus Sandbox start and stop for every trial | Estimated |
| Full A/A run (4 models) | About 21 hours per box with 4 boxes; about 69 agent-hours in total, so about 3 days on 1 box | Estimated |
| Full release run (4 models) | About 1.7 days per box with 4 boxes (1,060 trials, about 159 agent-hours, from the plan); about 7 days on 1 box. On GitHub Actions: see the Actions runbook | Estimated |
| Collect | Seconds to a few minutes | Recorded by `collect` as `timing.collectSeconds`; not yet measured on a full run |

What makes these wrong: real trials of the skill scenarios haven't run on the boxes yet, so their time per trial is a guess from earlier runs. A run that pauses (a locked screen, a restart that waits for you to sign in) takes longer by the time it's paused.

## The nightly scheduled stop

Dev Boxes in this pool stop (or hibernate) every night on a schedule, shown on the box's tile in the developer portal, for example "Hibernates at 1:00 AM tomorrow". Keeping Windows awake (for example with PowerToys Awake) does not prevent it, because the Dev Box service stops the whole machine. While a run is going, each box skips its own scheduled stop automatically (the `WinappBench-Keeper` task, every 15 minutes, using your Azure sign-in), and `run.ps1` refuses to start a run when it can't skip the next one.

If the keeper can't skip it (for example your Azure sign-in expired), `remote.ps1 status` shows an alert. `remote.ps1 signin -Box box-N` (safe during a run) shows why: the Azure sign-in error code and the stops the keeper skipped, in `boxes\box-N\signin.json`. `remote.ps1 diag -Box box-N` (also read-only) shows boot time, pending restart, recent updates, shutdown events and Remote Desktop state in `boxes\box-N\diag.json`. Then either sign in again on the box (`az login`) or skip it by hand:

- In the developer portal, open the box's menu and choose to skip or delay the scheduled stop.
- Or, on any machine signed in to Azure CLI: `az devcenter dev dev-box skip-action --dev-center <dev center> --project WinDevelopment --name winappcli-benchmark-1 --user-id me --action-name schedule-default`

## Prove a new box (24-hour soak test)

Before a box runs its first release, run a soak test on it: a full-length run with stand-in trials that hold the desktop like real ones, with no agent and no credits. It proves the box keeps drawing its desktop through a disconnected window, the nightly scheduled stop, and a restart.

Start it in the afternoon, so it runs through the night. On each box (its own number in `-Shard`):

```powershell
Start-Process pwsh -ArgumentList '-NoProfile', '-File', 'C:\src\winappCli\benchmarks\run.ps1', '-Dev', '-Label', 'soak-1', '-Shard', '1/4', '-Runner', 'C:\src\winappCli\benchmarks\runner\soak-runner.ps1'
```

Then, while it runs:

1. Minimize the Remote Desktop window for 10 minutes, then restore it. Then close it.
2. Leave it overnight.
3. Next morning, restart one box from the developer portal and don't sign in. Check whether it signs in and resumes by itself (`remote.ps1 status` shows it running again).

The box passes when the run finishes on its own (about 23 hours), `collect` says `Complete`, and `interventions.log` shows only the pauses you caused, plus any the managed idle lock caused. The shard's `shard-manifest.json` reports, under `desktop`, how many samples found the screen locked, the longest idle stretch, and how many restarts happened; compare it with the same numbers from real trials (the smoke run) to see whether a run's own activity keeps the idle lock away.

## Managed policy limits

Some settings on the boxes belong to corporate policy (Intune or Group Policy). Setup reads them, reports each as `WARN`, and never changes them. It doesn't work around them either, for example with fake keyboard or mouse input. What each means for a run:

| Limit (current boxes) | What you see | Why |
|---|---|---|
| The screen locks after 60 idle minutes | The run pauses before its next trial, `remote.ps1 status` shows `paused` with an alert, and `interventions.log` records it. Open the box and sign in; the run continues by itself. A trial that was running when the screen locked is retried. | A locked desktop can't show or drive an app. Real trials may send enough input to keep the screen unlocked; the soak test and the smoke run measure how often it locks. |
| Windows Update can't be paused | An update may restart the box. The run waits until someone signs in (automatic sign-in may be blocked by policy), then resumes by itself; `interventions.log` records the restart and its reason. | Restarts are scheduled by policy. |
| The pool hibernates a box after Remote Desktop disconnects (if set) | The keeper delays it while a run is going; if the box hibernates anyway, start it in the developer portal and sign in. | A pool setting. |

Every trial records the box's idle-lock minutes and whether update pausing is blocked (in `fingerprint.managedPolicy`), so results from boxes under different policies are never mixed in one run.

To run unattended, send your Dev Box or Intune admin this request:

> I run an automated benchmark of our Windows developer tools on 4 dedicated Dev Boxes (winappcli-benchmark-1 to -4, project WinDevelopment). Each run takes about 2.5 days and drives desktop apps through UI Automation, so it needs an unlocked desktop the whole time. Could you either move these boxes to a pool or Intune group, or give them an exception, with:
> 1. No idle screen lock while a benchmark run is active (or a lock timeout of at least 4 hours). The boxes are used only for the benchmark and are reached only by me through Windows App.
> 2. Windows Update restarts limited to a maintenance window I can schedule between runs (for example Saturday 02:00–06:00), instead of during a run.
> 3. If the pool hibernates boxes after Remote Desktop disconnects, no hibernate on disconnect for this pool.
> Nothing else about the boxes needs to change, and I can share the run schedule.

Until the admin grants it, runs work but need a person: sign in when a box pauses on a locked screen or after an update restart.

## Undo setup

Setup changes these on a box. Power settings (no sleep), the Remote Desktop GPU priority and the `C:\winapp-bench` folder don't weaken security and stay.

- **Automatic sign-in:** Winlogon `AutoAdminLogon = 1` and your user name, plus your password as the LSA secret `DefaultPassword` (encrypted by Windows, readable only by administrators).
- **Scheduled tasks** under `\WinappBench\`: resume after sign-in, the control-folder poll, the keeper, the watchdog, and the console handoff on disconnect.

To remove them, run as administrator on the box:

```powershell
pwsh -File C:\src\winappCli\benchmarks\setup-runner.ps1 -Box box-1 -Undo
```

This turns automatic sign-in off, deletes the stored password and the tasks, forgets the active run, and puts back any lock setting an earlier version of setup turned off.
## Troubleshooting

| What you see | Why | What to do |
|---|---|---|
| `remote.ps1` says "no answer" | OneDrive hasn't synced yet, or the box is off or signed out | Wait a few minutes and run `remote.ps1 status`. If there's no heartbeat, open the box |
| `paused` and you aren't connected | The screen locked, or the session didn't move to the box's screen when you disconnected | Open the box, unlock it, close the window again. If it repeats, check `C:\Program Files\WinappBench\logs\console-handoff.log` |
| `This box is in westus2; release runs need eastus2` (or another profile line) | The box doesn't match `runner-profile.json` | Recreate the box in the right pool. Dev runs only warn |
| `The box drifted from its setup` | A setting changed (often a policy) or `setup-runner.ps1` changed | Run `setup-runner.ps1 -Box box-N` again as administrator |
| Setup: `Windows Sandbox is enabled ... (the feature is on, but wsb isn't found)` | The `wsb` command comes with the Microsoft Store version of Windows Sandbox; turning the feature on installs only the older built-in app. On the current boxes the Store update first failed ("Certificate is not valid for Microsoft root" and a licensing error in the Store's event log), then went through on its own a few hours later | Open Windows Sandbox from Start once, then Microsoft Store > Library > Get updates; if it fails, try again later. Turn on `wsb` in Settings > Apps > Advanced app settings > App execution aliases. Then open a **new** PowerShell window, check that `wsb list --raw` prints JSON, and rerun setup from there |
| Setup: `Windows Sandbox app 0.8.114.0 (pinned; found ...)` or `Windows SDK Build Tools ... (found newer ...)` | The Store updated Windows Sandbox, or a newer Build Tools package is in the NuGet cache, so this box no longer matches `runner-profile.json`. Release runs refuse it; dev runs warn | If every box has the new version, update the pin in `runner-profile.json` in a pull request. Otherwise remove the newer Build Tools folder under `%USERPROFILE%\.nuget\packages\microsoft.windows.sdk.buildtools` and rerun setup |
| `Model ... didn't answer` | Copilot sign-in expired or the model isn't available to your account | On the box, sign in to Copilot again, then start again |
| `Versions changed during the run` | Something updated mid-run (the checkout, .NET, Visual Studio, Windows) | Start a new run; a run must use one set of versions |
| The box restarted and the run didn't continue | Automatic sign-in didn't work for your account (it may be blocked by sign-in policy) | Open the box and sign in; the run resumes by itself |
| `The pinned Copilot CLI is 1.0.96, but it runs as: ...` | A newer Copilot CLI on the box tried to take over the trials | Check that `run.ps1` is from the current commit (it turns Copilot auto-update off), then start again |
| `Ignored N variable(s) the starting shell carried` (warning) | The run was started from a Copilot agent window or another shell with its own git and tokens | Nothing to do; trials always use a fresh sign-in's environment |
| `The desktop is not usable` warning, or a run shows `paused`, while the Remote Desktop window is open | The window is minimized or on another Windows virtual desktop; both stop it drawing the box's screen | Close the Remote Desktop window (don't sign out). The box moves the session to its own screen and the run continues |
| `paused` with "Another window (...) covers the test window" | A window that stays on top of everything sits where the screen check draws | Minimize or close that window on the box; the run continues by itself |
| `collect` says a shard is missing | A box hasn't finished, or its zip hasn't synced | Check `remote.ps1 status`; the zip is also at `C:\winapp-bench\out` on the box |

Every pause, resume, restart and stop is written, with time and reason, to `interventions.log` in the run and published with it.

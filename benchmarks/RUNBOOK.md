# Benchmark runbook

How to run the winapp benchmark on the benchmark Dev Boxes, from creating a box to publishing a release run. You don't need anyone else's help to follow it. Development runs use the same commands with `-Dev`.

What you'll do: set up 4 identical boxes once, start a run with one command, check on it from your own machine, then collect the results.

## What a run needs

| | |
|---|---|
| Boxes | 4 Dev Boxes in the **WinDevelopment** project, region **East US 2**, x64, 32 vCPU, 128 GB. `benchmarks\runner-profile.json` lists the exact requirements; a release run refuses a box that doesn't match. Name them `winappcli-benchmark-1` to `-4`. |
| Accounts | Your own corporate sign-in, on all 4 boxes and your machine. The boxes and your machine share a OneDrive folder, `OneDrive\winapp-benchmark`, which carries commands and results. |
| Time | Setup: about 30 minutes per box, once. A full release run: about 3 days with 4 boxes (the plan prints its estimate). |
| Credits | A full release run is about 105,000 credits. Ask before starting one. |

## 1. Create the boxes (once)

1. In the Dev Box developer portal, create a dev box in project **WinDevelopment**, in a pool in **East US 2** with 32 vCPU and 128 GB. Name it `winappcli-benchmark-1`. Repeat for 2, 3 and 4.
2. Open each box with Windows App (Remote Desktop) and sign in.

## 2. Set up each box (once per box)

On each box, in its Remote Desktop session:

1. Sign in to OneDrive with your corporate account and let `OneDrive\winapp-benchmark` sync (create the folder on one box if it doesn't exist).
2. Open **PowerShell 7 as administrator** (install it with `winget install Microsoft.PowerShell` if it's missing) and run:

   ```powershell
   git clone https://github.com/microsoft/winappCli C:\src\winappCli
   cd C:\src\winappCli
   pwsh -File benchmarks\setup-runner.ps1 -Box box-1      # box-2 on the second box, and so on
   ```

3. Answer the two prompts: the Azure sign-in (used only to keep the box from its nightly scheduled stop while a run is going) and your Windows password (used only for automatic sign-in after a restart; it is stored as a Windows LSA secret, never in a file).
4. Read the summary. Every line should be `OK` or `CHANGED`. For each `FAILED` line, do what its next step says, then run the same command again. If it says a restart is needed, restart the box and sign in again.
5. Check it, as a normal (not administrator) PowerShell:

   ```powershell
   pwsh -File benchmarks\setup-runner.ps1 -Box box-1 -Check      # exit code 0 means the box is ready
   ```

Run setup again on a box whenever `setup-runner.ps1` has changed (the `-Check` says so) or your password changed (add `-UpdatePassword`).

## 3. Start a run

From your own machine, with this repository checked out:

```powershell
pwsh benchmarks\remote.ps1 start -Release v0.8.0        # every box runs its share: box-N runs shard N of 4
```

A release run tests the winapp CLI exactly as published for that release and the plugins from its tag, using the benchmark scripts from the commit your machine is on (it must be pushed, so every box runs the same one). Each box picks the command up within about a minute, checks out that commit, runs the box checks, and starts. To start a box by hand instead, open it and run `pwsh -File benchmarks\run.ps1 -Release v0.8.0 -Shard 2/4` (its own number).

**Then close every Remote Desktop window. Don't sign out.** Trials need a desktop that draws. When you close the window, the box moves your session to its own screen and keeps going. While a Remote Desktop window is connected to a box, a release run pauses before its next trial and says so; it continues by itself once you close the window.

A release run refuses to start, with a message saying why, when: the tag doesn't exist, the benchmark checkout has uncommitted changes, the box doesn't match `runner-profile.json`, the box's setup drifted, a model doesn't answer, there's less than 50 GB free, an earlier run is still running, or the box's next scheduled stop can't be skipped. Fix the cause and start again. Development runs only warn:

```powershell
pwsh benchmarks\remote.ps1 start -Dev -Label smoke -Box box-1 -Scenario calc -Model claude-sonnet-5.5 -Trials 1
pwsh benchmarks\run.ps1 -Dev -Label smoke -Scenario calc -Trials 1 -PlanOnly    # on a box: show the plan, run nothing
```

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
| `paused` | The desktop can't draw: a Remote Desktop window is connected or minimized, or the screen is locked | Close the Remote Desktop window, or open the box and unlock it |
| `stopped` | The run stopped itself: 3 harness errors in a row, retries on more than 5% of trials, versions changed, or you asked it to stop | Read the reason, fix the cause, then start the same command again. A stopped run never restarts by itself |
| `done` | The shard finished and its zip is in `OneDrive\winapp-benchmark\outbox` | Collect when all 4 are done |
| no heartbeat | The box is off, stopped by its schedule, restarting, or signed out | Open the box in the developer portal; start it and sign in. The run resumes on its own after sign-in |

To stop every box after its current trial: `pwsh benchmarks\remote.ps1 stop`.

## 5. Collect and publish

When all 4 boxes say `done`:

```powershell
pwsh benchmarks\remote.ps1 collect -Release v0.8.0
```

This combines the 4 zips and checks the whole run. It prints `Complete` or a list of what's wrong (for example a missing box, too many harness errors, or a cell with fewer than 2 measured trials). Only a complete release run can be published; see [RESULTS-FORMAT.md](RESULTS-FORMAT.md#publishing-a-release). Opening the data pull request (`collect.ps1 -Release v0.8.0 -OpenPr`) waits until the team has decided how results are published.

## The nightly scheduled stop

Dev Boxes in this pool stop (or hibernate) every night on a schedule, shown on the box's tile in the developer portal, for example "Hibernates at 1:00 AM tomorrow". Keeping Windows awake (for example with PowerToys Awake) does not prevent it, because the Dev Box service stops the whole machine. While a run is going, each box skips its own scheduled stop automatically (the `WinappBench-Keeper` task, every 15 minutes, using your Azure sign-in), and `run.ps1` refuses to start a run when it can't skip the next one.

If the keeper can't skip it (for example your Azure sign-in expired), `remote.ps1 status` shows an alert. Then either sign in again on the box (`az login`) or skip it by hand:

- In the developer portal, open the box's menu and choose to skip or delay the scheduled stop.
- Or, on any machine signed in to Azure CLI: `az devcenter dev dev-box skip-action --dev-center <dev center> --project WinDevelopment --name winappcli-benchmark-1 --action-name schedule-default`

## Prove a new box (24-hour soak test)

Before a box runs its first release, run a soak test on it: a full-length run with stand-in trials that hold the desktop like real ones, with no agent and no credits. It proves the box keeps drawing its desktop through a disconnected window, the nightly scheduled stop, and a restart.

Start it in the afternoon, so it runs through the night. On each box (its own number in `-Shard`):

```powershell
pwsh benchmarks\run.ps1 -Dev -Label soak-1 -Shard 1/4 -Runner benchmarks\runner\soak-runner.ps1
```

Then, while it runs:

1. Minimize the Remote Desktop window for 10 minutes, then restore it. Then close it.
2. Leave it overnight.
3. Next morning, restart one box from the developer portal and don't sign in. Check whether it signs in and resumes by itself (`remote.ps1 status` shows it running again).

The box passes when the run finishes on its own (about 23 hours), `collect` says `Complete`, and `interventions.log` shows only the pauses you caused.

## Troubleshooting

| What you see | Why | What to do |
|---|---|---|
| `remote.ps1` says "no answer" | OneDrive hasn't synced yet, or the box is off or signed out | Wait a few minutes and run `remote.ps1 status`. If there's no heartbeat, open the box |
| `paused` and you aren't connected | The screen locked, or the session didn't move to the box's screen when you disconnected | Open the box, unlock it, close the window again. If it repeats, check `C:\winapp-bench\logs\console-handoff.log` |
| `This box is in westus2; release runs need eastus2` (or another profile line) | The box doesn't match `runner-profile.json` | Recreate the box in the right pool. Dev runs only warn |
| `The box drifted from its setup` | A setting changed (often a policy) or `setup-runner.ps1` changed | Run `setup-runner.ps1 -Box box-N` again as administrator |
| `Model ... didn't answer` | Copilot sign-in expired or the model isn't available to your account | On the box, sign in to Copilot again, then start again |
| `Versions changed during the run` | Something updated mid-run (the checkout, .NET, Visual Studio, Windows) | Start a new run; a run must use one set of versions |
| The box restarted and the run didn't continue | Automatic sign-in didn't work for your account (it may be blocked by sign-in policy) | Open the box and sign in; the run resumes by itself |
| `collect` says a shard is missing | A box hasn't finished, or its zip hasn't synced | Check `remote.ps1 status`; the zip is also at `C:\winapp-bench\out` on the box |

Every pause, resume, restart and stop is written, with time and reason, to `interventions.log` in the run and published with it.

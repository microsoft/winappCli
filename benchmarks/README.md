# winapp benchmarks

Measures whether the winapp CLI and the winapp and winui agent skills (the plugins in `plugins\`) help AI agents build working WinUI apps, release by release.

| You want to | Read |
|---|---|
| Run the benchmark on the benchmark boxes (setup, start, check, collect) | [RUNBOOK.md](RUNBOOK.md) |
| Run a dev benchmark on GitHub-hosted runners (no boxes) | [RUNBOOK.md](RUNBOOK.md#run-on-github-hosted-runners) |
| Understand a trial file, a run's plan and manifest, or how a release is published | [RESULTS-FORMAT.md](RESULTS-FORMAT.md) |
| Change what a run contains (scenarios, models, trials, noise copies, retry and completeness thresholds) | [`runner\run-config.json`](runner/run-config.json), and add an entry to [`dashboard\method-changes.json`](dashboard/method-changes.json) when it changes results |
| Change which checks count as user-facing or technique | [`runner\check-categories.json`](runner/check-categories.json) |
| Work on the app-build harness or a skill scenario | [`apps\README.md`](apps/README.md), [`tasks\README.md`](tasks/README.md) |
| Build the results dashboard | [`dashboard\README.md`](dashboard/README.md) |

The commands, in the order you use them:

```powershell
pwsh -File benchmarks\setup-runner.ps1 -Box box-1                  # once per box, as administrator
pwsh benchmarks\remote.ps1 start -Release v0.8.0                    # from your machine: every box runs its share
pwsh benchmarks\remote.ps1 status
pwsh benchmarks\remote.ps1 collect -Release v0.8.0                  # combine the boxes' results and check the run
pwsh benchmarks\run.ps1 -Dev -Label try -Scenario calc -Trials 1    # on one box: a small development run
```

Tests (no agents, no credits):

```powershell
Invoke-Pester benchmarks
cd benchmarks\apps; npm test
cd benchmarks\dashboard; npm test
```

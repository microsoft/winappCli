# WinApp Reviewer (GitHub Actions)

An AI review of PRs labeled `auto-pr-review`: a code review by several model families plus a live before/after test of
the PR's CI build on a GitHub-hosted Windows runner, posted as one comment by `github-actions[bot]`.

## How it runs

```
ai-review-poll.yml   every 10 min   finds labeled PRs with a finished "Build and Package" run → dispatches:
ai-review.yml        per PR head     begin → health → review ×2 (Windows) → merge → publish
ai-review-collect.yml (private repo only) decrypts cost/timing artifacts → cost log; opens an issue if the model token fails
```

| Job | Runner | Secrets | GitHub permissions | Runs PR code? |
|---|---|---|---|---|
| poll (+ mirror in shadow mode) | Linux | none | `actions: write` (dispatch/cancel its own runs); mirror: `contents`, `pull-requests`, `issues: write` | no |
| begin | Linux | none | `contents`, `issues`, `pull-requests`, `statuses: write` | no |
| health | Linux | `COPILOT_PAT` (env `ai-review`) | none | no |
| review ×2 | Windows | `COPILOT_PAT` (env `ai-review`) | `contents: read`, `actions: read` | **yes, only as the local users `rvbefore`/`rvafter`**, which can't read the token (checked every run) |
| merge | Linux | `COPILOT_PAT` (env `ai-review`) | none | no (file tools only, confined to its folder) |
| publish | Linux | none (`GITHUB_TOKEN`) | `contents`, `issues`, `pull-requests`, `statuses: write` | no |

## Files

- `config.json`: the one switch (`mode`: `shadow` reviews mirrors of `source_repo` PRs inside `target_repo`; `live`
  reviews `target_repo`'s own PRs), caps, models, branches, and the age **public** key for private artifacts.
- `poll.ps1`, `publish.ps1`, `merge.ps1`, `sync-mirror.ps1` (shadow only), `collect.ps1` (private repo only).
- `lib/WorkerCore.psm1`: the Dev Box worker's decision logic (state, re-checks, carry-forward, labels), unchanged.
- `lib/AiReview.psm1`: GitHub I/O, the comment sanitizer, state and media branches.
- `review/`: the review prompt (`e2e-prompt.md`, `delta-prompt.md`), the merge prompt, CI-facts prep, and the runner
  host scripts that stand in for the Dev Box VMs (two local users, recording, UI driving, evidence images).

## State

- `ai-review-state` branch: `state/pr-<n>.json` per PR (reviews, findings, carried sections, comment ids) and
  `runs/pr-<n>/<sha>/` (the posted comment, meta, tested) for re-checks.
- `ai-review-media` branch: images and videos the comments link to.
- Private repo only: `ai-review-costs` branch, `runs.jsonl` (credits, minutes, runner cost per run).

## Public-repo rules

Job logs show short status lines only. Cost, timing, Copilot session logs and raw agent output are encrypted with
[age](https://age-encryption.org) to `config.json`'s `age_recipient` before upload; only the private collector has the
key. Every action is pinned to a full commit SHA. No `pull_request` or `pull_request_target` triggers.

How the Copilot token stays away from PR code, and what each job can do: [SECURITY.md](SECURITY.md).

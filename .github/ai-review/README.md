# WinApp Reviewer (GitHub Actions)

An AI review of PRs labeled `auto-pr-review`: a code review by several model families plus a live before/after test of
the PR's CI build on a GitHub-hosted Windows runner, posted as one comment by `github-actions[bot]`.

## How it runs

```
ai-review-poll.yml   every 10 min   finds labeled PRs with a finished "Build and Package" run → dispatches:
ai-review.yml        per PR head     begin → health → review ×2 (Windows) → merge → publish
```

| Job | Runner | Secrets | GitHub permissions | Runs PR code? |
|---|---|---|---|---|
| poll | Linux | none | `actions: write` (dispatch/cancel its own runs) | no |
| begin | Linux | none | `contents`, `issues`, `pull-requests`, `checks: write` | no |
| health | Linux | `COPILOT_PAT` (env `ai-review`) | none | no |
| review ×2 | Windows | `COPILOT_PAT` (env `ai-review`) | `contents: read`, `actions: read` | **yes, only as the local users `rvbefore`/`rvafter`**, which can't read the token (checked every run). The agent has no shell: file tools plus the `rvtools` MCP server (`review/host/rv-mcp.ps1`) |
| merge | Linux | `COPILOT_PAT` (env `ai-review`) | none | no (file tools only, confined to its folder) |
| publish | Linux | none (`GITHUB_TOKEN`) | `contents`, `issues`, `pull-requests`, `checks: write` | no |

## Files

- `config.json`: caps, models, branches, and the age **public** key for the encrypted artifacts.
- `poll.ps1`, `publish.ps1`, `merge.ps1`, `republish-media.ps1`.
- `lib/WorkerCore.psm1`: the Dev Box worker's decision logic (state, re-checks, carry-forward, labels), unchanged.
- `lib/AiReview.psm1`: GitHub I/O, the comment sanitizer, state and media branches.
- `review/host/agent-flags.ps1`: the review agent's Copilot CLI flags (no shell); `review/host/rv-mcp.ps1`: its tools.
- `review/host/surface-diff.ps1`: diffs the main and PR builds' `winapp --cli-schema` (run as the side users) into `inputs/surface-diff.json` for the comment's Public surface table.
- `review/`: the review prompt (`e2e-prompt.md`, `delta-prompt.md`), the merge prompt, CI-facts prep, and the runner
  host scripts that stand in for the Dev Box VMs (two local users, recording, UI driving, evidence images).

## State

- `ai-review-state` branch: `state/pr-<n>.json` per PR (reviews, findings, carried sections, comment ids) and
  `runs/pr-<n>/<sha>/` (the posted comment, meta, tested) for re-checks.
- `ai-review-media` branch: images and videos the comments link to.

## Public-repo rules

Job logs show short status lines only. Timing, Copilot session logs and raw agent output are encrypted with
[age](https://age-encryption.org) to `config.json`'s `age_recipient` before upload, so only the holder of the matching
private key can read them. Every action is pinned to a full commit SHA. No `pull_request` or `pull_request_target`
triggers.

How the Copilot token stays away from PR code, and what each job can do: [SECURITY.md](SECURITY.md).

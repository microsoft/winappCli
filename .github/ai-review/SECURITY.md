# AI reviewer: how the Copilot token stays away from PR code

**The rule:** nothing from a PR (its CI build, MSIX, sample app or scripts) may be able to read `COPILOT_PAT`, the
fine-grained token (only "Copilot Requests") that gives the reviewer its models.

Copilot CLI needs that token in its own environment, and the reviewer runs the PR's CI build to test it live. So the
review job keeps the two apart with Windows users, and every other job gets only what it needs. Job logs and plain
artifacts in this repo are public, so everything is written with that in mind.

## Who holds what

| Job | Copilot token | GitHub write access | Runs PR code |
|---|---|---|---|
| `poll` | — | dispatch and cancel its own review runs | no |
| `begin`, `publish` | — | comments, labels, commit status, the `ai-review-state` and `ai-review-media` branches | no |
| `health` | yes | — | no |
| `review` (Windows, ×2) | yes | — (`contents: read`, `actions: read`) | **only as the local users `rvbefore` / `rvafter`** |
| `merge` | yes | — | no; Copilot gets file tools only, inside its own folder |

- **Triggers:** only `schedule` and `workflow_dispatch`, which needs write access. No `pull_request` or
  `pull_request_target`, so a fork PR never runs these workflows.
- **The token** is an `ai-review` environment secret, limited to `main`, so a workflow on any other branch can't read
  it. Only the steps that start Copilot get it (plus the review job's last step, which scans the outputs for it), and
  they remove it from the environment when Copilot exits.
- **Pinning:** actions by commit SHA, Copilot CLI by exact npm version, downloaded tools (ffmpeg, winapp, age) by URL
  and SHA-256.

## PR code runs as a different Windows user

The review runner gets two standard local users: `rvbefore` (the `main` build) and `rvafter` (the PR build).
`review/host/rv-exec.ps1` starts PR code as one of them with `CreateProcessWithLogonW` and no environment block, so
nothing from the agent's environment is copied. Windows then enforces:

- **No access to the token holders.** Copilot runs as the runner account at High integrity; `OpenProcess` from a side
  user is denied.
- **No access to our files.** The side users' group is denied all access to the workspace, runner temp, the runner
  install and the hosted-compute agent. `C:\rv` (our tools) is read and execute only.
- **No admin.** The side users are in `Users` only. Our code trusts the MSIX certificate and installs packages; PR
  scripts never run elevated.
- **No accidental runs as the agent.** The PR build folders deny execute to the runner account.

`review/host/check-isolation.ps1` proves this on every run, after the token is in the environment and before Copilot
starts: a test script, started exactly the way PR code is, tries to find the token in its environment, read it from
the agent's process memory, read the private folders, write into the review output and act as an administrator. If
any attempt succeeds, the review doesn't run.

## The PR can't configure the agent

Copilot CLI runs inside the PR checkout. Before it starts, the review replaces every file Copilot reads as instructions
or configuration with `main`'s copy (or removes it): `.github/skills`, `.github/agents`, `.github/instructions`,
`.github/copilot-instructions.md`, `AGENTS.md`, `CLAUDE.md`, `GEMINI.md`, `.agents`, `.claude`, `.github/copilot`,
`.github/hooks`, `.github/extensions`, `.github/lsp.json`, `.github/mcp.json` and `.mcp.json`. The folder isn't trusted
(no `--trust-folder`), so Copilot also skips a repo's hooks and MCP servers, and the `lsp` tool is turned off: Copilot
starts a repo's `.github/lsp.json` language servers as its own user, with the token, even in an untrusted folder.

## What's public

| What | Where | Protection |
|---|---|---|
| The review comment, images and videos | the PR; the `ai-review-media` branch | sanitized before posting: marker check, @mention defusing, raw-HTML allowlist, length cap, media file-signature check |
| `comment.md`, `meta.json`, `tested.json`, media | artifacts `ai-review-run-<n>`, `ai-review-merged` | no secrets or cost; the review job scans its outputs for the token before upload |
| Job logs | Actions | short status lines only; agent output goes to files |
| Credits, timing, Copilot session logs, raw agent output | artifacts `ai-review-private-*` (`*.tar.age`) | encrypted with [age](https://age-encryption.org) to `config.json`'s public key; only the private cost collector has the private key |
| Review state (findings, comment ids) | `ai-review-state` branch | the same information as the public comments |

## What this doesn't protect against

- **Prompt injection.** PR text, code and app output are untrusted input to the agent, which runs as the token's user.
  Its shells don't get the token, but a determined injection could still reach it through the agent's own process.
  The token can only spend Copilot requests on its owner's seat, and can't read or write any repo.
- **A Windows privilege escalation** in PR code. This is user separation on one machine, not a VM.
- **Network.** Side users can reach the internet, so they could send out what they can read: the public PR, its
  builds and their own files.
- **The token doesn't expire.** A leak lasts until someone revokes it; the health check and the token scan are the
  tripwires.

**To turn the reviewer off:** Actions → *AI review poll* → *Disable workflow*. Nothing else starts on its own.

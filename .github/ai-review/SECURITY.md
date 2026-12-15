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

Copilot CLI runs inside the PR checkout. Right after checkout, `review/host/scrub-agent-config.ps1` replaces every file
Copilot reads as instructions or configuration with `main`'s copy (or removes it, if `main` has none):
`.github/skills`, `.github/agents`, `.github/instructions`, `.github/copilot-instructions.md`, `AGENTS.md`, `CLAUDE.md`,
`GEMINI.md`, `.agents`, `.claude`, `.github/copilot`, `.github/hooks`, `.github/extensions`, `.github/lsp.json`,
`.github/mcp.json` and `.mcp.json` (and removes `.vscode/mcp.json`, `.copilot`, `.gemini`). Two of these can start a
process as the agent's own user, which holds the token:

- **`.github/lsp.json`:** Copilot starts a repo's language servers on first use of its `lsp` tool, with the token in
  their environment, even in an untrusted folder. Every Copilot call runs with `--excluded-tools lsp`.
- **Custom agents** (`.github/agents`): an agent's frontmatter can declare an MCP server, which starts when that agent
  is launched.

The folder isn't trusted (no `--trust-folder`), so Copilot also skips a repo's hooks, MCP servers, repo settings and
extensions.

`review/host/agent-canary.ps1` proves this on every run, with the token in the environment and the review's exact
Copilot flags, before the review starts. It builds a throwaway repo with a harmless trap in each of those places (a
script that only records that it ran and whether the token was set), then checks two things. With the flags alone, no
trap may run and Copilot must report the repo's MCP servers and hooks as skipped. After the same scrub as the PR
checkout, no trap may run even when the agent is told to use `lsp` and to launch the trap's custom agent. If either
fails, the review doesn't run. Without the fix, the lsp trap ran with the token and the custom agent's MCP server
started; with it, nothing runs (checked on the runner with the pinned Copilot CLI).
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

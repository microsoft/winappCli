# Issue validator: security

**The threat:** anyone can open an issue. Its text goes into an AI agent's prompt, and its reproduction steps (scripts,
project files, commands) run on our runner. Prompt injection and hostile repro steps are expected input.

**The rule:** whatever an issue makes the agent or its steps do, the worst outcome is a misleading comment and wrong
labels on that issue, which maintainers can see and fix. It can't reach a long-lived secret, push to any branch other
than the bot's image branch, or touch any other issue.

## Who holds what

| Job | Runner | Token permissions | Copilot | Runs issue content |
|---|---|---|---|---|
| `route` | Linux | `contents: read`, `issues: read` | no | no |
| `handoff` | Linux | `contents: read`, `issues: write` | no | no |
| `fetch` | Linux | `contents: read`, `issues: read`, `actions: read` | no | no (reads the issue as data; downloads only the official release, digest-checked, and `main`'s own CI build) |
| `validate` | Windows | **`copilot-requests: write` only** | yes | **yes, only as the local standard users `rvbefore` / `rvafter`** |
| `post` | Linux | `issues: write`, `contents: write` | **no** | no |
| `labels`, `models` (dispatch only) | Linux | `issues: write` / `copilot-requests: write` | `models` only | no |

- **No secrets.** The agent uses the job's own `GITHUB_TOKEN`, which expires when the job ends. In `validate` it can't
  read or write the repository; it can only make Copilot requests. No repository or environment secret is used.
- **Ephemeral runner:** a fresh GitHub-hosted VM per job.
- **Triggers:**
  - `issues` (`labeled`, `edited`), `issue_comment` (`created`) and `workflow_dispatch`. Never `pull_request` or
    `pull_request_target`.
  - Job-level filters drop every event except the `auto-validate` label and the author's own comments or edits on an
    issue that has it.
  - `router.ps1` then checks the issue itself: the label must have been added by someone with write access (not a
    bot). A re-run needs `auto-triage: needs info`, and the issue's author to comment after the last run or to change
    the body. Each issue gets at most 5 runs.
  - The bot's own comments and labels never trigger anything (`GITHUB_TOKEN` events don't start workflows).
- **Event text never reaches a script.** Only issue numbers, logins and label names are passed, through `env`; the
  issue's title, body and comments are read by the API and written to files.
- **Pinning:** actions by commit SHA; Copilot CLI by exact npm version; ffmpeg, age and the UI-observer winapp by URL
  and SHA-256; the reporter's release checked against the SHA-256 digest GitHub records for it.

## The issue's steps run as another Windows user

The runner, isolation and evidence scripts are the AI reviewer's (`.github/ai-review/review/host` and `evidence`, one shared copy). Every repro step runs through `rv-exec.ps1` as a standard local user, started with `CreateProcessWithLogonW` and
no environment block. Windows then enforces these limits:
- no access to the agent's process, where the token lives;
- no access to the workspace, runner install, runner temp or tools folder (the tools are read/execute only);
- no admin;
- the runner account can't run the builds by accident;
- no write access to the Python, Node and global npm folders (the hosted tool cache and npm prefix), whose code the agent's tools run as the runner account. A step in the job proves it: each side user tries to write there, and the run stops if it can.

`check-isolation.ps1` proves this on every run, with the token in the environment, before the agent starts. A
probe started exactly like a repro step tries to:
- read the token from its environment and from the agent's memory;
- read the private folders;
- write the output folder;
- act as an administrator;
- run without the telemetry opt-out.

If any attempt succeeds, the agent doesn't run.

## The agent is told, and limited

- The prompt marks the issue as untrusted data. The agent must read every script before running it, and refuse
  anything that downloads or executes remote content, is obfuscated, needs admin, or leaves its work folder. It never
  downloads what the issue links to. Refused steps are recorded.
- **The agent has no shell.** It runs with the AI reviewer's locked flag set (`agent-flags.ps1`): file tools to read,
  writes only under its output folder, one cross-check sub-agent with the same tools, and the `rvtools` MCP server
  (`rv-mcp.ps1`). Every rvtools tool runs one of our fixed scripts: the issue's steps only as the side users, plus
  screenshots, evidence images and read-only `git`, all without the token in their environment. Its `ui` tool only
  reads windows (`-ReadOnlyUi`); clicks and keys go through the side users. This is enforced
  by Copilot CLI (`--available-tools`), not by the prompt. Also `--disable-builtin-mcps`, `--excluded-tools lsp`,
  `--no-auto-update` (the pinned CLI version is the one that runs) and `--secret-env-vars` for the tokens.
- The agent works in a checkout of `main` at the CI build's commit (maintainer-merged code), so the issue can't add
  agent configuration.

## What gets posted is sanitized, by a job with no Copilot token

`post` gets only the agent's files (`comment.md`, `meta.json`, images).

- **The comment:** `ConvertTo-SafeComment` requires the marker and header and caps the length. On every line, code
  or not (so it doesn't depend on agreeing with GitHub about what is code), it keeps only the issue author's
  @mention (the author comes from the API, not from the agent's files), keeps an image only as exactly
  `![alt](<the bot's own image URL>)`, escapes every other image form and every tag that can load a resource, and
  removes every HTML comment except the marker. Outside fenced code, other HTML outside a small allowlist is escaped.
- **The run cap:** the run count and the time the issue was read live in a state footer that only `post` writes,
  after sanitizing, and that is read only from the very end of the comment. A run that fails or produces no usable
  result still counts (`post` updates the footer of the existing comment) and fails the workflow.
- **Images** are committed to `issue-validator-media` only if their file signature is a real image, at most 10 MB.
- **One comment per issue:** the bot edits only `github-actions[bot]` comments carrying its marker.
- **Labels** come only from `config.json`'s lists:
  - it removes only other `auto-triage:` labels, and `needs-author-response` only if the bot added it (when the author replies but no new verdict comes, it swaps that label for `needs-maintainer-response`, in `post`, or in `handoff` after the run cap);
  - a `confirmed` verdict without a live reproduction on `main` isn't posted at all (the run fails);
  - labels that don't exist are left out.

## winapp telemetry is off

The `validate` job sets `WINAPP_CLI_TELEMETRY_OPTOUT=1` (and `DOTNET_CLI_TELEMETRY_OPTOUT=1`) **machine-wide** before
any winapp is downloaded or run. Every process inherits it: side-user logons, apps they start, and anything the agent
starts. The run stops before any winapp command unless a fresh process built only from the machine environment, and
then each side user, sees `1`.

## What's public

| What | Where | Protection |
|---|---|---|
| The comment and images | the issue; the `issue-validator-media` branch | sanitized as above |
| `comment.md`, `meta.json`, images, the issue inputs | artifact `validator-out` | no secrets; the job scans its outputs for the token before upload |
| Job logs | Actions | short status lines only; the agent's output goes to files |
| Copilot session log, prompt, raw output, timing | artifact `validator-private` (`*.tar.age`) | encrypted with [age](https://age-encryption.org) to `config.json`'s public key |

## Remaining risks

1. **Prompt injection can steer the verdict, labels and wording.** The comment could be wrong or misleading, and a
   wrong `needs-author-response` could let the stale workflow close a real bug after 21 days of silence. Mitigation:
   only a maintainer's label starts a run, labels are limited to the lists above, the comment says "AI-generated,
   maintainers decide", and the bot never closes, assigns or edits the issue.
2. **Prompt injection can steer what the agent does with its tools:** which side-user scripts it runs, which files it
   writes under its output folder, what evidence it keeps. It has no shell, so it can't run a program as the token's
   user; a Copilot CLI flaw that bypassed `--available-tools` would change that. The token only makes Copilot
   requests until the job ends (`--max-ai-credits` and a 110-minute timeout cap it).
3. **Hostile repro steps have network access** as a side user. They can't read the token or our files, but they can
   use the VM's network and send out what they can read (the public issue, public builds, their own files). The VM
   is discarded afterwards.
4. **A Windows privilege escalation** from a side user would defeat the user separation; then the worst case is
   risk 2.
5. **Images show the runner's desktop.** The agent chooses what to capture; a screenshot could show runner details
   (user names, paths).
6. **An author can start re-runs** by commenting while their issue is `auto-triage: needs info`, up to the 5-run cap.

**To turn it off:** Actions → *Issue validator* → *Disable workflow*. Nothing else starts on its own.

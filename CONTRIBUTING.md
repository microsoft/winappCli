# Contributing to the Windows App Development CLI

Thanks for your interest in WinApp! We welcome bug reports, feature ideas, documentation fixes, samples, and code changes.

This guide explains how to report issues, propose changes, and get a pull request (PR) merged. All community interactions must follow the [Microsoft Open Source Code of Conduct](CODE_OF_CONDUCT.md).

## Reporting security issues

**Do not report security vulnerabilities in public GitHub issues.** Follow the instructions in [SECURITY.md](SECURITY.md).

## Start with an issue

Before you start work on a fix or feature, search the [existing issues](https://github.com/microsoft/WinAppCli/issues), both open and closed. Someone may already be working on it.

If nothing matches, [file a new issue](https://github.com/microsoft/WinAppCli/issues/new/choose) and pick the template closest to your request:

- **Bug report:** something doesn't work. Include the WinApp version (`winapp --version`), the command you ran, what happened, and what you expected.
- **Feature request:** a new command, flag, or workflow.
- **Documentation:** something in the docs is missing, wrong, or unclear.

If you plan to implement the change yourself, say so in the issue. For new commands, flags, config keys, or other public behavior, wait for a maintainer to agree on the approach before you write code. Small bug fixes and doc fixes don't need this step.

See [SUPPORT.md](SUPPORT.md) for how issues are triaged.

### Automated bug check

A maintainer may add the `auto-validate` label to a bug report. `github-actions[bot]` then tries your steps on the winapp version you reported and on the latest `main` build, and posts one comment with what it found and who acts next. It also sets one `auto-triage:` label:

| Label | Meaning |
|---|---|
| `auto-triage: confirmed` | Reproduced on `main`: ready for a fix. |
| `auto-triage: fixed on main` | Already fixed; the comment says which release has the fix. |
| `auto-triage: needs info` | It needs something from you; the comment lists exactly what. Reply on the issue (or edit it) and it checks again, up to 5 checks per issue; after that, your reply goes to a maintainer. |
| `auto-triage: can't repro` | Your steps worked as expected on a clean machine; a maintainer follows up. |
| `auto-triage: not a bug` | By design, a feature request, or a docs issue. |

The comment is AI-generated; a maintainer makes the call. Including the winapp version and exact steps makes the check much more useful.

## Good first contributions

If you're new to the codebase, look for issues labeled:

- [`good first issue`](https://github.com/microsoft/WinAppCli/labels/good%20first%20issue)
- [`help wanted`](https://github.com/microsoft/WinAppCli/labels/help%20wanted)

Upvoting and commenting on existing feature requests also helps us prioritize.

## Contributor License Agreement (CLA)

**All contributors are required to sign the [Microsoft Contributor License Agreement](https://cla.opensource.microsoft.com).** The CLA confirms that you have the right to, and do, grant Microsoft the rights to use your contribution.

When you open a PR, the CLA bot checks whether you have already signed. If you haven't, it comments on the PR with instructions. Reply to the bot's comment to accept the agreement. You only need to sign once for all Microsoft repositories that use this CLA.

**If you don't sign the CLA, we will close the PR.** A bot adds the `needs-author-response` label to PRs with an unsigned CLA, and the PR is closed on the schedule in [Responding to review feedback](#responding-to-review-feedback). You can reopen it or open a new PR after you sign.

## Making a change

WinApp uses the standard GitHub [fork and pull](https://docs.github.com/pull-requests/collaborating-with-pull-requests/getting-started/about-collaborative-development-models#fork-and-pull-model) workflow:

1. Fork the repository and clone your fork.
2. Create a branch for your change: `git checkout -b fix-init-crash`.
3. Make your change and add or update tests.
4. Build and test locally (see below).
5. Push the branch to your fork and open a PR against `main`.

### Prerequisites

Development requires a Windows machine with:

- The .NET SDK version pinned in [`global.json`](global.json)
- Node.js, for the npm package in `src\winapp-npm`
- The Visual Studio C++ x64/x86 and ARM64 build tools, for a full build
- PowerShell 7.3 or newer, for npm packaging

### Build and test

```powershell
# Full build: CLI, tests, and npm, NuGet, and MSIX packages
.\scripts\build-cli.ps1

# Faster build of the CLI only
dotnet build src\winapp-CLI\winapp.sln -c Release

# Run the CLI from source
dotnet run --project src\winapp-CLI\WinApp.Cli\WinApp.Cli.csproj -- --help

# Run a subset of unit tests
dotnet run --project src\winapp-CLI\WinApp.Cli.Tests\WinApp.Cli.Tests.csproj -c Debug -- --filter "FullyQualifiedName~InitCommand"
```

Build with `-c Release` before you push. Code style warnings are errors in Release builds, so a change that builds cleanly in Debug can still fail CI.

Build output goes to the `artifacts` folder. See [AGENTS.md](AGENTS.md) for repository layout, sample tests, and CI details.

### Optional: review your changes before opening a PR

Maintainers use the [`pr-review`](.github/skills/pr-review/SKILL.md) skill for the first review of each PR. If you want to speed up that review, you can run the same skill on your branch first and fix its findings before you open the PR. This step is optional. From your clone of the repo, start GitHub Copilot (CLI or VS Code agent mode) and ask:

```text
Use the pr-review skill to review my changes
```

The skill checks for security, correctness and tests, CLI usability, simpler alternatives, and missing docs or samples. It prints a short list of findings and doesn't change your code unless you ask it to.

### What to include

- **Tests** for any bug you fix or behavior you add. A new public command must have tests.
- **Docs** for a new or changed command, flag, default, or error message. Update [docs/usage.md](docs/usage.md), the relevant guide in [docs/guides](docs/guides), and any affected skill in [plugins/winapp/skills](plugins/winapp/skills). Most bug fixes and refactors need no doc changes.
- **No unrelated changes.** Keep each PR focused on one issue so it is easier to review.

### Copying code from other projects

If your PR includes code or files from another project, the license must be permissive, its license header must stay intact, and the source must be credited.

## Pull requests

Fill in the [PR template](.github/PULL_REQUEST_TEMPLATE.md). Explain what changes for the user and why, and include before and after output for any command whose output changed.

A PR can be merged when:

- The CLA is signed.
- All CI checks pass.
- A maintainer approves it.
- All review comments are resolved.

Maintainers merge approved PRs with a squash merge.

### AI review

A maintainer can ask for an AI review of your PR by adding the `auto-pr-review` label. For PRs from forks, it starts after a maintainer approves your PR's CI run. Usually 20 to 45 minutes after CI finishes, `github-actions[bot]` posts one comment with:

- a verdict and the findings, most serious first;
- the public surface your PR adds, changes or removes (commands, options, config, APIs), with breaking changes marked ⚠️;
- a before/after test of your PR's CI build on a Windows machine, with screenshots and short videos.

When you push new commits, it checks them and updates the same comment. An `ai-review: …` label shows where it stands:

| Label | Meaning |
|---|---|
| `ai-review: reviewing` | It's running for your latest push. |
| `ai-review: waiting for CI` | It starts when CI finishes. |
| `ai-review: approve CI run` | A maintainer must approve your PR's CI run. Until then it reviews the code only. |
| `ai-review: changes requested` | It found blocking findings for you to fix. |
| `ai-review: needs human check` | Nothing blocking, but a maintainer should check the 🟡 items. |
| `ai-review: approve recommended` | Nothing blocking and nothing to check; a maintainer can approve. |
| `ai-review: not reviewed` | It couldn't run; the comment says why. |

The `AI review` check on your commit shows the same result. It's green when a maintainer can approve, and grey (neutral) otherwise, with a title that says why, such as "2 blocking findings: see the AI review comment". It's never red and never blocks a merge. Treat its findings like any reviewer's comments: fix them, or reply in the PR with why not. A maintainer still reviews and approves every PR.

### Responding to review feedback

Reviewers may ask questions or request changes. Reply to each comment, either with a fix or with a short explanation of why you disagree.

When we're waiting on you, the PR gets the `needs-author-response` label. A bot adds it when your CLA is unsigned or a reviewer has replied in a review thread you haven't answered. Maintainers can also add it themselves. Then the bot applies the same timeline used for issues:

| Days with no activity after the label is added | What happens |
|---|---|
| 14 | The bot adds the `stale` label and posts a warning. |
| 21 | The bot closes the PR. |

The label is removed once you comment, reply in the review threads, or push a commit, unless your CLA is still unsigned. If a closed PR is still relevant, reopen it after you've addressed the feedback.

## Thank you

Every issue, review, and PR helps make WinApp better. Thanks for contributing!

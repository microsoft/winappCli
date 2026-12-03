# Releasing WinApp

End-to-end runbook for shipping a new WinApp release. Every release is tracked by a
**release checklist issue**. Ask Copilot to "start a release" (the `release` skill in
`.github/skills/release/`) to create it, or file it by hand from
[`skills/release/references/release-checklist.md`](skills/release/references/release-checklist.md).

## TL;DR

```powershell
git checkout main
git pull --ff-only
git rev-list origin/main..HEAD   # must print nothing: no local-only commits
# Check the setup first. Prints every git/gh command, changes nothing.
.\scripts\start-release.ps1 -DryRun

# Release the version in version.json on main
.\scripts\start-release.ps1

# Or release a different version
.\scripts\start-release.ps1 -Version 0.9.0
```

Then track the run in the [WinDevCLI - Release pipeline](https://dev.azure.com/microsoft/pde-oss/_build?definitionId=182109)
and merge the `bump/v*` PR the script opens.

The script does everything except merging the bump PR. The pipeline creates the GitHub
release and tag; you never push a tag yourself.

## Release phases

| Phase | What happens |
|-------|--------------|
| 1. Plan and readiness | Features merged, CI green, bug bash (major and minor releases), docs and plugin skills current. |
| 2. Communications prep | Release notes drafted; blog post drafted, reviewed, and scheduled (major and minor releases). |
| 3. Cut the release | `start-release.ps1`, pipeline run, bump PR merged. |
| 4. Publish and validate | Every channel live and installable: GitHub, npm, NuGet, WinGet, MS Learn, plugin catalogs. |
| 5. Announce | Blog post published and shared on social channels. |

The checklist issue lists each step. The rest of this page explains the tooling.

## Before the release

- **Feature readiness.** All planned features are merged and CI on `main` is green.
  The weekly release rehearsal (Mondays, from `main`) should also be green; a red
  rehearsal usually means an expired credential that will block the real release.
- **Bug bash (major and minor releases).** Run a team bug bash early enough to fix
  what it finds.
- **Docs.** Docs, guides, samples, and `README.md` match the release.
- **Plugin skills.** The WinApp and WinUI plugin skills (`plugins/winapp/`,
  `plugins/winui/`) cover any new or changed commands. Their version fields follow
  `version.json` automatically; never set them by hand.
- **Release notes.** The pipeline's AI summary no longer works (GitHub Models was
  retired), so it publishes raw GitHub-generated notes. Draft curated notes before the
  release and paste them into the GitHub release afterward. A raw starting point:

  ```powershell
  git fetch origin
  $env:GH_TOKEN = gh auth token
  .\scripts\generate-release-notes.ps1 -SkipAI -CurrentRef (git rev-parse origin/main) -CurrentTag v<VERSION> -OutputPath "$env:TEMP\notes.md"
  ```

- **Blog post (major and minor releases).** Choose the headline features, then open
  the post as a draft PR in this repo (`blog/v<VERSION>/post.md` for review, plus
    `post.html` in the blog editor's format) so reviewers can comment line by line. Close the PR without merging once the post is published.
  Include demo videos or GIFs for key
  features, give every image rounded corners, and build the header image from
  [`skills/release/assets/blog-header.html`](skills/release/assets/blog-header.html).
  Get it reviewed (team, product marketing, and legal and PR review if needed), then
  schedule it for the release date. Past posts are on
  [#ifdef Windows](https://devblogs.microsoft.com/ifdef-windows/). The release skill
  has the full steps.

## Versioning model

- `version.json` on `main` holds the **next** version to release (for example `0.3.1`
  while `0.3.0` is in flight). The bump only raises the patch number, so for a minor or
  major release pass the version yourself, for example `-Version 0.4.0`.
- Each release lives on a long-lived branch `rel/v<MAJOR.MINOR.PATCH>`. Pushing a
  `rel/v*` branch starts the release pipeline.
- After a release, a `bump/v*` PR increments the patch number on `main`.
- `scripts/get-prerelease-label.ps1` maps branches to prerelease labels: `main` and
  `rel/*` give `prerelease`; other branches give a sanitized name (`dev/foo` gives `dev-foo`).

## Prerequisites

- A clone of `microsoft/winappcli` with push access to `origin`.
- `git`, `gh` (authenticated), PowerShell 7+.
- .NET SDK 10.x and Node 24+ (the script runs `scripts/build-cli.ps1` to regenerate
  version-stamped files).
- Visual Studio or its Build Tools with the C++ x64 and ARM64 toolsets and a Windows
  SDK. `build-cli.ps1` builds the native DevTools engine for both architectures.
- On `main`, up to date, with a clean working tree and no local-only commits
  (`git rev-list origin/main..HEAD` prints nothing). The script cuts the release from
  your local `main`, so an unpushed commit would ship without review.

## Standard flow

Use this when `version.json` on `main` already holds the version to ship.

`start-release.ps1` will:

1. Verify you're on `main`, the tree is clean, and you're up to date with `origin/main`.
2. Read `version.json` (for example `0.3.0`) and ask you to confirm.
3. Check that `rel/v0.3.0` doesn't already exist on `origin`.
4. Print a release plan and ask you to confirm.
5. Create and push `rel/v0.3.0`. This starts the release pipeline.
6. Create `bump/v0.3.1` from `main`, set `version.json` to `0.3.1`, run
   `build-cli.ps1 -SkipTests -SkipNpm -SkipMsix` to regenerate version-stamped files,
   then commit and push.
7. Open the PR `bump/v0.3.1` to `main`.

Then monitor the pipeline and merge the bump PR.

## Override flow

Use `-Version` to release a version other than the one in `version.json`, for example
cutting `0.3.0` while `main` says `0.2.2`.

- The version must be `Major.Minor.Patch`, must not match an existing `rel/v*` branch,
  and must be higher than every released version (suffixes like `-rc1` are ignored when
  comparing).
- Only `version.json` may be locally modified; it's restored from `HEAD` first.
  Commit or stash any edits to `start-release.ps1` before running. The script
  tolerates them, but a staged edit would be committed to the release branch.
- The release branch gets a `Set version to <X.Y.Z> for release` commit.
- The bump branch is computed from the released version: releasing `0.3.0` gives
  `bump/v0.3.1`, not `bump/v0.2.3`.

Other flags: `-DryRun` prints commands without running them. `-SkipConfirmation` skips
the y/N prompts (for automation only).

## Pipeline

The release pipeline is Azure DevOps, defined in [`.pipelines/release.yml`](../.pipelines/release.yml)
(1ES Pipeline Templates). See [`.pipelines/README.md`](../.pipelines/README.md) for
pipeline internals and the weekly rehearsal.

| Stage | What it does |
|-------|--------------|
| `Build` | Builds stable, ESRP-signed binaries, MSIX, npm, and NuGet packages from `version.json`. Generates release notes, checks the release asset names, and runs the test lanes on an unsigned copy. |
| `Release_GitHub` | Creates GitHub release `v<version>` and its tag (marked prerelease) with unversioned asset names such as `winappcli_x64.msix` and `microsoft-winappcli.tgz`. |
| `Publish_Symbols` | Publishes PDBs to symweb and MSDL. |
| `Release_Npm` | Publishes the npm package through ESRP. |
| `Release_NuGet` | Publishes the NuGet packages through ESRP. |
| `Release_WinGet` | Opens a PR to `microsoft/winget-pkgs` with `wingetcreate update Microsoft.WinAppCli`. Needs human review upstream. |
| `Release_MSLearn` | Opens a PR to `MicrosoftDocs/windows-dev-docs-pr` with the ported `docs/`. Needs human review. |

Queue-time parameters:

- `DoEsrp` (default `true`): signing plus npm and NuGet publish. `false` skips those,
  but the GitHub release, symbols (unless `PublishSymbols` is `false`), WinGet PR, and
  MS Learn PR still run.
- `GitHubReleaseAlreadyExists` (default `false`): set `true` when re-running after the
  GitHub release was already created.
- `PublishSymbols` (default `true`): publish PDBs to symweb and MSDL.

## After the release

- **Validate.** Confirm every channel is live: GitHub release and assets, npm, NuGet,
  WinGet, MS Learn. If a stage failed, fix the cause and use **Rerun failed stages** on
  the original pipeline run, so stages that already published don't run again. If
  WinGet still fails, publish it manually.
- **GitHub release.** Replace the raw notes with the curated ones, then change the
  release from prerelease to latest (the pipeline always creates it as a prerelease).
- **Plugin catalogs.** Marking the release as latest runs the
  [`Update plugin catalogs`](workflows/update-plugin-catalogs.yml) workflow. It opens a
  PR in [`microsoft/win-dev-skills`](https://github.com/microsoft/win-dev-skills) and in
  [`github/awesome-copilot`](https://github.com/github/awesome-copilot) that pins the
  `winappcli` and `winui` plugins to the new tag. Catalog maintainers merge them. If the
  workflow failed, re-run it by hand (details in
  [`.pipelines/README.md`](../.pipelines/README.md#plugin-catalog-prs)):

  ```powershell
  gh workflow run update-plugin-catalogs.yml --ref main -f tag=v0.3.0 -f dry_run=false
  ```

- **Announce.** Publish the blog post and share it on social channels (X, LinkedIn,
  Discord, GitHub Discussions).

## Recovery

If the script fails partway, it prints the cleanup commands. Common cases:

```powershell
# Abort a release. If rel/v0.3.0 was pushed, first cancel its run in the
# release pipeline; deleting the branch doesn't stop a run already queued.
git checkout main
git branch -D rel/v0.3.0
git push origin --delete rel/v0.3.0   # only if it was pushed

# Redo the bump branch
git checkout main
git branch -D bump/v0.3.1
git push origin --delete bump/v0.3.1
git checkout -- version.json
```

## Common problems

- **"Working tree is not clean"** when only `version.json` is dirty: use `-Version`.
  Otherwise commit or stash first.
- **Override version rejected as not higher:** run `git ls-remote --heads origin "rel/v*"`.
  Versions can't go backward.
- **Release branch already exists:** that version was already cut. Pick a higher one.
- **Bump PR never merged:** the next release sees an old `version.json`. `-Version`
  works around it, but merge the bump PR.
- **Script edits vanished:** the script discards uncommitted edits to
  `start-release.ps1`. Check `git stash list`; unstaged changes can't be recovered.

## File reference

| Path | Purpose |
|------|---------|
| `scripts/start-release.ps1` | Starts a release. Run this. |
| `scripts/build-cli.ps1` | Full build; regenerates version-stamped files. |
| `scripts/generate-release-notes.ps1` | Release notes generator (pipeline `Build` stage). |
| `scripts/get-prerelease-label.ps1` | Maps branch to prerelease label. |
| `scripts/get-build-number.ps1` | Build number for prerelease versions. |
| `scripts/check-release-credentials.ps1` | Read-only check of release credentials (weekly rehearsal). |
| `version.json` | Next version to release from `main`. |
| `.pipelines/release.yml` | ADO release pipeline, triggered by pushing `rel/v*`. |
| `.pipelines/templates/build.yaml` | Build template shared by ADO CI and release. |
| `.pipelines/Unstub.ps1` | Replaces stubbed values (such as the telemetry key) at build time. |
| `.github/workflows/build-package.yml` | GitHub Actions CI for `main` and PRs. Does not publish releases. |
| `.github/workflows/update-plugin-catalogs.yml` | Opens the plugin catalog PRs when a release is marked latest. |

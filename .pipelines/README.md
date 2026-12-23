# Pipelines

| Pipeline | File | Trigger | Purpose |
|----------|------|---------|---------|
| WinDevCLI - CI | [`ci.yml`](ci.yml) | `main`, `dev/**` | Prerelease build and tests on every push. |
| WinDevCLI - Release | [`release.yml`](release.yml) | `rel/v*` **and** a weekly schedule on `main` | Ships a release from `rel/v*`; rehearses one every Monday from `main`. |
| WinDevCLI - Fuzz | [`fuzz.yml`](fuzz.yml) | Manual | Submits the OneFuzz job. |

Shared step templates live in [`templates/`](templates):

- [`build-env.yaml`](templates/build-env.yaml) — agent setup (.NET, Node, Python, internal NuGet/npm/PyPI feeds and their auth). Shared by CI and release.
- [`build.yaml`](templates/build.yaml) — the build, packaging, optional ESRP signing, signature verification, and artifact publishing. It runs no tests.
- [`test-jobs.yaml`](templates/test-jobs.yaml) — the test suites, as parallel jobs in the `Build` stage: CLI shards 1, 2 and 4, UI Automation, Node/analyzer/Pester, DevTools native tests, and Python wheel metadata and wrapper tests. They run on separate unsigned agents instead of the signing job. Later stages depend on the whole `Build` stage, so a failing lane still blocks every release stage. CI tests the `Build` job's artifacts. The release tests an unsigned copy of the same stable build (`BuildForTests`) for the CLI/NuGet lanes so they don't wait for signing, and validates `Build`'s `python-package` artifact on its own test agent. That copy uses the committed find-ui corpus, so the `Build` job runs the find-ui corpus, search and ranking tests on the corpus it refreshed and ships.
- [`release-assets.yaml`](templates/release-assets.yaml) — renames built packages to the unversioned asset names the release publishes. Used twice: as a preflight dry-run on a copy in the `Build` stage (where a checkout exists, so the result can be verified by a tested script), and for real in `Release_GitHub` (which has no checkout).

> **Why templates and not scripts for release jobs.** 1ES release jobs
> (`templateContext.type: releaseJob`) cannot check out the repo, so no `.ps1` from the working
> tree is on disk there. A YAML `- template:` reference is fine regardless, because it is expanded
> at **compile** time. Share release-job logic as YAML, never as a script file.

---

## Publishing a prerelease of the library packages

The three source-built library packages — `Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation`,
`...UIAutomation.Recording`, and `...WinUIAnalyzer` — can be published to nuget.org as a prerelease
**without cutting a release**, to validate them before the first official release.

Queue **WinDevCLI - Release** manually with the **`publishPrereleaseNugets`** parameter ticked
(optionally set `prereleaseNugetVersion`; blank auto-computes `version.json` + `-prerelease.<build>`).
That adds two stages — `Prerelease_Nugets_Build` and `Prerelease_Nugets_Publish` — which pack just
those three packages (`package-nuget.ps1 -SkipCliPackage`, so the CLI tools package is never built),
ESRP-sign them, and publish only them to nuget.org through ESRP Release (see [Publishing to nuget.org](#publishing-to-nugetorg)).

Both stages are gated on the parameter, which **defaults false**, so they are pruned at *compile*
time on every scheduled rehearsal and every real `rel/v*` release — they are absent from the graph
unless someone explicitly ticks the box. A second positive gate, `not(startsWith(Build.SourceBranch,
'refs/heads/rel/v'))`, means even a manual queue against a release branch publishes nothing, so this
can never ride a real release. This is the one deliberate exception to the "mode from branch, not
parameter" rule below: it is not a discriminator between two automatic behaviours (which parameter
defaults would betray), but an additive, default-off, manual action.

Notes:

- Signing is required: the stages are also gated on `DoEsrp` (on by default), so they can never
  publish unsigned packages. Unticking `DoEsrp` prunes the path entirely — nothing publishes.
- The build stage runs the library test suites (`WinApp.UIAutomation.Tests` and the WinUI analyzer
  tests) before packing, so a test-failing commit can't be signed or published. This is narrower
  than the full stable `Build` (which also builds the NativeAOT CLI and MSIX) on purpose, to keep
  the path fast while still validating exactly what ships.
- The version must be a SemVer prerelease (e.g. `0.6.3-prerelease.1`); a stable version, including
  one with build metadata like `0.7.0+build-1`, is rejected. Blank auto-computes the prerelease.
- Run it from a **non-`rel/v*`, non-`main`** branch to also keep the `main`-gated rehearsal stages
  (WinGet, MS Learn, credentials) out of the run. The unconditional `Build` stage still runs
  regardless — that is the cost of folding this into the release pipeline rather than a separate one.
- The run branch must be allowed by the Branch control check on the signing connection, which
  ESRP Release also uses to publish.
- A successful push is an immutable nuget.org publish — bump the prerelease number per attempt.

---

## Publishing to nuget.org

Both `Release_NuGet` and `Prerelease_Nugets_Publish` hand the signed `.nupkg` files to ESRP Release
(`EsrpRelease@14`, `contenttype: NuGet`), which pushes them to nuget.org. No job in this pipeline
contacts `api.nuget.org`, which keeps the pipeline compliant with the `CFSClean` network isolation
policy. That policy blocks direct pushes to nuget.org.

ESRP only publishes package IDs that are onboarded for our ESRP client. A new package ID needs a
scope update with the ESRP Release team before its first release. Otherwise the release fails with
`ErrorCode 2201: Tenant is not allowed to publish`.

---

## Plugin catalog PRs

The `winui` and `winappcli` plugins are also listed in two catalogs that pin a release:
[microsoft/win-dev-skills](https://github.com/microsoft/win-dev-skills) and
[github/awesome-copilot](https://github.com/github/awesome-copilot). When a maintainer marks a
GitHub release as a full release (this pipeline publishes it as a prerelease), the
[`Update plugin catalogs`](../.github/workflows/update-plugin-catalogs.yml) workflow opens a PR in
each catalog. The PR sets each listing's `source.ref` to the tag, `source.sha` to the commit the
tag points at, and `version` to the release version. The win-dev-skills PR also adds a
`CHANGELOG.md` bullet. Catalog maintainers review and merge them as usual.

The workflow skips a catalog that already pins this release or a newer one, or where the bot
account already has an open PR for this release. PRs opened by anyone else don't count. It never
pins a prerelease or a tag like `v1.0.0-preview.1`. PRs are only ever opened by the copy of the
workflow on `main`: the release event starts a run on `main`, and runs from other branches can
only dry-run.

To see what it would do, without opening PRs:

```powershell
gh workflow run update-plugin-catalogs.yml -f tag=v0.8.0 -f dry_run=true
# or locally:
$env:GH_TOKEN = gh auth token
node scripts/plugin-catalogs/update-plugin-catalogs.mjs --tag v0.8.0 --dry-run
```

The run summary shows each catalog's diff and PR body. A dry run can't see the bot's open PRs, so
it says it would open one even if the bot already has. To open the PRs by hand, for example after
fixing a failed run:

```powershell
gh workflow run update-plugin-catalogs.yml --ref main -f tag=v0.8.0 -f dry_run=false
```

### One-time setup

We can't push branches to either catalog repo, so the PRs come from forks owned by the account
behind a token:

1. Pick a bot account that owns nothing but these forks. It needs no access to either catalog
   repo, and it must sign the Microsoft CLA on its first win-dev-skills PR.
2. On that account, create a classic personal access token with the `public_repo` and `workflow`
   scopes. Syncing a fork copies upstream changes to `.github/workflows`, which GitHub refuses
   without `workflow`. That scope also lets the token change workflows in any repo the account can
   push to, which is why the account should own nothing else. A fine-grained token or a GitHub App
   can't open a PR in a repo owned by another organization. If the account is a microsoft org
   member, authorize the token for SSO.
3. A repo admin creates a `plugin-catalogs` environment that only `main` can use, and stores the
   token there, not as a repository secret. A repository secret could be read by a workflow on any
   branch.

   ```powershell
   gh api -X PUT repos/microsoft/winappCli/environments/plugin-catalogs `
     -F "deployment_branch_policy[protected_branches]=false" `
     -F "deployment_branch_policy[custom_branch_policies]=true"
   gh api -X POST repos/microsoft/winappCli/environments/plugin-catalogs/deployment-branch-policies `
     -f name=main -f type=branch
   gh secret set PLUGIN_CATALOG_PR_TOKEN -R microsoft/winappCli --env plugin-catalogs
   ```

On first use the workflow forks both catalog repos into that account, and it syncs each fork's
`main` before every PR. When the token expires, the run fails with an authentication error in its
summary. Replace the secret in the `plugin-catalogs` environment, then rerun the workflow.

### OpenAI plugin directory

The OpenAI plugin directory doesn't pin a tag. A maintainer uploads each plugin as a ZIP in the
[OpenAI Platform plugin portal](https://platform.openai.com/plugins), following
[Upload and submit your plugin](https://developers.openai.com/plugins/deploy/submission). Build the
ZIPs from the release tag, so each plugin's `plugin.json` and `skills/` folder sit at the root of
its ZIP:

```powershell
git -c core.autocrlf=false archive --format=zip -o winappcli.zip v0.8.1:plugins/winapp
git -c core.autocrlf=false archive --format=zip -o winui.zip v0.8.1:plugins/winui/agent-plugin
```

The portal reads each listing from that root `plugin.json`: the name, version and keywords (at most
25), and the description, links and icons under `extensions.com.openai`. Keep that
`extensions.com.openai.interface` in sync with the plugin's `.codex-plugin/plugin.json`. Changing
the listing or the skills needs a new ZIP upload.

---

## The weekly release rehearsal

### Why

ES and 1ES policies change continuously, and we kept discovering which ones broke us **while a
release was in flight** — the most expensive possible moment. The rehearsal moves that discovery
to a Monday morning.

### How it works

There is no separate dry-run pipeline. `release.yml` runs **the real release** every Monday from
`main`, with only the final publishing actions omitted. Same 1ES Official template, same stages,
same jobs, same tasks, same service connections. A lookalike pipeline could only ever approximate
those; this *is* them.

**The mode is derived from the branch, never from a parameter.** This is the load-bearing detail:

```yaml
${{ if startsWith(variables['Build.SourceBranch'], 'refs/heads/rel/v') }}:
```

Azure DevOps compiles both scheduled **and** branch-triggered runs with the **default** values of
`parameters:`. A `dryRun` parameter therefore could not distinguish a Monday rehearsal from a real
release — defaulting it `false` would make the weekly run publish for real, and defaulting it
`true` would make every real release silently ship nothing. The branch can tell them apart.

Every gate is written as a **positive** test for `rel/v*`, so an unexpected branch fails **closed**.
Grep `refs/heads/rel/v` in `release.yml` to find all of them.

### Why this runs on the Official template

A rehearsal that publishes nothing looks like it belongs on `1ES.Unofficial.PipelineTemplate.yml`,
and that was the original design. It is deliberately **not** what this does.

Unofficial enforces a weaker SDL subset — PoliCheck runs in both, but TSA upload, CodeQL TSA
integration, SBOM enforcement and signing validation are Official-only. Those are exactly the
policies that change under us, so a rehearsal on Unofficial would be blind to the failures it
exists to catch. Staying on Official is the difference between rehearsing the release and
rehearsing something that resembles it.

Nothing is signed (`DoEsrp` is ANDed with the branch) and nothing is published, so a rehearsal
produces no production binaries despite running the Official template.

Do not "fix" this by switching to Unofficial.

### What the rehearsal skips

Publishing and signing are gated as follows:

| Action | Gate |
|---|---|
| ESRP code signing | `DoEsrp` ANDed with the branch |
| Shipped-binary signature verification | inside the ESRP block, so gated with it |
| GitHub release | compile-time `${{ if }}` |
| Symbol publication | whole stage omitted |
| npm publish (ESRP Release) | whole stage omitted |
| PyPI publish (ESRP Release) | whole stage omitted |
| nuget.org publish (`Release_NuGet`, ESRP Release) | whole stage omitted |
| WinGet fork sync + `--submit` | `WINGET_SUBMIT` env, `'false'` unless `rel/v*` |
| MS Learn push + PR | `MSLEARN_PUBLISH` env, `'false'` unless `rel/v*` |

Where a step is a shell script rather than a task, the gate is a **YAML-conditional environment
variable** that the script branches on. The condition stays at compile time, and the variable is
always defined — explicitly `'false'` in a rehearsal — so the script cannot inherit a stray
`WINGET_SUBMIT` from the agent environment. Only the literal `'true'` publishes.

### What the rehearsal still does

Everything else, for real:

- The full stable build for x64 and ARM64 with telemetry unstubbed (`Unstub.ps1`), plus every test
  suite, under the same `Permissive,CFSClean` isolation the release uses.
- MSIX, NuGet, npm and Python wheel packaging.
- Release-notes generation. This step cannot fail: `generate-release-notes.ps1` catches its own
  API failures and falls back to a git-log changelog. **GitHub Models was retired on 2026-07-30
  and now returns 410 for every token**, so the AI-summarised path is permanently dead and every
  release ships the git-log fallback. There is deliberately no credential check for it — a probe
  that can never pass would just turn the Monday build red forever.
- The real `Release_GitHub` job — artifact download, zip archiving, asset renaming — right up to
  the `GitHubRelease@1` call.
- **WinGet:** installs `wingetcreate`, verifies fork access, downloads the installers and generates
  the manifest. Only `--submit` is skipped. Because no release exists yet for the in-flight
  version, it rehearses against the **last published release**, so the download and hashing are
  real — that is where #568 broke.
- **MS Learn:** clones the fork, runs the port and validation scripts against this week's docs,
  prunes date-only churn, and commits locally. Only the push and PR are skipped — that is where
  #685 and #777 broke.
- Asset-name preflight. This one runs on **every** build, release or rehearsal: the packages are
  renamed on a copy and checked by `scripts/verify-release-assets.ps1` against the exact names the
  WinGet URLs and documented download links hardcode. The real rename happens later in
  `Release_GitHub`, which has no checkout and so cannot run the verifier — doing it here means a
  naming regression fails the build instead of silently publishing wrong URLs (#568).
- GitHub credential checks via `scripts/check-release-credentials.ps1` — PAT scopes and expiry,
  and fork push permission.
- **The two federated service connections, exercised for real.** `AzureCLI@2` acquires a token
  from the ESRP signing connection, and `AzurePowerShell@5` acquires one from the symbol
  publishing connection — the latter deliberately matching the task and cmdlet the real symbol
  stage runs, so a break in that task or in the Az modules is caught too. Nothing is signed
  and nothing is published, but it proves the connection exists, this pipeline is authorized to
  use it, **and the workload-identity federation credential still works** — the part that silently
  rotates or gets de-authorized under ES policy changes.

### Limitations

- **Signing is never exercised.** ESRP is off in a rehearsal, so a signing-side break still
  surfaces only during a real release. `Verify shipped binaries are signed` is gated with it and
  is therefore also rehearsal-inert — see [Signing and Code Sign Validation](#signing-and-code-sign-validation).
- **Code Sign Validation reports every first-party binary as unsigned.** Expected, and not
  actionable: nothing was signed. See the same section before filing anything.
- **Connection existence is not credential validity.** `github-service-connection` is checked for
  existence and readiness only; nothing authenticates the secret inside it without publishing.
  **It cannot be verified at all**, because it is consumed only by `GitHubRelease@1`, whose every
  action mutates. There is deliberately no check for it — a metadata lookup would prove nothing
  about the credential, and it is better to say so than to fake coverage. It is covered the moment
  you cut a real release.
- **ESRP's NuGet onboarding is not checked.** The signing identity's token is verified, but whether
  ESRP may publish each package is only known when a release runs.
- **The publish calls themselves never run.** The rehearsal validates their preconditions, not the
  final API call.

### Setup

The schedule is defined in YAML and needs **no new pipeline** — it runs on the existing
**WinDevCLI - Release** definition, which already has its variable groups and service connections
authorized. That is the main practical advantage of this design.

Two things to check in the ADO UI:

1. **"Override the YAML schedule" must be off**, or the weekly trigger will not fire.
2. Any **Branch control** check on the shared service connections must allow **both**
   `refs/heads/rel/v*` and `refs/heads/main`. A `rel/v*`-only filter would block the rehearsal;
   a `main`-only filter would block real releases.

No extra permission grant is needed. An earlier version of this check read the service endpoints
over REST, which required the build identity to have `View Service Connection` — a permission
nothing else needs, and which it does not have. That produced four false "Not found" failures for
two weeks running (builds 20260907.1 and 20260914.1) against connections that were all present and
authorized.

> **Why using a connection beats inspecting it.** Pipelines are authorized to *use* a service
> connection through pipeline authorization, which is separate from the ACL that governs *reading*
> it over REST. So releases can work perfectly while the endpoint list comes back empty — the two
> are unrelated, and the empty list means nothing.
>
> More importantly, no amount of metadata tells you whether a connection's credential still works.
> Acquiring a token does. That is why the ESRP and symbol-publishing connections are now exercised
> directly in `release.yml` rather than looked up.

`always: true` on the schedule is deliberate: without it a quiet week produces no run, and a quiet
week is exactly when an external policy change slips in unnoticed.

### Triaging a failure

| Failing step | Usually means |
|---|---|
| Build CLI | An internal feed, package or SDK dependency changed, or a real code break. Compare against the last green CI run. |
| A test job (`CLI tests`, `UI Automation tests`, `Node, analyzer and Pester tests`, `DevTools native tests`) | A test failed. Read the job log. Test reports (`.trx`, and Pester `.xml`) are in that job's `test-results-<lane>-<attempt>` artifact. Compare against the same lane on GitHub Actions. |
| Replace Stubbed Files | The internal telemetry package or its feed permissions changed. CI does not run this. |
| Generate Release Notes | `GITHUB_TOKEN_2` expired or lost access. Cannot fail the build — it falls back to a git-log changelog. |
| `Preflight - assert asset name contract` | Package naming changed, or an architecture stopped building. Fix `templates/release-assets.yaml` — `Release_GitHub` uses the same copy. Note this gate is **not** rehearsal-only; it fails real releases too, by design. |
| `Check release credentials` | Read the PASS/WARN/FAIL summary at the end of the log. `FAIL` is definitive; `WARN` means the check could not determine an answer and is not actionable on its own. A token-expiry `WARN` is the one worth acting on early — the PAT is regenerated by hand. |
| `Verify ESRP signing connection (token only, signs nothing)` / `Verify symbol publishing connection (token only, publishes nothing)` | The federated identity behind that connection no longer works — rotated, expired, or de-authorized for this pipeline. A real release would fail at signing or symbol publishing. Nothing was signed or published by the check itself. Both steps run even if an earlier check failed, so treat their verdicts independently. |
| WinGet (rehearsal path) | `wingetcreate`, the installer downloads, or the manifest schema changed. A real submission would fail the same way. |
| MS Learn (rehearsal path) | A doc edit landed that the port or validation script rejects. |
| `Verify shipped binaries are signed` | A binary is shipping unsigned. Read the failure line — it names each file, using `container!/path` for anything nested. See [Signing and Code Sign Validation](#signing-and-code-sign-validation). |
| `🛡 Guardian: Post Analysis` in **SDL Sources Analysis** | A source scanner (PSScriptAnalyzer runs only here, not in CI) found a new issue. Fix it. If it is under `benchmarks/`, which is not shipped, copy its entry from the run's `drop_sdl_sources` artifact (`.gdnsuppress`) into `.config/guardian/.gdnsuppress` and add a `justification`. 1ES PT cannot exclude a folder from the scan. |

### Running it on demand

Queue **WinDevCLI - Release** against `main` for a full rehearsal. Queueing against `rel/v*` is a
real release.

Any other branch gets **only** the build and the asset preflight — `Release_WinGet`,
`Release_MSLearn` and `Verify_Release_Credentials` are all restricted to `main`, and no step is
handed `GITHUB_TOKEN_2`. That is deliberate, but it means a green run on a feature branch is *not*
evidence the release path works. Use `main` for that.

The branch conditions are defense in depth, not a security boundary — the branch being run could
edit them. The authoritative control is the Branch control check on the service connections
described above.

The script also runs locally:

```powershell
$env:GH_TOKEN = 'ghp_...'
.\scripts\check-release-credentials.ps1 `
    -WingetPkgsFork '<owner>/winget-pkgs' `
    -MSLearnDocsFork '<owner>/windows-dev-docs-pr'
```

This command checks GitHub credentials only — the federated service connections are exercised by
the pipeline steps above, so it needs no Azure access and runs fine offline.

### Related

- `scripts/check-release-credentials.ps1` (+ tests in `scripts/tests/`)
- `scripts/verify-release-assets.ps1` (+ tests in `scripts/tests/`)
- `scripts/verify-signatures.ps1` (+ tests in `scripts/tests/`)
- `.pipelines/templates/release-assets.yaml` — the renaming, shared with the real release

All three test suites run as part of `scripts/build-cli.ps1`, and are deliberately **offline-only**:
that suite also runs during a real release build, so a test that reached `api.github.com` would let
a GitHub outage block a release.

> **Planned (phase 2):** a scheduled agent prompt that reads each weekly run and posts a summary to
> the team.

---

## Signing and Code Sign Validation

### What gets signed, and in what order

Order is the whole story here. `package-msix.ps1`, `package-npm.ps1`, `package-nuget.ps1` and `package-python.ps1` all copy `winapp.exe` out of `artifacts/cli`, so a binary signed *after* those scripts run ships unsigned no matter how thoroughly the container around it is signed.

`templates/build.yaml` therefore signs bottom-up:

1. **CLI binaries** — everything matching `**/*.exe` and `**/*.dll` under `artifacts/cli`. A glob,
   not a file list, because a native dependency dropped next to `winapp.exe` would otherwise ship
   unsigned. Already-signed third-party binaries are re-signed rather than skipped, so compliance
   does not rest on a publisher staying on Guardian's approved-policy list.
2. **Managed libraries** — the assemblies the UI Automation and analyzer packages pack.
3. **Repack NuGet packages** — `build-cli.ps1` packs the `.nupkg` files *before* any signing runs,
   so the first copies embed unsigned binaries. This repacks them.
4. **Containers** — the `.msix` packages and the `.nupkg` packages themselves.

The MSIX and NuGet signatures are a second, independent signature on the container. They do not
make the payload signed, and an MSIX will install happily with an unsigned `winapp.exe` inside it.

### Why there is a verification step

`Verify shipped binaries are signed` runs `scripts/verify-signatures.ps1` over `artifacts/cli`, the MSIX packages, the NuGet packages, the npm tarball and the Python wheels, expanding every container — including nested ones — and asserting each `.exe`/`.dll` carries a valid Authenticode signature.

It exists because Guardian's Code Sign Validation cannot catch a regression in step 3 or 4:

- It runs in the **release jobs**, over downloaded artifacts, **after** the build reported success.
- It runs in **audit mode**, so a finding is a warning on a green job.
- It **does not open `.msix` or `.tgz`**. It expands `.nupkg` (the scan output shows `gdn-*.nupkg/`
  folders) but a folder holding only `.msix` or `.tgz` yields zero targets — so the binaries users
  actually install are never inspected.

Release 0.6.0 shipped through that gap:
`Microsoft.Windows.SDK.BuildTools.WinApp.0.6.0.nupkg` was published with an unsigned
`tools/win-x64/winapp.exe`, reported as a CSV warning on a build that succeeded.

The step is inside the `DoEsrp` block, which is ANDed with `rel/v*`, so it is inert in a rehearsal —
a run that signs nothing would otherwise fail it every Monday.

The script also runs locally against any build output or downloaded artifact:

```powershell
.\scripts\verify-signatures.ps1 -Path .\artifacts\cli,.\artifacts\msix-packages,.\artifacts\nuget,.\artifacts\python,.\artifacts\*.tgz
```

A root that contains no binaries is a failure, not a pass — a gate that reports success after
verifying nothing is worse than no gate.

### Reading Code Sign Validation warnings

CSV is injected automatically into every job that consumes a pipeline artifact, and today it only
warns:

```
##[warning]Found CodeSign.MissingSigningCert error(s). [C+AI Security Sprint Wave 1] Code Sign
Validation (CSV) is enabled in audit mode to collect telemetry for future enforcement.
```

Before treating one as a bug, **check the branch**. On a rehearsal (`main`) nothing was signed, so
every first-party binary is reported `MissingSigningCert` and none of it is actionable. On a real
release (`rel/v*`) the same line is a genuine finding.

`CodeSign.MatchingPolicy` is a pass, not a warning — it means the file is signed by an approved
publisher.

1ES PT does not allow CSV to be narrowed in these jobs. `additionalTargetsGlobPattern` and per-job
or per-stage CSV settings are supported everywhere *except* production release jobs
(`isProduction: true`), where `policyFile` is the only accepted setting — and every artifact-
consuming job here is one. So findings have to be fixed, not excluded.

That is why the MS Learn scripts are signed rather than filtered. CSV's default target list
includes `**\*.ps1`, so the four scripts staged into the `mslearn-source` artifact are flagged.
Filtering them out of the artifact download would break the job that invokes them from that path,
so `release.yml` ESRP-signs them in the Build stage instead. A script's signature block is appended
text that survives the artifact round-trip — provided signing happens **before**
`1ES.PublishPipelineArtifact@1`, not after.

There is no published date for CSV leaving audit mode; 1ES PT commits to 90 days' notice. Questions
go to `1escsv@microsoft.com`.

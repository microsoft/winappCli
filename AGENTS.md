# Agent instructions for winapp

This file provides focused, actionable information to help an AI coding agent be immediately productive in this repo.

## Audience contracts

### Plain language (everything you write for people)

This covers PRs, issues, review comments, chat replies, commit messages, and
docs. Don't assume the reader knows this change, this code, or this
conversation.

- **Lead with what the user sees**, then why. Say the cause after the effect.
- **Show, don't describe.** Add one concrete example for each claim that isn't
  obvious: a command and its output, a file tree, or a short code snippet.
- **Explain the context, not the basics.** Define a project or Windows term the
  first time in a few words, for example "AUMID (the ID Windows uses for an
  installed app)". Don't explain git, JSON, or what a CLI flag is.
- **Use short sentences and everyday words.** Write "use", not "leverage". Name
  each thing one way and stick to it.
- **Don't talk down.** Never write "simply", "just", "obviously", "as you know",
  or "it's easy". Leave out filler, hedging, and praise ("robust",
  "comprehensive", "seamless").
- **When asking someone to choose,** assume they know nothing about the
  feature. First say what decision is needed and why it matters. Then, for each
  option, say in simple words what the user would see, with an example, and
  what it costs: extra code, time, or risk. Recommend one and say why.
- **Check before posting:** could someone who joined this week explain the
  change back after one read? If not, rewrite it. Don't add more text.

Example of a choice:

- Hard to follow: "Option A: fail fast on ambiguous AUMID. Option B: heuristic
  frame selection."
- Clear: "Two Calculator windows are minimized, so winapp can't tell which one
  you mean. (A) Stop and list both windows so you pick one with `-w`. It's
  always correct, but it costs one extra step. (B) Pick the most recently used
  window. There's no extra step, but it's sometimes the wrong window. I
  recommend A, because acting on the wrong window is confusing."

Example of an explanation:

- Hard to follow: "Resolves the target via the AUMID-matched frame when the
  content HWND detaches under minimization; surfaces `recoveryHint` in the JSON
  envelope."
- Clear: "When Calculator is minimized, `winapp ui search` finds nothing,
  because Windows detaches the app's content while it's minimized. Now
  `winapp ui focus -a calculator` restores the window, and the other commands
  tell you to run it."

### User documentation

Write for someone using winapp. Lead with the smallest command or input that
demonstrates the behavior, then answer: what can I do, what do I type, what
happens, and what action should I take if it fails. Describe observable behavior,
not implementation machinery.

Keep internal deliberation, review provenance, rejected alternatives, review
rounds/IDs, resolved blockers, and defenses of the implementation out of user
documentation. State each user-facing fact once on its canonical surface and link
to it elsewhere instead of copying it.

Example: "After cloning a project with `winapp.yaml`, run `winapp restore` to
reinstall its pinned SDK packages and projections without changing versions. For
a .NET project without `winapp.yaml`, run `dotnet restore` instead."

### Reviews and author communication

Assume the reader has no prior codebase or conversation context. A junior
developer should understand each finding after one read. Use a plain title, then:

- **What is wrong:** the behavior or design defect.
- **Show me:** the smallest concrete command, input, tree, or code path, preferably
  as input -> actual result -> expected result.
- **Why it matters:** the user, build, or maintenance consequence.
- **Smallest fix:** the least-complex change that resolves it.

Define unavoidable jargon at first use. Put paths and lines in supporting detail,
not in a title the reader must decode. If the issue cannot be demonstrated
concretely, lower its confidence or drop it.

Example:

- **What is wrong:** `--setup-sdks none` fails instead of skipping SDK updates.
- **Show me:** `winapp init --setup-sdks none` -> exits nonzero in the package
  update loop; expected: succeeds without updating SDKs.
- **Why it matters:** documented automation stops before initialization.
- **Smallest fix:** skip the package-update loop when the value is `none`.

### Building a change

Fix the user-visible problem in the linked issue with the smallest change that
solves it. Judge against that problem, not against how the task or kickoff asks
you to build it.

- Don't add a command, flag, option, enum value, config key, `--json` field,
  network lookup, or new service unless the problem needs it. If the task asks
  for more, ask the human first and say what the smaller version would be.
- When the issue lists alternatives, pick the smallest one that solves it.

Example: "a second `winapp package --generate-cert` fails with Access is
denied" -> replace the file, or say why it couldn't and what to do next. Don't
add an `--if-exists` mode.

### Pull requests and issues

Ask before opening a PR or filing an issue unless the user asked for one.

Write PR bodies and issues so anyone on the team, including someone who joined
this week, understands them in one read. Follow Plain language above and
`.github/PULL_REQUEST_TEMPLATE.md`. Keep only what helps the reader understand
the change; cut everything else.

1. **What and why:** what changes for the user, and why, in simple words.
2. **Before / after:** screenshots of the same command on `main` and on the
   branch. For CLI output, run
   `.\scripts\capture-terminal.ps1 -Command 'winapp ...' -Output after.png`.
   For multi-step flows or output that changes over time, record a video
   instead: `-Video -Output flow.mp4 -Command 'step 1', 'step 2'`. For UI
   changes, use `winapp ui screenshot` or `winapp ui record` on the app. Long,
   static output reads better as text in a collapsed `<details>` block than as
   a video. If you can't capture (for example, a cloud agent with no desktop),
   paste the text output instead. Skip this only when nothing a user runs or
   sees has changed.
3. **Not tested / risks:** what you could not verify, or "None".

Do not list every file, every edge case, or review history. If reviewers need
design reasoning or rejected alternatives, put a few lines in the collapsed
**Notes for reviewers** section at the bottom of the template, not in the main
body or in separate comments.

An issue is: the problem in simple words, the smallest repro
(command -> actual -> expected), and the winapp version.

### What blocks a PR

Only these block a merge:

- Wrong output, a crash, data loss, or a broken build or install.
- A break of a published contract (see Compatibility boundary).
- An in-scope security issue. winapp is a local dev tool that runs as the user.
  An attacker who can already write the user's files, environment, PATH, or
  config is out of scope, unless winapp is running a step as administrator. A
  security finding must name a realistic attacker, what they control, and what
  they gain. Drop it if they could already do the same thing another way, or if
  the effect isn't harmful. If the attack is unlikely and the fix means
  redesigning the feature, file a follow-up issue instead of blocking, unless
  it would leak signing keys or secrets or run code on other people's machines.
- A new public command with no tests.

A defect that needs two or more unusual conditions doesn't block: a Windows
API failing that normally succeeds, a device lost mid-run, two runs racing, a
value at the option's limit, or a hand-crafted file layout. File a follow-up
issue instead of fixing it in this PR. Data loss and in-scope security issues
still block. A condition the feature exists to handle isn't unusual: for an
audio recorder, unplugging headphones mid-recording is normal use.

Everything else is optional and must be labeled as optional. Reviews must not
ask for new commands, flags, config keys, output fields, or abstractions unless
they fix a blocking defect.

### Addressing review feedback

Applies to humans and agents, including automated PR loops and Copilot review
comments.

- Fix blocking findings with the smallest change, then reply in one line:
  "Fixed in <commit>: <what changes for the user>." The diff shows the rest, so
  don't restate it or list the tests and code you touched.
- For anything else, reply in one line ("Not changing in this PR: <reason>")
  and resolve the thread. Do not implement it. This includes bot nits, such as
  Copilot test-style comments and github-code-quality notes, that don't fail
  the build.
- Batch all fixes into one push. Run the full `pr-review` once per PR; after
  later pushes, run only its blocking-only delta check (did the fixes work, did
  anything new break).
- Don't post progress, status, or "here's what I did" comments. Update the PR
  body instead.
- Stop and ask a human before a fix adds a public command, flag, config key, or
  output field, adds a new service or abstraction, or grows the PR's diff by
  more than about half.
- Run at most two review-and-fix rounds. If blocking findings remain, stop and
  hand the PR to a human with a short summary.

## Compatibility boundary

Backward compatibility starts at the latest supported published release, not an
earlier commit, review round, current PR implementation, or unreleased release
work. Before adding or requesting an alias, fallback, migration path, legacy
branch, or compatibility abstraction, name all three:

1. The supported published version that contains the behavior.
2. The public contract or persisted user data that depends on it.
3. A real external consumer that would break.

If any cannot be named, replace the unreleased behavior cleanly instead of
preserving it with a shim. The only exception is a preview contract the project
has publicly committed to support.

## Big picture

Two main components:
- **src/winapp-CLI** (C#/.NET): The native CLI implemented with System.CommandLine. Key files: `Program.cs`, `Commands/*.cs` (e.g., `InitCommand.cs`, `PackageCommand.cs`). Build with `scripts/build-cli.ps1`.
- **src/winapp-npm** (Node): A thin Node wrapper/SDK and CLI (`cli.js`) that forwards most commands to the native CLI. Key helpers: `winapp-cli-utils.js`, `msix-utils.js`, `cpp-addon-utils.js`. Install with `npm install` inside `src/winapp-npm`.

## Developer workflows

```powershell
# Build everything and generate autogenerated files
# You can pass -SkipTests, -SkipMsix, and/or -SkipNpm to speed up the build when those pieces are not needed
.\scripts\build-cli.ps1

# Or build directly with dotnet
dotnet build src/winapp-CLI/winapp.sln -c Debug

# Run native CLI in-tree
dotnet run --project src/winapp-CLI/WinApp.Cli/WinApp.Cli.csproj -- <args>

# Build the NuGet packages. -SkipCliPackage builds only the UI Automation libraries, which need
# no published CLI and so pack in seconds; without it the CLI tools package is built too and
# artifacts/cli must already hold an x64 + arm64 publish.
.\scripts\package-nuget.ps1 -SkipCliPackage

# Update npm package after CLI changes
cd src/winapp-npm && npm run build              # builds C# CLI + copies to npm bin
cd src/winapp-npm && npm run build-copy-only    # copies already-built Release binaries

# Node package development
cd src/winapp-npm && npm install
node cli.js help

# Always call the build script at the end to ensure everything builds
.\scripts\build-cli.ps1

# Produce packages first, then validate them without republishing or deleting artifacts.
# Keep artifacts\cli and artifacts\nuget from the same build and source revision.
.\scripts\build-cli.ps1 -SkipTests -SkipDocs
.\scripts\build-cli.ps1 -OnlyTests -UseExistingArtifacts
```

`src\winapp-npm\src\winapp-commands.ts` is ignored generated output. Change the
CLI commands or `src\winapp-npm\scripts\generate-commands.mjs`, not that file.
Standalone npm compile, watch, and test commands regenerate it from an available
CLI binary. With no binary, they build and run the Debug CLI using the .NET SDK,
so fresh-checkout npm development requires Windows and .NET as well as Node.
The repository build extracts its current CLI schema explicitly and skips these
npm pre-hooks to preserve that schema. Schemas under `artifacts\` are also ignored;
never commit generated wrappers or schemas. `docs\npm-usage.md` is a hand-written
guide, and its TypeScript examples are checked against the public API by npm tests.

To measure which plugin skills Copilot CLI loads (and the tokens it uses) for realistic prompts, run the local agent benchmark: `pwsh benchmarks\agents\run.ps1 -Plan`. See [`benchmarks/agents/README.md`](benchmarks/agents/README.md).

To measure whether the plugins help Copilot build complete, working WinUI apps (build, launch, requirements, quality checks, design), run the app benchmark: `cd benchmarks\apps; npm ci; npm run bench -- --scenario calc --agent "barebones,cli-only,cli-plus-skills" --dry-run`. Trials cost real AI credits and take minutes each. See [`benchmarks/apps/README.md`](benchmarks/apps/README.md).

### Running tests on a Microsoft corporate machine

`api.nuget.org` is **not reachable** from corp machines. Any test that downloads a package
(anything touching `Microsoft.Windows.SDK.BuildTools`, so most of `PackageCommand`,
`SignCommand` and `MsixService` coverage) fails with:

```
Failed to install Microsoft.Windows.SDK.BuildTools: The SSL connection could not be established
```

**This is a known limitation, not a flaky test and not a transient outage.** Do not dismiss a
failure on these grounds and do not re-run hoping it passes.

`NugetService` resolves its package sources from the standard `nuget.config` hierarchy (rooted at
the working directory), so pointing it at a reachable mirror is a config change, not an
environment-variable override. Add a mirror of nuget.org to your user-level
`%APPDATA%\NuGet\NuGet.Config` — the corporate proxy works and needs no token:

```xml
<add key="azure-default" value="https://packagefeedproxy.microsoft.io/nuget/v3/index.json" protocolVersion="3" />
```

The repo-root `nuget.config` deliberately declares no `<packageSources>`, so that user-level source
is inherited by both `dotnet restore` and the CLI's own package downloads.

The live-feed integration tests in `NugetServiceTests` pin themselves to an isolated config so they
can't inherit a machine that has nuget.org disabled. Point them at the same mirror:

```powershell
$env:WINAPP_TEST_NUGET_SOURCE = 'https://packagefeedproxy.microsoft.io/nuget/v3/index.json'
```

Confirm the mirror answers before spending time on a long run:

```powershell
Invoke-RestMethod 'https://packagefeedproxy.microsoft.io/nuget/v3/index.json'
```

If you need the `pde-oss_Internal` feed itself (the one CI restores from), it requires a token:

```powershell
$t = azureauth aad --resource 499b84ac-1321-427f-aa17-267ca6975798 `
    --client 872cd9fa-d31f-45e0-9eab-6e460a02d1f1 `
    --tenant 72f988bf-86f1-41af-91ab-2d7cd011db47 --output token
$env:VSS_NUGET_ACCESSTOKEN = ($t | Select-Object -Last 1).Trim()
```

End-to-end tests that shell out to `dotnet add package Microsoft.WindowsAppSDK` need that feed to be
a registered source. If `nuget.org` is disabled and no internal feed is registered, they fail with
`[ERROR] - Failed to add Microsoft.WindowsAppSDK package reference`.

Do **not** fix this by adding a global package source — these tests run in `%TEMP%`, outside the
repo, so a repo-local `nuget.config` never applies to them, and a machine-wide registration is a
persistent change to a shared dev box. Instead point `APPDATA` at a throwaway directory holding
the repo's own feed config, which scopes the whole thing to the session:

```powershell
$feed = 'https://pkgs.dev.azure.com/microsoft/pde-oss/_packaging/pde-oss_Internal/nuget/v3/index.json'

# NuGet resolves its user-level config from %APPDATA%\NuGet\NuGet.Config, so redirecting APPDATA
# swaps in the repo's feed list without touching the real one.
$cfg = Join-Path $env:TEMP "winapp-nuget-$PID"
New-Item -ItemType Directory -Path "$cfg\NuGet" -Force | Out-Null
Copy-Item .pipelines\release-nuget.config "$cfg\NuGet\NuGet.Config"
$env:APPDATA = $cfg

# The Azure Artifacts credential provider needs the endpoint spelled out.
# VSS_NUGET_ACCESSTOKEN alone is NOT enough here - the service index returns 401 without this.
$env:VSS_NUGET_EXTERNAL_FEED_ENDPOINTS = @{
    endpointCredentials = @(@{ endpoint = $feed; username = 'docker'; password = $env:VSS_NUGET_ACCESSTOKEN })
} | ConvertTo-Json -Compress -Depth 5
```

`.pipelines/release-nuget.config` is the single source of truth for the feed URL — do not hardcode
it somewhere else. CI does the same thing less surgically, by copying that file over
`%APPDATA%\NuGet\NuGet.Config` on a throwaway agent.

Because `APPDATA` is redirected, run this in a dedicated shell and let it end with the run.

Note that the CLI's own package downloads read this same `nuget.config` hierarchy, so redirecting
`APPDATA` covers both them and anything that shells out to `dotnet`.

More generally: if something fails locally but passes in CI, the difference is configuration,
not luck. Check `.pipelines/templates/build.yaml` for the environment CI provides before
concluding a failure is environmental.

## Update affected user-facing documentation

Update docs or skills only when a reader's action changes or existing text
becomes false: a new or changed command, option, default, or `--json` field, a
documented example that now gives a different result, or a skill step an agent
would now get wrong. A clearer error or warning that prints its own next step
needs no docs. Most bug fixes, refactors, and internal changes need none. State
each fact once, on its canonical page, and link to it elsewhere. If you're
unsure, ask.

When you do change a page, read the whole page first, the way a user would.
Then:

- Put the new information where a reader would look for it. Rewrite the
  surrounding section if needed instead of appending another paragraph.
- Remove or shorten anything your change makes outdated or repetitive.
- Reread the page as a new user: is every part there for a reason, and can they
  find what they need without being overwhelmed? A page that grows with every
  PR is a sign that people append instead of edit.
- Prefer one short example over a paragraph of explanation.

The `Docs Update Check` workflow fails when a PR adds, removes, or changes a
command, option, or argument declaration (or `winapp.example.yaml`) without a
docs or skill change. If no docs are needed, add the `docs-not-needed` label (or
ask a maintainer to). Don't write docs only to pass the check.

Update only the surfaces that teach or expose the changed behavior. Never use
documentation to explain internal implementation details or review history.
Choose affected surfaces from:

- docs\usage.md
- docs\guides\
- samples\
- plugins\winapp\skills\
- README.md
- .github\plugin\marketplace.json (and .claude-plugin\marketplace.json)
- plugins\winapp\com.github.copilot\agents\

Add a page under `docs\` only when users need a new workflow or reference that
does not fit an existing canonical page.

## Sample & guide testing

Each sample under `samples/` has a self-contained **Pester 5.x** test file (`test.Tests.ps1`) that validates the corresponding guide workflow from scratch (Phase 1) and verifies the existing sample code still builds (Phase 2). Tests share infrastructure via `samples/SampleTestHelpers.psm1`.

### Running sample & guide tests locally

```powershell
# Run all sample tests
.\scripts\test-samples.ps1

# Run a specific sample
.\scripts\test-samples.ps1 -Samples dotnet-app

# Run with a locally built winapp npm tarball (package-npm.ps1 outputs to .\artifacts\)
.\scripts\test-samples.ps1 -WinappPath .\artifacts -Verbose

# Or pass a specific .tgz / a directory containing one (e.g., a CI artifact download)
.\scripts\test-samples.ps1 -WinappPath .\artifacts\npm -Verbose
```

### Writing a new sample & guide test

1. Create `test.Tests.ps1` in the sample directory (Pester naming convention)
2. Use `BeforeDiscovery` for skip logic (prerequisite checks run at discovery time)
3. Import shared helpers in `BeforeAll`: `Import-Module "$PSScriptRoot\..\SampleTestHelpers.psm1" -Force`
4. Accept `$WinappPath` and `$SkipCleanup` parameters via `param()` block
5. Phase 1 (`Context`): from-scratch guide workflow in a temp directory (scaffold, winapp init, build, cert, pack)
6. Phase 2 (`Context`): quick build of existing sample code to verify freshness
7. Add the sample name to the matrix in `.github/workflows/test-samples.yml`

#### Pester conventions for sample tests

- **`BeforeDiscovery`**: Set `$script:skip` using inline `Get-Command` checks (no module import). Pester evaluates `-Skip:$variable` during discovery, before `BeforeAll` runs.
- **`BeforeAll`**: Import `SampleTestHelpers.psm1`, install winapp, create temp directories. Guard with `if ($script:skip) { return }`.
- **`AfterAll`**: Clean up temp directories using `Remove-TempTestDirectory`.
- **`It` blocks**: Use `-Skip:$script:skip` for prerequisite gating. Use Pester `Should` assertions (`Should -Be 0`, `Should -Exist`, `Should -Not -BeNullOrEmpty`). When all setup happens in `BeforeAll` and depends on the prerequisite, you may apply `-Skip:$script:skip` to the enclosing `Context` instead.
- **Shared helpers**: `Invoke-WinappCommand` (throws on failure), `Test-Prerequisite` (returns bool), `New-TempTestDirectory`, `Remove-TempTestDirectory`, `Install-WinappGlobal`.

### CI integration

`Build and Package` publishes each CLI architecture and builds each DevTools engine
on its own runner (`build-parts`, `build-cli.ps1 -Stage Cli|Engine -Architecture`).
`build-artifacts` then combines them and creates every package (`-Stage Package`).
The default `-Stage All` still does everything in one run. Keep full git history in
these jobs so they all calculate the same build number and version. After the
packages are uploaded, the test suite, documentation validation, UI E2E, and (on PRs
and merge queue runs) sample tests start as independent jobs. The test suite uses
`-OnlyTests -UseExistingArtifacts`; it must not republish or delete the downloaded
CLI and NuGet packages.

PRs and merge groups that change only Markdown files in `docs\` or the repo root skip
every build and test lane and run only the docs port tests (`docs-tests`).
`docs\npm-usage.md` is checked by npm tests, and other files in `docs\` (such as
`winui-sample-index.schema.json`) are read by CLI tests, so changing them runs everything.

The ADO pipelines restore only from the internal `pde-oss_Internal` feed, which refuses most
nuget.org versions until they are about 7 days old. When a PR or merge group changes restore
inputs (`*.csproj`, `*.props`, `*.targets`, `nuget.config`), the `package-age`
job restores at the base and head commits and fails if the change adds a package version, direct
or transitive, published to nuget.org less than 7 days ago. Run it locally with
`.\scripts\test-package-age.ps1 -BaseRef origin/main`.

CI runs `-TestSuite Cli -CliShard 1`, `-CliShard 2`, `-CliShard 4`,
`-TestSuite Auxiliary`, and `-TestSuite UIAutomation` on separate runners, never
concurrently in one workspace. Together with the native integration shard below,
they cover the default `All` suite.
Auxiliary owns Node unit tests, analyzer tests/stand-down, and both Pester suites.
All three CLI lanes prepare the Node CLI needed by integration tests, but do not
rerun Node unit tests.

`validate-devtools` starts without waiting for the build. It runs the native
security/ABI/protocol and inspector tests in a separate output directory, and
runs managed binding/startup-hook contracts on .NET 8 and 10. It never writes
`artifacts\cli`; `validate-docs` checks the shipped engine payload in the downloaded
CLI. The real native-element capture lifetime gate remains in the
interactive UI job. Both jobs are required by `build-and-package`.

`scripts\test-managed-devtools.ps1` runs the headless managed contracts with a
test-only, app-local Windows App Runtime; it does not install a runtime or change
the desktop lifetime gate. Restore, build, discovery and execution each retain
bounded phase logs under `artifacts\TestResults\devtools`. The validation job
uploads partial results even on failure or cancellation.

`scripts\test-cli-shard.ps1` partitions the CLI suite into four disjoint sets:
native integration tests (shard 3, in `validate-devtools` after its fixture build),
package-command and perf-fixture tests (shard 1), end-to-end tests and the slowest
one-at-a-time classes (shard 4), and all remaining tests (shard 2).
The native lane sets `WINAPP_NATIVE_TEST_FIXTURE` to its freshly built dispatcher
fixture; ordinary artifact-reuse lanes do not build or require native test fixtures.
New tests always enter one shard. Each invocation requires at least one executed test,
accounts for every discovered case in TRX (including intentional skips), and
checks its unique TRX/coverage outputs. Keep the combined
`test-results` artifact and union source-line coverage across reports; do not
average shard percentages or double-count shared source lines.

Sample & guide tests use the reusable `.github/workflows/test-samples.yml`
matrix with `npm-package` and `nuget-packages` from the same run. Manual sample
runs still build their own packages and support selecting one sample. Sample
results are uploaded as JUnit XML via Pester's `TestResult` configuration.

The `e2e-test-ui` job also runs `tests\project-references`: real builds of
packaged WinUI apps that reference other projects. Run it locally after changing
how `winapp run` or `winapp package` build .NET projects; see its README.

Keep `build-and-package` and `test-samples-result` as top-level aggregate check
names for branch protection. They must fail on failures, cancellations, and
unexpected skips, not just test failures. `metrics` only reports, so
`build-and-package` does not wait for it. Metrics join package artifacts with
the validation job's TRX and coverage reports; never report zero tests just
because the packages were uploaded first. Publish combined test results even
when validation fails on main, but promote metrics to the main baseline only
after successful validation. Each job owns a distinct artifact name and
overwrites only that artifact on rerun; preserve other jobs' artifacts for
partial reruns. Fork PR code runs only with the PR's
token; the privileged comment workflow reads metrics as data, never executes it.

## Where to look first

| Area | Key files |
|------|-----------|
| CLI commands | `src/winapp-CLI/WinApp.Cli/Commands/*.cs` |
| Services | `src/winapp-CLI/WinApp.Cli/Services/*.cs` |
| Node CLI | `src/winapp-npm/cli.js`, `winapp-cli-utils.js` |
| Config example | `winapp.example.yaml` |
| CLI schema | `winapp --cli-schema`; command definitions in `src/winapp-CLI/WinApp.Cli/Commands/` |
| Shipped agent skills | `plugins/winapp/skills/` |
| Plugin (Copilot, Claude, Codex, Antigravity) | `plugins/winapp/` |
| Copilot-specific plugin components | `plugins/winapp/com.github.copilot/` |
| Plugin marketplaces | `.github/plugin/marketplace.json`, `.claude-plugin/marketplace.json` |
| Samples | `samples/` (electron, cpp-app, dotnet-app, etc.) |
| ADO pipelines | `.pipelines/` — see [`.pipelines/README.md`](.pipelines/README.md) |

### Editing the ADO pipelines

Agent setup (.NET, Node, internal feeds and their auth) is shared via
`.pipelines/templates/build-env.yaml`. Change it there, not in each pipeline.

1ES **release jobs cannot check out the repo**, so any step inside a `templateContext.type:
releaseJob` job cannot call a `.ps1` from the working tree. It *can* still share logic via a
YAML `- template:` reference, because templates are expanded at compile time — that is how
`release.yml`'s Build-stage preflight and its `Release_GitHub` job share
`templates/release-assets.yaml`. Prefer that over
duplicating inline script between the two.

`.pipelines/release.yml` both ships releases (from `rel/v*`) and rehearses one weekly (from
`main`). Every publishing action is gated on `startsWith(variables['Build.SourceBranch'],
'refs/heads/rel/v')` — derived from the branch, not a parameter, because Azure DevOps compiles
scheduled and triggered runs with parameter *defaults*. If you add a publishing step, gate it the
same way, and write the condition as a positive test for `rel/v*` so it fails closed.

## CLI command semantics

Run `winapp --cli-schema` for the complete command tree. If the CLI is not built,
read the command definitions under `src\winapp-CLI\WinApp.Cli\Commands\`.

## Quick change checklist

- **Adding a new CLI command**: Implement in C# under `Commands/`, register in `HostBuilderExtensions.cs`, inject into `WinAppRootCommand`, update `src/winapp-npm/cli.js` if needed.
- **Changing command descriptions**: Edit the description string in the command's constructor.
- **Changing CLI commands/workflows**: Update the relevant hand-written skill in `plugins/winapp/skills/` only if an agent following it would now do the wrong thing.
- **After C# CLI changes**: Run `cd src/winapp-npm && npm run build` to update npm package binaries.
- **Updating package versions**: Edit `winapp.example.yaml`.

## Integration points

- **NuGet**: Packages downloaded to NuGet global cache. Local `.winapp` folder contains generated headers and libs only. 
- **Build Tools**: makeappx.exe, signtool.exe, makepri.exe, etc. Auto-downloaded by the `tool` command or when commands that need them are invoked.
- **CppWinRT**: Generated headers in `.winapp/generated/include`. Response file at `.cppwinrt.rsp`.

## Documentation and skill maintenance

`scripts/generate-llm-docs.ps1` writes the built CLI's schema to
`artifacts\docs\cli-schema.json` and synchronizes plugin versions by default.
There is no tracked schema snapshot. `docs\npm-usage.md` is maintained by hand;
use the installed npm package's declarations for the exhaustive API surface.

The files under `plugins/winapp/skills/` are the hand-authored, shipped plugin
skills shared by GitHub Copilot and Claude Code. Edit these files directly.

The single plugin under `plugins/winapp/` conforms to the
[Agent Plugins 1.0 specification](https://agent-plugins.org/specification):

```text
plugins/winapp/
├── plugin.json                 # portable Agent Plugins 1.0 manifest ($schema + metadata only)
├── skills/<skill>/SKILL.md     # portable Agent Skills (fixed location)
├── com.github.copilot/
│   └── agents/winapp.agent.md  # Copilot-specific component
├── .claude-plugin/plugin.json  # Claude Code manifest (Claude is not an Agent Plugins client)
├── .antigravity-plugin/plugin.json  # Antigravity manifest (Antigravity reads it instead of plugin.json)
└── assets/logo.png             # Antigravity logo
```

`plugin.json` uses the closed Agent Plugins schema, so it must contain **only**
`$schema`, `name`, `version`, `description`, `author`, `homepage`, `repository`,
`license`, `keywords`, and `extensions`. Component paths are auto-discovered and
must not be declared there — adding fields like `agents` or `skills` back to it
breaks schema conformance. Claude Code has no `com.github.copilot/` awareness, so
`.claude-plugin/plugin.json` points its `agents` field at the same file rather than
duplicating it.

Antigravity installs each plugin root (`plugins/winapp`, `plugins/winui/agent-plugin`)
from its `.antigravity-plugin/plugin.json`, with the same `skills/` folder. It loads
agents only from `agents/`, which Copilot doesn't read for Agent Plugins manifests, so
Antigravity gets the skills only. Keep `name`, `version`, `author`, `license`,
`homepage`, and `repository` in that manifest equal to the root `plugin.json`.

Both hosts are listed through their marketplaces (`.github/plugin/marketplace.json`,
`.claude-plugin/marketplace.json`). The repo-root `plugin.json` is deliberately kept in
the **legacy** Copilot manifest format (no `$schema`) so that
`copilot plugin install microsoft/WinAppCli` and the awesome-copilot listing keep
resolving the repo as a plugin; adding `$schema` there would make its nested
`skills`/`agents` paths unknown fields that clients must ignore.
`generate-llm-docs.ps1` keeps every manifest's `version` field, winapp and WinUI alike, in
sync with `version.json`; the list is in `scripts/plugin-version-manifests.ps1`, and
`validate-llm-docs.ps1` fails on drift. Never set a plugin version by hand.

`scripts/validate-plugin-package.ps1` enforces all of the above: the closed manifest
schema, the plugin name constraints, the Copilot agent's location, the Claude `agents`
pointer resolving to a real file, the repo-root shim staying legacy, and each plugin
root's `.antigravity-plugin/plugin.json` (Antigravity's closed schema, the fields its
Marketplace requires, a logo inside the plugin, a `README.md` next to it, and identity
fields matching `plugin.json`). It warns when a `SKILL.md` body is over 24,000 bytes,
because Antigravity drops the rest. For every plugin
root under `plugins/` (any folder holding `plugin.json` and a `skills/` folder, such as
`plugins/winapp` or `plugins/winui/agent-plugin`) it also checks:

- **Errors:** each `skills/<id>/SKILL.md` exists with `name` and `description`; `name`
  equals the folder name and follows Agent Skills naming rules; description is at most
  1024 characters; every `SKILL.md` under `plugins/` sits at `<plugin root>/skills/<id>/`;
  relative links (and inline-code `references/`, `scripts/`, `assets/` paths) resolve to
  files inside the same plugin — use a full `https://` URL for repo docs, and name the
  owning skill for cross-skill paths (`` `winui-packaging`'s `references/x.md` ``);
  `winapp …` lines in fenced code blocks of skills and agents (including host wrappers in
  outer `agents/` folders) use command paths from a current CLI schema when
  `-CliSchemaPath` is supplied, plus the npm wrapper's `node` subcommands.
- **Warnings:** descriptions over 300 characters (`$DescriptionWarnChars`).
- **Report:** approximate token sizes per skill and agent, also written to the GitHub
  Actions job summary.

Structural checks need no build output, so run them directly while editing plugin files:

```powershell
.\scripts\validate-plugin-package.ps1
```

`validate-llm-docs.ps1` extracts a fresh schema from the built CLI and passes it to
the plugin validator, so the post-build CI job also checks command examples. Run
`.\scripts\validate-llm-docs.ps1` locally after building, or pass
`-CliSchemaPath .\artifacts\docs\cli-schema.json` to the plugin validator.
`Plugin Check` (`.github/workflows/plugin-check.yml`) runs structural checks on PRs
without waiting for a CLI build, skipping quickly when no plugin-related file changed.

`Plugin Check` also lints every plugin root with vally, the check Awesome Copilot runs
before it accepts a plugin listing update. It is stricter than the validator: each
`SKILL.md` must be at most 500 lines, and its relative links must stay inside its own
skill folder, so name another skill in plain text (`` `winapp-performance` ``) instead of
linking to its `SKILL.md`. Move long sections into the skill's `references/` folder. Run it
locally with:

```powershell
npm ci --prefix scripts/vally --ignore-scripts
node scripts/vally/lint-skills.mjs
```

Keep `@microsoft/vally` in `scripts/vally/package.json` at the version Awesome Copilot pins.

## C# service architecture guidelines

### File size limits

Line counts are signals to inspect cohesion, not extraction requirements. Around
500 lines is a useful prompt to check readability; around 800-1,000 lines deserves
an explicit cohesion review. Never extract solely to hit a line target. Keep one
cohesive implementation together when splitting it would create wrappers,
indirection, or scattered state.

### Service patterns
Use the appropriate pattern for new code:

| Pattern | When to use | Example |
|---------|------------|---------|
| **DI service** | Stateful logic or logic with dependencies; a concrete class can be registered directly | `PriService` |
| **Interface** | Multiple implementations, an established contract, or a necessary substitution/test boundary | `IPriService` |
| **Static helper** | Pure functions, no DI needed | `PeHelper`, `MrtAssetHelper` |
| **Data document** | Wraps a file/data format with typed access | `AppxManifestDocument` |
| **Partial class** | Splitting a large service with tight internal coupling | `MsixService.Runtime.cs` |

### Separation of concerns

- Organize around cohesive responsibilities, not one-caller layers.
- Prefer one cohesive implementation over several wrappers that only forward to
  one another.
- Extract shared logic when it creates a real reusable boundary or prevents
  meaningful duplication.
- Do not extract a method group merely because it uses only a few of a service's
  dependencies.

### XML handling
- **Use `XDocument` / `XElement`** (System.Xml.Linq) for structured XML manipulation — never regex
- Regex is acceptable ONLY for: pre-parse placeholder replacement (`$targetnametoken$`), raw text scanning before XML is valid
- Use `AppxManifestDocument` for AppxManifest.xml operations — it provides typed access and namespace-aware queries
- When adding new manifest manipulation, add methods to `AppxManifestDocument` rather than writing regex in consuming code

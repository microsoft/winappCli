---
name: uwp-to-winapp
description: "Use immediately when migrating, porting, or converting a C# UWP app to WinUI 3 or the Windows App SDK, including projects using Windows.UI.Xaml or UWP Package.appxmanifest files. C++/WinRT and Visual Basic UWP migrations are out of scope."
---

# UWP to WinApp migration

Preserve the application; do not redesign it. Keep every page, control, resource, helper, and navigation destination unless authoritative platform evidence proves that WinUI 3 has no desktop equivalent. Preserve consumed values, events, bindings, asynchronous completion, errors, and lifetime behavior; empty shims are not replacements.

Use `winapp migrate uwp` for conversion, TODO bookkeeping, and development. Machine acceptance, surface binding, and source/UIA comparison are not part of this product. Do not invoke raw `winapp run`, `winapp build`, or `winapp ui`. The tool owns report facts and development process identity; the agent owns source understanding and target implementation. Keep app-specific adapters in the migrated solution, not in the migration tools.

The order is **mechanical conversion -> parallel first-pass TODO implementation -> integrated build/run -> implementation review and honest handoff**. Complete the first implementation pass for every current TODO before any target build or launch. This is an implementation-order constraint, not a surface plan, proof binding, source baseline, or acceptance checkpoint.

Normal development observations do not prove app equivalence. Behavioral, pixel, lifecycle, restoration, timing, pointer-input, accessibility-quality, and business-logic equivalence remain separate validation obligations, not permission to omit implementation.

Use `winapp --version` and the relevant command's `--help` to inspect the installed CLI. Let the tool validate artifact versions and report missing prerequisites; do not hand-edit mechanically owned report fields or derived evidence.

## Read migration knowledge on demand

| When | Reference |
|---|---|
| A source package or project cannot be used unchanged | [Dependency replacements](references/dependency-contracts.md) |
| The source declares protocol or file activation | [Activation routing](references/activation-contracts.md) |
| Window ownership, XAML, collections, or hosted controls behave differently after conversion | [Platform differences](references/platform-semantic-differences.md) |

## 1. Create or refresh the deterministic target

Identify the exact entry UWP `.csproj` and pass its containing project directory to `create`. The directory must contain exactly one top-level C# UWP `.csproj`; manifest-only input is not supported. The source project does not need to build or launch. Do not substitute a solution or unrelated repository root.

For a new target:

```powershell
winapp migrate uwp create "<source-project-directory>" --output "<target>"
```

The tool follows literal conditional/transitive project references within the closest source Git workspace; without Git, only the entry directory is in scope. Use `--source-workspace "<directory>"` to explicitly include intended siblings or cross-repository projects. It does not scan every workspace project or run the source. Supported C# and UWP/XAML libraries are already prepared as independent projects under `.migration-projects`; inspect their source-to-target mappings, file inventories and remaining-work facts in `UWMIG003`/`UWMIG018` rather than porting the whole library again or merging its code into the application. Retained conditions, Choose branches and reference metadata are not instructions to activate every branch. Unsupported dependencies and custom build logic still require a real implementation, not a feature-shaped stub.

Supported literal shared-file references already have project-owned copies under `.migration-files/<workspace-relative-path>`, with original logical paths, conditions and item ownership retained. Inspect `sharedFileItems` and remaining-work facts rather than copying all shared folders or adding broad SDK globs. Expressions, unsafe paths, ambiguous resource identities and custom source build controls still require explicit repair; preserved conditional candidates are not proof that all configurations were evaluated.

For an existing target, refresh mechanically owned evidence:

```powershell
winapp migrate uwp verify "<target>"
```

For a selected development context, use `verify --configuration Release --architecture x64` and the relevant `--runtime`, `--framework` or repeatable `--property Name=Value` options. Read the recorded evaluation scope: an actual evaluated reference and a candidate-only ownership check are different. Verification does not build, perform build-time framework/platform negotiation, or cover all configurations; no new mandatory build profile is required.

Use `decide-project-item` for report-declared project-item decisions.

## 2. Complete the first TODO implementation pass

Start with the TODO index, then use each relevant item's `showCommand` to read its original detection facts, candidate strategies, risks, forbidden shortcuts, and completion checks before implementing its repair. Strategies are non-exhaustive; choose a source-preserving implementation rather than forcing a suggested approach. Do not build the target or its libraries to discover the initial repair scope.

```powershell
winapp migrate uwp todo status "<target>"
winapp migrate uwp todo show "<target>" "<todo-id>"
```

`status` and `show` return bounded JSON pages. Read one page per tool invocation and follow `nextCommand` while `hasMore` is true; do not loop through or concatenate multiple pages in one shell response, which can exceed the host's output limit again. A preview or the first page is not the complete guidance. Entries identify original JSON paths; oversized strings continue as `text` parts with UTF-16 `textOffset` and `textLength`. If a cursor becomes stale after report/history changes, restart that read without `--cursor`. Do not dump the entire report to retrieve TODO guidance.

Use multiple subagents concurrently for independent first-pass repair groups when the host supports delegation. Partition by disjoint file/touch/conflict sets, not one agent per TODO: overlapping TODOs and shared contracts must have one owner. Give every child its TODO IDs, owned files, shared interface decisions, and `showCommand` entries for all related guidance pages. Explicitly prohibit target/library build, launch, or UI operations during this pass. Keep shared project/resource/startup edits under one owner, and do independent parent-owned work while children run. If the host cannot delegate or no groups can safely run independently, keep the same first-pass-before-build order with one owner.

Children return actual source changes, covered TODO IDs, remaining blockers, and unverified obligations; they must not claim build/runtime success without running it. Wait for all first-pass work, integrate it, review cross-file contracts, and record only the implementations actually completed. Resolve unfinished app-owned work before building; do not mark it implemented just to open the gate.

```powershell
winapp migrate uwp todo record "<target>" "<todo-id>" --outcome implemented --summary "<source change; not yet build/runtime verified>" --evidence "<source-path>"
winapp migrate uwp todo status "<target>"
```

The first `dev build` or `dev run`, including `--debug-output`, is blocked until every current TODO is implemented, including recommended/optional items and obligations discovered before that attempt. `pendingFirstPass: 0` means the implementation-order prerequisite is satisfied, not that the app is correct. Parents should own integration and final bookkeeping rather than letting children declare the shared target ready.

`todo status` and `todo record` read implementation bookkeeping only: `verificationStatus: not-assessed` is not a pass or a failed verification. Do not create a surface plan, bind TODO surfaces, or collect canonical receipts.

Report schema `2.0` separates executable mechanical checks from source-contract review. `implementation-review` and its completion conditions are implementation/review guidance, not a requirement to build or produce acceptance evidence before recording the first pass. Preserve the `show` handoff for behavior that remains unexercised after implementation. When discovering an obligation, repeat `--affected-state` for relevant application/business states; these labels are descriptive context, not surface-plan IDs or generated UI assertions.

## 3. Build, debug, review and report implementation

After integrating and recording the entire first pass, run the common build, then launch and inspect the app.

```powershell
winapp migrate uwp dev build "<target>"
winapp migrate uwp dev run "<target>"
winapp migrate uwp dev ui "<target>" -- list-windows --json
winapp migrate uwp dev ui "<target>" -- inspect -w <target-hwnd> --json
```

Once the first allowed build/run attempt begins, normal iterative build/run/UI remains available even if it fails or later work reopens TODOs. Record actual failures against the existing TODO, repair them, and rebuild; `todo discover` is for a genuinely new migration obligation, not each compiler diagnostic. Preserve consumed behavior and finish known implementation work before the final review.

Use `dev run --debug-output` for foreground runtime diagnostics. Development commands save diagnostic logs without canonical proofs, automatic screenshots, comparison reports, or acceptance progress. If useful, request a target screenshot explicitly with `dev ui -- screenshot -w <target-hwnd> --output ".migration-evidence\development\target.png"`. It remains diagnostic evidence, not a canonical acceptance receipt.

Development JSON is a bounded diagnostic index, not the full output or a root-cause verdict. Follow `ResultPath` for complete diagnostic groups and `OutputPath`/`ErrorPath` for unchanged stdout/stderr, including warnings and exceptions; `--raw-output` prints the streams unchanged. Check omission/truncation flags. If only a tool-exit error such as `MSB3073` is reported, obtain the underlying compiler diagnostic before choosing a source repair; do not guess from the wrapper failure.

Report actual build/launch results, preserved source behavior, remaining TODOs, and unverified behavioral obligations. `todo record --outcome implemented` records implementation bookkeeping only. Do not invent a surface plan, rewrite pending verification as verified, or claim machine completion. Budget and no-progress stopping belong to the host.

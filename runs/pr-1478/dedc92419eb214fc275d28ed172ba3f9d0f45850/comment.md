<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `dedc924` · re-checked the changes since `efad443` · AI-generated, maintainers decide</sub>

This PR adds code fixes to the WinApp SDK analyzers, so the editor lightbulb, Fix All, and `dotnet format analyzers` can rewrite UWP namespaces (WUI0001 / WUI1001) and `Dispatcher.RunAsync` calls (WUI0003) to their WinUI 3 equivalents. Two minor findings remain open, and none block. The CLI isn't affected, so the live test on `efad443` was a smoke check of `winapp --version`. These analyzer changes weren't tested live, because the CI builds don't include the analyzer package.

<details><summary>Since the last review (`efad443` → `dedc924`)</summary>

The new commit fixes three earlier findings in the analyzer code fixes and adds tests for each. Namespace fixes now check that the target namespace exists. The priority fix writes the full name when the `using` is under `#if`. Removing a duplicate `using` keeps its trailing comment. The Dispatcher fix is also no longer offered when applying it would delete a comment inside a delegate wrapper or a reordered argument list.

| Earlier finding | Status |
|---|---|
| F1 · Composition fix can break mixed code | still open: the Composition mapping is unchanged ([`UwpNamespaceCodeFixProvider.cs:43`](https://github.com/microsoft/winappCli/blob/dedc92419eb214fc275d28ed172ba3f9d0f45850/src/winapp-Analyzer/Microsoft.WindowsAppSDK.Analyzers.CodeFixes/UwpNamespaceCodeFixProvider.cs#L43)) |
| F2 · Namespace fix can point at a namespace WinUI 3 doesn't have | ✅ fixed: when WinUI is referenced, the fix is offered only if the target namespace exists. `using Windows.UI.Xaml.Controls.Maps;` stays unchanged ([`UwpNamespaceCodeFixProvider.cs:348`](https://github.com/microsoft/winappCli/blob/dedc92419eb214fc275d28ed172ba3f9d0f45850/src/winapp-Analyzer/Microsoft.WindowsAppSDK.Analyzers.CodeFixes/UwpNamespaceCodeFixProvider.cs#L348)) |
| F3 · Optional: the `using` insertion is hand-written | still open: the insertion code wasn't changed ([`CodeFixHelpers.cs:198`](https://github.com/microsoft/winappCli/blob/dedc92419eb214fc275d28ed172ba3f9d0f45850/src/winapp-Analyzer/Microsoft.WindowsAppSDK.Analyzers.CodeFixes/CodeFixHelpers.cs#L198)) |
| F4 · Dispatcher fix can write a Debug-only short name | ✅ fixed: the short name is used only when a `using` outside any `#if` brings it into scope. Otherwise the fix writes the full name, with `global::` when needed ([`CodeFixHelpers.cs:166`](https://github.com/microsoft/winappCli/blob/dedc92419eb214fc275d28ed172ba3f9d0f45850/src/winapp-Analyzer/Microsoft.WindowsAppSDK.Analyzers.CodeFixes/CodeFixHelpers.cs#L166)) |
| F5 · Removing a redundant UWP `using` also deletes a comment on the same line | ✅ fixed: the trailing comment moves to the next kept line ([`UwpNamespaceCodeFixProvider.cs:239`](https://github.com/microsoft/winappCli/blob/dedc92419eb214fc275d28ed172ba3f9d0f45850/src/winapp-Analyzer/Microsoft.WindowsAppSDK.Analyzers.CodeFixes/UwpNamespaceCodeFixProvider.cs#L239)) |
</details>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 2 minor finding(s)</summary>

- **Composition fix can break mixed code.** `using Windows.UI.Composition;` plus `static Visual Create(Windows.UI.Composition.Compositor c) => c.CreateContainerVisual();`. After the WUI1001 fix, `Visual` means `Microsoft.UI.Composition.Visual`, so the build fails with CS0029. This is worth a follow-up issue or a documented limitation. [`UwpNamespaceCodeFixProvider.cs:43`](https://github.com/microsoft/winappCli/blob/dedc92419eb214fc275d28ed172ba3f9d0f45850/src/winapp-Analyzer/Microsoft.WindowsAppSDK.Analyzers.CodeFixes/UwpNamespaceCodeFixProvider.cs#L43) <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
- **Optional: the `using` insertion is hand-written.** About 250 lines decide where `using Microsoft.UI.Dispatching;` goes, which Roslyn's `Simplifier` and `ImportAdder` already do. One visible effect: the new `using` lands above `using System;`. It also lands at file scope even when the file keeps its usings inside the namespace. [`CodeFixHelpers.cs:198`](https://github.com/microsoft/winappCli/blob/dedc92419eb214fc275d28ed172ba3f9d0f45850/src/winapp-Analyzer/Microsoft.WindowsAppSDK.Analyzers.CodeFixes/CodeFixHelpers.cs#L198) <!-- finding F3 -->
  - [ ] 👍 useful <!-- wr-rate 3 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 3 down -->
  - [ ] 😕 unsure <!-- wr-rate 3 unsure -->
</details>

#### What changed in the code
<sub>From the review of `efad443` · This PR's components and flow are the same; the new commit only refines edge cases inside the code fixes.</sub>
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_script["package-nuget.ps1"] --> b_an["Analyzers project<br/>builds the DLL and packs the NuGet"]
    b_an --> b_pkg["WinUIAnalyzer NuGet<br/>analyzer DLL + stand-down .targets"]
    b_pkg --> b_ide["IDE / dotnet build<br/>shows WUI0001, WUI0003, WUI1001"]
    b_ide --> b_dev["Developer fixes each one by hand"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_script["✏️ package-nuget.ps1<br/>packs the new Package project"] --> a_pk["🆕 Package project<br/>packs both DLLs"]
    a_an["✏️ Analyzers project<br/>no longer packs"] --> a_pk
    a_cf["🆕 CodeFixes project<br/>UWP namespace + Dispatcher fixers"] --> a_pk
    a_pk --> a_pkg["✏️ WinUIAnalyzer NuGet<br/>+ CodeFixes DLL, .targets also removes it"]
    a_pkg --> a_ide["IDE / dotnet build<br/>shows WUI0001, WUI0003, WUI1001"]
    a_ide --> a_fix["🆕 Lightbulb, Fix All,<br/>dotnet format analyzers"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
  class a_pk,a_cf,a_fix new
  class a_script,a_an,a_pkg chg
```

<details><summary><b>How it flows</b> · 🆕 the IDE or dotnet format asks the new code fixes for a fix · 🆕 usings and Dispatcher calls are rewritten automatically</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant Dev as Developer
  participant IDE as IDE / dotnet
  participant An as WinUI analyzer
  Dev->>IDE: build a project ported from UWP
  IDE->>An: analyze code
  An-->>IDE: WUI0001 / WUI1001 (UWP using), WUI0003 (Dispatcher)
  IDE-->>Dev: warnings, no fix offered
  Dev->>Dev: edit every using and Dispatcher call by hand
```

**After · this PR**

```mermaid
sequenceDiagram
  participant Dev as Developer
  participant IDE as IDE / dotnet format
  participant An as WinUI analyzer
  participant Fix as 🆕 Code fixes
  Dev->>IDE: build a project ported from UWP
  IDE->>An: analyze code
  An-->>IDE: WUI0001 / WUI1001 (UWP using), WUI0003 (Dispatcher)
  IDE->>Fix: 🆕 ask for a fix (lightbulb, Fix All, dotnet format analyzers)
  Fix-->>IDE: 🆕 Microsoft.UI.* usings, DispatcherQueue.HasThreadAccess / TryEnqueue
  IDE-->>Dev: 🆕 code rewritten; awaited RunAsync left for manual edit
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

When you move a UWP app to WinUI 3, the WinUI analyzer package already warned about old code, such as `using Windows.UI.Xaml;` or `Dispatcher.RunAsync(...)`, but you had to fix every warning by hand. This PR adds automatic fixes to the same NuGet package. In Visual Studio you can click the lightbulb, or apply the fix everywhere at once. From the command line, `dotnet format analyzers --diagnostics WUI0001 WUI0003 WUI1001` does the same. The fixes switch old `using` lines to their `Microsoft.UI.*` names and turn `Dispatcher` calls into `DispatcherQueue` calls. They skip cases where the rewrite could change behavior, such as an awaited `RunAsync`.
</details>

#### Before → after · recorded live
<sub>Recorded on `efad443` · The CLI is unchanged since the recorded run.</sub>
⏸️ Not run: this PR changes only the `Microsoft.Windows.SDK.BuildTools.WinUIAnalyzer` NuGet package, and the CI builds available for live testing are the winapp CLI exe and MSIX, which don't include it. The 138 analyzer and code-fix tests and the NuGet package-content tests passed in CI.

#### Tested live (things CI doesn't check)
<sub>Tested on `efad443` · The new commit doesn't touch anything the earlier live checks ran.</sub>
| | Portable exe | MSIX install |
|---|---|---|
| `winapp --version` still runs on main and on the PR build (the CLI is unchanged) | ✅ | ✅ |
| Code fixes in an IDE or with `dotnet format analyzers` | – | – |

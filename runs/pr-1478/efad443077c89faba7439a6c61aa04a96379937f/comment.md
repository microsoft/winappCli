<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve. @zateutsch nothing required; 5 optional follow-ups below.

<sub>Reviewed `efad443` · tested with CI run 48899856599 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 5 minor finding(s)</summary>

- **Composition fix can break mixed code.** `using Windows.UI.Composition;` plus `static Visual Create(Windows.UI.Composition.Compositor c) => c.CreateContainerVisual();`. After the WUI1001 fix, `Visual` means `Microsoft.UI.Composition.Visual`, so the build fails with CS0029. This is worth a follow-up issue or a documented limitation. [`UwpNamespaceCodeFixProvider.cs:43`](https://github.com/microsoft/winappCli/blob/efad443077c89faba7439a6c61aa04a96379937f/src/winapp-Analyzer/Microsoft.WindowsAppSDK.Analyzers.CodeFixes/UwpNamespaceCodeFixProvider.cs#L43) <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
  <sub>Found by 1 of 2 review runs.</sub>
- **Namespace fix can point at a namespace WinUI 3 doesn't have.** `using Windows.UI.Xaml.Controls.Maps;` becomes `using Microsoft.UI.Xaml.Controls.Maps;`, which fails with CS0234. Smallest fix: when `Microsoft.UI.Xaml` is referenced, offer the fix only if the target namespace exists. [`UwpNamespaceCodeFixProvider.cs:252`](https://github.com/microsoft/winappCli/blob/efad443077c89faba7439a6c61aa04a96379937f/src/winapp-Analyzer/Microsoft.WindowsAppSDK.Analyzers.CodeFixes/UwpNamespaceCodeFixProvider.cs#L252) <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
  <sub>Found by 1 of 2 review runs.</sub>
- **Optional: the `using` insertion is hand-written.** About 250 lines decide where `using Microsoft.UI.Dispatching;` goes, which Roslyn's `Simplifier` and `ImportAdder` already do. A visible side effect: the new using lands above `using System;`, and at file scope even when the file keeps its usings inside the namespace. The other run considered this and cut it, judging that the simplifier would shorten names under a `#if DEBUG` using (see F4). [`CodeFixHelpers.cs:187`](https://github.com/microsoft/winappCli/blob/efad443077c89faba7439a6c61aa04a96379937f/src/winapp-Analyzer/Microsoft.WindowsAppSDK.Analyzers.CodeFixes/CodeFixHelpers.cs#L187) <!-- finding F3 -->
  - [ ] 👍 useful <!-- wr-rate 3 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 3 down -->
  - [ ] 😕 unsure <!-- wr-rate 3 unsure -->
  <sub>Found by 1 of 2 review runs.</sub>
- **Dispatcher fix can write a Debug-only short name.** The fix can write a short `DispatcherQueuePriority` name that only compiles in Debug. This happens when `using Microsoft.UI.Dispatching;` sits inside a namespace under `#if DEBUG`, because only file-level `using` lines are checked for `#if`. A follow-up issue is fine. [`CodeFixHelpers.cs:142`](https://github.com/microsoft/winappCli/blob/efad443077c89faba7439a6c61aa04a96379937f/src/winapp-Analyzer/Microsoft.WindowsAppSDK.Analyzers.CodeFixes/CodeFixHelpers.cs#L142) <!-- finding F4 -->
  - [ ] 👍 useful <!-- wr-rate 4 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 4 down -->
  - [ ] 😕 unsure <!-- wr-rate 4 unsure -->
  <sub>Found by 1 of 2 review runs.</sub>
- **Removing a redundant UWP `using` also deletes a comment on the same line.** For example, `using Windows.UI.Xaml; // TODO: port Window.Current` loses the TODO, while RULES.md says comments are preserved. [`UwpNamespaceCodeFixProvider.cs:202`](https://github.com/microsoft/winappCli/blob/efad443077c89faba7439a6c61aa04a96379937f/src/winapp-Analyzer/Microsoft.WindowsAppSDK.Analyzers.CodeFixes/UwpNamespaceCodeFixProvider.cs#L202) <!-- finding F5 -->
  - [ ] 👍 useful <!-- wr-rate 5 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 5 down -->
  - [ ] 😕 unsure <!-- wr-rate 5 unsure -->
  <sub>Found by 1 of 2 review runs.</sub>
</details>

#### What changed in the code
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
⏸️ Not run: this PR changes only the `Microsoft.Windows.SDK.BuildTools.WinUIAnalyzer` NuGet package, and the CI builds available for live testing are the winapp CLI exe and MSIX, which don't include it. The 138 analyzer and code-fix tests and the NuGet package-content tests passed in CI.

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `winapp --version` still runs on main and on the PR build (the CLI is unchanged) | ✅ | ✅ |
| Code fixes in an IDE or with `dotnet format analyzers` | – | – |

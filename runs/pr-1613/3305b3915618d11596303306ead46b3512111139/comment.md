<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can review and approve once the `e2e-test-ui` check finishes. @azchohfi nothing required.

<sub>Reviewed `3305b39` · re-checked the changes since `4233ae8` · AI-generated, maintainers decide</sub>

This PR fixes two wrong answers from `winapp ui wait-for <word> --gone` in Reactor apps (WinUI apps written in C# without XAML). In very large apps it now succeeds once the text is gone, where before it always timed out. When several elements share a C# variable name, it now lists them, where before it said "gone" while they were still on screen. The one earlier blocking finding is fixed in the code. That fix wasn't run live, because no approved CI build of this commit is available yet. The live recording and table below come from `4233ae8`.

<details><summary>Since the last review (<code>4233ae8</code> → <code>3305b39</code>)</summary>

The new commits apply `--type` and `--class-name` to the elements that share the C# name before refusing. If none of them matches, the word is searched as text, as on `main`. If one matches, the wait goes on. If more than one matches, the command still refuses. A new unit test covers each of these cases.

| Earlier finding | Status |
|---|---|
| `--gone` with `--type` fails when other elements share the C# name | ✅ fixed (code only): each shared-name element is now checked against `--type`, and UI Automation's slug lookup rejects a TextBlock for `--type Button`, so `wait-for uploadError --type Button --gone` reports "gone" as on `main` · [`DevToolsSelectorUiAutomation.cs:112`](https://github.com/microsoft/winappCli/blob/3305b3915618d11596303306ead46b3512111139/src/winapp-CLI/WinApp.Cli/Services/DevTools/DevToolsSelectorUiAutomation.cs#L112) |
</details>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 1 minor finding</summary>

- A shared-name element that has an AutomationId can match an unrelated control by substring, so the wait keeps running until it times out (it never reports a false "gone"). Example: two TextBlocks are both `var uploadError`, one of them has AutomationId `error`, and a Button is named "Clear error". `winapp ui wait-for uploadError --type Button --gone` times out instead of reporting "Element disappeared". This only happens with all four of those conditions together. Possible follow-up: look the AutomationId up by exact match only. [`DevToolsSelectorUiAutomation.cs:136`](https://github.com/microsoft/winappCli/blob/3305b3915618d11596303306ead46b3512111139/src/winapp-CLI/WinApp.Cli/Services/DevTools/DevToolsSelectorUiAutomation.cs#L136) <sub>New since `4233ae8`.</sub> <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
</details>

⏸️ Not run: no approved CI build exists for this commit yet, so this re-check is code-only. The live test and recordings below are from `4233ae8`.

#### What changed, for the user
<sub>From the review of `4233ae8` · This PR's user-facing change is the same; the new commits only fix the --type case.</sub>
![wait-for --gone on a shared C# name: main says it's gone, this PR lists the elements; with --type Button it now fails](https://github.com/microsoft/winappCli/blob/9186434b84bfb25d1f97b5cd6cc3fa8e109605ba/pr-1613/4233ae8-52646695106/r2-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: both commands print Element disappeared](https://github.com/microsoft/winappCli/blob/9186434b84bfb25d1f97b5cd6cc3fa8e109605ba/pr-1613/4233ae8-52646695106/r2-before-term.png?raw=true)

**After · this PR**

![PR: both commands list the two uploadError TextBlocks](https://github.com/microsoft/winappCli/blob/9186434b84bfb25d1f97b5cd6cc3fa8e109605ba/pr-1613/4233ae8-52646695106/r2-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>From the review of `4233ae8` · The new commits add a helper inside the same service; the components and the flow are unchanged.</sub>
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["winapp ui wait-for --gone"] --> b_sel["DevTools selector<br/>(C# name → element)"]
    b_sel --> b_shared["Shared C# name<br/>→ treated as text"]
    b_shared --> b_uia["UI Automation text search"]
    b_sel --> b_tree["Reactor visual tree<br/>(20k element limit)"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["winapp ui wait-for --gone"] --> a_gone["🆕 FindUnlessGone<br/>(--gone only)"]:::new
    a_gone --> a_sel["DevTools selector<br/>(C# name → element)"]
    a_sel --> a_shared["✏️ Shared C# name<br/>→ list the elements"]:::chg
    a_sel --> a_tree["Reactor visual tree<br/>(20k element limit)"]
    a_gone --> a_uia["UI Automation text search"]
    a_gone --> a_list["🆕 Full Reactor element list<br/>(checks the name is gone)"]:::new
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🆕 --gone resolves names its own way · ✏️ a shared C# name is listed, not read as text · 🆕 the full Reactor list confirms the name is gone</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant W as wait-for --gone
  participant D as DevTools selector
  participant A as UI Automation
  U->>W: wait-for uploadError --gone
  W->>D: resolve C# name "uploadError"
  D-->>W: 2 elements share it → use as text
  W->>A: find text "uploadError"
  A-->>W: no match
  W-->>U: Element disappeared (exit 0, wrong: both still on screen)
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant W as wait-for --gone
  participant D as DevTools selector
  participant A as UI Automation
  U->>W: wait-for uploadError --gone
  W->>D: 🆕 resolve for --gone
  D-->>W: ✏️ 2 elements share it → "in doubt" error
  W->>A: find text "uploadError"
  A-->>W: no match
  W->>D: 🆕 full Reactor list: any element still named uploadError?
  D-->>W: yes (2)
  W-->>U: ✏️ lists both slugs (exit 1); exit 0 only once none is left
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

In a Reactor app, `winapp ui wait-for uploadError --gone` waits until the element whose C# variable is `uploadError` goes away. When two elements had that same variable name, main gave up on the name and searched for the word "uploadError" as on-screen text. No text matched, so it said "gone" right away, while both elements were still visible. With this PR, `--gone` lists the elements that share the name and asks you to pick one. It reports gone only once no element with that name is left. The one gap: adding `--type Button` should narrow the list, but the PR still counts the TextBlocks too.
</details>

#### Before → after · recorded live
<sub>Recorded on `4233ae8` · Recorded on 4233ae8; this commit wasn't run live (no approved CI build).</sub>
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: wait-for uploadError --gone and --type Button --gone both print 'Element disappeared' while both TextBlocks are visible](https://github.com/microsoft/winappCli/blob/9186434b84bfb25d1f97b5cd6cc3fa8e109605ba/pr-1613/4233ae8-52646695106/r2-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/9186434b84bfb25d1f97b5cd6cc3fa8e109605ba/pr-1613/4233ae8-52646695106/r2-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 20 s)](https://github.com/microsoft/winappCli/blob/9186434b84bfb25d1f97b5cd6cc3fa8e109605ba/pr-1613/4233ae8-52646695106/r2-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: both commands list the two uploadError TextBlocks (exit 1); the second is the --type Button regression](https://github.com/microsoft/winappCli/blob/9186434b84bfb25d1f97b5cd6cc3fa8e109605ba/pr-1613/4233ae8-52646695106/r2-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/9186434b84bfb25d1f97b5cd6cc3fa8e109605ba/pr-1613/4233ae8-52646695106/r2-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 21 s)](https://github.com/microsoft/winappCli/blob/9186434b84bfb25d1f97b5cd6cc3fa8e109605ba/pr-1613/4233ae8-52646695106/r2-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: same steps with the main MSIX alias: both print 'Element disappeared'](https://github.com/microsoft/winappCli/blob/9186434b84bfb25d1f97b5cd6cc3fa8e109605ba/pr-1613/4233ae8-52646695106/r2-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/9186434b84bfb25d1f97b5cd6cc3fa8e109605ba/pr-1613/4233ae8-52646695106/r2-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 20 s)](https://github.com/microsoft/winappCli/blob/9186434b84bfb25d1f97b5cd6cc3fa8e109605ba/pr-1613/4233ae8-52646695106/r2-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: same steps with the PR MSIX alias: both list the two TextBlocks](https://github.com/microsoft/winappCli/blob/9186434b84bfb25d1f97b5cd6cc3fa8e109605ba/pr-1613/4233ae8-52646695106/r2-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/9186434b84bfb25d1f97b5cd6cc3fa8e109605ba/pr-1613/4233ae8-52646695106/r2-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 23 s)](https://github.com/microsoft/winappCli/blob/9186434b84bfb25d1f97b5cd6cc3fa8e109605ba/pr-1613/4233ae8-52646695106/r2-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
<sub>Tested on `4233ae8` · Tested on 4233ae8; the --type row there predates the fix and wasn't re-run.</sub>
| | Portable exe | MSIX install |
|---|---|---|
| `wait-for <shared name> --gone` while both elements are on screen lists them, instead of a false "gone" | ✅ | ✅ |
| `wait-for <shared name> --gone` after the elements are hidden reports gone | ✅ | – |
| `wait-for <shared name> --type Button --gone` (no such button) reports gone, as on main | ❌ | ❌ |
| 21,000-element app, `wait-for Loading --gone`: not shown. DevTools never finished indexing the app on the runner, so both builds said "Could not tell" (the PR didn't falsely say gone) | – | – |
| MSIX install and `winapp` alias run the PR build | – | ✅ |

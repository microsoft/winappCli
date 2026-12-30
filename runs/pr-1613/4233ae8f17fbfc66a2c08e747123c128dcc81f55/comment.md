<!-- winapp-reviewer v1 -->
### 🤖 AI review · ⚠️ 1 blocking finding
**Next →** @azchohfi fix 1 finding. Maintainers: nothing yet.

<sub>Reviewed `4233ae8` · tested with CI run 52424408489 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

**🟠 Blocking** · `--gone` with `--type` now fails when other elements share the C# name · [`DevToolsSelectorUiAutomation.cs:405`](https://github.com/microsoft/winappCli/blob/4233ae8f17fbfc66a2c08e747123c128dcc81f55/src/winapp-CLI/WinApp.Cli/Services/DevTools/DevToolsSelectorUiAutomation.cs#L405) <!-- finding F1 -->
<details><summary>Show me · why it matters · smallest fix</summary>

![main reports gone for --type Button; this PR fails and lists two TextBlocks](https://github.com/microsoft/winappCli/blob/9186434b84bfb25d1f97b5cd6cc3fa8e109605ba/pr-1613/4233ae8-52646695106/r2-finding-1.png?raw=true)

This Reactor app has two `TextBlock`s that are both `var uploadError = …`, and no Button with that name:

```console
> winapp ui wait-for uploadError --type Button -a reactor-app --gone --timeout 4000
main:     Element disappeared after 72ms                                    (exit 0)
this PR:  ✗ 2 rendered Reactor elements are named 'uploadError'. Pass one of their slugs:
          [textblock-b70c930738] TextBlock #uploadError App.cs:20 in <App>
          [textblock-5a786eb757] TextBlock #uploadError App.cs:20 in <App>  (exit 1)
expected: Element disappeared                                               (exit 0, as on main)
```

Also reproduced on the PR's MSIX build with a different app (`var error`, [line 171](https://github.com/microsoft/winappCli/blob/4233ae8f17fbfc66a2c08e747123c128dcc81f55/src/winapp-CLI/WinApp.Cli/Services/DevTools/DevToolsSelectorUiAutomation.cs#L171)).

**Why it matters:** scripts that add `--type` to say which control they mean break. A `wait-for --gone` step that passed on main now fails, and the error lists TextBlocks the user never asked about. The shared-name refusal counts every element with the name and ignores `--type` / `--class-name`. The full-list check (`NoElementIsNamed`, [line 118](https://github.com/microsoft/winappCli/blob/4233ae8f17fbfc66a2c08e747123c128dcc81f55/src/winapp-CLI/WinApp.Cli/Services/DevTools/DevToolsSelectorUiAutomation.cs#L118)) also compares names only.

**Smallest fix:** apply the selector's `--type` / `--class-name` to the named elements before refusing. Refuse only if more than one still matches. If none matches, search as text, as on main. Don't skip the refusal whenever `--type` is set: `--type TextBlock` would bring back the false "gone" this PR fixes.
</details>

- [ ] 👍 useful <!-- wr-rate 1 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
- [ ] 😕 unsure <!-- wr-rate 1 unsure -->

#### What changed, for the user
![wait-for --gone on a shared C# name: main says it's gone, this PR lists the elements; with --type Button it now fails](https://github.com/microsoft/winappCli/blob/9186434b84bfb25d1f97b5cd6cc3fa8e109605ba/pr-1613/4233ae8-52646695106/r2-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: both commands print Element disappeared](https://github.com/microsoft/winappCli/blob/9186434b84bfb25d1f97b5cd6cc3fa8e109605ba/pr-1613/4233ae8-52646695106/r2-before-term.png?raw=true)

**After · this PR**

![PR: both commands list the two uploadError TextBlocks](https://github.com/microsoft/winappCli/blob/9186434b84bfb25d1f97b5cd6cc3fa8e109605ba/pr-1613/4233ae8-52646695106/r2-after-term.png?raw=true)
</details>

#### What changed in the code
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
| | Portable exe | MSIX install |
|---|---|---|
| `wait-for <shared name> --gone` while both elements are on screen lists them, instead of a false "gone" | ✅ | ✅ |
| `wait-for <shared name> --gone` after the elements are hidden reports gone | ✅ | – |
| `wait-for <shared name> --type Button --gone` (no such button) reports gone, as on main | ❌ | ❌ |
| 21,000-element app, `wait-for Loading --gone`: not shown. DevTools never finished indexing the app on the runner, so both builds said "Could not tell" (the PR didn't falsely say gone) | – | – |
| MSIX install and `winapp` alias run the PR build | – | ✅ |

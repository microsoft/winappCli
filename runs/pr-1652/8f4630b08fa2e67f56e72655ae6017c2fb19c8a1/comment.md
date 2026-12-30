<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `8f4630b` · tested with CI run 52833927074 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 2 minor findings</summary>

- **The hint for ctrl+alt+del and win+l suggests a flag that can't help.** `send-keys ctrl+alt+del` now says "Also pass --allow-system-keys for ctrl+alt+del" (and `win+l` says the same for win+&lt;key&gt;). If you follow it (`--via send-input --allow-system-keys`), you get "stays blocked even with --allow-system-keys". Reproduced live; both calls fail safely with no keys sent. Fix: leave combos that are always blocked out of the hint (check `SystemKeyGuard.FindNeverBypassableCombos` first). · [`UiSendKeysCommand.cs:192-196`](https://github.com/microsoft/winappCli/blob/8f4630b08fa2e67f56e72655ae6017c2fb19c8a1/src/winapp-CLI/WinApp.Cli/Commands/UiSendKeysCommand.cs#L192-L196) <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
- **Two error messages point at each other for an elevated or packaged (AppX) target.** When send-input is blocked by UIPI (Windows stops a normal process from sending input to an elevated app), the error says "Try --via post-message". For ctrl, shift or win combos, post-message now refuses and says to use send-input. Not run live, because it needs an elevated target. Fix: change the hint to "Try --via post-message (named keys, text and alt combos only)". · [`KeyboardInput.cs:315`](https://github.com/microsoft/winappCli/blob/8f4630b08fa2e67f56e72655ae6017c2fb19c8a1/src/winapp-CLI/WinApp.UIAutomation/Input/KeyboardInput.cs#L315) <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
  <sub>Found by 1 of 2 review runs.</sub>
</details>

#### What changed, for the user
![Notepad holds "hello". On main, send-keys ctrl+a reports success and the text becomes "ahello". On this PR, it exits 1, names --via send-input, and the text stays "hello".](https://github.com/microsoft/winappCli/blob/c4e761561e75d33151bc335dc01da6ed74a1ee67/pr-1652/8f4630b-52850944161/r2-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: ctrl+a prints "Posted 1 key action(s)" and the text becomes "ahello"](https://github.com/microsoft/winappCli/blob/c4e761561e75d33151bc335dc01da6ed74a1ee67/pr-1652/8f4630b-52850944161/r2-before-term.png?raw=true)

**After · this PR**

![PR: ctrl+a is refused with a pointer to --via send-input, and the text stays "hello"](https://github.com/microsoft/winappCli/blob/c4e761561e75d33151bc335dc01da6ed74a1ee67/pr-1652/8f4630b-52850944161/r2-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["winapp ui send-keys"] --> b_parse["Key parser"]
    b_parse --> b_pre["Preflight checks<br/>(screen-reader keys, system combos)"]
    b_pre --> b_post["post-message transport<br/>(default)"]
    b_pre --> b_input["send-input transport"]
    b_post --> b_app["Target app<br/>sees ctrl+a as plain a"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["winapp ui send-keys"] --> a_parse["Key parser"]
    a_parse --> a_pre["✏️ Preflight checks<br/>refuses ctrl/shift/win combos on post-message"]:::chg
    a_pre --> a_post["post-message transport<br/>(default: keys, text, alt combos)"]
    a_pre --> a_input["send-input transport"]
    a_pre --> a_err["🆕 Error: use --via send-input<br/>exit 1, nothing sent"]:::new
    a_docs["✏️ docs + agent skill"]:::chg
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · ✏️ preflight checks for ctrl/shift/win on post-message · 🆕 exit 1 with a pointer to --via send-input instead of typing the bare letter</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User / script
  participant W as winapp ui send-keys
  participant A as Notepad
  U->>W: send-keys ctrl+a -a notepad
  W->>W: parse, preflight passes
  W->>A: post WM_KEYDOWN ctrl, WM_KEYDOWN a
  A->>A: key state has no ctrl held, types "a"
  W-->>U: ✓ Posted 1 key action (exit 0)
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User / script
  participant W as winapp ui send-keys
  participant A as Notepad
  U->>W: send-keys ctrl+a -a notepad
  W->>W: ✏️ preflight finds ctrl in a combo on post-message
  W-->>U: 🆕 ✗ need --via send-input, no keys sent (exit 1)
  U->>W: send-keys ctrl+a -a notepad --via send-input
  W->>A: real key input (ctrl held)
  A->>A: selects all
  W-->>U: ✓ Sent 1 key action (exit 0)
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

`winapp ui send-keys` sends keys to an app by posting window messages by default. A posted message can't make the app believe Ctrl, Shift or Win is held down. So `ctrl+a` arrived as a plain "a", and the command still said it succeeded. Scripts and agents typed stray letters into text boxes without noticing. Now, on the default path, the command refuses any combo with Ctrl, Shift or Win and sends nothing. It exits 1 and says to add `--via send-input`, which sends real keyboard input. Plain keys, text and Alt combos work as before.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: send-keys ctrl+a reports success and Notepad's text becomes "ahello"; ctrl+a via send-input then 'bye' gives "bye"](https://github.com/microsoft/winappCli/blob/c4e761561e75d33151bc335dc01da6ed74a1ee67/pr-1652/8f4630b-52850944161/r2-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/c4e761561e75d33151bc335dc01da6ed74a1ee67/pr-1652/8f4630b-52850944161/r2-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 26 s)](https://github.com/microsoft/winappCli/blob/c4e761561e75d33151bc335dc01da6ed74a1ee67/pr-1652/8f4630b-52850944161/r2-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: send-keys ctrl+a is refused (exit 1, points to --via send-input) and the text stays "hello"; ctrl+a via send-input then 'bye' gives "bye"](https://github.com/microsoft/winappCli/blob/c4e761561e75d33151bc335dc01da6ed74a1ee67/pr-1652/8f4630b-52850944161/r2-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/c4e761561e75d33151bc335dc01da6ed74a1ee67/pr-1652/8f4630b-52850944161/r2-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 25 s)](https://github.com/microsoft/winappCli/blob/c4e761561e75d33151bc335dc01da6ed74a1ee67/pr-1652/8f4630b-52850944161/r2-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: same steps with the MSIX install of main: "ahello"](https://github.com/microsoft/winappCli/blob/c4e761561e75d33151bc335dc01da6ed74a1ee67/pr-1652/8f4630b-52850944161/r2-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/c4e761561e75d33151bc335dc01da6ed74a1ee67/pr-1652/8f4630b-52850944161/r2-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 26 s)](https://github.com/microsoft/winappCli/blob/c4e761561e75d33151bc335dc01da6ed74a1ee67/pr-1652/8f4630b-52850944161/r2-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: same steps with the MSIX install of the PR: refused, text stays "hello"](https://github.com/microsoft/winappCli/blob/c4e761561e75d33151bc335dc01da6ed74a1ee67/pr-1652/8f4630b-52850944161/r2-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/c4e761561e75d33151bc335dc01da6ed74a1ee67/pr-1652/8f4630b-52850944161/r2-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 26 s)](https://github.com/microsoft/winappCli/blob/c4e761561e75d33151bc335dc01da6ed74a1ee67/pr-1652/8f4630b-52850944161/r2-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `send-keys ctrl+a` into Notepad holding "hello": main says success and types a stray "a"; the PR exits 1, names `--via send-input`, and the text stays "hello" | ✅ | ✅ |
| The suggested fix works: `ctrl+a --via send-input` still selects all (`"ctrl+a delete" --via send-input` clears the text) | ✅ | ✅ |
| `win+a` and a combo later in a sequence (`"down ctrl+a delete"`) are refused before any key is sent; `--json` gives `invalid_arguments`, exit 1 | ✅ | – |
| `text=ctrl+a` still types the literal text; `alt+o` is still sent | ✅ | – |
| MSIX alias runs the right build (main vs PR version) | – | ✅ |
| `win+l` / `ctrl+alt+del` hint suggests `--allow-system-keys`, which then still refuses (minor finding F1) | ❌ | – |

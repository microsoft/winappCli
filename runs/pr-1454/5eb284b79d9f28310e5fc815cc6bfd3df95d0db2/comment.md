<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve. @pcbeingused33 nothing required; the 2 minor findings below are optional.

<sub>Reviewed `5eb284b` · re-checked the changes since `8611419` · AI-generated, maintainers decide</sub>

This PR makes `winapp ui send-keys "{Enter}"` press Enter instead of typing the text `{Enter}`. A braced known key or combo (`{Tab}`, `{ctrl+s}`) now works like its plain form, and `text={Enter}` and `--verbatim` still type the braces. Nothing blocks it. All CI checks now pass. The live before → after test below ran on `8611419`, and the PR's code hasn't changed since.

<details><summary>Since the last review (`8611419` → `5eb284b`)</summary>

The only new commit merges `main` into the branch. The PR's two files (`KeyStringParser.cs` and its tests) are byte-for-byte the same as before. `main` didn't touch the send-keys command or the key parser, so the live test wasn't re-run.

| Earlier finding | Status |
|---|---|
| A braced combo with a typo now fails, and the error hint drops the braces | Still open: the hint is still built from the token without braces ([`KeyStringParser.cs:343`](https://github.com/microsoft/winappCli/blob/5eb284b79d9f28310e5fc815cc6bfd3df95d0db2/src/winapp-CLI/WinApp.UIAutomation/Input/KeyStringParser.cs#L343)) |
| Docs and `--help` don't mention the `{Enter}` form | Still open: the docs still say any token that isn't a known key is typed as text ([`docs/ui-automation.md:976`](https://github.com/microsoft/winappCli/blob/5eb284b79d9f28310e5fc815cc6bfd3df95d0db2/docs/ui-automation.md?plain=1#L976)) |
| CI failures are unrelated to this PR | ✅ No longer applies: every check passes on this PR's current CI run |
</details>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 2 minor finding(s)</summary>

- **A braced combo with a typo now fails, and the error hint drops the braces.** Reproduced live on `8611419`: `send-keys "{ctrl+bogus}"` types `{ctrl+bogus}` on `main`, but on this PR it exits 1 with `Unknown key 'bogus' in 'ctrl+bogus'`. That matches the unbraced `ctrl+bogus`, and failing loudly is safer than typing text, so keep the behavior. But the hint is built from the token without its braces: `{ctrl+a+b}` says `use text=ctrl+a+b`, which types `ctrl+a+b`, not `{ctrl+a+b}`. Fix: build the hint from the original token, and correct the PR body's "any other braced token is still typed as text". · [`KeyStringParser.cs:176`](https://github.com/microsoft/winappCli/blob/5eb284b79d9f28310e5fc815cc6bfd3df95d0db2/src/winapp-CLI/WinApp.UIAutomation/Input/KeyStringParser.cs#L176), [`KeyStringParser.cs:343`](https://github.com/microsoft/winappCli/blob/5eb284b79d9f28310e5fc815cc6bfd3df95d0db2/src/winapp-CLI/WinApp.UIAutomation/Input/KeyStringParser.cs#L343) <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
- **Docs and `--help` don't mention the `{Enter}` form.** The docs still say any token that isn't a known key is typed as text, but now `{Enter}` presses Enter. One sentence would fix it: "`{Enter}` and `{ctrl+s}` work like `enter` and `ctrl+s`; use `text={Enter}` to type the braces." · [`docs/ui-automation.md:976`](https://github.com/microsoft/winappCli/blob/5eb284b79d9f28310e5fc815cc6bfd3df95d0db2/docs/ui-automation.md?plain=1#L976), [`SKILL.md:311`](https://github.com/microsoft/winappCli/blob/5eb284b79d9f28310e5fc815cc6bfd3df95d0db2/plugins/winapp/skills/winapp-ui-automation/SKILL.md?plain=1#L311) <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
</details>

#### What changed, for the user
<sub>From the review of `8611419` · The PR's code is unchanged since 8611419, so what users see is the same.</sub>
![send-keys "hello {Enter} world": main types the braces, this PR presses Enter](https://github.com/microsoft/winappCli/blob/d939f372027fb84f2aaca4449968b872cd69a728/pr-1454/8611419-52409008830/r2-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: the rich text box reads "hello {Enter} world"](https://github.com/microsoft/winappCli/blob/d939f372027fb84f2aaca4449968b872cd69a728/pr-1454/8611419-52409008830/r2-before-key.png?raw=true)

**After · this PR**

![PR: the rich text box shows hello and world on two lines](https://github.com/microsoft/winappCli/blob/d939f372027fb84f2aaca4449968b872cd69a728/pr-1454/8611419-52409008830/r2-after-key.png?raw=true)
</details>

#### What changed in the code
<sub>From the review of `8611419` · The new commit only merges main; the PR's code change is identical.</sub>
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["winapp ui send-keys"] --> b_parse["KeyStringParser<br/>{Enter} is unknown, so typed as text"]
    b_parse --> b_keys["Named keys and combos table"]
    b_parse --> b_guard["System-key guard"]
    b_guard --> b_app["Target app"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["winapp ui send-keys"] --> a_parse["✏️ KeyStringParser<br/>removes outer braces before key lookup"]
    a_parse --> a_keys["Named keys and combos table"]
    a_parse --> a_guard["System-key guard"]
    a_guard --> a_app["Target app"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
  class a_parse chg
```

<details><summary><b>How it flows</b> · 🆕 the parser strips the braces and looks up the key · ✏️ the app gets text, Enter, text instead of one text run</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User or agent
  participant C as send-keys
  participant P as KeyStringParser
  participant A as Target app
  U->>C: send-keys "hello {Enter} world"
  C->>P: Parse
  P->>P: "{Enter}" is not a known key name
  P-->>C: one text action "hello {Enter} world"
  C->>A: types the characters {Enter}
  C-->>U: Sent 1 key action(s), exit 0
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User or agent
  participant C as send-keys
  participant P as KeyStringParser
  participant A as Target app
  U->>C: send-keys "hello {Enter} world"
  C->>P: Parse
  P->>P: 🆕 strip braces, look up "Enter"
  P-->>C: ✏️ text "hello", Enter key, text "world"
  C->>A: ✏️ types hello, presses Enter, types world
  C-->>U: Sent 3 key action(s), exit 0
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

Many automation tools write keys in braces, like `{Enter}` or `{Tab}`, so people and AI agents often try that form with `winapp ui send-keys`. Before this PR, winapp didn't recognize braces. It typed the letters `{Enter}` into the app and still reported success, so the script never learned anything went wrong. Now winapp removes the outer braces and checks whether what's left is a key it knows. If it is, like `{Enter}` or `{ctrl+s}`, winapp presses that key. If not, like `{foo}`, it types the text as before. To type the braces on purpose, use `text={Enter}` or `--verbatim`.
</details>

#### Before → after · recorded live
<sub>Recorded on `8611419` · The PR's send-keys code is unchanged since these clips were recorded.</sub>
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: send-keys "hello {Enter} world" into the sample's RichEditor; the box shows hello {Enter} world on one line](https://github.com/microsoft/winappCli/blob/d939f372027fb84f2aaca4449968b872cd69a728/pr-1454/8611419-52409008830/r2-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/d939f372027fb84f2aaca4449968b872cd69a728/pr-1454/8611419-52409008830/r2-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 22 s)](https://github.com/microsoft/winappCli/blob/d939f372027fb84f2aaca4449968b872cd69a728/pr-1454/8611419-52409008830/r2-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: same command; the box shows hello and world on two lines (Enter pressed)](https://github.com/microsoft/winappCli/blob/d939f372027fb84f2aaca4449968b872cd69a728/pr-1454/8611419-52409008830/r2-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/d939f372027fb84f2aaca4449968b872cd69a728/pr-1454/8611419-52409008830/r2-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 23 s)](https://github.com/microsoft/winappCli/blob/d939f372027fb84f2aaca4449968b872cd69a728/pr-1454/8611419-52409008830/r2-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: same steps with the MSIX winapp alias; braces typed as text](https://github.com/microsoft/winappCli/blob/d939f372027fb84f2aaca4449968b872cd69a728/pr-1454/8611419-52409008830/r2-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/d939f372027fb84f2aaca4449968b872cd69a728/pr-1454/8611419-52409008830/r2-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 23 s)](https://github.com/microsoft/winappCli/blob/d939f372027fb84f2aaca4449968b872cd69a728/pr-1454/8611419-52409008830/r2-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: same steps with the MSIX winapp alias; Enter pressed, two lines](https://github.com/microsoft/winappCli/blob/d939f372027fb84f2aaca4449968b872cd69a728/pr-1454/8611419-52409008830/r2-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/d939f372027fb84f2aaca4449968b872cd69a728/pr-1454/8611419-52409008830/r2-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 22 s)](https://github.com/microsoft/winappCli/blob/d939f372027fb84f2aaca4449968b872cd69a728/pr-1454/8611419-52409008830/r2-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
<sub>Tested on `8611419` · The PR's send-keys code is unchanged since these checks ran.</sub>
| | Portable exe | MSIX install |
|---|---|---|
| `send-keys "hello {Enter} world"` into the sample's rich text box presses Enter (main typed `{Enter}`) | ✅ | ✅ |
| `send-keys "world {Home} hello {Space}"` into a WinUI text box: `main` leaves `world {Home} hello {Space}`, the PR leaves `hello world` | ✅ | ✅ |
| `one {Enter} two` sends text, Enter, text (3 actions, the same as plain `enter`) | – | ✅ |
| An unknown braced token `{Entr}` is still typed as text | ✅ | – |
| `{foo}`, `text={Enter}` and `--verbatim "{Enter}"` still type the braces | ✅ | ✅ |
| Braced system key `{win+r}` is still refused without `--allow-system-keys` | ✅ | – |
| Braced combo with a typo (`{ctrl+bogus}`) now exits 1 with "Unknown key" instead of typing text (1 of 2 runs) | ❌ | ❌ |
| MSIX installs and its `winapp` alias runs the build under test | – | ✅ |

<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `345cae1` · tested with CI run 52861736164 · AI-generated, maintainers decide</sub>

#### Findings
None blocking ✅

#### What changed, for the user
![On main, toggle-on in Edge exits 1 although the box turned on, and a mixed box ends Off; with this PR both exit 0 and end On](https://github.com/microsoft/winappCli/blob/ef17ac92412ef3ae2875a9a0f563702cb8c26fff/pr-1661/345cae1-52865466469/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: both toggle-on commands fail, plain box is checked anyway, mixed box ends unchecked](https://github.com/microsoft/winappCli/blob/ef17ac92412ef3ae2875a9a0f563702cb8c26fff/pr-1661/345cae1-52865466469/r1-before-edge.png?raw=true)

**After · this PR**

![PR: both toggle-on commands succeed and both boxes are checked](https://github.com/microsoft/winappCli/blob/ef17ac92412ef3ae2875a9a0f563702cb8c26fff/pr-1661/345cae1-52865466469/r1-after-edge.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["winapp ui invoke<br/>--action toggle-on/off"] --> b_svc["UiAutomationService.InvokeAsync"]
    b_svc --> b_inv["ExplicitUiInvoker"]
    b_inv --> b_read["Read state once<br/>right after Toggle()"]
    b_inv --> b_retry["🗑️ Second toggle whenever<br/>a mixed box isn't there yet"]:::del
    b_inv --> b_app["App's checkbox<br/>(TogglePattern)"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["winapp ui invoke<br/>--action toggle-on/off"] --> a_svc["UiAutomationService.InvokeAsync"]
    a_svc --> a_inv["✏️ ExplicitUiInvoker<br/>second toggle only after a seen change"]:::chg
    a_inv --> a_wait["🆕 WaitForToggleState<br/>polls every 15 ms, up to 1 s"]:::new
    a_inv --> a_app["App's checkbox<br/>(TogglePattern)"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🆕 winapp waits up to 1 s for the new state · ✏️ a mixed box is toggled again only if the first toggle turned it the wrong way · 🗑️ no blind second toggle</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant W as winapp ui invoke
  participant B as Edge checkbox
  U->>W: toggle-on mixed
  W->>B: read ToggleState → Indeterminate
  W->>B: Toggle()
  W->>B: read at once → still Indeterminate (Edge not updated yet)
  W->>B: 🗑️ Toggle() again (undoes the first one)
  W->>B: read at once → still Indeterminate
  W-->>U: exit 1 "did not reach ... after 2 toggle(s)" (box ends Off)
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant W as winapp ui invoke
  participant B as Edge checkbox
  U->>W: toggle-on mixed
  W->>B: read ToggleState → Indeterminate
  W->>B: Toggle()
  loop 🆕 every 15 ms, up to 1 s
    W->>B: read → Indeterminate … then On
  end
  W->>B: ✏️ toggle again only if it changed to Off
  W-->>U: exit 0 "performed toggle" (box On)
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

`winapp ui invoke --action toggle-on` clicks a checkbox through Windows accessibility and then checks that it is on. Browsers like Edge take a few milliseconds to report the new state, so winapp checked too early, saw "off", and said the command failed even though the box was checked. For a half-checked ("mixed") box it was worse: winapp clicked again, which undid the first click. Now winapp keeps checking for up to 1 second, and only clicks a second time if it actually saw the first click turn the box the wrong way. A checkbox that really refuses to change still fails, about 1 second later than before.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: Edge test page + terminal: toggle-on plain (exit 1, box On), toggle-on mixed (2 toggles, exit 1, box ends Off)](https://github.com/microsoft/winappCli/blob/ef17ac92412ef3ae2875a9a0f563702cb8c26fff/pr-1661/345cae1-52865466469/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/ef17ac92412ef3ae2875a9a0f563702cb8c26fff/pr-1661/345cae1-52865466469/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 36 s)](https://github.com/microsoft/winappCli/blob/ef17ac92412ef3ae2875a9a0f563702cb8c26fff/pr-1661/345cae1-52865466469/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same steps: toggle-on plain and mixed both exit 0, both boxes On](https://github.com/microsoft/winappCli/blob/ef17ac92412ef3ae2875a9a0f563702cb8c26fff/pr-1661/345cae1-52865466469/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/ef17ac92412ef3ae2875a9a0f563702cb8c26fff/pr-1661/345cae1-52865466469/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 30 s)](https://github.com/microsoft/winappCli/blob/ef17ac92412ef3ae2875a9a0f563702cb8c26fff/pr-1661/345cae1-52865466469/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same steps through the MSIX winapp alias (0.10.0.37): both fail, mixed box ends Off](https://github.com/microsoft/winappCli/blob/ef17ac92412ef3ae2875a9a0f563702cb8c26fff/pr-1661/345cae1-52865466469/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/ef17ac92412ef3ae2875a9a0f563702cb8c26fff/pr-1661/345cae1-52865466469/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 30 s)](https://github.com/microsoft/winappCli/blob/ef17ac92412ef3ae2875a9a0f563702cb8c26fff/pr-1661/345cae1-52865466469/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same steps through the MSIX winapp alias (0.10.0.39): both succeed, both boxes On](https://github.com/microsoft/winappCli/blob/ef17ac92412ef3ae2875a9a0f563702cb8c26fff/pr-1661/345cae1-52865466469/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/ef17ac92412ef3ae2875a9a0f563702cb8c26fff/pr-1661/345cae1-52865466469/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 30 s)](https://github.com/microsoft/winappCli/blob/ef17ac92412ef3ae2875a9a0f563702cb8c26fff/pr-1661/345cae1-52865466469/r1-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `toggle-on` on a plain Edge checkbox exits 0 when the box turns on (main: exit 1) | ✅ | ✅ |
| `toggle-on` on a mixed Edge checkbox ends On after 1 toggle (main: 2 toggles, ends Off) | ✅ | ✅ |
| `toggle-on` on a custom checkbox that updates 250 ms later exits 0 (main: exit 1) | ✅ | – |
| `toggle-off` on plain and slow checkboxes exits 0 (main: exit 1) | ✅ | – |
| `toggle-off` then `toggle-on` 5 times on the plain and slow boxes: no wrong exit code or final state | ✅ | – |
| A checkbox that rejects changes still fails with exit 1 (~1.2 s; main ~0.2 s) | ✅ | – |
| Already-on box reports `performed none`; `--json` output unchanged | ✅ | – |

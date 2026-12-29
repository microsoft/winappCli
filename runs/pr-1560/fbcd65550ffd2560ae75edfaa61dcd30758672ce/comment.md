<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve. @zateutsch nothing required.

<sub>Reviewed `fbcd6555` · tested with CI run 50857287456 · AI-generated, maintainers decide</sub>

#### Findings
None blocking ✅

#### What changed, for the user
![A bad --audio value, --if-exists 2, and a missing --devtools value: before shows .NET type names or a silently created certificate; after shows one line naming the allowed values](https://github.com/microsoft/winappCli/blob/352ad4adbb804b6d7c636e3dbc20b2256f9f8d4c/pr-1560/fbcd655-52413591905/r2-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main build: .NET type name for --audio, --if-exists 2 creates a certificate](https://github.com/microsoft/winappCli/blob/352ad4adbb804b6d7c636e3dbc20b2256f9f8d4c/pr-1560/fbcd655-52413591905/r2-before-term.png?raw=true)

**After · this PR**

![PR build: one-line errors naming the allowed lowercase values, plus a --help pointer](https://github.com/microsoft/winappCli/blob/352ad4adbb804b6d7c636e3dbc20b2256f9f8d4c/pr-1560/fbcd655-52413591905/r2-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmds["Commands with enum options<br/>(package, cert generate, init, run, ui record, ...)"] --> b_parse["System.CommandLine default enum parser<br/>accepts names and numbers"]
    b_parse --> b_prog["Program.cs parse-error handling"]
    b_prog --> b_dev["RunCommand.DevToolsValueError<br/>🗑️ --devtools-only message"]:::del
    b_prog --> b_help["Full command help<br/>(except ui / devtools)"]
    b_prog --> b_json["--json error output<br/>(run --profile, ask, find-*)"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmds["✏️ Commands with enum options<br/>wrapped in EnumOption.Configure"]:::chg --> a_enum["🆕 EnumOption helper<br/>names only, lowercase help and completions"]:::new
    a_enum --> a_prog["✏️ Program.cs parse-error handling"]:::chg
    a_prog --> a_help["✏️ One-line error + 'Run winapp ... --help'<br/>for every leaf command"]:::chg
    a_prog --> a_json["✏️ --json error output<br/>(any run error, + cert generate)"]:::chg
    a_render["✏️ CompactHelpRenderer<br/>lowercase enum defaults"]:::chg
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🆕 enum values parsed by name only · ✏️ one-line error + --help pointer instead of full help · ✏️ numbers like 2 rejected, as JSON with --json</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant P as Program.cs
  participant S as System.CommandLine
  U->>P: winapp package . --if-exists bogus
  P->>S: parse
  S-->>P: error "expected type 'WinApp.Cli.Models.IfExists'"
  P-->>U: error + "Did you mean Error / Overwrite / Skip" + full help (~95 lines)
  U->>P: winapp cert generate --if-exists 2
  S-->>P: 2 parsed as Skip (no error)
  P-->>U: certificate created
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant P as Program.cs
  participant E as EnumOption parser
  U->>P: winapp package . --if-exists bogus
  P->>E: 🆕 parse by name only
  E-->>P: ✏️ "--if-exists must be 'error', 'overwrite' or 'skip', not 'bogus'."
  P-->>U: ✏️ that line + "Run 'winapp package --help' for usage."
  U->>P: winapp cert generate --json --if-exists 2
  E-->>P: ✏️ 2 rejected (numbers no longer accepted)
  P-->>U: ✏️ {"error": "..."} on stdout, exit 1
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

Some winapp options take one word from a fixed list, like `--if-exists error|overwrite|skip`. Before, a typo printed an internal .NET type name (`WinApp.Cli.Models.IfExists`) followed by up to ~95 lines of help, so the actual mistake scrolled away. A number like `--if-exists 2` was quietly accepted as one of the choices. Now every such option goes through one small helper: it accepts only the listed words (any letter case), and a mistake prints one line naming the allowed values plus `Run 'winapp <command> --help' for usage.` Help text, defaults and tab completion now show the same lowercase words.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: Terminal: package --if-exists bogus (type name + full help), ui record --audio IncButton (type name), cert generate --json --if-exists 2 (certificate created)](https://github.com/microsoft/winappCli/blob/352ad4adbb804b6d7c636e3dbc20b2256f9f8d4c/pr-1560/fbcd655-52413591905/r2-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/352ad4adbb804b6d7c636e3dbc20b2256f9f8d4c/pr-1560/fbcd655-52413591905/r2-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 29 s)](https://github.com/microsoft/winappCli/blob/352ad4adbb804b6d7c636e3dbc20b2256f9f8d4c/pr-1560/fbcd655-52413591905/r2-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same three commands: one-line errors with allowed lowercase values, --help pointer, JSON error for --if-exists 2](https://github.com/microsoft/winappCli/blob/352ad4adbb804b6d7c636e3dbc20b2256f9f8d4c/pr-1560/fbcd655-52413591905/r2-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/352ad4adbb804b6d7c636e3dbc20b2256f9f8d4c/pr-1560/fbcd655-52413591905/r2-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 29 s)](https://github.com/microsoft/winappCli/blob/352ad4adbb804b6d7c636e3dbc20b2256f9f8d4c/pr-1560/fbcd655-52413591905/r2-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same three commands via the MSIX winapp alias on main](https://github.com/microsoft/winappCli/blob/352ad4adbb804b6d7c636e3dbc20b2256f9f8d4c/pr-1560/fbcd655-52413591905/r2-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/352ad4adbb804b6d7c636e3dbc20b2256f9f8d4c/pr-1560/fbcd655-52413591905/r2-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 28 s)](https://github.com/microsoft/winappCli/blob/352ad4adbb804b6d7c636e3dbc20b2256f9f8d4c/pr-1560/fbcd655-52413591905/r2-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same three commands via the MSIX winapp alias on the PR](https://github.com/microsoft/winappCli/blob/352ad4adbb804b6d7c636e3dbc20b2256f9f8d4c/pr-1560/fbcd655-52413591905/r2-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/352ad4adbb804b6d7c636e3dbc20b2256f9f8d4c/pr-1560/fbcd655-52413591905/r2-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 28 s)](https://github.com/microsoft/winappCli/blob/352ad4adbb804b6d7c636e3dbc20b2256f9f8d4c/pr-1560/fbcd655-52413591905/r2-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `package . --generate-cert --if-exists bogus`: one line + `--help` pointer (main: type name + 98 lines of help) | ✅ | ✅ |
| `cert generate --if-exists bogus`: 3 lines instead of 39 | ✅ | ✅ |
| `ui record -a notepad --audio IncButton`: allowed values, no .NET type name, "put it before the options" hint | ✅ | ✅ |
| `target record sandbox --audio systm`: no `ui record` hint, no full help | ✅ | – |
| `manifest generate --template 2`: number rejected (main tried to load `appxmanifest.2.xml`) | ✅ | ✅ |
| `cert generate --json` with `--if-exists 2`, a bad or a missing value: `{"error": ...}` on stdout, exit 1 (main: `2` created a certificate) | ✅ | ✅ |
| `manifest generate --if-exists 1`: rejected (main: generated a manifest) | ✅ | – |
| `run . --devtools` with and without `--json`: "needs a value" message, exit 1 | ✅ | ✅ |
| `init --setup-sdks nope` / no value: one line + help pointer (main: 69 lines) | ✅ | – |
| Non-enum parse error (`cert generate --valid-days abc`): one line + help pointer | ✅ | – |
| Any case still accepted (`--if-exists OVERWRITE`, `--template SPARSE`) | ✅ | – |
| Help shows lowercase values (`<error\|overwrite\|skip>`, `<packaged\|sparse>`) | ✅ | – |
| `winapp --cli-schema` still succeeds | ✅ | – |

<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve. @zateutsch nothing required.

<sub>Reviewed `0735612` · tested with CI run 52405439706 · AI-generated, maintainers decide</sub>

#### Findings
None blocking ✅

#### What changed, for the user
![Two winapp cert generate runs leave 2 certificates in Cert:\CurrentUser\My on main and 0 on this PR](https://github.com/microsoft/winappCli/blob/ccdd73cdd25135cbcb877be9c1a59e653167fa28/pr-1605/0735612-52637507534/r2-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main build: the CN=Contoso count goes from 0 to 2 after two cert generate runs](https://github.com/microsoft/winappCli/blob/ccdd73cdd25135cbcb877be9c1a59e653167fa28/pr-1605/0735612-52637507534/r2-before-term.png?raw=true)

**After · this PR**

![PR build: the CN=Contoso count stays 0 after two cert generate runs](https://github.com/microsoft/winappCli/blob/ccdd73cdd25135cbcb877be9c1a59e653167fa28/pr-1605/0735612-52637507534/r2-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["cert generate /<br/>package --generate-cert"] --> b_svc["CertificateService<br/>GenerateDevCertificateAsync"]
    b_svc --> b_key["Named CNG key<br/>MSIXDev-guid"]
    b_svc --> b_pfx[".pfx / .cer files"]
    b_svc --> b_store["Cert:\CurrentUser\My copy<br/>🗑️ added on every run"]:::del
    b_seam["PersistToCurrentUserStore<br/>🗑️ test-only switch"]:::del -.-> b_svc
    b_pfx --> b_use["sign / package / cert install"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["cert generate /<br/>package --generate-cert"] --> a_svc["✏️ CertificateService<br/>GenerateDevCertificateAsync"]:::chg
    a_svc --> a_key["✏️ In-memory CNG key<br/>no name, nothing saved"]:::chg
    a_svc --> a_pfx[".pfx / .cer files"]
    a_pfx --> a_use["sign / package / cert install"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · ✏️ the key lives only in memory · 🗑️ no copy is added to Cert:\CurrentUser\My</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant C as winapp cert generate
  participant K as Windows key storage
  participant F as devcert.pfx
  participant S as Cert:\CurrentUser\My
  U->>C: cert generate --publisher CN=Contoso
  C->>K: create named key MSIXDev-guid (saved on disk)
  C->>F: write .pfx (cert + private key)
  C->>S: add certificate copy linked to the saved key
  U->>C: run again with --if-exists overwrite
  C->>K: create another named key
  C->>F: replace .pfx
  C->>S: add a second copy (first one stays behind)
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant C as winapp cert generate
  participant K as Memory
  participant F as devcert.pfx
  U->>C: cert generate --publisher CN=Contoso
  C->>K: ✏️ create unnamed key in memory only
  C->>F: write .pfx (cert + private key)
  Note over C: 🗑️ no copy added to Cert:\CurrentUser\My
  U->>C: run again with --if-exists overwrite
  C->>K: ✏️ new in-memory key, freed when done
  C->>F: replace .pfx
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

Before this PR, each `winapp cert generate` run also saved a copy of the new certificate and its private key in your Windows personal certificate store, but winapp never reads that copy. Running it again, for example with `--if-exists overwrite`, added one more copy each time and never removed the old ones. Now winapp creates the key in memory, writes it into the `.pfx` file, and saves nothing else. Signing, packaging and `cert info` all read the `.pfx`, so they work the same as before. Copies left by older versions stay in the store until you remove them; `docs/security.md` shows how.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: main portable exe: store count 0, cert generate, cert generate --if-exists overwrite, store count 2](https://github.com/microsoft/winappCli/blob/ccdd73cdd25135cbcb877be9c1a59e653167fa28/pr-1605/0735612-52637507534/r2-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/ccdd73cdd25135cbcb877be9c1a59e653167fa28/pr-1605/0735612-52637507534/r2-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 16 s)](https://github.com/microsoft/winappCli/blob/ccdd73cdd25135cbcb877be9c1a59e653167fa28/pr-1605/0735612-52637507534/r2-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: PR portable exe: store count 0, cert generate, cert generate --if-exists overwrite, store count 0](https://github.com/microsoft/winappCli/blob/ccdd73cdd25135cbcb877be9c1a59e653167fa28/pr-1605/0735612-52637507534/r2-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/ccdd73cdd25135cbcb877be9c1a59e653167fa28/pr-1605/0735612-52637507534/r2-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 22 s)](https://github.com/microsoft/winappCli/blob/ccdd73cdd25135cbcb877be9c1a59e653167fa28/pr-1605/0735612-52637507534/r2-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: main MSIX alias: same steps, store count 0 - 2](https://github.com/microsoft/winappCli/blob/ccdd73cdd25135cbcb877be9c1a59e653167fa28/pr-1605/0735612-52637507534/r2-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/ccdd73cdd25135cbcb877be9c1a59e653167fa28/pr-1605/0735612-52637507534/r2-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 21 s)](https://github.com/microsoft/winappCli/blob/ccdd73cdd25135cbcb877be9c1a59e653167fa28/pr-1605/0735612-52637507534/r2-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: PR MSIX alias: same steps, store count 0 - 0](https://github.com/microsoft/winappCli/blob/ccdd73cdd25135cbcb877be9c1a59e653167fa28/pr-1605/0735612-52637507534/r2-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/ccdd73cdd25135cbcb877be9c1a59e653167fa28/pr-1605/0735612-52637507534/r2-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 22 s)](https://github.com/microsoft/winappCli/blob/ccdd73cdd25135cbcb877be9c1a59e653167fa28/pr-1605/0735612-52637507534/r2-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| Two `cert generate` runs (second with `--if-exists overwrite`) leave 0 entries in `Cert:\CurrentUser\My` (main: 2) | ✅ | ✅ |
| `package --generate-cert` twice builds and signs both MSIX files, 0 store entries (main: 2) | ✅ | ✅ |
| `winapp sign` with the generated `.pfx` signs an exe (signer matches the `.pfx`) | ✅ | – |
| No saved key file left in `%APPDATA%\Microsoft\Crypto\Keys` | ✅ | – |
| `cert info devcert.pfx` reports `Has Private Key: True` | ✅ | – |

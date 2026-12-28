<!-- winapp-reviewer v1 -->
### 🤖 AI review · ⚠️ 1 blocking finding
**Next →** @pcbeingused33 fix 1 finding, then update the branch from `main` so the failed samples CI jobs re-run. Maintainers: nothing yet.

<sub>Reviewed `6aa8549` · tested with CI run 47855464475 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

**🟠 Blocking** · With a custom certificate password, the suggested command breaks the next pack · [`src/winapp-CLI/WinApp.Cli/Services/CertificateService.cs:730`](https://github.com/microsoft/winappCli/blob/6aa8549c80bc07733f8ee3d2139945220aa35637/src/winapp-CLI/WinApp.Cli/Services/CertificateService.cs#L730) <!-- finding F1 -->
<details><summary>Show me · why it matters · smallest fix</summary>

![PR build: after following the hint, pack with the same --cert-password fails with Cryptography_Pfx_BadPassword](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-finding-1.png?raw=true)

```console
> winapp cert generate --publisher CN=Fabrikam --password s3cret      # manifest says CN=Contoso
> winapp pack app --cert devcert.pfx --cert-password s3cret
✗ ... Regenerate the certificate with 'winapp cert generate --manifest "...\Package.appxmanifest"
  --output "...\devcert.pfx" --if-exists overwrite' ...
> winapp cert generate --manifest "...\Package.appxmanifest" --output "...\devcert.pfx" --if-exists overwrite
⚠ Protected with the default password ('password'), which is public.
> winapp pack app --cert devcert.pfx --cert-password s3cret
✗ Failed to create MSIX package: Cryptography_Pfx_BadPassword      # expected: package signed
```

**Why it matters:** on `main` the hint failed harmlessly ("already exists"). Now following it replaces the file, swaps the user's private password for the public default, and leads to a second, confusing error. The new test even uses a custom password (`testpassword123`) and expects the command without `--password`.

**Smallest fix:** when `!CertificateService.UsesDefaultPassword(password)`, append ` --password <your password>` to the suggestion as a placeholder (never the real value), and update the test to expect it.
</details>

- [ ] 👍 useful <!-- wr-rate 1 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
- [ ] 😕 unsure <!-- wr-rate 1 unsure -->


<details><summary>⚪ 1 minor finding</summary>

- Samples CI jobs fail because the branch is behind `main`: all 16 `samples / *` jobs stopped at "actions/cache@v5 is not allowed … must be pinned to a full-length commit SHA", pulled in by `subosito/flutter-action` at [`.github/workflows/test-samples.yml:159`](https://github.com/microsoft/winappCli/blob/6aa8549c80bc07733f8ee3d2139945220aa35637/.github/workflows/test-samples.yml#L159). `main` already replaced that step, so merging `main` and re-running CI should turn `build-and-package` green. Not caused by this diff; all build, unit, e2e and docs jobs passed. <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
</details>

#### What changed, for the user
![On main the printed hint fails with "already exists"; on this PR it replaces devcert.pfx and the next pack signs the package](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: pack mismatch, the printed cert generate command fails with "already exists", pack fails again](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-before-flow.png?raw=true)

**After · this PR**

![PR: pack mismatch hint includes --output and --if-exists overwrite, the command replaces devcert.pfx, pack signs the package](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-after-flow.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_pack["winapp pack --cert devcert.pfx"] --> b_val["CertificateService<br/>publisher check"]
    b_val --> b_msg["Mismatch hint<br/>cert generate --manifest"]
    b_msg --> b_gen["winapp cert generate"]
    b_gen --> b_err["'already exists' error<br/>different path or remove file"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_pack["winapp pack --cert devcert.pfx"] --> a_val["CertificateService<br/>publisher check"]
    a_val --> a_msg["✏️ Mismatch hint<br/>+ --output devcert.pfx --if-exists overwrite<br/>(only for devcert.pfx)"]:::chg
    a_msg --> a_gen["winapp cert generate"]
    a_gen --> a_pfx["devcert.pfx replaced"]
    a_gen -.-> a_err["✏️ 'already exists' error<br/>also names --if-exists overwrite"]:::chg
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · ✏️ the mismatch hint adds --output and --if-exists overwrite for devcert.pfx · ✏️ running it replaces the file · ✏️ the next pack signs</summary>

**Before · main**

```mermaid
sequenceDiagram
  actor U as User
  participant P as winapp pack
  participant C as CertificateService
  participant G as winapp cert generate
  U->>P: pack app --cert devcert.pfx
  P->>C: check publisher (CN=Fabrikam vs CN=Contoso)
  C-->>U: mismatch: run cert generate --manifest "..."
  U->>G: cert generate --manifest "..."
  G-->>U: Certificate file already exists
  U->>P: pack app --cert devcert.pfx
  P-->>U: same mismatch error
```

**After · this PR**

```mermaid
sequenceDiagram
  actor U as User
  participant P as winapp pack
  participant C as CertificateService
  participant G as winapp cert generate
  U->>P: pack app --cert devcert.pfx
  P->>C: check publisher (CN=Fabrikam vs CN=Contoso)
  C-->>U: ✏️ mismatch: run cert generate --manifest "..." --output "...\devcert.pfx" --if-exists overwrite
  U->>G: ✏️ the suggested command
  G-->>U: ✏️ overwrites devcert.pfx (CN=Contoso, default password)
  U->>P: pack app --cert devcert.pfx
  P-->>U: ✏️ package signed
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

To sign a package, the certificate's publisher name has to match the one in the app's manifest. When they don't match, `winapp pack` tells you how to make a new certificate. On `main`, that suggested command fails right away, because `devcert.pfx` (the default certificate file) is already there, so you're stuck. This PR adds `--output <that file> --if-exists overwrite` to the suggestion when the certificate is `devcert.pfx`, so copying the command replaces the old certificate and the next `pack` works. It only does this for `devcert.pfx`, so it never suggests overwriting a certificate with any other name.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: pack mismatch - run main's printed hint (cert generate --manifest) - 'Certificate file already exists' - pack fails again](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 36 s)](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: pack mismatch - run the PR's printed hint (adds --output devcert.pfx --if-exists overwrite) - file overwritten - pack signs the package](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 36 s)](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same steps as before.mp4 through the MSIX winapp alias (main 0.10.0.8)](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 35 s)](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same steps as after.mp4 through the MSIX winapp alias (PR 0.8.1.96)](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 36 s)](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| Publisher mismatch on `devcert.pfx`: hint adds `--output` and `--if-exists overwrite` | ✅ | ✅ |
| Running the printed hint replaces `devcert.pfx`, and the next `pack` signs the package (main: still fails) | ✅ | ✅ |
| `cert generate` on an existing file names `--if-exists overwrite` in its error | ✅ | – |
| `--json` "already exists" error output unchanged | ✅ | – |
| A certificate with another name (`mycert.pfx`, `other.pfx`) gets no overwrite suggestion | ✅ | – |
| Certificate given as `..\devcert.pfx` → suggestion uses its full path | ✅ | – |
| With a custom `--cert-password`, following the hint keeps `pack` working | ❌ | – |

# Python package identity

This console sample calls `Windows.ApplicationModel.Package` to compare ordinary execution with Windows package identity.

Follow the [Python prerequisites](../../docs/guides/python.md#prerequisites) and enable **Windows Developer Mode** before the identity run.

## 1. Initialize

```powershell
cd .\samples\python-identity
winapp init --use-defaults --add-python-bindings
```

## 2. Prepare the application environment

```powershell
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -e .\.winapp\python\winapp_bindings
```

Skip environment creation if `.venv` already exists. Both runs below import these same installed packages.

## 3. Run with development identity

```powershell
winapp run --identity .\app.py
```

Expected output: `Package Family Name: python-identity.debug_publisherhash`.

## 4. Clear development identity

```powershell
winapp identity clear
```

This removes the development registration and private environment while keeping the generated bindings. See [cleanup behavior](../../docs/guides/python.md#6-clean-up-development-identity) for recovery and preserved data.

## 5. Compare without identity

```powershell
.\.venv\Scripts\python.exe .\app.py
```

Expected output: `Not packaged`, because this interpreter has no Windows package identity.

## 6. Package as MSIX

Follow the [Python guide's MSIX workflow](../../docs/guides/python.md#7-package-as-msix).

## Test

From the repository root, with Pester 5 and a built Python wheel:

```powershell
.\scripts\test-samples.ps1 -Samples python-identity -WinappPath .\artifacts\python
```

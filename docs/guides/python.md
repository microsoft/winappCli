<!-- mslearn: true -->
<!-- description: Use winapp with Python to generate Windows API bindings, run a script with package identity, clean up development identity, and prepare an MSIX. -->

# Using winapp CLI with Python

> [!IMPORTANT]
> Python support in WinApp CLI is in **Preview** and experimental.

This guide creates a Python console app that checks its Windows package identity, the app registration required by some Windows APIs. Run it normally to see **Not packaged**, then with `winapp run --identity` to print its package family name.

For complete source, see the [Python identity sample](../../samples/python-identity).

## Prerequisites

- **Windows 11**.
- **Windows CPython 3.11-3.14**, x64 or ARM64.
- **The Python edition of winapp (Preview).** For a local build from this repository, [install the wheel from your winapp build](../../src/winapp-python/docs/development.md#install-and-try-the-local-wheel). When published to PyPI:

```powershell
python -m pip install --upgrade microsoft-winappcli
python -m winappcli --help
```

The package includes the native CLI.

Use this Python package's `winapp` command below. If `winapp` resolves to another installation, use `python -m winappcli` with the Python where you installed the package.

## 1. Prepare the Python project

```powershell
mkdir python-identity
cd .\python-identity
python -m venv .venv
```

Skip `python -m venv .venv` if `.venv` already exists. Both the identity run and the packaging step below use the packages installed in this environment.

## 2. Initialize the project

```powershell
winapp init . --use-defaults --add-python-bindings
```

This prepares SDKs, a manifest and icons, creates `pyproject.toml`, and generates a bindings package under `.winapp\python\winapp_bindings`. If the native step prints `No known project type`, continue when Python setup reports **Python bindings generated** or **Bindings current**.

To use the Windows SDK's `Package` API, replace `additional-winmds = []` in the `[tool.winapp.python-bindings]` table in `pyproject.toml` with:

```toml
additional-winmds = [
    { namespace = "Windows.ApplicationModel", classes = ["Package"] },
]
```

This adds `Package` without removing the default Windows App SDK bindings. Keep the other settings unchanged, then regenerate:

```powershell
winapp generate
```

Install the generated bindings into `.venv` (this also installs `dynwinrt`):

```powershell
.\.venv\Scripts\python.exe -m pip install -e .\.winapp\python\winapp_bindings
```

## 3. Add the identity check

Create `app.py`:

```python
from dynwinrt import has_package_identity
from winapp_bindings.windows.application_model import Package


def main() -> int:
    if not has_package_identity():
        print("Not packaged")
        return 0
    package = Package.get_current()
    print(f"Package Family Name: {package.id.family_name}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
```

## 4. Run without identity

```powershell
.\.venv\Scripts\python.exe .\app.py
```

Expected application stdout:

```text
Not packaged
```

## 5. Run with identity

Enable **Windows Developer Mode** in Windows Settings, then run:

```powershell
winapp run --identity .\app.py
```

Expected output has this shape:

```text
Package Family Name: python-identity.debug_publisherhash
```

winapp uses the project's `.venv` and its installed packages by default, running a private copy under `.winapp` with package identity. To use another environment, pass `--python .\my-env\Scripts\python.exe`.

Identity requires a standard x64 or ARM64 CPython 3.11-3.14 installation (conda, Microsoft Store, embedded, debug, and free-threaded layouts are not supported).

## 6. Clean up development identity

```powershell
winapp identity clear
```

This removes this project's development registration and private runtime, not `.venv`, its packages, or application data. If another project owns the same package name, clear it from that project or use a different identity in your manifest.

## 7. Package as MSIX

Build an application directory with PyInstaller, then package that directory with winapp. Use the ordinary `.venv` from [step 1](#1-prepare-the-python-project), not the private identity environment.

### Build the application directory

Install PyInstaller into `.venv`:

```powershell
.\.venv\Scripts\python.exe -m pip install pyinstaller
```

Build the console application:

```powershell
.\.venv\Scripts\pyinstaller.exe --noconfirm --name PythonIdentity .\app.py
```

This creates `dist\PythonIdentity\PythonIdentity.exe` along with the bundled Python runtime and dependencies. Running it directly still prints `Not packaged`.

### Add a console alias

Register an app execution alias so this console app can be launched as `PythonIdentity.exe` after installation:

```powershell
winapp manifest add-alias --name PythonIdentity.exe
```

### Sign and package

Before packaging for distribution, put the CPython, DynWinRT, PyInstaller and other bundled license notices in `dist\PythonIdentity\licenses`.

Generate a development certificate matching the manifest and package the application directory:

```powershell
winapp cert generate --manifest .\Package.appxmanifest --output .\devcert.pfx
winapp package .\dist\PythonIdentity `
  --manifest .\Package.appxmanifest `
  --executable PythonIdentity.exe `
  --cert .\devcert.pfx `
  --output .\dist\PythonIdentity.msix
```

The result is `dist\PythonIdentity.msix`. Its architecture matches the Python used to build the executable. Keep `devcert.pfx` private; use a release-signing certificate for distribution.

### Install and run

Trust the development certificate from **Administrator PowerShell** in your project directory:

```powershell
winapp cert install .\devcert.pfx
```

Then install and launch the console app from normal PowerShell:

```powershell
Add-AppxPackage .\dist\PythonIdentity.msix
PythonIdentity.exe
```

The installed app prints its package family name instead of `Not packaged`, without needing a separate Python installation.

To reinstall after code changes, increment `Version` in `Package.appxmanifest` first. Uninstall the app through Windows Settings when finished.

## Next steps

- [Python identity sample](../../samples/python-identity): runnable sample project for this guide.
- [CLI reference](../usage.md): manifests, certificates, signing and packaging.

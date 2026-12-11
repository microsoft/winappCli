# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.

"""Run a script with a project-owned development registration and the application's packages."""

from contextlib import ExitStack, contextmanager, nullcontext, redirect_stdout, suppress
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import sys
import tempfile
import uuid
import xml.etree.ElementTree as ET

from .dependencies import validate_project_python
from .errors import WinappError
from .paths import local_path
from .progress import Workflow
from .python_runtime import (
    Interpreter, application_environment, file_digest, prepare_runtime, probe_interpreter, runtime_key,
    select_identity_python,
)
from .tools import run_tool

RECORD_NAME = "python-identity.json"
ROOT_NAME = "python-identity"
APPX_NS = "{http://schemas.microsoft.com/appx/manifest/foundation/windows10}"
GENERATION = re.compile(r"v-[0-9a-f]{12}")
QUERY = """
$manager = [Windows.Management.Deployment.PackageManager,Windows.Management.Deployment,ContentType=WindowsRuntime]::new()
$packages = @(Get-AppxPackage -Name $env:WINAPP_PY_PACKAGE |
    Where-Object { $_.Name -eq $env:WINAPP_PY_PACKAGE } | ForEach-Object {
        $p = $manager.FindPackageForUser('', $_.PackageFullName)
        [pscustomobject]@{ Name=$p.Id.Name; PackageFullName=$p.Id.FullName; Publisher=$p.Id.Publisher;
            InstalledPath=$p.InstalledPath; ExternalPath=$p.EffectiveExternalPath; IsDevelopmentMode=$p.IsDevelopmentMode }
    })
ConvertTo-Json -InputObject $packages -Compress -Depth 3
"""
REMOVE = "Remove-AppxPackage -Package $env:WINAPP_PY_PACKAGE -PreserveApplicationData -Confirm:$false"
VERIFY = """
import ctypes, json, sys, sysconfig
from ctypes import wintypes
k = ctypes.WinDLL("kernel32", use_last_error=True)
k.GetCurrentPackageFullName.argtypes = [ctypes.POINTER(wintypes.UINT), wintypes.LPWSTR]
k.GetCurrentPackageFullName.restype = wintypes.LONG
n = wintypes.UINT()
name = None
if k.GetCurrentPackageFullName(ctypes.byref(n), None) == 122:
    buf = ctypes.create_unicode_buffer(n.value)
    if k.GetCurrentPackageFullName(ctypes.byref(n), buf) == 0:
        name = buf.value
k.GetModuleFileNameW.argtypes = [wintypes.HMODULE, wintypes.LPWSTR, wintypes.DWORD]
k.GetModuleFileNameW.restype = wintypes.DWORD
image = ctypes.create_unicode_buffer(32768)
if not k.GetModuleFileNameW(None, image, len(image)):
    raise ctypes.WinError(ctypes.get_last_error())
print(json.dumps([name, image.value, sys._base_executable, sys.prefix, sys.base_prefix,
                  sys.version.split()[0], sysconfig.get_platform()]))
"""


def _manifest(project: Path, selected: Path | None) -> tuple[Path, str, str]:
    for candidate in ([selected] if selected is not None else [Path("Package.appxmanifest"), Path("appxmanifest.xml")]):
        path = local_path(project / candidate, boundary=project)
        if path.is_file():
            break
    else:
        raise WinappError("Package manifest not found. Pass --manifest or run 'winapp manifest generate'.")
    try:
        root = ET.parse(path).getroot()
    except ET.ParseError as error:
        raise WinappError(f"Invalid appxmanifest at {path}: {error}") from error
    identity = root.find(f"{APPX_NS}Identity")
    apps = root.findall(f"{APPX_NS}Applications/{APPX_NS}Application")
    if identity is None or len(apps) != 1 or not apps[0].get("Id"):
        raise WinappError("Python identity requires a manifest with one Identity and one Application.")
    name, publisher = identity.get("Name", ""), identity.get("Publisher", "")
    if not re.fullmatch(r"[\w.-]+", name, re.ASCII) or not publisher or re.search(r"\$[\w]+\$", publisher):
        raise WinappError("Python identity requires literal Identity Name and Publisher values.")
    return path, name if name.endswith(".debug") else name + ".debug", publisher


def _require_developer_mode() -> None:
    import winreg

    try:
        with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE,
                            r"SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock") as key:
            enabled, _ = winreg.QueryValueEx(key, "AllowDevelopmentWithoutDevLicense")
    except FileNotFoundError:
        enabled = 0
    if enabled != 1:
        raise WinappError("Enable Windows Developer Mode in Windows Settings before running with development identity.")


@contextmanager
def _lock(path: Path, message: str):
    import msvcrt

    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("a+b") as stream:
        stream.seek(0)
        try:
            msvcrt.locking(stream.fileno(), msvcrt.LK_NBLCK, 1)
        except OSError as error:
            raise WinappError(message) from error
        try:
            yield
        finally:
            stream.seek(0)
            msvcrt.locking(stream.fileno(), msvcrt.LK_UNLCK, 1)


def _operation_lock(project: Path):
    return _lock(local_path(project / ".winapp" / ".python-identity.lock", boundary=project),
                 "This project's identity is in use. Wait for the other run to exit.")


@contextmanager
def _registration_locks(*names: str):
    home = local_path(Path.home())
    with ExitStack() as stack:
        for name in sorted({n.casefold() for n in names}):
            key = hashlib.sha256(name.encode()).hexdigest()
            path = local_path(home / ".winapp" / "state" / "python-identity-locks" / f"{key}.lock", boundary=home)
            stack.enter_context(_lock(path, f"{name} is being registered by another project. Retry after it finishes."))
        yield


def _powershell(script: str, package: str) -> str:
    exe = Path(os.environ.get("SystemRoot", r"C:\Windows")) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    command = "$ErrorActionPreference='Stop';[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false);\n" + script
    try:
        result = subprocess.run([str(exe), "-NoProfile", "-NonInteractive", "-Command", command],
                                env={**os.environ, "WINAPP_PY_PACKAGE": package}, timeout=60, capture_output=True,
                                text=True, encoding="utf-8", errors="replace", check=False)
    except (OSError, subprocess.TimeoutExpired) as error:
        raise WinappError(f"Could not query or update Windows package {package}: {error}") from error
    if result.returncode:
        raise WinappError(f"Windows package operation failed for {package}: {(result.stderr or result.stdout).strip()}")
    return result.stdout.strip()


def _directory_id(directory: Path) -> str:
    info = directory.stat()
    if not info.st_ino:
        raise WinappError(f"Cannot verify ownership of the local cache at {directory}.")
    return f"{info.st_dev:x}:{info.st_ino:x}"


def _read_record(project: Path, cache: Path) -> dict | None:
    path = local_path(cache.parent / RECORD_NAME, boundary=project)
    if not path.exists():
        if cache.exists():
            raise WinappError(f"Private directory exists without an ownership record: {cache}. Refusing to modify it.")
        return None
    try:
        r = json.loads(path.read_text(encoding="utf-8"))
        if (not isinstance(r, dict) or r.get("schema") != 3
            or not all(isinstance(r.get(k), str) and r[k] for k in ("cache_id", "project", "generation", "package", "publisher"))
            or not Path(r["project"]).is_absolute() or not GENERATION.fullmatch(r["generation"])
            or not re.fullmatch(r"[\w.-]+\.debug", r["package"], re.ASCII)
            or any(r.get(k) is not None and not isinstance(r[k], str) for k in ("key", "full_name", "stamp"))):
            raise ValueError("unknown format")
    except ValueError as error:
        raise WinappError(f"Unrecognized Python identity ownership record: {path}. No files or registration changed. "
                          "For an older preview, use that version's 'winapp identity clear' first.") from error
    if (cache.exists() and _directory_id(cache) != r["cache_id"]) or (not cache.exists() and Path(r["project"]) != project):
        raise WinappError(f"The ownership record does not identify this cache: {cache}. "
                          "Do not copy .winapp between projects; clear the identity in its owning project.")
    return r


def _write_record(project: Path, record: dict) -> None:
    destination = local_path(project / ".winapp" / RECORD_NAME, boundary=project)
    with tempfile.NamedTemporaryFile(dir=destination.parent, prefix=".identity-", delete=False) as f:
        temp = Path(f.name)
        f.write(json.dumps(record, indent=2).encode() + b"\n")
    try:
        os.replace(temp, destination)
    finally:
        temp.unlink(missing_ok=True)


def _clear_readonly(func, path, _exc) -> None:
    os.chmod(path, stat.S_IWRITE)
    func(path)


def _remove_tree(path: Path) -> None:
    kw = {"onexc": _clear_readonly} if sys.version_info >= (3, 12) else {"onerror": _clear_readonly}
    shutil.rmtree(path, **kw)


def _registration(project: Path, name: str, record: dict | None, *, publisher: str | None = None) -> str | None:
    try:
        packages = json.loads(_powershell(QUERY, name))
    except ValueError as error:
        raise WinappError(f"Windows returned invalid registration information for {name}.") from error
    if not isinstance(packages, list):
        raise WinappError(f"Windows returned an unexpected registration list for {name}.")
    if not packages:
        return None
    if len(packages) == 1 and isinstance(packages[0], dict):
        p = packages[0]
        p_name, p_pub = p.get("Name"), p.get("Publisher")
        full, location, external = p.get("PackageFullName"), p.get("InstalledPath"), p.get("ExternalPath")
        if (isinstance(p_name, str) and p_name.casefold() == name.casefold() and isinstance(p_pub, str)
            and p.get("IsDevelopmentMode") is True and isinstance(full, str)
            and full.casefold().startswith(name.casefold() + "_")
            and isinstance(location, str) and isinstance(external, str)):
            current = project / ".winapp" / "debug"
            if record is not None:
                previous = Path(record["project"]) / ".winapp" / "debug"
                # InstalledPath is Windows' recorded string even after a folder move. InstallLocation is not.
                runtime = previous.parent / ROOT_NAME / record["generation"] / "runtime"
                if (record["package"].casefold() == name.casefold()
                    and p_pub.casefold() == record["publisher"].casefold()
                    and record.get("full_name") in (None, full) and Path(location) == previous
                    and Path(external) == runtime and (previous == current or not runtime.exists())):
                    return full
            elif publisher is not None:
                ext = Path(external)
                if (p_pub.casefold() == publisher.casefold() and Path(location) == current
                    and ext.name.lower() == "runtime" and ext.parent.parent == project / ".winapp" / ROOT_NAME
                    and GENERATION.fullmatch(ext.parent.name)):
                    return full
    raise WinappError(f"{name} is already registered and cannot be verified as this project's. "
                      "Clear it from its owning project or choose a different manifest identity.")


def _cache_key(project: Path, manifest: Path, interpreter: Interpreter) -> str:
    yaml = local_path(project / "winapp.yaml", boundary=project)
    return hashlib.sha256(json.dumps([str(project), str(manifest), file_digest(manifest),
                                     file_digest(yaml) if yaml.is_file() else None,
                                     runtime_key(interpreter, project)]).encode()).hexdigest()


def _stamp(venv: Path, info: Interpreter) -> str | None:
    files = ("Scripts/python.exe", "pyvenv.cfg", "Lib/site-packages/winapp-project.pth",
             "runtime/python.exe", f"runtime/{info.dll.name}")
    paths = [local_path(venv / name, boundary=venv) for name in files]
    if not all(p.is_file() for p in paths):
        return None
    return hashlib.sha256("".join(file_digest(p) for p in paths).encode()).hexdigest()


def _discard_other_generations(cache: Path, keep: Path) -> None:
    for old in cache.iterdir():
        if old != keep and GENERATION.fullmatch(old.name):
            try:
                _remove_tree(local_path(old, boundary=cache))
            except OSError as error:
                print(f"Warning: could not remove the previous runtime {old}: {error}. "
                      "Close its processes before clearing.", file=sys.stderr)


def _verify(venv: Path, info: Interpreter, full_name: str) -> None:
    try:
        result = subprocess.run([str(venv / "Scripts/python.exe"), "-I", "-B", "-c", VERIFY], cwd=venv,
                                capture_output=True, text=True, encoding="utf-8", errors="replace",
                                env=application_environment(venv), timeout=30, check=False)
        if result.returncode:
            raise WinappError(f"Private Python could not verify its identity: {(result.stderr or result.stdout).strip()}")
        values = json.loads(result.stdout.strip().splitlines()[-1])
        if not isinstance(values, list) or len(values) != 7 or not all(isinstance(v, str) for v in values[1:]):
            raise ValueError("invalid process information")
        name, image, worker, prefix, base, version, platform = values
    except (ValueError, IndexError, OSError, subprocess.TimeoutExpired) as error:
        raise WinappError(f"Could not verify the private Python: {error}") from error
    if (name != full_name or Path(image) != venv / "runtime/python.exe" or Path(worker) != Path(image)
        or Path(prefix) != venv or Path(base) != venv / "runtime"
        or version != str(info.version) or platform != info.platform):
        raise WinappError(f"Private Python does not have the expected identity or runtime: package={name}, image={image}.")


def _prepare(project: Path, cache: Path, native: Path, manifest: Path, name: str, publisher: str, info: Interpreter,
             record: dict | None, verbose: bool) -> Path:
    key = _cache_key(project, manifest, info)
    previous_name = record["package"] if record else name
    previous = _registration(project, previous_name, record, publisher=None if record else publisher)
    target_existing = (
        _registration(project, name, None, publisher=publisher)
        if name.casefold() != previous_name.casefold() else None
    )
    if record and previous and record.get("key") == key and record.get("full_name") == previous:
        venv = local_path(cache / record["generation"], boundary=cache)
        if record.get("stamp") and _stamp(venv, info) == record["stamp"]:
            _verify(venv, info, previous)
            print("Reusing development identity", flush=True)
            return venv

    _require_developer_mode()
    new_cache = not cache.exists()
    cache.mkdir(exist_ok=True)
    venv = cache / ("v-" + uuid.uuid4().hex[:12])
    try:
        pending = {"schema": 3, "cache_id": _directory_id(cache), "project": str(project), "generation": venv.name,
                   "package": name, "publisher": publisher, "full_name": None}
        if new_cache:
            _write_record(project, pending if record is None else {**record, "cache_id": pending["cache_id"]})
    except (OSError, WinappError):
        if new_cache:
            with suppress(OSError):
                cache.rmdir()
        raise
    with Workflow("Preparing development identity", verbose=verbose) as workflow:
        venv.mkdir()
        registration_attempted = False
        wrote_pending = False
        try:
            with workflow.step("Copy local Python and link application packages"):
                prepare_runtime(venv, info, verbose=verbose)
                if _cache_key(project, manifest, info) != key:
                    raise WinappError("Python or the manifest changed during preparation. Retry after the update finishes.")
            with workflow.step("Register and verify identity"):
                local_path(project / ".winapp" / "debug", boundary=project)
                if previous:
                    if _registration(project, previous_name, record, publisher=None if record else publisher) != previous:
                        raise WinappError("The development registration changed during preparation; retry.")
                    _powershell(REMOVE, previous)
                if target_existing:
                    if _registration(project, name, None, publisher=publisher) != target_existing:
                        raise WinappError("The development registration changed during preparation; retry.")
                    _powershell(REMOVE, target_existing)
                _registration(project, name, None)
                _write_record(project, pending)
                wrote_pending = True
                # Native registration can succeed before a later step fails. Clean up on error; if cleanup
                # itself fails, keep the pending record and host so 'winapp identity clear' can remove it.
                registration_attempted = True
                _discard_other_generations(cache, venv)
                args = [str(native), "create-debug-identity", str(venv / "runtime/python.exe"), "--manifest", str(manifest)]
                if verbose:
                    args.append("-v")
                run_tool(args, project, verbose=verbose)
                full = _registration(project, name, pending)
                if full is None:
                    raise WinappError(f"Windows did not register the development package {name}.")
                _verify(venv, info, full)
                stamp = _stamp(venv, info)
                if stamp is None:
                    raise WinappError("The private Python cache is incomplete after registration.")
                _write_record(project, {**pending, "full_name": full, "key": key, "stamp": stamp})
        except BaseException:
            if registration_attempted:
                try:
                    full = _registration(project, name, pending)
                    if full is not None:
                        _powershell(REMOVE, full)
                    registration_attempted = False
                except (OSError, WinappError):
                    pass
            raise
        finally:
            if not registration_attempted:
                _remove_tree(venv)
                if wrote_pending or (new_cache and record is None):
                    (cache.parent / RECORD_NAME).unlink(missing_ok=True)
                    with suppress(OSError):
                        cache.rmdir()
        workflow.succeed("Identity ready.")
    return venv


def run_with_identity(
    project: Path, script: Path, script_args: list[str], native: Path,
    manifest_option: Path | None, *, python_option: Path | None = None, verbose: bool = False, quiet: bool = False,
) -> int:
    script = local_path(project / script, boundary=project)
    if script.suffix.lower() != ".py" or not script.is_file():
        raise WinappError(f"An existing project-local .py script is required: {script}")
    manifest, name, publisher = _manifest(project, manifest_option)
    selected = select_identity_python(project, python_option)
    project_venv = python_option is None and selected == project / ".venv/Scripts/python.exe"
    info = probe_interpreter(selected, project, require_venv=project_venv)
    validate_project_python(project, info)
    cache = local_path(project / ".winapp" / ROOT_NAME, boundary=project)
    with _operation_lock(project):
        record = _read_record(project, cache)
        with (_registration_locks(name, record["package"] if record else name),
              open(os.devnull, "w", encoding="utf-8") if quiet else nullcontext(sys.stderr) as status,
              redirect_stdout(status)):
            print(f"Application Python: {selected}", flush=True)
            venv = _prepare(project, cache, native, manifest, name, publisher, info, record, verbose)
        return subprocess.run([str(venv / "Scripts/python.exe"), str(script), *script_args], cwd=project,
                              env=application_environment(venv), check=False).returncode


def clear_identity(project: Path) -> int:
    cache = local_path(project / ".winapp" / ROOT_NAME, boundary=project)
    with _operation_lock(project):
        record = _read_record(project, cache)
        if record is None:
            try:
                _, name, publisher = _manifest(project, None)
            except WinappError as error:
                raise WinappError(f"No Python identity ownership record found in {cache.parent}.") from error
            with _registration_locks(name):
                full = _registration(project, name, None, publisher=publisher)
                if not full:
                    raise WinappError(f"No Python identity ownership record found in {cache.parent}.")
                _powershell(REMOVE, full)
                if _registration(project, name, None, publisher=publisher):
                    raise WinappError(f"The development package {full} is still registered; no files were removed.")
        else:
            with _registration_locks(record["package"]):
                full = _registration(project, record["package"], record)
                if full:
                    _powershell(REMOVE, full)
                    if _registration(project, record["package"], record):
                        raise WinappError(f"The development package {full} is still registered; no files were removed.")
                if cache.exists():
                    _remove_tree(cache)
                (cache.parent / RECORD_NAME).unlink()
    print("Project Python identity cleared; application packages and data were preserved.", flush=True)
    return 0

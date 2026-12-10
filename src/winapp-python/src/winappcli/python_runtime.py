# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.

"""Select the application's Python and build a private Windows identity host from it."""

from dataclasses import dataclass
import hashlib
import json
import os
from pathlib import Path
import shutil
import stat
import subprocess
import sys

from packaging.version import Version

from .errors import WinappError
from .paths import is_reparse_link, local_path, resolved_local_path
from .tools import run_tool

EXCLUDED_STDLIB = frozenset({"site-packages", "test", "idlelib", "turtledemo"})

PROBE = """
import json, os, site, sys, sysconfig
sites = [p for p in site.getsitepackages() if os.path.basename(p).lower() == "site-packages"]
if not os.environ.get("PYTHONNOUSERSITE"):
    include_user = sys.prefix == sys.base_prefix
    if not include_user:
        cfg = os.path.join(sys.prefix, "pyvenv.cfg")
        if os.path.isfile(cfg):
            with open(cfg, encoding="utf-8", errors="replace") as stream:
                for line in stream:
                    k, sep, v = line.partition("=")
                    if sep and k.strip().lower() == "include-system-site-packages":
                        include_user = v.strip().lower() == "true"
                        break
    if include_user:
        user_base = os.environ.get("PYTHONUSERBASE") or site.getuserbase()
        user_site = sysconfig.get_path("purelib", f"{os.name}_user", {"userbase": user_base})
        if user_site and os.path.isdir(user_site):
            base_norm = os.path.normcase(os.path.abspath(sys.base_prefix))
            index = next(
                (i for i, p in enumerate(sites)
                 if os.path.normcase(os.path.abspath(p)).startswith(base_norm + os.sep)),
                len(sites),
            )
            sites.insert(index, user_site)
print(json.dumps({
    "version": sys.version.split()[0], "implementation": sys.implementation.name,
    "platform": sysconfig.get_platform(), "os": sys.platform,
    "standard_abi": not (sysconfig.get_config_var("Py_GIL_DISABLED") or
                         sysconfig.get_config_var("Py_DEBUG") or hasattr(sys, "gettotalrefcount")),
    "prefix": sys.prefix, "base": sys.base_prefix, "base_exe": sys._base_executable,
    "sites": sites,
}))
"""


@dataclass(frozen=True)
class Interpreter:
    version: Version
    platform: str
    prefix: Path
    base: Path
    base_exe: Path
    sites: tuple[Path, ...]
    standard_abi: bool

    @property
    def dll(self) -> Path:
        return self.base / f"python{self.version.major}{self.version.minor}.dll"


def clean_python_environment() -> dict[str, str]:
    environment = dict(os.environ)
    for name in ("PYTHONHOME", "PYTHONPATH", "__PYVENV_LAUNCHER__"):
        environment.pop(name, None)
    return environment


def application_environment(venv: Path) -> dict[str, str]:
    env = clean_python_environment()
    env["VIRTUAL_ENV"] = str(venv)
    env["PATH"] = str(venv / "Scripts") + os.pathsep + env.get("PATH", "")
    env["PYTHONDONTWRITEBYTECODE"] = "1"
    return env


def select_identity_python(project: Path, selected: Path | None = None) -> Path:
    env = project / ".venv"
    if selected is not None:
        candidate = project / selected
    elif os.path.lexists(env):
        candidate = env / "Scripts" / "python.exe"
    elif (project / ".python-version").is_file():
        raise WinappError("Prepare the project's pinned Python environment (for uv, run 'uv sync'), "
                          "or pass --python <python.exe>.")
    else:
        candidate = Path(sys.executable)
    executable = local_path(candidate, allow_root_link=True)
    if executable.suffix.lower() != ".exe" or not executable.is_file():
        raise WinappError(f"Selected Python interpreter not found: {executable}. "
                          "Prepare the application environment or pass --python <python.exe>.")
    return executable


def probe_interpreter(executable: Path, project: Path, *, require_venv: bool = False) -> Interpreter:
    try:
        result = subprocess.run([str(executable), "-I", "-B", "-c", PROBE], cwd=project,
                                capture_output=True, text=True, encoding="utf-8", errors="replace",
                                env=clean_python_environment(), timeout=30, check=False)
    except (OSError, subprocess.TimeoutExpired) as error:
        raise WinappError(f"Could not probe Python at {executable}: {error}") from error
    if result.returncode:
        raise WinappError(f"Selected Python could not start: {executable}. {(result.stderr or result.stdout).strip()}")
    try:
        data = json.loads(result.stdout.strip().splitlines()[-1])
        if (not isinstance(data, dict) or data.get("implementation") != "cpython" or data.get("os") != "win32"
            or data.get("platform") not in ("win-amd64", "win-arm64") or type(data.get("standard_abi")) is not bool
            or not isinstance(data.get("version"), str) or not isinstance(data.get("sites"), list) or not data["sites"]):
            raise ValueError("expected Windows x64 or ARM64 CPython with site-packages")
        paths = [data.get("prefix"), data.get("base"), data.get("base_exe"), *data["sites"]]
        if any(not isinstance(p, str) or not Path(p).is_absolute() for p in paths):
            raise ValueError("expected absolute interpreter paths")
        base = resolved_local_path(Path(paths[1]))
        base_exe = resolved_local_path(Path(paths[2]))
        sites = tuple(dict.fromkeys(resolved_local_path(Path(p)) for p in data["sites"]))
        info = Interpreter(Version(data["version"]), data["platform"], Path(paths[0]), base, base_exe,
                           sites, data["standard_abi"])
    except (ValueError, IndexError) as error:
        raise WinappError(f"Unsupported Python interpreter at {executable}: {error}") from error
    if require_venv and (resolved_local_path(info.prefix) == info.base or info.prefix != executable.parent.parent):
        raise WinappError(f"Expected the selected virtual environment at {executable}, got {info.prefix}.")
    return info


def file_digest(path: Path) -> str:
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def runtime_key(info: Interpreter, project: Path) -> str:
    base = resolved_local_path(info.base)
    base_exe = resolved_local_path(info.base_exe)
    dll = base / f"python{info.version.major}{info.version.minor}.dll"
    resolved_project = resolved_local_path(project)
    cache = resolved_project / ".winapp" / "python-identity"
    if (info.version.major != 3 or not 11 <= info.version.minor <= 14 or not info.standard_abi
        or base_exe != base / "python.exe" or (base / "conda-meta").exists()
        or "windowsapps" in (part.lower() for part in base.parts) or any(base.glob("python*._pth"))
        or not (base / "Lib" / "venv" / "__init__.py").is_file() or not (base / "DLLs").is_dir()
        or not dll.is_file()):
        raise WinappError(f"Cannot copy this Python layout for identity: {base}. Pass --python with a standard "
                          "Windows CPython 3.11-3.14 x64 or ARM64 installation or its virtual environment. "
                          "Store, conda, embedded, debug and free-threaded layouts are not supported.")
    sites = [resolved_local_path(p) for p in info.sites]
    prefix = resolved_local_path(info.prefix)
    if resolved_project.is_relative_to(base) or any(p.is_relative_to(cache) for p in (base, prefix, *sites)):
        raise WinappError("The source Python and the project's private identity runtime must not overlap.")
    return hashlib.sha256(json.dumps([
        str(base), str(info.version), info.platform, [str(p) for p in sites],
        file_digest(base_exe), file_digest(dll),
        file_digest(resolved_local_path(prefix / "pyvenv.cfg")) if prefix != base else None,
    ]).encode()).hexdigest()


def prepare_runtime(venv: Path, info: Interpreter, *, verbose: bool) -> None:
    base = resolved_local_path(info.base)
    base_exe = resolved_local_path(info.base_exe)
    runtime = venv / "runtime"
    runtime.mkdir(parents=True, exist_ok=False)
    for source in (base_exe, *base.glob("pythonw.exe"),
                   *base.glob("*.dll"), *base.glob("LICENSE*.txt")):
        shutil.copy2(local_path(source, boundary=base), runtime / source.name)

    def excluded(directory: str, names: list[str]) -> set[str]:
        in_lib = Path(directory) == base / "Lib"
        skip = {n for n in names if n == "__pycache__" or (in_lib and n.lower() in EXCLUDED_STDLIB)}
        for name in set(names) - skip:
            source = Path(directory) / name
            if is_reparse_link(source.lstat()):
                raise WinappError(f"Cannot copy a linked Python runtime file: {source}. Select another Python.")
        return skip

    for name in ("Lib", "DLLs", "tcl"):
        source = local_path(base / name, boundary=base)
        if source.is_dir():
            shutil.copytree(source, runtime / name, ignore=excluded)
    # Windows multiprocessing starts sys._base_executable, not necessarily the venv launcher.
    # Create the venv with the copy so both the application and its workers use the registered EXE.
    run_tool([str(runtime / "python.exe"), "-I", "-B", "-m", "venv", "--without-pip", str(venv)],
             runtime, verbose=verbose, environment=clean_python_environment())
    site_dir = local_path(venv / "Lib" / "site-packages", boundary=venv)
    # addsitedir processes editable installs' own .pth files; a plain path line doesn't.
    (site_dir / "winapp-project.pth").write_text(
        "".join(f"import site; site.addsitedir({ascii(str(resolved_local_path(path)))})\n" for path in info.sites),
        encoding="ascii")

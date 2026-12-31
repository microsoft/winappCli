# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.

import os
import json
from pathlib import Path
import subprocess

from packaging.version import InvalidVersion, Version

from .errors import WinappError


def _child_environment(environment: dict[str, str] | None = None) -> dict[str, str]:
    result = dict(os.environ if environment is None else environment)
    result["WINAPP_CLI_CALLER"] = "python"
    return result


def run_tool(
    arguments: list[str], project: Path, *, verbose: bool = False,
    environment: dict[str, str] | None = None,
) -> str:
    if verbose:
        print(f"> {arguments[0]}", flush=True)
    try:
        result = subprocess.run(
            arguments, cwd=project, text=True, encoding="utf-8", errors="replace",
            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, check=False,
            env=_child_environment(environment),
        )
    except OSError as error:
        raise WinappError(f"Could not start {arguments[0]}: {error}") from error
    if result.returncode != 0:
        raise WinappError(
            f"{Path(arguments[0]).name} failed (exit {result.returncode}).\n{result.stdout.strip()}"
        )
    if verbose and result.stdout.strip():
        print(result.stdout.rstrip(), flush=True)
    return result.stdout


def installed_codegen_version(project: Path, python: Path) -> Version | None:
    output = run_tool([
        str(python), "-I", "-c",
        "import importlib.metadata as m, json\n"
        "try: value = m.version('dynwinrt-codegen')\n"
        "except m.PackageNotFoundError: value = None\n"
        "print(json.dumps(value))",
    ], project)
    try:
        value = json.loads(output)
    except json.JSONDecodeError as error:
        raise WinappError("Generator Python returned invalid codegen package metadata.") from error
    if value is None:
        return None
    if not isinstance(value, str):
        raise WinappError("Generator Python returned invalid codegen package metadata.")
    try:
        return Version(value)
    except InvalidVersion as error:
        raise WinappError("dynwinrt-codegen has invalid version metadata; reinstall the package.") from error


_CODEGEN_CAPABILITIES: dict[Path, frozenset[str]] = {}


def codegen_supports_spec(executable: Path) -> bool:
    return "input.spec" in _CODEGEN_CAPABILITIES.get(executable, frozenset())


def find_codegen(project: Path, expected_version: Version | None, python: Path) -> tuple[Path, Version]:
    executable = python.parent / "dynwinrt-codegen.exe"
    install = subprocess.list2cmdline(["winapp", "restore", str(project)])
    required = f"dynwinrt-codegen=={expected_version}" if expected_version is not None else "dynwinrt-codegen"
    if not executable.is_file():
        raise WinappError(
            f"{required} is not installed in the generator environment. Run: {install}"
        )
    actual = installed_codegen_version(project, python)
    if actual is None:
        raise WinappError(f"The installer did not provide {required} package metadata. Run: {install}")
    if expected_version is not None and actual != expected_version:
        raise WinappError(f"The project requires {required}, but the generator environment has {actual}. Run: {install}")
    capabilities = frozenset(run_tool([str(executable), "capabilities"], project).splitlines())
    missing = {
        "lang.py", "selector.namespace-class", "input.winmd-list", "input.ref-list",
        "python.winappsdk-bootstrap-config",
    } - capabilities
    if missing:
        raise WinappError(f"dynwinrt-codegen is missing required capabilities: {', '.join(sorted(missing))}")
    _CODEGEN_CAPABILITIES[executable] = capabilities
    return executable, actual


def signed_exit_code(code: int) -> int:
    # Windows subprocess returns a DWORD, but SystemExit needs a signed C int.
    return code - (1 << 32) if code >= (1 << 31) else code


def forward_native(executable: Path, args: list[str], project: Path) -> int:
    environment = _child_environment()
    try:
        result = subprocess.run(
            [str(executable), *args], cwd=project, check=False,
            env=environment,
        )
        return signed_exit_code(result.returncode)
    except OSError as error:
        raise WinappError(f"Could not start native winapp at {executable}: {error}") from error

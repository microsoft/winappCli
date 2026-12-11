# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.

from collections.abc import Callable, Iterator
from contextlib import contextmanager
import os
from pathlib import Path
import sys
import tempfile
import tomllib

from packaging.specifiers import InvalidSpecifier, SpecifierSet
from packaging.version import Version
import tomlkit
from tomlkit.toml_document import TOMLDocument

from .errors import WinappError
from .paths import local_path
from .python_runtime import Interpreter, clean_python_environment, probe_interpreter
from .tools import run_tool


def read_pyproject(project: Path) -> dict:
    source = local_path(project / "pyproject.toml", boundary=project)
    if not source.is_file():
        return {}
    try:
        return tomllib.loads(source.read_text(encoding="utf-8-sig"))
    except tomllib.TOMLDecodeError as error:
        raise WinappError(f"Invalid {source}: {error}") from error


def edit_pyproject(project: Path, update: Callable[[TOMLDocument], None]) -> None:
    source = local_path(project / "pyproject.toml", boundary=project)
    before = source.read_bytes() if source.exists() else b""
    try:
        document = tomlkit.parse(before.decode("utf-8-sig"))
        update(document)
        text = tomlkit.dumps(document)
        if b"\r\n" in before:
            text = text.replace("\r\n", "\n").replace("\n", "\r\n")
        after = (b"\xef\xbb\xbf" if before.startswith(b"\xef\xbb\xbf") else b"") + text.encode("utf-8")
        tomllib.loads(after.decode("utf-8-sig"))
    except (tomlkit.exceptions.ParseError, tomllib.TOMLDecodeError) as error:
        raise WinappError(f"Cannot update {source}: {error}") from error
    if before == after:
        return
    with tempfile.NamedTemporaryFile(prefix=f".{source.name}-", dir=source.parent, delete=False) as stream:
        temporary = Path(stream.name)
        stream.write(after)
    try:
        if (source.read_bytes() if source.exists() else b"") != before:
            raise WinappError(f"{source} changed during configuration; not overwriting it.")
        os.replace(temporary, source)
    finally:
        temporary.unlink(missing_ok=True)


def validate_project_python(project: Path, interpreter: Interpreter) -> None:
    settings = read_pyproject(project).get("project", {})
    if not isinstance(settings, dict):
        raise WinappError("[project] in pyproject.toml must be a table.")
    requirement = settings.get("requires-python")
    if requirement is None:
        return
    if not isinstance(requirement, str):
        raise WinappError("[project].requires-python must be a version constraint string.")
    try:
        compatible = SpecifierSet(requirement).contains(interpreter.version, prereleases=True)
    except InvalidSpecifier as error:
        raise WinappError(f"Invalid project requires-python: {requirement}") from error
    if not compatible:
        raise WinappError(f"Project requires Python {requirement}, but the selected environment uses {interpreter.version}. "
                          "Prepare the project .venv or pass --python <python.exe>.")


@contextmanager
def temporary_codegen_python(project: Path, *, verbose: bool = False) -> Iterator[Path]:
    directory = local_path(project / ".winapp", boundary=project)
    directory.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".codegen-", dir=directory) as temporary:
        target = local_path(Path(temporary), boundary=project)
        run_tool(
            [sys.executable, "-I", "-m", "venv", "--without-pip", str(target)],
            target, verbose=verbose, environment=clean_python_environment(),
        )
        executable = local_path(target / "Scripts" / "python.exe", boundary=project)
        probe_interpreter(executable, target, require_venv=True)
        yield executable


def pip_command(executable: Path, *arguments: str) -> list[str]:
    return [sys.executable, "-I", "-m", "pip", "--python", str(executable), *arguments]


def install_codegen(project: Path, executable: Path, version: Version | None, *, verbose: bool = False) -> None:
    if verbose:
        requested = f"dynwinrt-codegen=={version}" if version is not None else "the latest dynwinrt-codegen"
        print(f"Installing {requested} in the generator environment: {executable}...", flush=True)
    resolution = ["--force-reinstall"] if version is not None else ["--upgrade", "--force-reinstall", "--pre"]
    requirement = f"dynwinrt-codegen=={version}" if version is not None else "dynwinrt-codegen"
    working_directory = executable.parent.parent if executable.parent.parent.is_dir() else project
    run_tool(
        pip_command(executable, "install", "--disable-pip-version-check", "--no-input",
                    "--only-binary=:all:", *resolution, requirement),
        working_directory, verbose=verbose, environment=clean_python_environment(),
    )

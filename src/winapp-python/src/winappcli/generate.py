# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.

import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import stat
import tempfile
import tomllib
import uuid
from collections.abc import Iterator
from contextlib import contextmanager, nullcontext

from packaging.requirements import InvalidRequirement, Requirement
from packaging.utils import canonicalize_name
from packaging.version import Version

from .config import BindingsConfig, set_codegen_version
from .dependencies import install_codegen, temporary_codegen_python
from .errors import WinappError
from .metadata import WinmdInventory, load_inventory, select_metadata
from .paths import check_output_tree, is_reparse_link, local_path, unique_paths
from .progress import Workflow
from .tools import codegen_supports_spec, find_codegen, run_tool

MARKER = ".winapp-python.json"
IGNORED_OUTPUT_DIRS = frozenset({".b", ".dynwinrt-build", "__pycache__", "build", "dist"})
BOOTSTRAP_DLL = "Microsoft.WindowsAppRuntime.Bootstrap.dll"


@contextmanager
def prepare_codegen(
    project: Path, version: Version | None, *, verbose: bool = False, progress: Workflow | None = None,
) -> Iterator[tuple[Path, Version]]:
    with temporary_codegen_python(project, verbose=verbose) as python:
        with progress.step("Install generator") if progress else nullcontext() as step:
            install_codegen(project, python, version, verbose=verbose)
            executable, selected = find_codegen(project, version, python)
            if version is None:
                set_codegen_version(project, selected)
            if step:
                step.complete(f"Codegen: {selected}")
        yield executable, selected


def _bootstrap_inputs(
    config: BindingsConfig, inventory: WinmdInventory, *, verbose: bool = False,
) -> tuple[str | None, tuple[Path, ...]]:
    versions = [
        package.version for package in inventory.packages
        if package.name.lower() == "microsoft.windowsappsdk"
    ]
    if len(versions) > 1:
        raise WinappError("The restored inventory contains multiple Microsoft.WindowsAppSDK packages.")
    if not versions:
        return None, ()
    version = re.fullmatch(r"(\d+)\.(\d+)(?:\.\d+){1,2}", versions[0])
    if version is None:
        if verbose:
            print("Bootstrap configuration was not generated: it requires a stable Windows App SDK version.", flush=True)
        return None, ()
    # Native restore also supplies x86 and ARM64EC, which DynWinRT does not ship.
    candidates = tuple(
        local_path(config.project / ".winapp" / "bin" / architecture / BOOTSTRAP_DLL, boundary=config.project)
        for architecture in ("x64", "arm64")
    )
    dlls = tuple(path for path in candidates if path.is_file())
    if not dlls:
        raise WinappError("Windows App SDK Bootstrap DLLs are missing. Run 'winapp restore' to restore them.")
    return f"{int(version[1])}.{int(version[2])}", dlls


def _hash_file(digest, path: Path) -> None:
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)


def _inputs_digest(
    config: BindingsConfig, roots: tuple[Path, ...], refs: tuple[Path, ...], codegen_version: Version,
    bootstrap_version: str | None, bootstrap_dlls: tuple[Path, ...], inventory: WinmdInventory,
) -> str:
    digest = hashlib.sha256(json.dumps({
        "package": config.package,
        "codegen": str(codegen_version),
        "additional_winmds": [
            {"path": str(entry.path) if entry.path else None,
             "namespace": entry.namespace, "classes": entry.classes}
            for entry in config.additional_winmds
        ],
        "packages": [(p.name, p.version) for p in inventory.packages],
        "emit": [str(path) for path in roots],
        "refs": [str(path) for path in refs],
        "package_layout": "src",
        "bootstrap_version": bootstrap_version,
        "bootstrap_dlls": [str(path) for path in bootstrap_dlls],
    }, sort_keys=True).encode("utf-8"))
    for path in unique_paths([*roots, *refs]):
        digest.update(str(path).lower().encode("utf-8"))
        _hash_file(digest, path)
        documentation = path.with_suffix(".xml")
        if documentation.is_file():
            local_path(documentation)
            _hash_file(digest, documentation)
    for path in bootstrap_dlls:
        _hash_file(digest, path)
    return digest.hexdigest()


def _output_stamp(directory: Path) -> str:
    # Checking size/mtime catches ordinary edits without re-reading thousands of
    # generated files on every restore. --force remains available for a rebuild.
    digest = hashlib.sha256()
    for root, directories, files in os.walk(directory, followlinks=False):
        checked = []
        for name in directories:
            if name in IGNORED_OUTPUT_DIRS or name.endswith(".egg-info"):
                continue
            details = (Path(root) / name).lstat()
            if is_reparse_link(details):
                raise WinappError(f"A generated directory is a symlink or junction: {Path(root) / name}")
            checked.append(name)
        directories[:] = sorted(checked)
        for name in sorted(files):
            if name == MARKER or name.endswith((".pyc", ".pyo")):
                continue
            path = Path(root) / name
            details = path.lstat()
            if is_reparse_link(details):
                raise WinappError(f"A generated file is a symlink or junction: {path}")
            digest.update(path.relative_to(directory).as_posix().encode("utf-8"))
            digest.update(f"|{details.st_size}|{details.st_mtime_ns}\n".encode("ascii"))
    return digest.hexdigest()


def validate_output(output: Path, package: str) -> None:
    check_output_tree(output)
    if not output.exists() or not any(output.iterdir()):
        return
    marker = output / MARKER
    if not marker.is_file():
        raise WinappError(
            f"Refusing to replace {output}: it is not a winapp-managed Python package. "
            "Move your files elsewhere or choose a different package name."
        )
    try:
        owner = json.loads(marker.read_text(encoding="utf-8"))
    except json.JSONDecodeError as error:
        raise WinappError(f"Invalid ownership marker in {output}; refusing to replace it.") from error
    if not isinstance(owner, dict) or owner.get("schema") != 1 or owner.get("package") != package:
        raise WinappError(f"Unrecognized ownership marker in {output}; refusing to replace it.")


def validate_generated_package(
    output: Path, config: BindingsConfig, codegen_version: Version, *, check_tree: bool = True,
) -> None:
    initializer = output / "src" / config.package / "__init__.py"
    if check_tree:
        check_output_tree(output)
    else:
        local_path(initializer, boundary=output)
        local_path(output / "pyproject.toml", boundary=output)
    if not initializer.is_file() or not (output / "pyproject.toml").is_file():
        raise WinappError("Codegen did not produce an installable Python package; previous output was preserved.")
    try:
        document = tomllib.loads((output / "pyproject.toml").read_text(encoding="utf-8"))
    except tomllib.TOMLDecodeError as error:
        raise WinappError(f"Codegen produced an invalid pyproject.toml: {error}") from error
    project = document.get("project")
    if not isinstance(project, dict) or project.get("name") != config.package.replace("_", "-"):
        raise WinappError("Codegen produced an unexpected package name; previous output was preserved.")
    dependencies = project.get("dependencies")
    if not isinstance(dependencies, list) or any(not isinstance(item, str) for item in dependencies):
        raise WinappError("Codegen did not declare its Python runtime dependency.")
    try:
        runtime = [
            Requirement(item) for item in dependencies
            if canonicalize_name(Requirement(item).name) == "dynwinrt"
        ]
    except InvalidRequirement as error:
        raise WinappError(f"Codegen produced an invalid runtime dependency: {error}") from error
    specifiers = list(runtime[0].specifier) if len(runtime) == 1 else []
    exact_pin = len(specifiers) == 1 and specifiers[0].operator == "==" and "*" not in specifiers[0].version
    bounded_range = (
        any(s.operator in {">=", "=="} and "*" not in s.version for s in specifiers)
        and any(s.operator in {"<", "<="} and "*" not in s.version for s in specifiers)
        and all(s.operator in {">=", "<", "<="} and "*" not in s.version for s in specifiers)
    )
    if (
        len(runtime) != 1 or runtime[0].url or runtime[0].marker
        or not (exact_pin or bounded_range)
        or not runtime[0].specifier.contains(codegen_version, prereleases=True)
    ):
        raise WinappError("The generated dynwinrt runtime pin does not match codegen; previous output was preserved.")


def generate(
    config: BindingsConfig, executable: Path | None, codegen_version: Version, *, verbose: bool = False,
    force: bool = False, progress: Workflow | None = None, inventory: WinmdInventory | None = None,
    supports_spec: bool | None = None,
) -> Path:
    if config.codegen_version is None or codegen_version != config.codegen_version:
        raise WinappError("Codegen does not match the project's codegen-version; bindings were not changed.")
    if inventory is None:
        inventory = load_inventory(config.project)
    emit_winmds, refs = select_metadata(config, inventory)
    bootstrap_version, bootstrap_dlls = _bootstrap_inputs(config, inventory, verbose=verbose)
    inputs_digest = _inputs_digest(
        config, emit_winmds, refs, codegen_version, bootstrap_version, bootstrap_dlls, inventory,
    )
    output = local_path(config.output, boundary=config.project)
    marker = output / MARKER
    if marker.is_file() and not force:
        local_path(marker, boundary=config.project)
        try:
            cache = json.loads(marker.read_text(encoding="utf-8"))
        except json.JSONDecodeError as error:
            raise WinappError(f"Invalid ownership marker in {output}; refusing to reuse it.") from error
        if not isinstance(cache, dict) or cache.get("schema") != 1 or cache.get("package") != config.package:
            raise WinappError(f"Unrecognized ownership marker in {output}; refusing to reuse it.")
        if (
            cache.get("codegen_version") == str(codegen_version)
            and cache.get("inputs_digest") == inputs_digest
            and cache.get("files_stamp") == _output_stamp(output)
        ):
            validate_generated_package(output, config, codegen_version, check_tree=False)
            print(f"Bindings current: {config.package}", flush=True)
            if verbose:
                print(f"Bindings output: {output}", flush=True)
            return output
    validate_output(output, config.package)
    output.parent.mkdir(parents=True, exist_ok=True)

    with (
        (prepare_codegen(config.project, codegen_version, verbose=verbose, progress=progress)
         if executable is None else nullcontext((executable, codegen_version))) as (tool, _),
        progress.step("Generate bindings") if progress else nullcontext(),
        tempfile.TemporaryDirectory(prefix=".generate-", dir=output.parent) as temporary,
    ):
        staging = Path(temporary)
        # Codegen derives Python import names from the output leaf, so keep that leaf stable.
        generated = staging / config.package
        all_metadata = unique_paths([*emit_winmds, *refs])
        batch_spec = codegen_supports_spec(tool) if supports_spec is None else supports_spec
        passes: list[tuple[tuple[Path, ...], tuple[Path, ...], str | None, tuple[str, ...], tuple[str, ...]]] = []
        if emit_winmds:
            passes.append((emit_winmds, refs, None, (), ()))
        spec_entries = [entry for entry in config.additional_winmds if entry.classes and entry.path is None]
        if batch_spec and len(spec_entries) > 1:
            qualified = tuple(
                f"{entry.namespace}.{name}" for entry in spec_entries for name in entry.classes
            )
            passes.append(((), all_metadata, None, (), qualified))
            remaining = [entry for entry in config.additional_winmds if entry.classes and entry.path is not None]
        else:
            remaining = [entry for entry in config.additional_winmds if entry.classes]
        for entry in remaining:
            roots = (entry.path,) if entry.path is not None else ()
            references = tuple(path for path in all_metadata if path not in roots)
            passes.append((roots, references, entry.namespace, entry.classes, ()))
        for index, (roots, references, namespace, classes, spec_classes) in enumerate(passes):
            emit_list = staging / f"inputs-{index}.txt"
            ref_list = staging / f"references-{index}.txt"
            emit_list.write_text("".join(f"{path}\n" for path in roots), encoding="utf-8")
            ref_list.write_text("".join(f"{path}\n" for path in references), encoding="utf-8")
            args = [
                str(tool), "generate", "--lang", "py",
                "--winmd-list", str(emit_list), "--ref-list", str(ref_list),
                "--output", str(generated),
            ]
            if bootstrap_version is not None:
                args.extend(("--winappsdk-version", bootstrap_version))
                for dll in bootstrap_dlls:
                    args.extend(("--winappsdk-bootstrap-path", str(dll)))
            if spec_classes:
                spec_path = staging / f"spec-{index}.json"
                spec_path.write_text(
                    json.dumps({"version": 1, "namespaces": [], "classes": list(spec_classes)}),
                    encoding="utf-8",
                )
                args.extend(("--spec", str(spec_path)))
            else:
                if namespace is not None:
                    args.extend(("--namespace", namespace))
                if classes:
                    args.extend(("--class-name", ",".join(classes)))
            run_tool(args, config.project, verbose=verbose)
        validate_generated_package(generated, config, codegen_version)
        (generated / MARKER).write_text(json.dumps({
            "schema": 1, "package": config.package, "codegen_version": str(codegen_version),
            "inputs_digest": inputs_digest, "files_stamp": _output_stamp(generated),
        }, indent=2) + "\n", encoding="utf-8")
        validate_output(output, config.package)
        backup = output.parent / f".{config.package}.backup-{uuid.uuid4().hex}"
        had_output = output.exists()
        if had_output:
            output.rename(backup)
        try:
            generated.rename(output)
        except OSError as error:
            if had_output:
                try:
                    backup.rename(output)
                except OSError as restore_error:
                    raise WinappError(
                        f"Could not publish bindings or restore the old directory. "
                        f"Previous bindings remain at {backup}: {restore_error}"
                    ) from error
            raise
        if had_output:
            shutil.rmtree(backup)
    print(f"Python bindings generated: {output.relative_to(config.project)}", flush=True)
    print("Install this package into your application environment with your package manager.", flush=True)
    if verbose:
        print(f"Bindings output: {output}", flush=True)
    return output

# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.

from collections import deque
from dataclasses import dataclass
import os
from pathlib import Path
import stat
import sys

from .errors import WinappError
from .metadata import load_inventory, packages_hash
from .paths import is_reparse_link, local_path

GLOBAL_VALUE_OPTIONS = frozenset({"--caller", "--project-framework", "--guest-comments", "--guest-inspection"})
VALUE_OPTIONS = GLOBAL_VALUE_OPTIONS | {
    "--config-dir", "--setup-sdks", "--exe", "--name", "--publisher",
    "--output-dir", "--on",
}
BOOLEAN_OPTIONS = frozenset({
    "--use-defaults", "--no-prompt", "--config-only", "--sparse",
    "--ignore-config", "--no-config", "--no-gitignore", "--force",
    "--quiet", "-q", "--verbose", "-v", "--json",
})
IGNORED_DIRECTORIES = frozenset({
    "node_modules", "bin", "obj", "debug", "release", "packages", "dist",
    "build", "out", "target", "artifacts", "testresults", "__pycache__",
    "venv", "site-packages",
})
MAX_CANDIDATES = 10
BOOLEAN_ALIASES = {
    "--no-prompt": "--use-defaults", "--no-config": "--ignore-config",
    "-q": "--quiet", "-v": "--verbose",
}


@dataclass(frozen=True)
class NativeWorkspace:
    project: Path | None
    config_directory: Path | None
    flags: frozenset[str]
    setup_sdks: str

    @property
    def config_only(self) -> bool:
        return "--config-only" in self.flags

    @property
    def skip_bindings(self) -> bool:
        return self.setup_sdks == "none" or not self.flags.isdisjoint({"--sparse", "--ignore-config"})


def resolve_native_workspace(arguments: list[str], directory: Path, *, noninteractive: bool) -> NativeWorkspace:
    values: dict[str, str] = {}
    booleans: dict[str, bool] = {}
    positional: list[str] = []
    uncertain = False
    index = 0
    while index < len(arguments):
        argument = arguments[index]
        index += 1
        if argument == "--":
            positional.extend(arguments[index:])
            break
        name, separator, value = argument.partition("=")
        if not separator and argument.startswith("-"):
            name, separator, value = argument.partition(":")
        if name in BOOLEAN_OPTIONS:
            if not separator:
                value = "true"
                if index < len(arguments) and arguments[index].lower() in {"true", "false"}:
                    value = arguments[index]
                    index += 1
            booleans[BOOLEAN_ALIASES.get(name, name)] = value.lower() == "true"
        elif name in VALUE_OPTIONS:
            if not separator:
                if index >= len(arguments):
                    uncertain = True
                    continue
                value = arguments[index]
                index += 1
            values[name] = value
        elif argument.startswith("-"):
            uncertain = True
        else:
            positional.append(argument)
    defaults = booleans.get("--use-defaults", False)
    project = None
    if not uncertain and len(positional) <= 1:
        if positional:
            project = directory / positional[0]
        elif defaults or noninteractive:
            project = directory
    config_directory = (
        directory / values["--config-dir"]
        if "--config-dir" in values else None
    )
    return NativeWorkspace(
        project, config_directory, frozenset(k for k, enabled in booleans.items() if enabled),
        values.get("--setup-sdks", "").lower(),
    )


def validate_init_workspace(project: Path, *, config_only: bool) -> None:
    if config_only:
        packages_hash(project)
    else:
        load_inventory(project)


def find_init_workspaces(directory: Path, *, config_only: bool) -> list[Path]:
    directory = local_path(directory)
    pending = deque([directory])
    candidates: list[Path] = []
    while pending and len(candidates) < MAX_CANDIDATES:
        project = pending.popleft()
        if (project / "pyvenv.cfg").exists():
            continue
        try:
            source = local_path(project / "winapp.yaml", boundary=project)
            inventory = local_path(project / ".winapp" / "winmds.lock.json", boundary=project)
            if source.is_file() and (config_only or inventory.is_file()):
                validate_init_workspace(project, config_only=config_only)
                candidates.append(project)
        except WinappError as error:
            print(f"warning: Skipping bindings candidate {project}: {error}", file=sys.stderr)
        try:
            with os.scandir(project) as entries:
                children = []
                for entry in entries:
                    if entry.name.startswith(".") or entry.name.lower() in IGNORED_DIRECTORIES:
                        continue
                    info = entry.stat(follow_symlinks=False)
                    if stat.S_ISDIR(info.st_mode) and not is_reparse_link(info):
                        children.append(Path(entry.path))
                pending.extend(sorted(children, key=lambda path: str(path).lower()))
        except PermissionError as error:
            print(f"warning: Cannot search bindings targets in {project}: {error}", file=sys.stderr)
    if pending:
        print("warning: Bindings target search reached 10 candidates; specify a directory if yours is not listed.",
              file=sys.stderr)
    return candidates

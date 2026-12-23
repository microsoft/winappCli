# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.

import os
from pathlib import Path
import stat

from .errors import WinappError


LINK_REPARSE_TAGS = frozenset({
    getattr(stat, "IO_REPARSE_TAG_SYMLINK", 0xA000000C),
    getattr(stat, "IO_REPARSE_TAG_MOUNT_POINT", 0xA0000003),
})


def is_network_path(path: Path | str) -> bool:
    text = str(path).replace("/", "\\")
    if not text.startswith("\\\\"):
        return False
    if text.startswith(("\\\\?\\", "\\\\.\\")):
        return text[4:].upper().startswith("UNC\\")
    return True


def is_reparse_link(info: os.stat_result) -> bool:
    if stat.S_ISLNK(info.st_mode):
        return True
    attributes = getattr(info, "st_file_attributes", 0)
    if not (attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT):
        return False
    tag = getattr(info, "st_reparse_tag", None)
    return tag is None or tag in LINK_REPARSE_TAGS


def _validate_text(full: Path) -> Path:
    if is_network_path(full):
        raise WinappError(f"Use a local path, not a network path: {full}")
    if "\n" in str(full) or "\r" in str(full):
        raise WinappError(f"Paths cannot contain line breaks: {full!s}")
    return full


def resolved_local_path(path: Path) -> Path:
    """Resolve local links on an external root while refusing network targets."""
    full = _validate_text(Path(os.path.abspath(path)))
    real = Path(os.path.realpath(full))
    return _validate_text(real)


def local_path(path: Path, *, boundary: Path | None = None, allow_root_link: bool = False) -> Path:
    """Check lexical containment and reject symlinks/junctions inside the checked boundary."""
    full = _validate_text(Path(os.path.abspath(path)))
    if boundary is not None:
        root = _validate_text(Path(os.path.abspath(boundary)))
        if full == root or not full.is_relative_to(root):
            raise WinappError(f"Path must be inside {root}: {full}")
        resolved_local_path(root)
        relative = full.relative_to(root)
        candidates = [] if allow_root_link else [root]
        current = root
        for part in relative.parts:
            current = current / part
            candidates.append(current)
        for candidate in candidates:
            try:
                info = candidate.lstat()
            except FileNotFoundError:
                continue
            if is_reparse_link(info):
                raise WinappError(f"Symlinks and junctions are not supported here: {candidate}")
        return full

    if not allow_root_link:
        try:
            info = full.lstat()
        except FileNotFoundError:
            info = None
        if info is not None and is_reparse_link(info):
            raise WinappError(f"Symlinks and junctions are not supported here: {full}")
    resolved_local_path(full)
    return full


def winmd_path(path: Path, *, boundary: Path, allow_root_link: bool = False) -> Path:
    full = local_path(path, boundary=boundary, allow_root_link=allow_root_link)
    if full.suffix.lower() != ".winmd" or not full.is_file():
        raise WinappError(f"Metadata file is missing or is not a .winmd file: {full}")
    return full


def unique_paths(paths: list[Path]) -> tuple[Path, ...]:
    by_name = {str(path).lower(): path for path in paths}
    return tuple(by_name[key] for key in sorted(by_name))


def check_output_tree(directory: Path) -> None:
    local_path(directory)
    if not directory.exists():
        return
    if not directory.is_dir():
        raise WinappError(f"Expected a generated package directory: {directory}")
    for root, directories, files in os.walk(directory, followlinks=False):
        for name in directories + files:
            local_path(Path(root) / name, boundary=directory)

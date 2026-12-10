# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.

from pathlib import Path
import subprocess
import sys
from packaging.version import Version
from unittest.mock import patch

from winappcli import dependencies as deps
from winappcli.errors import WinappError

from helpers import ProjectTest


class DependencyTests(ProjectTest):
    def setUp(self):
        super().setUp()
        self.python = self.project / ".winapp" / ".codegen-test" / "Scripts" / "python.exe"

    def test_generator_environment_uses_tool_python_not_application_settings(self):
        (self.project / "pyproject.toml").write_text(
            '[project]\nrequires-python=">=3.14"\ndynamic=["dependencies"]\n'
            '[tool.poetry]\n[tool.pdm]\n[tool.uv]\n', encoding="utf-8",
        )
        for name in ("poetry.lock", "pdm.lock", "Pipfile", "uv.lock"):
            (self.project / name).write_bytes(b"manager-owned data")
        before = {path: path.read_bytes() for path in self.project.iterdir() if path.is_file()}
        with (
            patch.object(deps, "probe_interpreter") as probe,
            patch.object(deps, "run_tool") as run,
        ):
            with deps.temporary_codegen_python(self.project) as python:
                self.assertEqual(python.parent.parent.parent, self.project / ".winapp")
                self.assertTrue(python.parent.parent.name.startswith(".codegen-"))
                self.assertTrue(python.parent.parent.is_dir())
        self.assertEqual(run.call_args.args[0], [
            sys.executable, "-I", "-m", "venv", "--without-pip", str(python.parent.parent),
        ])
        probe.assert_called_once_with(python, python.parent.parent, require_venv=True)
        self.assertFalse(python.parent.parent.exists())
        self.assertFalse((self.project / ".venv").exists())
        self.assertEqual({path: path.read_bytes() for path in before}, before)

    def test_preseeded_environments_are_never_used_or_deleted(self):
        seeded = [
            self.project / ".winapp" / name / "Scripts" / "python.exe"
            for name in ("codegen", ".codegen-leftover")
        ]
        for path in seeded:
            path.parent.mkdir(parents=True)
            path.write_bytes(b"untrusted executable")
        created = []
        with (
            patch.object(deps, "probe_interpreter") as probe,
            patch.object(deps, "run_tool") as run,
        ):
            for _ in range(2):
                with deps.temporary_codegen_python(self.project) as python:
                    self.assertNotIn(python, seeded)
                    self.assertEqual(list(python.parent.parent.iterdir()), [])
                    created.append(python)
                self.assertFalse(python.parent.parent.exists())
        self.assertNotEqual(created[0], created[1])
        self.assertEqual([call.args[0] for call in probe.call_args_list], created)
        self.assertEqual(run.call_count, 2)
        for call in run.call_args_list:
            self.assertEqual(call.args[0][0], sys.executable)
        for path in seeded:
            self.assertEqual(path.read_bytes(), b"untrusted executable")

    def test_temporary_environment_is_cleaned_on_creation_probe_and_caller_failure(self):
        directory = self.project / ".winapp"
        before = set(directory.iterdir())
        for phase in ("create", "probe", "caller", "interrupt"):
            with (
                self.subTest(phase=phase),
                patch.object(deps, "run_tool", side_effect=WinappError("creation failed") if phase == "create" else None),
                patch.object(deps, "probe_interpreter", side_effect=WinappError("probe failed") if phase == "probe" else None),
                self.assertRaises(KeyboardInterrupt if phase == "interrupt" else WinappError),
            ):
                with deps.temporary_codegen_python(self.project):
                    if phase == "interrupt":
                        raise KeyboardInterrupt
                    raise WinappError("caller failed")
            self.assertEqual(set(directory.iterdir()), before)

    def test_redirected_winapp_directory_is_rejected_before_creating_an_environment(self):
        import stat

        directory = self.project / ".winapp"
        original = Path.lstat

        def attributes(path, *args, **kwargs):
            value = original(path, *args, **kwargs)
            if path == directory:
                from types import SimpleNamespace
                return SimpleNamespace(st_mode=value.st_mode, st_file_attributes=stat.FILE_ATTRIBUTE_REPARSE_POINT)
            return value

        with (
            patch.object(Path, "lstat", attributes),
            patch.object(deps, "run_tool") as run,
            self.assertRaisesRegex(WinappError, "Symlinks and junctions"),
        ):
            with deps.temporary_codegen_python(self.project):
                self.fail("A redirected directory was accepted")
        run.assert_not_called()

    def test_project_module_cannot_replace_standard_library_venv(self):
        (self.project / "venv.py").write_text(
            "raise SystemExit('PROJECT_VENV_EXECUTED')\n", encoding="utf-8",
        )
        with deps.temporary_codegen_python(self.project) as python:
            self.assertTrue(python.is_file())
            self.assertFalse((self.project / ".venv").exists())
            result = subprocess.run(
                [str(python), "-I", "-c", "import importlib.util as u; assert u.find_spec('pip') is None"],
                capture_output=True, text=True, timeout=30,
            )
            self.assertEqual(result.returncode, 0, result.stderr)
        self.assertFalse(python.parent.parent.exists())

    def test_codegen_resolves_latest_including_previews_only_when_unpinned(self):
        before = (self.project / "pyproject.toml").read_bytes()
        with patch.object(deps, "run_tool") as run:
            deps.install_codegen(self.project, self.python, None)
        command = run.call_args.args[0]
        self.assertEqual(command[:7], [sys.executable, "-I", "-m", "pip", "--python", str(self.python), "install"])
        self.assertIn("--upgrade", command)
        self.assertIn("--force-reinstall", command)
        self.assertIn("--pre", command)
        self.assertEqual(command[-1], "dynwinrt-codegen")
        self.assertEqual((self.project / "pyproject.toml").read_bytes(), before)

    def test_codegen_install_is_exact_and_independent_of_project_manager(self):
        (self.project / "pyproject.toml").write_text("[tool.poetry]\n[tool.uv]\n", encoding="utf-8")
        self.python.parent.mkdir(parents=True, exist_ok=True)
        with patch.object(deps, "run_tool") as run:
            deps.install_codegen(self.project, self.python, Version("0.1.0rc23"))
        command = run.call_args.args[0]
        self.assertEqual(command[:7], [sys.executable, "-I", "-m", "pip", "--python", str(self.python), "install"])
        self.assertIn("--only-binary=:all:", command)
        self.assertEqual(command[-1], "dynwinrt-codegen==0.1.0rc23")
        self.assertEqual(run.call_args.args[1], self.python.parent.parent)
        self.assertNotIn("--upgrade", command)
        self.assertNotIn("--pre", command)

    def test_codegen_install_failure_is_not_hidden_by_existing_packages(self):
        with (
            patch.object(deps, "run_tool", side_effect=WinappError("package source unavailable")),
            self.assertRaisesRegex(WinappError, "package source unavailable"),
        ):
            deps.install_codegen(self.project, self.python, None)

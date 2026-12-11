# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.

from dataclasses import replace
import json
import os
from pathlib import Path
import subprocess
import sys
import sysconfig
from unittest.mock import patch
import venv

from winappcli import python_runtime as runtime
from winappcli.dependencies import validate_project_python
from winappcli.errors import WinappError

from helpers import ProjectTest


class RuntimeTests(ProjectTest):
    def test_explicit_then_project_then_tool_and_no_silent_fallback(self):
        project_python = self.project / ".venv/Scripts/python.exe"
        explicit = self.root / "other/python.exe"
        explicit.parent.mkdir()
        explicit.touch()
        with patch.dict(os.environ, {"VIRTUAL_ENV": str(explicit.parent)}):
            self.assertEqual(runtime.select_identity_python(self.project), Path(sys.executable))
            (self.project / ".python-version").write_text("3.13")
            with self.assertRaisesRegex(WinappError, "uv sync"):
                runtime.select_identity_python(self.project)
            project_python.parent.mkdir(parents=True)
            with self.assertRaisesRegex(WinappError, "interpreter not found"):
                runtime.select_identity_python(self.project)
            project_python.touch()
            self.assertEqual(runtime.select_identity_python(self.project), project_python)
            self.assertEqual(runtime.select_identity_python(self.project, explicit), explicit)
            self.assertEqual(runtime.select_identity_python(self.project, Path(".venv/Scripts/python.exe")), project_python)
            with self.assertRaisesRegex(WinappError, "interpreter not found"):
                runtime.select_identity_python(self.project, Path("missing.exe"))

    def test_layout_and_project_constraints_are_checked_before_copy(self):
        info = runtime.probe_interpreter(Path(sys.executable), self.project)
        (self.project / "pyproject.toml").write_text('[project]\nrequires-python = ">=4"\n')
        with self.assertRaisesRegex(WinappError, "Project requires Python.*--python"):
            validate_project_python(self.project, info)
        for other in (replace(info, standard_abi=False), replace(info, base=self.root / "incomplete")):
            with self.subTest(other=other), self.assertRaisesRegex(WinappError, "Cannot copy this Python layout"):
                runtime.runtime_key(other, self.project)

    def test_copied_runtime_shares_live_packages_and_editables_but_not_the_source_executable(self):
        app_env = self.project / ".venv"
        venv.EnvBuilder(with_pip=False).create(app_env)
        selected = runtime.select_identity_python(self.project)
        info = runtime.probe_interpreter(selected, self.project, require_venv=True)
        site = app_env / "Lib/site-packages"
        source = self.project / "editable \u6d4b\u8bd5"
        source.mkdir()
        (source / "demo_editable.py").write_text("value = 1\n")
        (site / "editable.pth").write_text(f"import site; site.addsitedir({ascii(str(source))})\n", encoding="ascii")
        private = self.project / ".winapp/python-identity/venv-test"
        runtime.prepare_runtime(private, info, verbose=False)
        entry = private / "Scripts/python.exe"
        self.assertFalse((private / "runtime/Lib/site-packages").exists())
        self.assertFalse((private / "runtime/Lib/test").exists())
        self.assertFalse((private / "runtime/Lib/idlelib").exists())
        self.assertFalse((private / "runtime/Lib/turtledemo").exists())
        self.assertFalse(os.path.samefile(private / "runtime/python.exe", info.base_exe))
        # An application dependency installed after preparation must be visible without another copy.
        (site / "demo_shared.py").write_text("value = 2\n")
        result = subprocess.run([str(entry), "-I", "-B", "-c",
                                 "import sys, json, ssl, sqlite3, demo_editable, demo_shared; "
                                 "print(json.dumps([sys._base_executable, sys.base_prefix, sys.prefix, "
                                 "demo_editable.__file__, demo_shared.__file__]))"],
                                cwd=self.project, env=runtime.application_environment(private),
                                timeout=30, text=True, capture_output=True, check=True)
        self.assertEqual(
            [Path(p).resolve() for p in json.loads(result.stdout)],
            [
                (private / "runtime/python.exe").resolve(),
                (private / "runtime").resolve(),
                private.resolve(),
                (source / "demo_editable.py").resolve(),
                (site / "demo_shared.py").resolve(),
            ],
        )

    def test_junctioned_base_python_and_user_site_packages_are_supported(self):
        base = Path(sys.base_prefix)
        junction = self.root / "uv-python-junction"
        created = subprocess.run(
            ["cmd", "/c", "mklink", "/J", str(junction), str(base)],
            capture_output=True, text=True, check=False,
        )
        if created.returncode != 0:
            self.skipTest(f"Junction creation unavailable: {created.stderr or created.stdout}")
        app_env = self.project / ".venv"
        subprocess.run(
            [str(junction / "python.exe"), "-I", "-B", "-m", "venv", "--without-pip", str(app_env)],
            cwd=self.project, check=True, timeout=60,
        )
        selected = runtime.select_identity_python(self.project)
        info = runtime.probe_interpreter(selected, self.project, require_venv=True)
        self.assertEqual(info.base, base.resolve())
        self.assertTrue(runtime.runtime_key(info, self.project))

        user_base = self.root / "userbase"
        user_site = Path(sysconfig.get_path("purelib", f"{os.name}_user", {"userbase": str(user_base)}))
        user_site.mkdir(parents=True)
        (user_site / "user_pkg.py").write_text("VALUE = 42\n", encoding="utf-8")
        sys_venv = self.root / "sys-venv"
        venv.EnvBuilder(system_site_packages=True, with_pip=False).create(sys_venv)
        base_site = (base / "Lib" / "site-packages").resolve()
        with patch.dict(os.environ, {"PYTHONUSERBASE": str(user_base)}):
            base_info = runtime.probe_interpreter(base / "python.exe", self.project)
            isolated_info = runtime.probe_interpreter(selected, self.project, require_venv=True)
            sys_venv_info = runtime.probe_interpreter(sys_venv / "Scripts" / "python.exe", self.project, require_venv=True)
        # Preserve CPython precedence: venv site-packages -> enabled user site -> base site-packages.
        self.assertEqual(base_info.sites[:2], (user_site.resolve(), base_site))
        self.assertNotIn(user_site.resolve(), isolated_info.sites)
        self.assertEqual(
            sys_venv_info.sites[:3],
            ((sys_venv / "Lib" / "site-packages").resolve(), user_site.resolve(), base_site),
        )

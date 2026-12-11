# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.

from contextlib import redirect_stderr, redirect_stdout
from dataclasses import replace
import io
import json
from pathlib import Path
import shutil
import subprocess
import sys
from unittest.mock import patch

from winappcli import identity
from winappcli.errors import WinappError
from winappcli.python_runtime import probe_interpreter

from helpers import ProjectTest


class IdentityTests(ProjectTest):
    def setUp(self):
        super().setUp()
        self.manifest = self.project / "Package.appxmanifest"
        self.manifest.write_text(
            '<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10">'
            '<Identity Name="LocalCopyDemo" Publisher="CN=LocalCopy" Version="1.0.0.0"/>'
            '<Applications><Application Id="App"/></Applications></Package>')
        (self.project / "app.py").write_text("pass")
        self.cache = self.project / ".winapp/python-identity"
        self.path = self.project / ".winapp/python-identity.json"
        self.info = probe_interpreter(Path(sys.executable), self.project)
        self.packages = {}
        self.prepared = []
        self.registered = []
        self.removed = []
        self.diagnostics = io.StringIO()
        for p in (
            patch.object(identity.Path, "home", return_value=self.root),
            patch.object(identity, "probe_interpreter", return_value=self.info),
            patch.object(identity, "_require_developer_mode"),
            patch.object(identity, "_powershell", side_effect=self.windows),
            patch.object(identity, "prepare_runtime", side_effect=self.copy),
            patch.object(identity, "run_tool", side_effect=self.register),
            patch.object(identity, "_verify"),
            patch.object(identity.subprocess, "run", return_value=subprocess.CompletedProcess([], 37)),
            redirect_stderr(self.diagnostics), redirect_stdout(io.StringIO()),
        ):
            self.enterContext(p)

    def windows(self, command, name):
        if command == identity.QUERY:
            return json.dumps([self.packages[name]] if name in self.packages else [])
        self.assertEqual(command, identity.REMOVE)
        match = next(p for p in self.packages.values() if p["PackageFullName"] == name)
        self.removed.append(name)
        del self.packages[match["Name"]]
        return ""

    def copy(self, venv, info, **_):
        self.prepared.append(venv)
        for file in ("Scripts/python.exe", "runtime/python.exe", f"runtime/{info.dll.name}", "pyvenv.cfg",
                     "Lib/site-packages/winapp-project.pth"):
            target = venv / file
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(b"local copy")

    def register(self, args, project, **_):
        self.assertEqual(args[:2], ["native.exe", "create-debug-identity"])
        name = identity._manifest(project, Path(args[4]))[1]
        self.assertNotIn(name, self.packages)
        self.assertTrue(Path(args[2]).is_relative_to(project / ".winapp/python-identity"))
        location = project / ".winapp/debug"
        location.mkdir(exist_ok=True)
        self.registered.append(Path(args[2]))
        self.packages[name] = {"Name": name, "Publisher": "CN=LocalCopy", "IsDevelopmentMode": True,
                               "InstalledPath": str(location), "ExternalPath": str(Path(args[2]).parent),
                               "PackageFullName": name + "_1.0.0.0_x64__abc"}

    def launch(self, **opts):
        return identity.run_with_identity(self.project, Path("app.py"), ["two words", "--help"],
                                          Path("native.exe"), None, **opts)

    def test_reuse_ignores_dependency_files_and_preserves_streams_and_arguments(self):
        self.assertEqual(self.launch(), 37)
        first = self.path.read_bytes()
        (self.project / "requirements.txt").write_text("-r missing.txt\n")
        (self.project / "uv.lock").write_text("not parsed")
        with patch.object(identity.subprocess, "run", return_value=subprocess.CompletedProcess([], 37)) as app:
            self.assertEqual(self.launch(quiet=True), 37)
        self.assertEqual(self.path.read_bytes(), first)
        self.assertEqual(len(self.registered), 1)
        self.assertEqual(len(self.prepared), 1)
        self.assertEqual(app.call_args.args[0][1:], [str(self.project / "app.py"), "two words", "--help"])
        self.assertNotIn("stdout", app.call_args.kwargs)
        self.assertEqual(Path(app.call_args.kwargs["env"]["VIRTUAL_ENV"]), self.prepared[0])

    def test_unregister_then_run_repairs_a_missing_registration(self):
        self.launch()
        self.packages.clear()
        self.launch()
        self.assertEqual(len(self.registered), 2)
        self.assertNotEqual(*self.prepared)
        self.assertFalse(self.prepared[0].exists())
        self.assertEqual(len(self.packages), 1)

    def test_switching_environments_on_the_same_python_changes_the_shared_packages(self):
        self.launch()
        other = self.root / "other-env"
        other.mkdir()
        (other / "pyvenv.cfg").write_text(f"home = {self.info.base}\n")
        changed = replace(self.info, prefix=other, sites=(other / "Lib/site-packages",))
        with patch.object(identity, "probe_interpreter", return_value=changed):
            self.launch()
        self.assertEqual(len(self.registered), 2)
        self.assertFalse(self.prepared[0].exists())

    def test_copy_failure_preserves_the_old_runtime_and_registration(self):
        self.launch()
        old = self.path.read_bytes()
        self.manifest.write_text(self.manifest.read_text().replace("1.0.0.0", "1.1.0.0"))
        with (patch.object(identity, "prepare_runtime", side_effect=PermissionError("source is busy")),
              self.assertRaisesRegex(PermissionError, "source is busy")):
            self.launch()
        self.assertFalse(self.removed)
        self.assertEqual(old, self.path.read_bytes())
        self.launch()
        self.assertEqual(len(self.removed), 1)
        self.assertEqual(len(self.registered), 2)

    def test_copying_or_replacing_the_registration_cannot_remove_another_projects_package(self):
        self.launch()
        package = self.packages["LocalCopyDemo.debug"]
        package["ExternalPath"] = str(self.root / "another/runtime")
        for operation in (self.launch, lambda: identity.clear_identity(self.project)):
            with self.assertRaisesRegex(WinappError, "owning project"):
                operation()
        self.assertFalse(self.removed)
        other = self.root / "second worktree"
        shutil.copytree(self.project, other)
        with self.assertRaisesRegex(WinappError, "does not identify this cache"):
            identity.clear_identity(other)
        self.assertTrue(self.path.exists())
        self.assertTrue(self.prepared[0].exists())

    def test_existing_foreign_or_unrecorded_directory_is_not_adopted(self):
        self.packages["LocalCopyDemo.debug"] = {"Name": "LocalCopyDemo.debug"}
        with self.assertRaisesRegex(WinappError, "owning project"):
            self.launch()
        self.assertFalse(self.prepared)
        self.cache.mkdir()
        (self.cache / "unrelated").write_text("keep")
        with self.assertRaisesRegex(WinappError, "without an ownership record"):
            identity.clear_identity(self.project)
        self.assertTrue((self.cache / "unrelated").is_file())

    def test_failed_verification_unregisters_and_unremovable_failure_can_still_be_cleared(self):
        with (patch.object(identity, "_verify", side_effect=WinappError("verify timed out")),
              self.assertRaisesRegex(WinappError, "verify timed out")):
            self.launch()
        self.assertFalse(self.packages)
        self.assertFalse(self.path.exists())
        self.assertFalse(self.cache.exists())

        def partial(args, project, **kwargs):
            self.register(args, project, **kwargs)
            raise WinappError("registration interrupted")

        def fail_first_remove(script, *args):
            if script is identity.REMOVE:
                raise WinappError("removal locked")
            return self.windows(script, *args)

        with (patch.object(identity, "run_tool", side_effect=partial),
              patch.object(identity, "_powershell", side_effect=fail_first_remove),
              self.assertRaisesRegex(WinappError, "registration interrupted")):
            self.launch()
        self.assertIn("LocalCopyDemo.debug", self.packages)
        with (patch.object(identity, "probe_interpreter") as probe, patch.object(identity, "_verify") as verify):
            self.assertEqual(identity.clear_identity(self.project), 0)
            probe.assert_not_called()
            verify.assert_not_called()
        self.assertFalse(self.path.exists())
        self.assertFalse(self.cache.exists())
        self.assertFalse(self.packages)

    def test_a_damaged_cache_is_rebuilt_instead_of_running_its_host(self):
        self.launch()
        self.registered[0].write_bytes(b"changed exe")
        self.launch()
        self.assertEqual(len(self.registered), 2)
        self.assertFalse(self.registered[0].exists())

    def test_moved_project_rebuilds_with_new_paths_and_leaves_old_paths_alone(self):
        self.launch()
        moved = self.root / "renamed"
        self.project.rename(moved)
        self.project = moved
        self.launch()
        self.assertEqual(len(self.registered), 2)
        self.assertTrue(self.registered[-1].is_relative_to(moved))

    def test_active_run_blocks_clear_without_touching_registration(self):
        self.launch()
        with identity._operation_lock(self.project), self.assertRaisesRegex(WinappError, "in use"):
            identity.clear_identity(self.project)
        self.assertFalse(self.removed)
        self.assertEqual(identity.clear_identity(self.project), 0)
        self.assertFalse(self.cache.exists())

    def test_deleting_winapp_folder_does_not_lock_project_out_of_run_or_clear(self):
        self.launch()
        self.packages["LocalCopyDemo.debug"]["Publisher"] = "CN=localcopy"
        shutil.rmtree(self.project / ".winapp")
        # A copy failure during recovery must not leave a stale pending record that blocks retry.
        with (patch.object(identity, "prepare_runtime", side_effect=PermissionError("busy")),
              self.assertRaisesRegex(PermissionError, "busy")):
            self.launch()
        self.assertFalse(self.path.exists())
        self.assertFalse(self.cache.exists())
        self.launch()
        self.assertEqual(len(self.removed), 1)
        self.assertEqual(len(self.registered), 2)

        shutil.rmtree(self.project / ".winapp")
        self.assertEqual(identity.clear_identity(self.project), 0)
        self.assertEqual(len(self.removed), 2)
        self.assertFalse(self.packages)

        # A different worktree still cannot clear or take over another project's registration.
        self.launch()
        other = self.root / "other-worktree"
        other.mkdir()
        shutil.copy2(self.manifest, other / "Package.appxmanifest")
        (other / "app.py").write_text("pass")
        with self.assertRaisesRegex(WinappError, "owning project"):
            identity.clear_identity(other)
        with self.assertRaisesRegex(WinappError, "owning project"):
            identity.run_with_identity(other, Path("app.py"), [], Path("native.exe"), None)

    def test_zero_inode_volume_failure_removes_new_empty_cache_directory(self):
        with (patch.object(identity, "_directory_id", side_effect=WinappError("Cannot verify ownership")),
              self.assertRaisesRegex(WinappError, "Cannot verify ownership")):
            self.launch()
        self.assertFalse(self.cache.exists())
        self.assertFalse(self.path.exists())

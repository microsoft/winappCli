# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.

from contextlib import chdir, nullcontext, redirect_stderr, redirect_stdout
import io
import os
from pathlib import Path
import subprocess
import sys
from unittest.mock import patch

from packaging.version import Version

from winappcli.cli import main
from winappcli.errors import WinappError
from winappcli.generate import generate as generate_bindings, prepare_codegen
from winappcli.tools import find_codegen, forward_native, run_tool

from helpers import ProjectTest


class ToolTests(ProjectTest):
    def setUp(self):
        super().setUp()
        self.scripts = self.root / "venv Scripts"
        self.scripts.mkdir()
        self.codegen = self.scripts / "dynwinrt-codegen.exe"
        self.codegen.write_bytes(b"fake executable")
        self.python = self.scripts / "python.exe"
        self.native = self.root / "native winapp.exe"
        self.native.write_bytes(b"fake executable")

    def test_find_codegen_checks_location_version_and_capabilities(self):
        full_caps = (
            "lang.py\nselector.namespace-class\ninput.winmd-list\n"
            "input.ref-list\npython.winappsdk-bootstrap-config\n"
        )
        with (
            patch("winappcli.tools.installed_codegen_version", return_value=Version("0.1.0rc21")),
            patch("winappcli.tools.run_tool", return_value=full_caps),
        ):
            self.assertEqual(find_codegen(self.project, Version("0.1.0rc21"), self.python),
                             (self.codegen, Version("0.1.0rc21")))

        with (
            patch("winappcli.tools.installed_codegen_version", return_value=Version("0.1.0rc20")),
            self.assertRaisesRegex(WinappError, "dynwinrt-codegen==0.1.0rc21"),
        ):
            find_codegen(self.project, Version("0.1.0rc21"), self.python)

        for caps, pattern in (
            ("something-else", "capabilities"),
            ("lang.py\nselector.namespace-class\ninput.winmd-list\ninput.ref-list\n",
             "python.winappsdk-bootstrap-config"),
        ):
            with (
                self.subTest(pattern=pattern),
                patch("winappcli.tools.installed_codegen_version", return_value=Version("0.1.0rc24")),
                patch("winappcli.tools.run_tool", return_value=caps),
                self.assertRaisesRegex(WinappError, pattern),
            ):
                find_codegen(self.project, Version("0.1.0rc24"), self.python)

        self.codegen.unlink()
        with patch("shutil.which") as search, self.assertRaises(WinappError) as failure:
            find_codegen(self.project, Version("0.1.0rc21"), self.python)
        search.assert_not_called()
        message = str(failure.exception)
        self.assertIn("generator environment", message)
        self.assertIn("winapp restore", message)
        self.assertIn(str(self.project), message)
        self.assertNotIn("python -m pip", message)

    def test_run_tool_surfaces_failures_and_hides_credentials(self):
        result = subprocess.CompletedProcess(["fake.exe"], 9, "real diagnostic")
        with patch("winappcli.tools.subprocess.run", return_value=result) as launch:
            with self.assertRaisesRegex(WinappError, "exit 9.*\nreal diagnostic"):
                run_tool(["fake.exe", "an argument with spaces"], self.project)
        self.assertEqual(launch.call_args.args[0], ["fake.exe", "an argument with spaces"])
        self.assertNotIn("shell", launch.call_args.kwargs)

        arguments = ["fake.exe", "privatepkg @ https://user:CANARY_TOKEN@example.invalid/pkg.whl"]
        output = io.StringIO()
        with (
            patch("winappcli.tools.subprocess.run", return_value=subprocess.CompletedProcess(arguments, 0, "installer diagnostic\n")),
            redirect_stdout(output),
        ):
            run_tool(arguments, self.project, verbose=True)
        self.assertNotIn("CANARY_TOKEN", output.getvalue())
        self.assertIn("installer diagnostic", output.getvalue())

        with patch("winappcli.tools.subprocess.run", side_effect=FileNotFoundError("missing")):
            with self.assertRaisesRegex(WinappError, "Could not start"):
                run_tool(["missing.exe"], self.project)

    def test_native_forwarding_preserves_stdio_and_caller_env(self):
        with (
            patch.dict(os.environ, {"WINAPP_CLI_CALLER": "parent"}),
            patch("winappcli.tools.subprocess.run", return_value=subprocess.CompletedProcess([], 37, "")) as launch,
        ):
            self.assertEqual(forward_native(self.native, ["package", "--help"], self.project), 37)
            self.assertEqual(launch.call_args.args[0], [str(self.native), "package", "--help"])
            self.assertEqual(launch.call_args.kwargs["cwd"], self.project)
            self.assertEqual(launch.call_args.kwargs["env"]["WINAPP_CLI_CALLER"], "python")
            self.assertEqual(os.environ["WINAPP_CLI_CALLER"], "parent")
            for stream in ("stdin", "stdout", "stderr", "capture_output"):
                self.assertNotIn(stream, launch.call_args.kwargs)

            launch.return_value = subprocess.CompletedProcess([], 0, "")
            run_tool(["winapp.exe", "restore", str(self.project)], self.project)
            self.assertEqual(launch.call_args.kwargs["env"]["WINAPP_CLI_CALLER"], "python")
            self.assertEqual(os.environ["WINAPP_CLI_CALLER"], "parent")

    def test_native_windows_status_survives_the_python_process_exit(self):
        if sys.platform != "win32":
            self.skipTest("Windows DWORD exit status")
        # Return the access-violation status deliberately, without causing a crash.
        with_child = (
            "from pathlib import Path\n"
            "from unittest.mock import patch\n"
            "from winappcli.cli import main\n"
            "import sys\n"
            "with patch('winappcli.cli.bundled_cli', return_value=Path(sys.executable)):\n"
            "    sys.exit(main(['-c', 'import sys; sys.exit(-1073741819)']))"
        )
        self.assertEqual(subprocess.run([sys.executable, "-c", with_child]).returncode, 0xC0000005)


class CliTests(ProjectTest):
    def setUp(self):
        super().setUp()
        self.stdout = io.StringIO()
        self.stderr = io.StringIO()
        self.project_python = self.project / ".venv" / "Scripts" / "python.exe"
        self.project_python.parent.mkdir(parents=True)
        self.project_python.write_bytes(b"project launcher")
        for patcher in (
            patch("winappcli.cli.sys.platform", "win32"),
            patch("winappcli.cli.platform.python_implementation", return_value="CPython"),
            patch("winappcli.cli.platform.machine", return_value="AMD64"),
        ):
            patcher.start()
            self.addCleanup(patcher.stop)

    def invoke(self, *arguments):
        with chdir(self.project), redirect_stdout(self.stdout), redirect_stderr(self.stderr):
            return main(list(arguments))

    def test_generate_does_not_restore_or_install_application_dependencies(self):
        with (
            patch("winappcli.generate.prepare_codegen", return_value=nullcontext((Path("codegen.exe"), self.codegen_version))),
            patch("winappcli.generate.run_tool", side_effect=self.fake_codegen) as generate,
            patch("winappcli.cli.run_tool") as restore,
            patch("winappcli.dependencies.run_tool") as install,
        ):
            self.assertEqual(self.invoke("generate"), 0)
        generate.assert_called_once()
        restore.assert_not_called()
        install.assert_not_called()
        self.assertIn(r"Python bindings generated: .winapp\python\myapp_winrt", self.stdout.getvalue())
        self.assertIn("Install this package into your application environment", self.stdout.getvalue())

    def test_restore_precedes_codegen_without_application_install(self):
        order = []
        with (
            patch("winappcli.cli.bundled_cli", return_value=Path("winapp.exe")),
            patch("winappcli.cli.forward_native", side_effect=lambda *a: order.append("restore") or 0) as run,
            patch("winappcli.cli.generate", side_effect=lambda *a, **kw: order.append("generate")),
        ):
            self.assertEqual(self.invoke("restore", "."), 0)
        self.assertEqual(order, ["restore", "generate"])
        run.assert_called_once_with(Path("winapp.exe"), ["restore", "."], self.project)

    def test_restore_subdirectory_generates_from_the_config_directory_native_used(self):
        settings = self.root / "shared config"
        settings.mkdir()
        (self.project / "winapp.yaml").rename(settings / "winapp.yaml")
        arguments = ["restore", "--config-dir", settings.name, self.project.name]
        with (
            chdir(self.root), redirect_stdout(self.stdout), redirect_stderr(self.stderr),
            patch("winappcli.cli.bundled_cli", return_value=Path("native.exe")),
            patch("winappcli.cli.forward_native", return_value=0) as native,
            patch("winappcli.generate.prepare_codegen", return_value=nullcontext((Path("codegen.exe"), self.codegen_version))),
            patch("winappcli.generate.run_tool", side_effect=self.fake_codegen),
        ):
            self.assertEqual(main(arguments), 0, self.stderr.getvalue())
        native.assert_called_once_with(Path("native.exe"), arguments, self.root)
        self.assertTrue(self.config().output.is_dir())
        self.assertFalse((settings / ".winapp").exists())

    def test_output_options_before_or_after_commands_keep_python_workflows(self):
        cases = (
            (["--quiet"], False, True), (["-q", "true"], False, True),
            (["--quiet=false"], False, False), (["-q", "FALSE"], False, False),
            (["--verbose"], True, False), (["-v"], True, False),
            (["--verbose", "false"], False, False), (["-v=TRUE"], True, False),
            (["--json=false"], False, False),
        )
        for command in ("restore", "update", "generate"):
            for flags, verbose, quiet in cases:
                for leading in (True, False):
                    arguments = [*flags, command] if leading else [command, *flags]
                    self.stdout.seek(0)
                    self.stdout.truncate()
                    with (
                        self.subTest(command=command, flags=flags, leading=leading),
                        patch("winappcli.cli.bundled_cli", return_value=Path("winapp.exe")),
                        patch("winappcli.cli.run_tool") as native,
                        patch("winappcli.cli.forward_native", return_value=0) as forward,
                        patch("winappcli.cli._bindings_after_sdk",
                              side_effect=lambda *a, **kw: print("Python bindings completed")) as bindings,
                    ):
                        self.assertEqual(self.invoke(*arguments), 0)
                        bindings.assert_called_once()
                        self.assertEqual(bindings.call_args.kwargs["verbose"], verbose)
                        if command == "generate":
                            forward.assert_not_called()
                        else:
                            forward.assert_called_once_with(Path("winapp.exe"), [command, *flags], self.project)
                        self.assertEqual(native.call_count, int(command == "update"))
                        if quiet:
                            self.assertEqual(self.stdout.getvalue(), "")
                        else:
                            self.assertIn("Python bindings completed", self.stdout.getvalue())

    def test_python_json_and_conflicting_or_invalid_output_options_fail_before_work(self):
        commands = (
            ["generate"], ["identity", "clear"],
            ["run", "--project", str(self.project), "app.py"],
            ["run", "--identity", "--project", str(self.project), "app.py"],
        )
        cases = (
            (["--json"], "--json is not supported"),
            (["--json", "TRUE"], "--json is not supported"),
            (["--quiet", "--verbose"], "Cannot specify both"),
            (["--quiet=bogus"], "expected true or false"),
            (["-v="], "expected true or false"),
        )
        for command in commands:
            for flags, message in cases:
                for leading in (True, False):
                    arguments = [*flags, *command] if leading else [command[0], *flags, *command[1:]]
                    self.stderr.seek(0)
                    self.stderr.truncate()
                    with (
                        self.subTest(command=command, flags=flags, leading=leading),
                        patch("winappcli.cli.bundled_cli") as native,
                        patch("winappcli.cli._bindings_after_sdk") as bindings,
                        patch("winappcli.cli.clear_identity") as clear,
                        patch("winappcli.cli.run_with_identity") as identity,
                        self.assertRaises(SystemExit) as failure,
                        redirect_stdout(self.stdout), redirect_stderr(self.stderr),
                    ):
                        main(arguments)
                    self.assertEqual(failure.exception.code, 2)
                    self.assertIn(message, self.stderr.getvalue())
                    native.assert_not_called()
                    bindings.assert_not_called()
                    clear.assert_not_called()
                    identity.assert_not_called()

    def test_quiet_python_workflow_keeps_error_diagnostics(self):
        with (
            patch("winappcli.cli.bundled_cli", return_value=Path("winapp.exe")),
            patch("winappcli.cli.forward_native", return_value=0),
            patch("winappcli.cli._bindings_after_sdk", side_effect=WinappError("binding generation failed")),
        ):
            self.assertEqual(self.invoke("--quiet", "restore"), 1)
        self.assertEqual(self.stdout.getvalue(), "")
        self.assertIn("error: binding generation failed", self.stderr.getvalue())

    def test_sdk_json_keeps_stdout_native_only(self):
        with (
            patch("winappcli.cli.bundled_cli", return_value=Path("winapp.exe")),
            patch("winappcli.cli.forward_native", side_effect=lambda *a: print('{"result":0}') or 0) as forward,
            patch("winappcli.cli._bindings_after_sdk", side_effect=lambda *a, **kw: print("Python progress")) as bindings,
        ):
            self.assertEqual(self.invoke("--json", "restore", "."), 0)
        forward.assert_called_once_with(Path("winapp.exe"), ["restore", "--json", "."], self.project)
        bindings.assert_called_once()
        self.assertEqual(self.stdout.getvalue(), '{"result":0}\n')

    def test_nested_restore_creates_child_winapp_before_native_and_cleans_on_failure(self):
        parent_winapp = self.root / ".winapp"
        parent_winapp.mkdir()
        child = self.root / "nested-app"
        child.mkdir()
        (child / "winapp.yaml").write_text("packages: []\n", encoding="utf-8")
        (child / "pyproject.toml").write_text(
            '[tool.winapp.python-bindings]\npackage = "demo"\ncodegen-version = "0.1.0rc24"\n',
            encoding="utf-8",
        )
        existed_during_native = []

        def fake_native(_exe, _args, _cwd):
            existed_during_native.append((child / ".winapp").is_dir())
            return 1

        with (
            chdir(self.root), redirect_stdout(self.stdout), redirect_stderr(self.stderr),
            patch("winappcli.cli.bundled_cli", return_value=Path("winapp.exe")),
            patch("winappcli.cli.forward_native", side_effect=fake_native),
        ):
            self.assertEqual(main(["restore", ".\\nested-app"]), 1)
        self.assertEqual(existed_during_native, [True])
        self.assertFalse((child / ".winapp").exists())

    def test_identity_clear_output_options_work_at_each_command_level(self):
        for arguments in (
            ["--quiet", "identity", "clear"],
            ["identity", "-q", "clear"],
            ["identity", "clear", "--quiet=true"],
        ):
            with (
                self.subTest(arguments=arguments),
                patch("winappcli.cli.clear_identity", side_effect=lambda *a: print("Cleared identity") or 0) as clear,
                patch("winappcli.cli.bundled_cli") as native,
            ):
                self.assertEqual(self.invoke(*arguments), 0)
                clear.assert_called_once_with(self.project)
                native.assert_not_called()
                self.assertEqual(self.stdout.getvalue(), "")

    def test_prepare_codegen_resolves_records_and_validates_project_pin(self):
        source = self.project / "pyproject.toml"
        before = source.read_bytes()
        with (
            patch("winappcli.generate.temporary_codegen_python", return_value=nullcontext(self.project_python)),
            patch("winappcli.generate.install_codegen") as install,
            patch("winappcli.generate.find_codegen", return_value=(Path("codegen.exe"), self.codegen_version)),
        ):
            with prepare_codegen(self.project, self.codegen_version) as prepared:
                self.assertEqual(prepared, (Path("codegen.exe"), self.codegen_version))
        install.assert_called_once_with(self.project, self.project_python, self.codegen_version, verbose=False)
        self.assertEqual(source.read_bytes(), before)

        self.project_python.with_name("dynwinrt-codegen.exe").touch()
        for requested, installed, pattern in (
            (None, None, "installer did not provide"),
            (self.codegen_version, Version("0.1.0rc23"), "project requires"),
        ):
            with (
                self.subTest(requested=requested, installed=installed),
                patch("winappcli.generate.temporary_codegen_python", return_value=nullcontext(self.project_python)),
                patch("winappcli.generate.install_codegen"),
                patch("winappcli.tools.installed_codegen_version", return_value=installed),
                self.assertRaisesRegex(WinappError, pattern),
            ):
                with prepare_codegen(self.project, requested):
                    self.fail("Invalid codegen metadata was accepted")
        self.assertEqual(source.read_bytes(), before)

        source.write_text(source.read_text().replace(f'codegen-version = "{self.codegen_version}"\n', ""), encoding="utf-8")
        expected_winmds = self.config().additional_winmds
        selected = Version("0.1.0rc23")
        with (
            patch("winappcli.generate.temporary_codegen_python", return_value=nullcontext(self.project_python)),
            patch("winappcli.generate.install_codegen") as install,
            patch("winappcli.generate.find_codegen", return_value=(Path("codegen.exe"), selected)),
        ):
            with prepare_codegen(self.project, None):
                pass
        install.assert_called_once_with(self.project, self.project_python, None, verbose=False)
        self.assertEqual(self.config().codegen_version, selected)
        self.assertEqual(self.config().additional_winmds, expected_winmds)

    def test_restore_and_generate_do_not_resolve_a_missing_pin(self):
        source = self.project / "pyproject.toml"
        source.write_text(source.read_text().replace(f'codegen-version = "{self.codegen_version}"\n', ""), encoding="utf-8")
        for command in ("restore", "generate"):
            with self.subTest(command=command):
                with (
                    patch("winappcli.cli.bundled_cli", return_value=Path("winapp.exe")),
                    patch("winappcli.cli.forward_native", return_value=0),
                    patch("winappcli.generate.temporary_codegen_python") as prepare,
                    patch("winappcli.cli.generate") as generate,
                ):
                    self.assertEqual(self.invoke(command), 1)
                prepare.assert_not_called()
                generate.assert_not_called()
                self.assertIn("no codegen-version recorded", self.stderr.getvalue())

    def test_update_advances_codegen_version_or_preserves_pin_on_failure(self):
        source = self.project / "pyproject.toml"
        before = source.read_bytes()
        with (
            patch("winappcli.cli.bundled_cli", return_value=Path("winapp.exe")),
            patch("winappcli.cli.forward_native", return_value=0),
            patch("winappcli.cli.run_tool"),
            patch("winappcli.generate.temporary_codegen_python", return_value=nullcontext(self.project_python)),
            patch("winappcli.generate.install_codegen", side_effect=WinappError("package source unavailable")),
            patch("winappcli.cli.generate") as generate,
        ):
            self.assertEqual(self.invoke("update"), 1)
        generate.assert_not_called()
        self.assertEqual(source.read_bytes(), before)
        self.assertIn("package source unavailable", self.stderr.getvalue())

        selected = Version("0.1.0rc23")
        with (
            patch("winappcli.cli.bundled_cli", return_value=Path("winapp.exe")),
            patch("winappcli.cli.forward_native", return_value=0),
            patch("winappcli.cli.run_tool"),
            patch("winappcli.generate.temporary_codegen_python", return_value=nullcontext(self.project_python)),
            patch("winappcli.generate.install_codegen") as install,
            patch("winappcli.generate.find_codegen", return_value=(Path("codegen.exe"), selected)),
            patch("winappcli.cli.generate", return_value=self.config().output) as generate,
        ):
            self.assertEqual(self.invoke("update"), 0)
        install.assert_called_once_with(self.project, self.project_python, None, verbose=False)
        self.assertEqual(self.config().codegen_version, selected)
        self.assertEqual(generate.call_args.args[2], selected)

    def test_current_bindings_skip_generator_setup_but_force_and_update_still_prepare_it(self):
        environments = []
        application = self.project_python.read_bytes()
        configurations = (self.project / "pyproject.toml").read_bytes()

        def install(project, python, selected, **kwargs):
            environment = python.parent.parent
            self.assertTrue(environment.is_dir())
            self.assertEqual(environment.parent, self.project / ".winapp")
            python.parent.mkdir()
            python.write_bytes(b"test Python")
            python.with_name("dynwinrt-codegen.exe").write_bytes(b"test codegen")
            environments.append(environment)

        def generate(arguments, project, **kwargs):
            self.assertTrue(Path(arguments[0]).is_file(), "Generator was removed before generation")
            return self.fake_codegen(arguments, project, **kwargs)

        init = ["init", ".", "--use-defaults", "--add-python-bindings"]
        commands = [
            (["generate"], 1, 1), (["generate"], 1, 1), (["restore", "."], 1, 1),
            (init, 1, 1), (["generate", "--force"], 2, 2), (["update"], 3, 2),
            ([*init, "--config-only"], 4, 2),
        ]
        with (
            patch("winappcli.dependencies.run_tool") as create_environment,
            patch("winappcli.dependencies.probe_interpreter"),
            patch("winappcli.generate.install_codegen", side_effect=install),
            patch("winappcli.generate.find_codegen", side_effect=lambda project, selected, python: (
                python.with_name("dynwinrt-codegen.exe"), self.codegen_version)),
            patch("winappcli.generate.run_tool", side_effect=generate) as generator,
            patch("winappcli.cli.bundled_cli", return_value=Path("winapp.exe")),
            patch("winappcli.cli.run_tool"),
            patch("winappcli.cli.forward_native", return_value=0),
            chdir(self.project), redirect_stdout(self.stdout), redirect_stderr(self.stderr),
        ):
            for arguments, installs, generations in commands:
                with self.subTest(arguments=arguments):
                    self.assertEqual(main(arguments), 0, self.stderr.getvalue())
                    self.assertEqual(create_environment.call_count, installs)
                    self.assertEqual(len(environments), installs)
                    self.assertEqual(generator.call_count, generations)
                    self.assertFalse(list((self.project / ".winapp").glob(".codegen-*")))
            self.winmd.write_bytes(b"updated SDK metadata")
            self.assertEqual(main(["restore", "."]), 0)
            self.assertEqual(len(environments), 5)
            self.assertEqual(generator.call_count, 3)
        self.assertEqual(len(set(environments)), len(environments))
        self.assertTrue(self.config().output.is_dir())
        self.assertEqual(self.project_python.read_bytes(), application)
        self.assertEqual((self.project / "pyproject.toml").read_bytes(), configurations)

    def test_codegen_failures_clean_the_environment_and_preserve_existing_bindings(self):
        with patch("winappcli.generate.run_tool", side_effect=self.fake_codegen):
            output = generate_bindings(self.config(), Path("codegen.exe"), self.codegen_version)
        before = {path: path.read_bytes() for path in output.rglob("*") if path.is_file()}
        configuration = (self.project / "pyproject.toml").read_bytes()
        for phase in ("install", "metadata", "capabilities", "generate", "interrupt"):
            environments = []

            def install(project, python, selected, **kwargs):
                environments.append(python.parent.parent)
                if phase == "install":
                    raise WinappError("installation failed")
                python.parent.mkdir()
                python.with_name("dynwinrt-codegen.exe").touch()

            def find(project, selected, python):
                if phase == "metadata":
                    raise WinappError("Missing codegen metadata")
                if phase == "capabilities":
                    raise WinappError("missing capabilities")
                return python.with_name("dynwinrt-codegen.exe"), selected

            with (
                self.subTest(phase=phase),
                patch("winappcli.dependencies.run_tool"),
                patch("winappcli.dependencies.probe_interpreter"),
                patch("winappcli.generate.install_codegen", side_effect=install),
                patch("winappcli.generate.find_codegen", side_effect=find),
                patch("winappcli.generate.run_tool",
                      side_effect=KeyboardInterrupt if phase == "interrupt" else WinappError("generation failed")),
            ):
                self.assertEqual(self.invoke("generate", "--force"), 130 if phase == "interrupt" else 1)
            self.assertEqual(len(environments), 1)
            self.assertFalse(environments[0].exists())
            self.assertFalse(list((self.project / ".winapp").glob(".codegen-*")))
            self.assertEqual({path: path.read_bytes() for path in output.rglob("*") if path.is_file()}, before)
            self.assertEqual((self.project / "pyproject.toml").read_bytes(), configuration)

    def test_unconfigured_projects_error_on_generate_and_skip_on_sdk_commands(self):
        (self.project / "pyproject.toml").write_text('[project]\nname = "app"\n', encoding="utf-8")
        self.assertEqual(self.invoke("generate"), 1)
        self.assertIn("python-bindings", self.stderr.getvalue())

        for command in (["restore"], ["update"]):
            with (
                self.subTest(command=command),
                patch("winappcli.cli.bundled_cli", return_value=Path("winapp.exe")),
                patch("winappcli.cli.forward_native", return_value=0) as native,
                patch("winappcli.generate.find_codegen") as codegen,
            ):
                self.assertEqual(self.invoke(*command), 0)
            native.assert_called_once()
            codegen.assert_not_called()

        (self.project / "pyproject.toml").unlink()
        (self.project / "winapp.yaml").unlink()
        with (
            patch("winappcli.cli.bundled_cli", return_value=Path("winapp.exe")),
            patch("winappcli.cli.forward_native", return_value=0) as native,
            patch("winappcli.generate.temporary_codegen_python") as environment,
        ):
            self.assertEqual(self.invoke("restore", str(self.project)), 0)
        native.assert_called_once_with(Path("winapp.exe"), ["restore", str(self.project)], self.project)
        environment.assert_not_called()

    def test_upstream_failures_stop_binding_generation(self):
        for command, status in (("restore", 37), ("update", 19)):
            with (
                self.subTest(command=command),
                patch("winappcli.cli.bundled_cli", return_value=Path("winapp.exe")),
                patch("winappcli.cli.forward_native", return_value=status),
                patch("winappcli.cli.generate") as codegen,
            ):
                self.assertEqual(self.invoke(command), status)
            codegen.assert_not_called()

        with (
            patch("winappcli.cli.bundled_cli", return_value=Path("winapp.exe")),
            patch("winappcli.cli.forward_native", return_value=0),
            patch("winappcli.cli.run_tool", side_effect=WinappError("restore failed")) as restore,
            patch("winappcli.cli._bindings_after_sdk") as bindings,
        ):
            self.assertEqual(self.invoke("update"), 1)
        restore.assert_called_once()
        bindings.assert_not_called()
        self.assertIn("restore failed", self.stderr.getvalue())

        with patch("winappcli.generate.prepare_codegen", side_effect=WinappError("pip failed")):
            self.assertEqual(self.invoke("generate"), 1)
        self.assertIn("pip failed", self.stderr.getvalue())

    def test_native_sdk_errors_are_not_reparsed_or_hidden(self):
        for arguments in (
            ["restore", "--install"], ["restore", "--project", "."], ["update", "--channel", "preview"],
            ["restore", "--python", "custom.exe"], ["update", "--python", "custom.exe"],
        ):
            with (
                self.subTest(arguments=arguments),
                patch("winappcli.cli.bundled_cli", return_value=Path("winapp.exe")),
                patch("winappcli.cli.forward_native", return_value=2) as native,
                patch("winappcli.cli.try_load_config") as config,
            ):
                self.assertEqual(self.invoke(*arguments), 2)
                native.assert_called_once_with(Path("winapp.exe"), arguments, self.project)
                config.assert_not_called()

    def test_generation_rejects_application_interpreter_selection_before_work(self):
        with (
            patch("winappcli.generate.temporary_codegen_python") as environment,
            self.assertRaises(SystemExit) as failure,
        ):
            self.invoke("generate", "--python", ".custom\\Scripts\\python.exe")
        self.assertEqual(failure.exception.code, 2)
        environment.assert_not_called()

    def test_update_runs_restore_before_generation_unless_sdks_skipped(self):
        order = []
        with (
            patch("winappcli.cli.bundled_cli", return_value=Path("winapp.exe")),
            patch("winappcli.cli.forward_native", side_effect=lambda *a: order.append("update") or 0) as native,
            patch("winappcli.cli.run_tool", side_effect=lambda args, *a, **kw: order.append(args[1])) as restore,
            patch("winappcli.cli._bindings_after_sdk", side_effect=lambda *a, **kw: order.append("generate")),
        ):
            self.assertEqual(self.invoke("update", "--setup-sdks", "preview"), 0)
        self.assertEqual(order, ["update", "restore", "generate"])
        native.assert_called_once_with(Path("winapp.exe"), ["update", "--setup-sdks", "preview"], self.project)
        restore.assert_called_once_with(["winapp.exe", "restore"], self.project, verbose=False)

        with (
            patch("winappcli.cli.bundled_cli", return_value=Path("winapp.exe")),
            patch("winappcli.cli.forward_native", return_value=0) as native,
            patch("winappcli.cli.run_tool") as restore,
            patch("winappcli.cli._bindings_after_sdk") as bindings,
        ):
            self.assertEqual(self.invoke("update", "--setup-sdks=none"), 0)
        native.assert_called_once_with(Path("winapp.exe"), ["update", "--setup-sdks=none"], self.project)
        restore.assert_not_called()
        bindings.assert_not_called()

    def test_native_forwarding_keeps_output_options(self):
        for arguments in (
            ["package", "--help"],
            ["--quiet", "package", "--help"],
            ["--json", "false", "cert", "info", "--verbose=false"],
            ["-v", "tool", "--help"],
            ["--quiet=false", "--json", "cert", "info"],
            ["-q", "package", "--help"],
        ):
            with (
                self.subTest(arguments=arguments),
                patch("winappcli.cli.bundled_cli", return_value=Path("winapp.exe")) as locate,
                patch("winappcli.cli.forward_native", return_value=37) as native,
            ):
                self.assertEqual(main(arguments), 37)
                locate.assert_called_once_with()
                self.assertEqual(native.call_args.args[1], arguments)

    def test_native_run_inputs_and_options_are_forwarded_unchanged(self):
        directory = self.project / "build.py"
        directory.mkdir()
        for arguments, expected in (
            (["run"], ["run"]),
            (["run", ".\\dist"], ["run", ".\\dist"]),
            (["run", ".\\App.exe"], ["run", ".\\App.exe"]),
            (["run", ".\\App.csproj", "-c", "Release"], ["run", ".\\App.csproj", "-c", "Release"]),
            (["run", ".\\App.vcxproj", "--arch", "arm64"], ["run", ".\\App.vcxproj", "--arch", "arm64"]),
            (["run", ".\\App.sln", "--project", "App"], ["run", ".\\App.sln", "--project", "App"]),
            (["run", "--project", str(self.project), str(directory)],
             ["run", "--project", str(self.project), str(directory)]),
            (["run", ".\\dist", "--", "--help"], ["run", ".\\dist", "--", "--help"]),
            (["run", ".\\dist", "--", "--identity"], ["run", ".\\dist", "--", "--identity"]),
            (["run", "--args", "input.py", ".\\dist"], ["run", "--args", "input.py", ".\\dist"]),
            (["run", "--args", "-h", ".\\dist"], ["run", "--args", "-h", ".\\dist"]),
            (["run", "--args", "-v foo", ".\\dist"], ["run", "--args", "-v foo", ".\\dist"]),
            (["run", "--json=bogus", "."], ["run", "--json=bogus", "."]),
            (["run", "-verbose", "."], ["run", "-verbose", "."]),
            (["run", "--exe", "launcher.py", ".\\dist"], ["run", "--exe", "launcher.py", ".\\dist"]),
            (["run", ".\\App.csproj", "--identity"], ["run", ".\\App.csproj", "--identity"]),
            (["run", "--identity", ".\\dist"], ["run", "--identity", ".\\dist"]),
            (["--quiet", "run", ".\\dist"], ["run", "--quiet", ".\\dist"]),
            (["--json", "run", ".\\App.exe"], ["run", "--json", ".\\App.exe"]),
            (["run", "--json", ".\\dist"], ["run", "--json", ".\\dist"]),
            (["-v", "false", "run", "--json=true", ".\\App.csproj"], ["run", "-v", "false", "--json=true", ".\\App.csproj"]),
            (["run", "--quiet", "false", "--args", "input.py", ".\\dist"], ["run", "--quiet", "false", "--args", "input.py", ".\\dist"]),
        ):
            with (
                self.subTest(arguments=arguments),
                patch("winappcli.cli.bundled_cli", return_value=Path("winapp.exe")) as locate,
                patch("winappcli.cli.forward_native", return_value=37) as native,
                patch("winappcli.cli.run_with_identity") as identity,
            ):
                self.assertEqual(main(arguments), 37)
                locate.assert_called_once_with()
                self.assertEqual(native.call_args.args[1], expected)
                identity.assert_not_called()

    def test_ordinary_python_run_is_rejected_without_launching_or_preparing_any_environment(self):
        (self.project / "app.py").write_text("raise RuntimeError('must not execute')", encoding="utf-8")
        (self.project / "pyproject.toml").write_text("invalid metadata", encoding="utf-8")
        for arguments in (
            ["run", ".\\app.py"],
            ["run", "--project", str(self.project), "missing.PY"],
            ["--quiet", "run", "app.py"],
            ["run", "-q", "app.py", "--", "--identity"],
            ["run", "--project", str(self.project), "--python", "selected", "app.py"],
            ["run", "--project", str(self.project), "--manifest", "selected", "app.py"],
        ):
            self.stdout.seek(0)
            self.stdout.truncate()
            self.stderr.seek(0)
            self.stderr.truncate()
            with (
                self.subTest(arguments=arguments),
                patch("winappcli.cli.Path.cwd", return_value=self.project),
                patch("subprocess.run") as launch,
                patch("winappcli.cli.bundled_cli") as native,
                patch("winappcli.cli.run_with_identity") as identity,
                patch("winappcli.generate.temporary_codegen_python") as environment,
                redirect_stdout(self.stdout), redirect_stderr(self.stderr),
            ):
                self.assertEqual(main(arguments), 1)
            self.assertEqual(self.stdout.getvalue(), "")
            self.assertIn("require --identity", self.stderr.getvalue())
            launch.assert_not_called()
            native.assert_not_called()
            identity.assert_not_called()
            environment.assert_not_called()

    def test_unsupported_or_missing_python_run_args_fail_cleanly(self):
        (self.project / "app.py").write_text("", encoding="utf-8")
        for arguments, expected in (
            (["run", "--identity", "--detach", "app.py"], "Pass script arguments after '--'"),
            (["run", "app.py", "--detach", "--identity"], "Pass script arguments after '--'"),
            (["run", "--identity", "app.py", "--detach"], "Pass script arguments after '--'"),
            (["run", "--identity"], "required: script"),
        ):
            self.stderr.seek(0)
            self.stderr.truncate()
            with (
                self.subTest(arguments=arguments),
                patch("winappcli.cli.Path.cwd", return_value=self.project),
                patch("winappcli.cli.bundled_cli") as native,
                patch("winappcli.cli.run_with_identity") as identity,
                self.assertRaises(SystemExit) as failure,
                redirect_stdout(self.stdout), redirect_stderr(self.stderr),
            ):
                main(arguments)
            self.assertEqual(failure.exception.code, 2)
            self.assertIn(expected, self.stderr.getvalue())
            native.assert_not_called()
            identity.assert_not_called()

    def test_identity_run_forwards_options_script_args_and_exit_codes(self):
        (self.project / "app.py").write_text("", encoding="utf-8")
        for flags, verbose, quiet in (
            (["--quiet"], False, True), (["-v", "TRUE"], True, False),
            (["--quiet=false", "--verbose=false"], False, False),
        ):
            for leading in (True, False):
                arguments = [*flags, "run"] if leading else ["run", *flags]
                with (
                    self.subTest(flags=flags, leading=leading),
                    patch("winappcli.cli.bundled_cli", return_value=Path("winapp.exe")),
                    patch("winappcli.cli.run_with_identity", return_value=37) as identity,
                    redirect_stdout(self.stdout), redirect_stderr(self.stderr),
                ):
                    self.assertEqual(main([
                        *arguments, "--identity", "--project", str(self.project), "app.py", "--", "--json",
                    ]), 37)
                    self.assertEqual(identity.call_args.kwargs["verbose"], verbose)
                    self.assertEqual(identity.call_args.kwargs["quiet"], quiet)
                    self.assertEqual(identity.call_args.args[2], ["--json"])

        for suffix in (
            ["--", "--identity", "--help", "two words"],
            ["--", "--project", "elsewhere", "--python", "custom.exe"],
            ["--", "--quiet", "--verbose", "false", "--json", "true"],
            ["--", "--", "--identity"],
        ):
            with (
                self.subTest(suffix=suffix),
                patch("winappcli.cli.Path.cwd", return_value=self.project),
                patch("winappcli.cli.bundled_cli", return_value=Path("winapp.exe")),
                patch("winappcli.cli.run_with_identity", return_value=37) as identity,
                patch("winappcli.cli.forward_native") as native,
                redirect_stdout(self.stdout), redirect_stderr(self.stderr),
            ):
                self.assertEqual(main(["run", "--identity", ".\\app.py", *suffix]), 37)
                self.assertEqual(identity.call_args.args[0], self.project)
                self.assertIsNone(identity.call_args.kwargs["python_option"])
                self.assertEqual(identity.call_args.args[2], suffix[1:])
                native.assert_not_called()

        for status, expected in ((37, 37), (0xC0000005, -1073741819)):
            with (
                self.subTest(status=status),
                patch("winappcli.cli.bundled_cli", return_value=Path("winapp.exe")),
                patch("winappcli.cli.run_with_identity", return_value=status) as launch,
            ):
                self.assertEqual(self.invoke(
                    "run", "app.py", "--identity", "--project", str(self.project),
                    "--python", ".custom\\Scripts\\python.exe", "--", "two words",
                ), expected)
                self.assertEqual(launch.call_args.kwargs["python_option"], Path(".custom\\Scripts\\python.exe"))
                self.assertEqual(launch.call_args.args[2], ["two words"])

    def test_identity_clear_and_leading_global_value_options(self):
        with patch("winappcli.cli.clear_identity", return_value=0) as clear:
            with patch("winappcli.cli.bundled_cli") as native:
                self.assertEqual(self.invoke("identity", "clear"), 0)
        clear.assert_called_once_with(self.project)
        native.assert_not_called()

        with (
            patch("winappcli.cli.Path.cwd", return_value=self.project),
            patch("winappcli.cli.bundled_cli", return_value=Path("winapp.exe")),
            patch("winappcli.cli._bindings_after_sdk") as bindings,
            patch("winappcli.cli.run_with_identity", return_value=0) as launch,
        ):
            self.assertEqual(main(["--caller", "ci", "generate"]), 0)
            self.assertEqual(main(["--project-framework=python", "generate"]), 0)
            self.assertEqual(main(["--caller", "ci", "-q", "run", "--identity", "app.py"]), 0)
        self.assertEqual(bindings.call_count, 2)
        self.assertEqual(launch.call_args.args[1], Path("app.py"))
        self.assertTrue(launch.call_args.kwargs["quiet"])

    def test_non_windows_reports_supported_platform(self):
        with patch("winappcli.cli.sys.platform", "linux"):
            self.assertEqual(self.invoke("generate"), 1)
        self.assertIn("Windows", self.stderr.getvalue())

    def test_redirected_output_handles_unicode_project_paths(self):
        project = self.root / "example-\u4f8b"
        project.mkdir()
        result = subprocess.run(
            [sys.executable, "-m", "winappcli", "generate", "--project", str(project)],
            capture_output=True, text=True, encoding="utf-8",
            env={**os.environ, "PYTHONIOENCODING": "ascii"},
        )
        self.assertEqual(result.returncode, 1)
        self.assertIn(str(project), result.stderr)
        self.assertNotIn("Traceback", result.stderr)

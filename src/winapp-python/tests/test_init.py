# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.

from contextlib import nullcontext, redirect_stderr, redirect_stdout
import io
import json
import os
from pathlib import Path
from unittest.mock import patch

from winappcli.cli import main
from winappcli.errors import WinappError

from helpers import ProjectTest


class NativeInitTests(ProjectTest):
    def setUp(self):
        super().setUp()
        self.stdout = io.StringIO()
        self.stderr = io.StringIO()
        for patcher in (
            patch("winappcli.cli.Path.cwd", return_value=self.project),
            patch("winappcli.cli.bundled_cli", return_value=Path("winapp.exe")),
            patch("winappcli.cli.sys.platform", "win32"),
            patch("winappcli.cli.platform.python_implementation", return_value="CPython"),
            patch("winappcli.cli.platform.machine", return_value="AMD64"),
            patch("winappcli.cli.sys.stdin.isatty", return_value=False),
            patch.dict(os.environ, {"CI": ""}),
        ):
            patcher.start()
            self.addCleanup(patcher.stop)

    def native(self, executable, arguments, working_directory):
        return 0

    def invoke(self, *arguments):
        with redirect_stdout(self.stdout), redirect_stderr(self.stderr):
            return main(["init", *arguments])

    def unconfigured(self):
        (self.project / "pyproject.toml").write_text('[project]\nname = "Example-App"\n', encoding="utf-8")

    def test_existing_config_defaults_and_ci_preserve_metadata_without_prompt(self):
        for flags, tty, env in (
            ([], False, {}),
            (["--use-defaults"], False, {}),
            (["--no-prompt"], False, {}),
            (["--use-defaults", "--add-python-bindings"], False, {}),
            ([str(self.project), "--use-defaults:true"], True, {}),
            ([], True, {"CI": "true"}),
        ):
            with (
                self.subTest(flags=flags, tty=tty, env=env),
                patch("winappcli.cli.sys.stdin.isatty", return_value=tty),
                patch.dict(os.environ, env),
                patch("winappcli.cli.forward_native", side_effect=self.native) as native,
                patch("winappcli.cli._configure_after_init") as setup,
                patch("builtins.input") as prompt,
            ):
                self.assertEqual(self.invoke(*flags), 0)
            expected_native = ["init", *(f for f in flags if f != "--add-python-bindings")]
            self.assertEqual(native.call_args.args[:3], (Path("winapp.exe"), expected_native, self.project))
            setup.assert_called_once_with(self.project, reset=False, config_only=False, verbose=False)
            prompt.assert_not_called()

    def test_noninteractive_new_project_requires_explicit_opt_in(self):
        for flags in ([], ["--use-defaults"], ["--no-prompt"]):
            with self.subTest(flags=flags):
                self.unconfigured()
                before = (self.project / "pyproject.toml").read_bytes()
                with (
                    patch("winappcli.cli.forward_native", side_effect=self.native),
                    patch("winappcli.cli._configure_after_init") as setup,
                ):
                    self.assertEqual(self.invoke(*flags), 0)
                setup.assert_not_called()
                self.assertEqual((self.project / "pyproject.toml").read_bytes(), before)

    def test_interactive_confirmation_accepts_declines_and_resets(self):
        self.unconfigured()
        with (
            patch("winappcli.cli.sys.stdin.isatty", return_value=True),
            patch("winappcli.cli.forward_native", side_effect=self.native),
            patch("builtins.input", side_effect=["invalid", ""]) as prompt,
            patch("winappcli.cli._configure_after_init") as setup,
        ):
            self.assertEqual(self.invoke(str(self.project)), 0)
        self.assertEqual(prompt.call_count, 2)
        setup.assert_called_once()

        with (
            patch("winappcli.cli.sys.stdin.isatty", return_value=True),
            patch("winappcli.cli.forward_native", side_effect=self.native),
            patch("builtins.input", return_value="no"),
            patch("winappcli.cli._configure_after_init") as setup,
        ):
            self.assertEqual(self.invoke(), 0)
        setup.assert_not_called()

        self.write_config()
        with (
            patch("winappcli.cli.sys.stdin.isatty", return_value=True),
            patch("winappcli.cli.forward_native", side_effect=self.native),
            patch("builtins.input", return_value="yes") as prompt,
            patch("winappcli.cli._configure_after_init") as setup,
        ):
            self.assertEqual(self.invoke(str(self.project)), 0)
        prompt.assert_called_once()
        self.assertTrue(setup.call_args.kwargs["reset"])

    def test_explicit_opt_in_only_strips_its_own_flag(self):
        arguments = [
            str(self.project), "--setup-sdks", "preview", "--use-defaults",
            "--config-dir=" + str(self.project), "--no-gitignore", "--verbose",
        ]
        with (
            patch("winappcli.cli.forward_native", side_effect=self.native) as native,
            patch("winappcli.cli._configure_after_init") as setup,
        ):
            self.assertEqual(self.invoke(*arguments, "--add-python-bindings"), 0)
        self.assertEqual(native.call_args.args[1], ["init", *arguments])
        setup.assert_called_once_with(self.project, reset=False, config_only=False, verbose=True)

    def test_leading_output_options_do_not_bypass_python_setup(self):
        for flags, verbose in (
            (["--quiet"], False), (["-q", "false"], False),
            (["--verbose=true"], True), (["-v"], True),
        ):
            with (
                self.subTest(flags=flags),
                patch("winappcli.cli.forward_native", side_effect=self.native) as native,
                patch("winappcli.cli._configure_after_init") as setup,
                redirect_stdout(self.stdout), redirect_stderr(self.stderr),
            ):
                self.assertEqual(main([*flags, "init", "--use-defaults"]), 0)
                self.assertEqual(native.call_args.args[1], ["init", *flags, "--use-defaults"])
                setup.assert_called_once_with(self.project, reset=False, config_only=False, verbose=verbose)

    def test_explicit_opt_in_requires_noninteractive_setup_and_rejects_no_sdk_modes(self):
        for arguments, env in (
            (["--sparse"], {}), (["--setup-sdks", "none"], {}), (["--setup-sdks=none"], {}),
            ([], {}), ([], {"CI": "true"}),
        ):
            with self.subTest(arguments=arguments, env=env):
                with (
                    patch("winappcli.cli.sys.stdin.isatty", return_value=True),
                    patch.dict(os.environ, env),
                    patch("winappcli.cli.forward_native") as native,
                ):
                    self.assertEqual(self.invoke(*arguments, "--add-python-bindings"), 1)
                native.assert_not_called()

    def test_python_flags_other_than_opt_in_are_forwarded_to_native_validation(self):
        arguments = ["--install", "--python", "other.exe", "--package", "other_winrt", "--type", "Uri"]
        with (
            patch("winappcli.cli.forward_native", return_value=2) as native,
            patch("winappcli.cli._configure_after_init") as setup,
        ):
            self.assertEqual(self.invoke(*arguments), 2)
        self.assertEqual(native.call_args.args[1], ["init", *arguments])
        setup.assert_not_called()

    def test_native_failure_is_returned_before_config_or_dependency_changes(self):
        source = self.project / "pyproject.toml"
        source.write_text("not valid TOML", encoding="utf-8")
        (self.project / "App.csproj").write_text("<Project />", encoding="utf-8")
        with (
            patch("winappcli.cli.forward_native", return_value=37),
            patch("winappcli.cli._configure_after_init") as setup,
        ):
            self.assertEqual(self.invoke("--new-native-option"), 37)
        self.assertEqual(source.read_text(), "not valid TOML")
        setup.assert_not_called()

    def test_dotnet_projects_reject_python_bindings_without_modifying_files(self):
        csproj = self.project / "App.CSPROJ"
        csproj.write_text("<Project />", encoding="utf-8")
        source = self.project / "pyproject.toml"
        before = source.read_bytes()
        for flags in (
            ["--use-defaults", "--quiet", "--add-python-bindings"],
            ["--use-defaults", "--add-python-bindings", "--config-only"],
            ["--use-defaults"],
        ):
            self.stderr.seek(0)
            self.stderr.truncate()
            with (
                self.subTest(flags=flags),
                patch("winappcli.cli.forward_native", side_effect=self.native) as forwarded,
                patch("winappcli.cli._configure_after_init") as setup,
            ):
                self.assertEqual(self.invoke(*flags), 1)
                forwarded.assert_called_once()
                setup.assert_not_called()
                self.assertEqual(source.read_bytes(), before)
                self.assertIn(".NET projects", self.stderr.getvalue())

        csproj.unlink()
        target = self.project / "C# app"
        target.mkdir()
        (target / "App.csproj").write_text("<Project />", encoding="utf-8")
        with (
            patch("winappcli.cli.forward_native", side_effect=self.native) as native,
            patch("winappcli.cli._configure_after_init") as setup,
        ):
            self.assertEqual(self.invoke(str(target), "--use-defaults", "--add-python-bindings"), 1)
        native.assert_called_once()
        setup.assert_not_called()
        self.assertFalse((target / "pyproject.toml").exists())

    def test_dotnet_without_python_bindings_and_nested_csproj_succeed(self):
        nested = self.project / "native host"
        nested.mkdir()
        (nested / "App.csproj").write_text("<Project />", encoding="utf-8")
        (self.project / "not-a-project.csproj").mkdir()
        with (
            patch("winappcli.cli.forward_native", side_effect=self.native),
            patch("winappcli.cli._configure_after_init") as setup,
        ):
            self.assertEqual(self.invoke("--use-defaults", "--add-python-bindings"), 0)
        setup.assert_called_once_with(self.project, reset=False, config_only=False, verbose=False)

        (self.project / "App.csproj").write_text("<Project />", encoding="utf-8")
        for name in ("pyproject.toml", "winapp.yaml", ".winapp\\winmds.lock.json"):
            (self.project / name).unlink()
        for interactive, flags in ((False, ["--use-defaults"]), (True, [str(self.project)]), (True, [])):
            with (
                self.subTest(interactive=interactive, flags=flags),
                patch("winappcli.cli.sys.stdin.isatty", return_value=interactive),
                patch("winappcli.cli.forward_native", side_effect=self.native) as native,
                patch("builtins.input", return_value="no") as prompt,
                patch("winappcli.cli._configure_after_init") as setup,
            ):
                self.assertEqual(self.invoke(*flags), 0)
                native.assert_called_once()
                prompt.assert_not_called()
                setup.assert_not_called()
                self.assertFalse((self.project / "pyproject.toml").exists())

    def test_setup_uses_the_native_selected_project_not_the_callers_cwd(self):
        selected = self.project / "native-selected project"
        selected.mkdir()
        (selected / "winapp.yaml").write_bytes((self.project / "winapp.yaml").read_bytes())
        (selected / ".winapp").mkdir()
        (selected / ".winapp" / "winmds.lock.json").write_text(json.dumps(self.inventory), encoding="utf-8")

        def native(executable, arguments, working_directory):
            self.assertEqual(working_directory, self.project)
            return 0

        with (
            patch("winappcli.cli.sys.stdin.isatty", return_value=True),
            patch("winappcli.cli.forward_native", side_effect=native),
            patch("builtins.input", side_effect=["2", "yes"]),
            patch("winappcli.cli._configure_after_init") as setup,
        ):
            self.assertEqual(self.invoke(), 0)
        self.assertEqual(setup.call_args.args[0], selected)

    def test_interactive_artifacts_are_only_candidates_and_need_confirmation(self):
        for answer, expected_calls in (("no", 0), ("yes", 1)):
            with (
                self.subTest(answer=answer),
                patch("winappcli.cli.sys.stdin.isatty", return_value=True),
                patch("winappcli.cli.forward_native", side_effect=self.native),
                patch("builtins.input", return_value=answer) as prompt,
                patch("winappcli.cli._configure_after_init") as setup,
            ):
                self.assertEqual(self.invoke(), 0)
                prompt.assert_called_once()
                self.assertIn(str(self.project), prompt.call_args.args[0])
                self.assertEqual(setup.call_count, expected_calls)

    def test_multiple_candidates_can_be_declined_without_modifying_projects(self):
        child = self.project / "other"
        child.mkdir()
        (child / "winapp.yaml").write_bytes((self.project / "winapp.yaml").read_bytes())
        (child / ".winapp").mkdir()
        (child / ".winapp" / "winmds.lock.json").write_text(json.dumps(self.inventory), encoding="utf-8")
        with (
            patch("winappcli.cli.sys.stdin.isatty", return_value=True),
            patch("winappcli.cli.forward_native", side_effect=self.native),
            patch("builtins.input", side_effect=["invalid", "0"]),
            patch("winappcli.cli._configure_after_init") as setup,
        ):
            self.assertEqual(self.invoke(), 0)
        setup.assert_not_called()
        self.assertIn("Enter one of the listed numbers", self.stdout.getvalue())

    def test_eof_during_artifact_confirmation_is_an_explicit_error(self):
        with (
            patch("winappcli.cli.sys.stdin.isatty", return_value=True),
            patch("winappcli.cli.forward_native", side_effect=self.native),
            patch("builtins.input", side_effect=EOFError),
            patch("winappcli.cli._configure_after_init") as setup,
        ):
            self.assertEqual(self.invoke(), 1)
        setup.assert_not_called()
        self.assertIn("Input ended", self.stderr.getvalue())

    def test_no_ready_artifacts_skip_bindings_without_an_explicit_request(self):
        (self.project / ".winapp" / "winmds.lock.json").unlink()
        with (
            patch("winappcli.cli.sys.stdin.isatty", return_value=True),
            patch("winappcli.cli.forward_native", side_effect=self.native),
            patch("builtins.input") as prompt,
            patch("winappcli.cli._configure_after_init") as setup,
        ):
            self.assertEqual(self.invoke(), 0)
        prompt.assert_not_called()
        setup.assert_not_called()
        self.assertIn("no usable project-local SDK", self.stdout.getvalue())

    def test_config_only_interactive_target_requires_confirmation_even_without_new_files(self):
        (self.project / ".winapp" / "winmds.lock.json").unlink()
        with (
            patch("winappcli.cli.sys.stdin.isatty", return_value=True),
            patch("winappcli.cli.forward_native", side_effect=self.native),
            patch("builtins.input", return_value="yes") as prompt,
            patch("winappcli.cli._configure_after_init") as setup,
        ):
            self.assertEqual(self.invoke("--config-only"), 0)
        prompt.assert_called_once()
        self.assertTrue(setup.call_args.kwargs["config_only"])

    def test_quiet_ambiguous_target_does_not_guess_or_prompt(self):
        with (
            patch("winappcli.cli.sys.stdin.isatty", return_value=True),
            patch("winappcli.cli.forward_native", side_effect=self.native),
            patch("builtins.input") as prompt,
            patch("winappcli.cli._configure_after_init") as setup,
        ):
            self.assertEqual(self.invoke("--quiet"), 1)
        prompt.assert_not_called()
        setup.assert_not_called()
        self.assertIn("Specify a directory", self.stderr.getvalue())

    def test_help_and_schema_skip_setup_and_expose_python_option(self):
        for flag in ("--help", "-h", "-?", "/?", "--cli-schema", "--version"):
            self.stdout.seek(0)
            self.stdout.truncate()
            args = ["--add-python-bindings", flag] if flag in {"--help", "-h", "-?", "/?"} else [flag]
            with (
                self.subTest(flag=flag),
                patch("winappcli.cli.sys.stdin.isatty", return_value=True),
                patch("winappcli.cli.forward_native", return_value=0) as native,
                patch("winappcli.cli._configure_after_init") as setup,
            ):
                self.assertEqual(self.invoke(*args), 0)
            self.assertEqual(native.call_args.args[1], ["init", flag])
            setup.assert_not_called()
            if flag in {"--help", "-h", "-?", "/?"}:
                self.assertIn("--add-python-bindings", self.stdout.getvalue())
                self.assertIn("Python Options:", self.stdout.getvalue())

    def test_native_non_sdk_modes_skip_and_explicit_requests_fail_loudly(self):
        for flags in (["--setup-sdks", "none"], ["--sparse"], ["--ignore-config"]):
            with self.subTest(flags=flags):
                with (
                    patch("winappcli.cli.forward_native", side_effect=self.native),
                    patch("winappcli.cli._configure_after_init") as setup,
                ):
                    self.assertEqual(self.invoke(*flags), 0)
                    self.assertEqual(self.invoke(*flags, "--add-python-bindings"), 1)
                setup.assert_not_called()

    def test_external_sdk_layout_is_not_guessed_or_written_into(self):
        with (
            patch("winappcli.cli.forward_native", side_effect=self.native),
            patch("winappcli.cli._configure_after_init") as setup,
        ):
            self.assertEqual(self.invoke("--config-dir", str(self.root / "external")), 0)
            self.assertEqual(self.invoke("--config-dir", str(self.root / "external"), "--add-python-bindings"), 1)
        setup.assert_not_called()

    def test_invalid_sdk_inventory_does_not_change_python_files(self):
        for data in ("not JSON", "[]", '{"schema":1}'):
            with self.subTest(data=data):
                def native(executable, arguments, working_directory):
                    (self.project / ".winapp" / "winmds.lock.json").write_text(data, encoding="utf-8")
                    return 0
                with (
                    patch("winappcli.cli.forward_native", side_effect=native),
                    patch("winappcli.cli._configure_after_init") as setup,
                ):
                    self.assertEqual(self.invoke(), 1)
                setup.assert_not_called()

    def test_native_runs_before_generation_without_application_installation(self):
        order = []
        def native(*args, **kwargs):
            order.append("native")
            return self.native(*args, **kwargs)
        with (
            patch("winappcli.cli.forward_native", side_effect=native),
            patch("winappcli.cli.generate", side_effect=lambda *a, **kw: order.append("generate") or self.config().output),
            patch("winappcli.dependencies.run_tool") as install,
        ):
            self.assertEqual(self.invoke("--add-python-bindings"), 0)
        self.assertEqual(order, ["native", "generate"])
        install.assert_not_called()

    def test_init_preserves_application_files_and_environments_on_success_and_failure(self):
        for name in ("requirements.txt", "uv.lock", "poetry.lock"):
            (self.project / name).write_bytes(b"manager-owned content")
        venv = self.project / ".venv"
        venv.mkdir(exist_ok=True)
        (venv / "marker").write_bytes(b"do not modify")
        source = self.project / "pyproject.toml"
        before = {path: path.read_bytes() for path in self.project.rglob("*")
                  if path.is_file() and ".winapp" not in path.parts}
        with (
            patch("winappcli.cli.forward_native", side_effect=self.native),
            patch("winappcli.cli.generate", side_effect=WinappError("generation failed")),
            patch("winappcli.dependencies.run_tool") as install,
        ):
            self.assertEqual(self.invoke("--add-python-bindings"), 1)
        install.assert_not_called()
        self.assertEqual(
            {path: path.read_bytes() for path in self.project.rglob("*")
             if path.is_file() and ".winapp" not in path.parts}, before,
        )
        self.assertNotIn("dynwinrt", source.read_text())

    def test_config_only_prepares_codegen_and_preserves_existing_table_without_generation(self):
        self.write_config(package="custom_winrt")
        source = self.project / "pyproject.toml"
        before = source.read_bytes()
        order = []
        with (
            patch("winappcli.cli.forward_native", side_effect=self.native),
            patch("winappcli.cli.prepare_codegen", side_effect=lambda *a, **kw: order.append("prepare") or nullcontext()),
            patch("winappcli.cli.generate") as generate,
            patch("winappcli.dependencies.run_tool") as install,
        ):
            self.assertEqual(self.invoke("--use-defaults", "--config-only", "--add-python-bindings"), 0)
        self.assertEqual(order, ["prepare"])
        self.assertEqual(source.read_bytes(), before)
        generate.assert_not_called()
        install.assert_not_called()

    def test_init_writes_default_package_without_overwriting_custom_pin_or_dependencies(self):
        self.unconfigured()
        with (
            patch("winappcli.cli.forward_native", side_effect=self.native),
            patch("winappcli.cli._bindings_after_sdk") as bindings,
        ):
            self.assertEqual(self.invoke("--add-python-bindings"), 0)
        self.assertEqual(self.config().package, "winapp_bindings")
        text = (self.project / "pyproject.toml").read_text()
        self.assertNotIn("dynwinrt", text)
        self.assertNotIn("dependency-groups", text)

        self.write_config(package="custom_winrt")
        with (
            patch("winappcli.cli.forward_native", side_effect=self.native),
            patch("winappcli.cli._bindings_after_sdk") as bindings,
        ):
            self.assertEqual(self.invoke("--use-defaults"), 0)
        self.assertEqual(self.config().package, "custom_winrt")
        self.assertFalse(bindings.call_args.kwargs["upgrade_codegen"])
        self.assertEqual(self.config().codegen_version, self.codegen_version)

    def test_setup_failure_returns_nonzero_after_native_success(self):
        with (
            patch("winappcli.cli.forward_native", side_effect=self.native),
            patch("winappcli.cli._configure_after_init", side_effect=WinappError("setup failed")),
        ):
            self.assertEqual(self.invoke(), 1)
        self.assertIn("setup failed", self.stderr.getvalue())

    def test_quiet_only_suppresses_python_output_not_native_streams(self):
        def native(*args, **kwargs):
            print("native output")
            return self.native(*args, **kwargs)
        with (
            patch("winappcli.cli.forward_native", side_effect=native),
            patch("winappcli.cli._configure_after_init", side_effect=lambda *a, **kw: print("Python output")),
        ):
            self.assertEqual(self.invoke("--quiet"), 0)
        self.assertIn("native output", self.stdout.getvalue())
        self.assertNotIn("Python output", self.stdout.getvalue())

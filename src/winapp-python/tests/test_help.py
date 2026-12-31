# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.

from contextlib import redirect_stderr, redirect_stdout
import io
from pathlib import Path
from unittest.mock import patch

from winappcli.cli import main
from winappcli.errors import WinappError

from helpers import ProjectTest


class HelpTests(ProjectTest):
    def setUp(self):
        super().setUp()
        self.stdout = io.StringIO()
        self.stderr = io.StringIO()
        self.native = Path("winapp.exe")
        (self.project / "pyproject.toml").write_text("invalid project metadata", encoding="utf-8")
        for patcher in (
            patch("winappcli.cli.Path.cwd", return_value=self.project),
            patch("winappcli.cli.bundled_cli", return_value=self.native),
        ):
            patcher.start()
            self.addCleanup(patcher.stop)

    def forward_help(self, executable, arguments, directory):
        print(f"native help: {' '.join(arguments)}")
        return 0

    def invoke_help(self, arguments, expected_code=0):
        self.stdout.seek(0)
        self.stdout.truncate()
        with redirect_stdout(self.stdout), redirect_stderr(self.stderr):
            try:
                code = main(arguments)
            except SystemExit as exit_status:
                code = exit_status.code
        self.assertEqual(code, expected_code)
        return self.stdout.getvalue()

    def test_root_help_forwards_native_then_lists_python_workflows(self):
        for arguments in (
            ["--help"], ["-h"], ["help"], ["--quiet", "--help"], ["--verbose", "false", "help"],
        ):
            with self.subTest(arguments=arguments):
                with (
                    patch("winappcli.cli.forward_native", side_effect=self.forward_help) as forward,
                    patch("winappcli.generate.temporary_codegen_python") as codegen,
                    patch("winappcli.cli.clear_identity") as clear,
                ):
                    text = self.invoke_help(arguments)
                forward.assert_called_once_with(self.native, ["--help"], self.project)
                self.assertLess(text.index("native help:"), text.index("Python Extensions:"))
                extension_help = text.split("Python Extensions:\n", 1)[1]
                rows = extension_help.split("\n\n", 1)[0].splitlines()
                self.assertEqual([row.strip().split("  ", 1)[0] for row in rows], [
                    "init --add-python-bindings", "restore", "generate", "update",
                    "run --identity <script>", "identity clear",
                ])
                self.assertIn(
                    "Python quick start:\n"
                    "  winapp init . --use-defaults --add-python-bindings\n"
                    "  python -m venv .venv  # skip if it already exists\n"
                    r"  .\.venv\Scripts\python.exe -m pip install -e .\.winapp\python\winapp_bindings" "\n"
                    r"  winapp run --identity .\app.py" "\n",
                    extension_help,
                )
                self.assertIn('Use "winapp <command> --help" for command options.', extension_help)
                for parser_detail in ("usage:", "positional arguments:", "options:", "[VERBOSE]", "--requirements"):
                    self.assertNotIn(parser_detail, extension_help)
                codegen.assert_not_called()
                clear.assert_not_called()
                self.assertFalse((self.project / ".venv").exists())

    def test_no_arguments_show_combined_help_with_existing_usage_error_code(self):
        with (
            patch("winappcli.cli.forward_native", side_effect=self.forward_help),
            redirect_stdout(self.stdout), redirect_stderr(self.stderr),
        ):
            self.assertEqual(main([]), 2)
        self.assertIn("native help:", self.stdout.getvalue())
        self.assertIn("Python Extensions:", self.stdout.getvalue())

    def test_shared_sdk_help_and_schema_bypass_python_configuration(self):
        for command in ("restore", "update"):
            for arguments, expected in (
                ([command, "--help"], [command, "--help"]),
                (["--quiet", command, "-h"], [command, "--quiet", "-h"]),
                ([command, "--cli-schema"], [command, "--cli-schema"]),
            ):
                with (
                    self.subTest(arguments=arguments),
                    patch("winappcli.cli.forward_native", return_value=0) as forward,
                    patch("winappcli.cli.try_load_config") as config,
                ):
                    self.assertEqual(main(arguments), 0)
                    forward.assert_called_once_with(self.native, expected, self.project)
                    config.assert_not_called()

    def test_output_options_before_help_do_not_bypass_python_help(self):
        for command in ("generate", "identity"):
            with (
                self.subTest(command=command),
                patch("winappcli.cli.forward_native") as forward,
                patch("winappcli.generate.temporary_codegen_python") as codegen,
            ):
                text = self.invoke_help(["--quiet", command, "--help"])
            self.assertIn(f"winapp {command}", text)
            self.assertIn("--quiet", text)
            forward.assert_not_called()
            codegen.assert_not_called()

    def test_run_and_identity_clear_help_text(self):
        with patch("winappcli.cli.forward_native", side_effect=self.forward_help) as forward:
            text = self.invoke_help(["run", "--help"])
        forward.assert_called_once_with(self.native, ["run", "--help"], self.project)
        self.assertLess(text.index("native help:"), text.index("Python run workflow:"))
        self.assertIn("Python .py scripts require --identity", text)
        self.assertIn("private development environment", text)
        self.assertIn("default: project .venv", " ".join(text.split()))

        with patch("winappcli.cli.clear_identity") as clear:
            clear_text = " ".join(self.invoke_help(["identity", "clear", "--help"]).split())
        self.assertIn("Remove this project's development identity and private environment.", clear_text)
        self.assertIn("Application data is kept.", clear_text)
        clear.assert_not_called()

    def test_native_help_and_missing_bundle_errors_are_not_hidden(self):
        for command in ([], ["run"]):
            with self.subTest(command=command), patch("winappcli.cli.forward_native", return_value=37):
                text = self.invoke_help([*command, "--help"], expected_code=37)
                self.assertNotIn("Python Extensions:", text)
                self.assertNotIn("Python run workflow:", text)

        with (
            patch("winappcli.cli.bundled_cli", side_effect=WinappError("Native CLI is missing")),
            redirect_stdout(self.stdout), redirect_stderr(self.stderr),
        ):
            self.assertEqual(main(["--help"]), 1)
        self.assertIn("Native CLI is missing", self.stderr.getvalue())
        self.assertNotIn("Python Extensions:", self.stdout.getvalue())

    def test_python_only_help_does_not_need_native_cli_or_project_configuration(self):
        for arguments in (
            ["generate", "--help"], ["identity", "--help"], ["identity", "clear", "--help"],
        ):
            with self.subTest(arguments=arguments):
                with patch("winappcli.cli.bundled_cli") as locate:
                    text = self.invoke_help(arguments)
                locate.assert_not_called()
                self.assertIn(f"winapp {' '.join(arguments[:-1])}", text)
                self.assertNotIn("native help:", text)

    def test_generic_native_help_and_completion_forward_unchanged(self):
        for arguments in (
            ["manifest", "--help"],
            ["complete", "--commandline", "winapp ge", "--position", "12"],
        ):
            with (
                self.subTest(arguments=arguments),
                patch("winappcli.cli.forward_native", side_effect=self.forward_help) as forward,
                redirect_stdout(self.stdout), redirect_stderr(self.stderr),
            ):
                self.assertEqual(main(arguments), 0)
            forward.assert_called_once_with(self.native, arguments, self.project)
        self.assertNotIn("Python Extensions:", self.stdout.getvalue())

    def test_help_after_separator_remains_an_application_argument(self):
        with (
            patch("winappcli.cli._require_supported_python"),
            patch("winappcli.cli.run_with_identity", return_value=37) as launch,
            patch("winappcli.cli.forward_native") as forward,
            redirect_stdout(self.stdout), redirect_stderr(self.stderr),
        ):
            self.assertEqual(main(["run", "--identity", "app.py", "--", "--help"]), 37)
        self.assertEqual(launch.call_args.args[2], ["--help"])
        forward.assert_not_called()

    def test_version_combines_package_and_native_and_propagates_errors(self):
        with (
            patch("winappcli.cli.version", return_value="0.7.2.dev37") as package_version,
            patch("winappcli.cli.forward_native", side_effect=lambda *a: print("0.7.2-prerelease.37") or 0) as forward,
            patch("winappcli.generate.temporary_codegen_python") as codegen,
        ):
            text = self.invoke_help(["--version"])
        self.assertEqual(text.strip().splitlines(), [
            "Python Package: microsoft-winappcli v0.7.2.dev37", "Native CLI:", "0.7.2-prerelease.37",
        ])
        package_version.assert_called_once_with("microsoft-winappcli")
        forward.assert_called_once_with(self.native, ["--version"], self.project)
        codegen.assert_not_called()

        with patch("winappcli.cli.forward_native", return_value=37):
            self.invoke_help(["--version"], expected_code=37)

        self.stdout.seek(0)
        self.stdout.truncate()
        self.stderr.seek(0)
        self.stderr.truncate()
        with (
            patch("winappcli.cli.bundled_cli", side_effect=WinappError("Native CLI is missing")),
            redirect_stdout(self.stdout), redirect_stderr(self.stderr),
        ):
            self.assertEqual(main(["--version"]), 1)
        self.assertIn("Python Package: microsoft-winappcli", self.stdout.getvalue())
        self.assertIn("Native CLI is missing", self.stderr.getvalue())

    def test_native_root_schema_preserves_output_arguments_and_exit_status(self):
        payload = '{"commands":[]}\n'
        for arguments in (["--cli-schema"], ["--quiet", "--cli-schema"]):
            for exit_code in (0, 37):
                with self.subTest(arguments=arguments, exit_code=exit_code):
                    self.stdout.seek(0)
                    self.stdout.truncate()
                    self.stderr.seek(0)
                    self.stderr.truncate()

                    def forward_schema(*_args):
                        print(payload, end="")
                        return exit_code

                    with (
                        patch("winappcli.cli.bundled_cli", return_value=self.native) as locate,
                        patch("winappcli.cli.forward_native", side_effect=forward_schema) as forward,
                        patch("winappcli.cli.build_parser") as parser,
                        redirect_stdout(self.stdout), redirect_stderr(self.stderr),
                    ):
                        self.assertEqual(main(arguments), exit_code)

                    locate.assert_called_once_with()
                    forward.assert_called_once_with(self.native, arguments, self.project)
                    parser.assert_not_called()
                    self.assertEqual(self.stdout.getvalue(), payload)
                    self.assertEqual(self.stderr.getvalue(), "")

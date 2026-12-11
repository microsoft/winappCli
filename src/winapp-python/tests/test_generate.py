# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.

import json
from pathlib import Path
from unittest.mock import patch

from packaging.version import Version

from winappcli.config import set_codegen_version
from winappcli.errors import WinappError
from winappcli.generate import (
    BOOTSTRAP_DLL, MARKER, generate, validate_output,
)
from winappcli.metadata import packages_hash

from helpers import ProjectTest


class GenerationTests(ProjectTest):
    def change_appsdk_version(self, version):
        package = next(item for item in self.inventory["packages"] if item["name"] == "Microsoft.WindowsAppSDK")
        source = self.project / "winapp.yaml"
        source.write_text(source.read_text().replace(package["version"], version), encoding="utf-8")
        package["version"] = version
        self.inventory["yaml_packages_hash"] = packages_hash(self.project)
        self.save_inventory()

    def test_class_selection_uses_all_references_and_namespace(self):
        def verify(arguments, project, **kwargs):
            self.assertEqual(arguments[:4], ["codegen.exe", "generate", "--lang", "py"])
            self.assertEqual(project, self.project)
            roots = Path(arguments[arguments.index("--winmd-list") + 1])
            refs = Path(arguments[arguments.index("--ref-list") + 1])
            self.assertEqual(roots.read_text(), "")
            self.assertEqual(refs.read_text().splitlines(), [str(self.winmd)])
            self.assertEqual(arguments[arguments.index("--namespace") + 1], "Windows.Foundation")
            self.assertEqual(arguments[arguments.index("--class-name") + 1], "Uri")
            # A random staging leaf would change generated Python imports.
            self.assertEqual(Path(arguments[arguments.index("--output") + 1]).name, "myapp_winrt")
            return self.fake_codegen(arguments, project, **kwargs)

        with patch("winappcli.generate.run_tool", side_effect=verify) as tool:
            output = generate(self.config(), Path("codegen.exe"), self.codegen_version)
        self.assertEqual(tool.call_count, 1)
        self.assertTrue((output / "pyproject.toml").is_file())
        self.assertTrue((output / "src" / "myapp_winrt" / "__init__.py").is_file())
        self.assertFalse((output / "__init__.py").exists())
        self.assertTrue((output / MARKER).is_file())
        self.assertEqual(list(output.parent.iterdir()), [output])

    def test_unknown_output_and_foreign_marker_are_never_overwritten(self):
        output = self.config().output
        output.mkdir(parents=True)
        note = output / "handwritten.py"
        note.write_text("keep me", encoding="utf-8")
        with patch("winappcli.generate.run_tool") as tool:
            with self.assertRaisesRegex(WinappError, "not a winapp-managed"):
                generate(self.config(), Path("codegen.exe"), self.codegen_version)
        tool.assert_not_called()
        self.assertEqual(note.read_text(), "keep me")
        (output / MARKER).write_text('{"schema": 1, "package": "someone_else"}', encoding="utf-8")
        with self.assertRaisesRegex(WinappError, "Unrecognized"):
            validate_output(output, "myapp_winrt")

    def test_failed_codegen_preserves_previous_output(self):
        with patch("winappcli.generate.run_tool", side_effect=self.fake_codegen):
            output = generate(self.config(), Path("codegen.exe"), self.codegen_version)
        before = (output / "src" / "myapp_winrt" / "Uri.py").read_bytes()

        def fail(arguments, project, **kwargs):
            self.fake_codegen(arguments, project, **kwargs)
            raise WinappError("intentional tool failure")

        with patch("winappcli.generate.run_tool", side_effect=fail):
            with self.assertRaisesRegex(WinappError, "intentional"):
                generate(self.config(), Path("codegen.exe"), self.codegen_version, force=True)
        self.assertEqual((output / "src" / "myapp_winrt" / "Uri.py").read_bytes(), before)
        self.assertEqual(list(output.parent.iterdir()), [output])

    def test_removing_additional_classes_keeps_default_bindings(self):
        self.add_appsdk_inventory()
        with patch("winappcli.generate.run_tool", side_effect=self.fake_codegen):
            output = generate(self.config(), Path("codegen.exe"), self.codegen_version)
            self.assertTrue((output / "src" / "myapp_winrt" / "Uri.py").exists())
            self.write_config(selection="[]")
            generate(self.config(), Path("codegen.exe"), self.codegen_version)
        self.assertFalse((output / "src" / "myapp_winrt" / "Uri.py").exists())
        self.assertTrue((output / "src" / "myapp_winrt" / "AppNotification.py").exists())

    def test_bad_generated_runtime_pin_preserves_previous_output(self):
        with patch("winappcli.generate.run_tool", side_effect=self.fake_codegen):
            output = generate(self.config(), Path("codegen.exe"), self.codegen_version)

        for replacement in ("dynwinrt==0.1.0rc20", "dynwinrt>=0.1.0", "dynwinrt>=0.1.0rc25,<0.2.0"):
            def mismatch(arguments, project, *, dep=replacement, **kwargs):
                self.fake_codegen(arguments, project, **kwargs)
                generated = Path(arguments[arguments.index("--output") + 1]) / "pyproject.toml"
                generated.write_text(
                    generated.read_text().replace("dynwinrt==0.1.0-preview.21", dep), encoding="utf-8",
                )
                return ""

            with self.subTest(dep=replacement), patch("winappcli.generate.run_tool", side_effect=mismatch):
                with self.assertRaisesRegex(WinappError, "runtime pin"):
                    generate(self.config(), Path("codegen.exe"), self.codegen_version, force=True)
            self.assertIn("0.1.0-preview.21", (output / "pyproject.toml").read_text())

    def test_bounded_runtime_abi_contract_pin_and_spec_batching_work_with_rc25(self):
        self.add_appsdk_inventory()
        self.codegen_version = Version("0.1.0rc25")
        self.write_config(selection=(
            '[{namespace = "Windows.Foundation", classes = ["Uri"]}, '
            '{namespace = "Windows.Storage", classes = ["ApplicationData"]}]'
        ))
        spec_payloads = []

        def fake_rc25(arguments, project, **kwargs):
            if "--spec" in arguments:
                payload = json.loads(Path(arguments[arguments.index("--spec") + 1]).read_text(encoding="utf-8"))
                spec_payloads.append(payload)
                output = Path(arguments[arguments.index("--output") + 1])
                source = output / "src" / output.name
                source.mkdir(parents=True, exist_ok=True)
                for qname in payload["classes"]:
                    (source / f"{qname.rsplit('.', 1)[-1]}.py").write_text("# generated\n", encoding="utf-8")
                return ""
            self.fake_codegen(arguments, project, **kwargs)
            generated = Path(arguments[arguments.index("--output") + 1]) / "pyproject.toml"
            generated.write_text(
                generated.read_text().replace("dynwinrt==0.1.0-preview.25", "dynwinrt>=0.1.0rc25,<0.2.0"),
                encoding="utf-8",
            )
            return ""

        with patch("winappcli.generate.run_tool", side_effect=fake_rc25) as tool:
            output = generate(self.config(), Path("codegen.exe"), self.codegen_version, supports_spec=True)
        self.assertEqual(tool.call_count, 2)
        self.assertEqual(spec_payloads, [{
            "version": 1,
            "namespaces": [],
            "classes": ["Windows.Foundation.Uri", "Windows.Storage.ApplicationData"],
        }])
        self.assertTrue((output / "src" / "myapp_winrt" / "Uri.py").exists())
        self.assertTrue((output / "src" / "myapp_winrt" / "ApplicationData.py").exists())
        self.assertIn("dynwinrt>=0.1.0rc25,<0.2.0", (output / "pyproject.toml").read_text())

    def test_missing_or_legacy_root_layout_generated_package_fails(self):
        with patch("winappcli.generate.run_tool", return_value=""):
            with self.assertRaisesRegex(WinappError, "installable"):
                generate(self.config(), Path("codegen.exe"), self.codegen_version)
        self.assertFalse(self.config().output.exists())

        def root_layout(arguments, project, **kwargs):
            self.fake_codegen(arguments, project, **kwargs)
            output = Path(arguments[arguments.index("--output") + 1])
            (output / "src" / "myapp_winrt" / "__init__.py").rename(output / "__init__.py")
            return ""

        with (
            patch("winappcli.generate.run_tool", side_effect=root_layout),
            self.assertRaisesRegex(WinappError, "installable"),
        ):
            generate(self.config(), Path("codegen.exe"), self.codegen_version)
        self.assertFalse(self.config().output.exists())

    def test_swap_failure_restores_previous_directory(self):
        with patch("winappcli.generate.run_tool", side_effect=self.fake_codegen):
            output = generate(self.config(), Path("codegen.exe"), self.codegen_version)
        rename = Path.rename

        def failing_rename(source, target):
            if source.name == "myapp_winrt" and source.parent.name.startswith(".generate-"):
                raise OSError("locked")
            return rename(source, target)

        with patch("winappcli.generate.run_tool", side_effect=self.fake_codegen):
            with patch.object(Path, "rename", failing_rename):
                with self.assertRaisesRegex(OSError, "locked"):
                    generate(self.config(), Path("codegen.exe"), self.codegen_version, force=True)
        self.assertTrue((output / "src" / "myapp_winrt" / "Uri.py").is_file())
        self.assertEqual(list(output.parent.iterdir()), [output])

    def test_cache_reuses_unchanged_inputs_and_invalidates_on_changes(self):
        with patch("winappcli.generate.run_tool", side_effect=self.fake_codegen) as tool:
            output = generate(self.config(), Path("codegen.exe"), self.codegen_version)
            generate(self.config(), Path("codegen.exe"), self.codegen_version)
            self.assertEqual(tool.call_count, 1)

            self.winmd.write_bytes(b"changed metadata")
            generate(self.config(), Path("codegen.exe"), self.codegen_version)
            self.assertEqual(tool.call_count, 2)

            (output / "src" / "myapp_winrt" / "Uri.py").write_text("# user edited", encoding="utf-8")
            generate(self.config(), Path("codegen.exe"), self.codegen_version)
            self.assertEqual(tool.call_count, 3)
            self.assertEqual((output / "src" / "myapp_winrt" / "Uri.py").read_text(), "# generated\n")

            marker = output / MARKER
            state = json.loads(marker.read_text())
            del state["codegen_version"]
            marker.write_text(json.dumps(state), encoding="utf-8")
            generate(self.config(), Path("codegen.exe"), self.codegen_version)
            self.assertEqual(tool.call_count, 4)

            self.write_config(selection='[{namespace = "Windows.Storage", classes = ["ApplicationData"]}]')
            generate(self.config(), Path("codegen.exe"), self.codegen_version)
            self.assertEqual(tool.call_count, 5)
        self.assertFalse((output / "src" / "myapp_winrt" / "Uri.py").exists())
        self.assertTrue((output / "src" / "myapp_winrt" / "ApplicationData.py").exists())

    def test_default_sdk_generation_passes_policy_inputs_without_type_filter(self):
        self.add_appsdk_inventory()
        self.write_config(selection="[]")

        def check(arguments, project, **kwargs):
            self.assertNotIn("--class-name", arguments)
            roots = Path(arguments[arguments.index("--winmd-list") + 1]).read_text()
            refs = Path(arguments[arguments.index("--ref-list") + 1]).read_text()
            self.assertIn("AppNotifications.winmd", roots)
            self.assertIn("Widgets.winmd", roots)
            self.assertNotIn("Microsoft.UI.Xaml.winmd", roots)
            self.assertIn("Microsoft.UI.Xaml.winmd", refs)
            self.assertNotIn("WebView2.winmd", roots + refs)
            return self.fake_codegen(arguments, project, **kwargs)

        with patch("winappcli.generate.run_tool", side_effect=check) as tool:
            output = generate(self.config(), Path("codegen.exe"), self.codegen_version)
            generate(self.config(), Path("codegen.exe"), self.codegen_version)
        self.assertEqual(tool.call_count, 1)
        self.assertTrue((output / "src" / "myapp_winrt" / "AppNotification.py").is_file())

    def test_all_passes_receive_restored_bootstrap_inputs_for_supported_architectures(self):
        self.add_appsdk_inventory()
        self.write_config(selection=(
            '[{namespace = "Microsoft.UI.Xaml", classes = ["Window"]}, '
            '{namespace = "Windows.Foundation", classes = ["Uri"]}]'
        ))
        with patch("winappcli.generate.run_tool", side_effect=self.fake_codegen) as tool:
            output = generate(self.config(), Path("codegen.exe"), self.codegen_version)
        self.assertEqual(tool.call_count, 3)
        for call in tool.call_args_list:
            arguments = call.args[0]
            self.assertEqual(arguments[arguments.index("--winappsdk-version") + 1], "1.8")
            paths = [
                arguments[index + 1] for index, argument in enumerate(arguments)
                if argument == "--winappsdk-bootstrap-path"
            ]
            self.assertEqual(paths, [
                str(self.project / ".winapp" / "bin" / architecture / BOOTSTRAP_DLL)
                for architecture in ("x64", "arm64")
            ])
        self.assertFalse(list(output.rglob("_winapp_runtime.py")))

    def test_bootstrap_version_bytes_architectures_and_config_invalidate_cache(self):
        self.add_appsdk_inventory()
        self.write_config(selection="[]")
        x64_dll = self.project / ".winapp" / "bin" / "x64" / BOOTSTRAP_DLL
        arm64_dll = self.project / ".winapp" / "bin" / "arm64" / BOOTSTRAP_DLL
        with patch("winappcli.generate.run_tool", side_effect=self.fake_codegen) as tool:
            output = generate(self.config(), Path("codegen.exe"), self.codegen_version)
            self.change_appsdk_version("2.5.1")
            generate(self.config(), Path("codegen.exe"), self.codegen_version)
            self.assertEqual(tool.call_args.args[0][tool.call_args.args[0].index("--winappsdk-version") + 1], "2.5")

            x64_dll.write_bytes(b"replacement Bootstrap")
            generate(self.config(), Path("codegen.exe"), self.codegen_version)
            bundled = output / "src" / "myapp_winrt" / "_native" / "winappsdk" / "x64" / BOOTSTRAP_DLL
            self.assertEqual(bundled.read_bytes(), b"replacement Bootstrap")

            arm64_dll.unlink()
            generate(self.config(), Path("codegen.exe"), self.codegen_version)
            self.assertEqual(tool.call_args.args[0].count("--winappsdk-bootstrap-path"), 1)
            self.assertFalse((output / "src" / "myapp_winrt" / "_native" / "winappsdk" / "arm64").exists())
            arm64_dll.write_bytes(b"restored arm64 Bootstrap")
            generate(self.config(), Path("codegen.exe"), self.codegen_version)
            self.assertEqual(tool.call_args.args[0].count("--winappsdk-bootstrap-path"), 2)

            config = output / "src" / "myapp_winrt" / "_winappsdk.json"
            config.unlink()
            generate(self.config(), Path("codegen.exe"), self.codegen_version)
            self.assertTrue(config.is_file())
        self.assertEqual(tool.call_count, 6)

    def test_missing_bootstrap_dlls_preserve_previous_output(self):
        self.add_appsdk_inventory()
        with patch("winappcli.generate.run_tool", side_effect=self.fake_codegen):
            output = generate(self.config(), Path("codegen.exe"), self.codegen_version)
        before = (output / MARKER).read_bytes()
        for architecture in ("x64", "arm64"):
            (self.project / ".winapp" / "bin" / architecture / BOOTSTRAP_DLL).unlink()
        with (
            patch("winappcli.generate.run_tool") as tool,
            self.assertRaisesRegex(WinappError, "Bootstrap DLLs are missing.*winapp restore"),
        ):
            generate(self.config(), Path("codegen.exe"), self.codegen_version)
        tool.assert_not_called()
        self.assertEqual((output / MARKER).read_bytes(), before)

    def test_bootstrap_options_omitted_without_stable_appsdk(self):
        with patch("winappcli.generate.run_tool", side_effect=self.fake_codegen) as tool:
            output = generate(self.config(), Path("codegen.exe"), self.codegen_version)
        self.assertNotIn("--winappsdk-version", tool.call_args.args[0])
        self.assertFalse((output / "src" / "myapp_winrt" / "_winappsdk.json").exists())

        self.add_appsdk_inventory()
        self.change_appsdk_version("2.5.1-preview1")
        with patch("winappcli.generate.run_tool", side_effect=self.fake_codegen) as tool:
            output = generate(self.config(), Path("codegen.exe"), self.codegen_version)
        self.assertNotIn("--winappsdk-version", tool.call_args.args[0])
        self.assertNotIn("--winappsdk-bootstrap-path", tool.call_args.args[0])
        self.assertFalse((output / "src" / "myapp_winrt" / "_winappsdk.json").exists())

    def test_build_outputs_do_not_make_installed_src_bindings_stale(self):
        with patch("winappcli.generate.run_tool", side_effect=self.fake_codegen) as tool:
            output = generate(self.config(), Path("codegen.exe"), self.codegen_version)
            for relative in (Path(".b") / "build-id" / "lib" / "myapp_winrt", Path("src") / "myapp_winrt.egg-info"):
                directory = output / relative
                directory.mkdir(parents=True)
                (directory / "metadata").write_text("build output", encoding="utf-8")
            generate(self.config(), Path("codegen.exe"), self.codegen_version)
        self.assertEqual(tool.call_count, 1)

    def test_duplicate_appsdk_versions_are_not_guessed(self):
        self.add_appsdk_inventory()
        self.inventory["packages"].append({"name": "Microsoft.WindowsAppSDK", "version": "2.5.1", "winmds": []})
        self.save_inventory()
        with (
            patch("winappcli.generate.run_tool") as tool,
            self.assertRaisesRegex(WinappError, "multiple Microsoft.WindowsAppSDK"),
        ):
            generate(self.config(), Path("codegen.exe"), self.codegen_version)
        tool.assert_not_called()
        self.assertFalse(self.config().output.exists())

    def test_default_output_and_extra_class_passes_are_combined_before_publication(self):
        self.add_appsdk_inventory()
        self.write_config(selection=(
            '[{namespace = "Windows.Foundation", classes = ["Uri"]}, '
            '{namespace = "Windows.Storage", classes = ["ApplicationData"]}]'
        ))
        with patch("winappcli.generate.run_tool", side_effect=self.fake_codegen) as tool:
            output = generate(self.config(), Path("codegen.exe"), self.codegen_version)
        self.assertEqual(tool.call_count, 3)
        self.assertTrue((output / "src" / "myapp_winrt" / "AppNotification.py").exists())
        self.assertTrue((output / "src" / "myapp_winrt" / "Uri.py").exists())
        self.assertTrue((output / "src" / "myapp_winrt" / "ApplicationData.py").exists())
        self.assertEqual(tool.call_args_list[-1].args[0][-4:],
                         ["--namespace", "Windows.Storage", "--class-name", "ApplicationData"])

    def test_file_specific_selection_keeps_other_files_as_references(self):
        custom = self.project / "custom.winmd"
        custom.write_bytes(b"custom")
        reference = self.project / "reference.winmd"
        reference.write_bytes(b"reference")
        self.write_config(
            selection='[{winmd-path = "custom.winmd", namespace = "Vendor.Custom", classes = ["Thing"]}]',
            extra='additional-refs = ["reference.winmd"]\n',
        )

        def verify(arguments, project, **kwargs):
            roots = Path(arguments[arguments.index("--winmd-list") + 1]).read_text().splitlines()
            refs = Path(arguments[arguments.index("--ref-list") + 1]).read_text().splitlines()
            self.assertEqual(roots, [str(custom)])
            self.assertIn(str(reference), refs)
            self.assertIn(str(self.winmd), refs)
            self.assertNotIn(str(custom), refs)
            return self.fake_codegen(arguments, project, **kwargs)

        with patch("winappcli.generate.run_tool", side_effect=verify):
            generate(self.config(), Path("codegen.exe"), self.codegen_version)

    def test_project_codegen_version_update_regenerates_matching_runtime(self):
        source = self.project / "pyproject.toml"
        with patch("winappcli.generate.run_tool", side_effect=self.fake_codegen) as tool:
            output = generate(self.config(), Path("codegen.exe"), self.codegen_version)
            self.codegen_version = Version("0.1.0rc23")
            set_codegen_version(self.project, self.codegen_version)
            generate(self.config(), Path("codegen.exe"), self.codegen_version)
            self.assertEqual(tool.call_count, 2)
            generate(self.config(), Path("codegen.exe"), self.codegen_version)
            self.assertEqual(tool.call_count, 2)
        marker = json.loads((output / MARKER).read_text())
        self.assertEqual(marker["codegen_version"], "0.1.0rc23")
        self.assertIn("dynwinrt==0.1.0-preview.23", (output / "pyproject.toml").read_text())
        self.assertIn('codegen-version = "0.1.0rc23"', source.read_text())

    def test_mismatched_generator_does_not_overwrite_previous_output(self):
        with patch("winappcli.generate.run_tool", side_effect=self.fake_codegen):
            output = generate(self.config(), Path("codegen.exe"), self.codegen_version)
        before = (output / "pyproject.toml").read_bytes()
        set_codegen_version(self.project, Version("0.1.0rc23"))
        with (
            patch("winappcli.generate.run_tool") as tool,
            self.assertRaisesRegex(WinappError, "Codegen does not match"),
        ):
            generate(self.config(), Path("codegen.exe"), self.codegen_version)
        tool.assert_not_called()
        self.assertEqual((output / "pyproject.toml").read_bytes(), before)

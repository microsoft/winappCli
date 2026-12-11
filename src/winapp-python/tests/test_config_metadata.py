# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.

import hashlib
from pathlib import Path
import stat
import tomllib
from types import SimpleNamespace
import unittest
from packaging.version import Version
from unittest.mock import patch

from winappcli.config import DEFAULT_PACKAGE, add_config, load_config, set_codegen_version, try_load_config
from winappcli.errors import WinappError
from winappcli.metadata import load_inventory, packages_hash, read_inventory, select_metadata
from winappcli.paths import local_path

from helpers import ProjectTest


class ConfigTests(ProjectTest):
    def test_loads_deduplicates_and_allows_empty_or_unpinned_configuration(self):
        config = self.config()
        self.assertEqual(config.package, "myapp_winrt")
        self.assertEqual(config.additional_winmds[0].namespace, "Windows.Foundation")
        self.assertEqual(config.additional_winmds[0].classes, ("Uri",))
        self.assertEqual(config.codegen_version, self.codegen_version)
        self.assertEqual(config.output, self.project / ".winapp" / "python" / "myapp_winrt")

        self.write_config(selection=(
            '[{namespace = "Windows.Foundation", classes = ["Uri", "Uri"]}, '
            '{namespace = "Windows.Foundation", classes = ["Uri"]}]'
        ))
        self.assertEqual(len(self.config().additional_winmds), 1)
        self.assertEqual(self.config().additional_winmds[0].classes, ("Uri",))

        self.write_config(selection="[]")
        self.assertEqual(self.config().additional_winmds, ())

        source = self.project / "pyproject.toml"
        source.write_text(source.read_text().replace(f'codegen-version = "{self.codegen_version}"\n', ""), encoding="utf-8")
        self.assertIsNone(self.config().codegen_version)

    def test_unconfigured_missing_and_invalid_toml_handling(self):
        source = self.project / "pyproject.toml"
        source.write_text('[project]\nname = "sample"\n', encoding="utf-8")
        self.assertIsNone(try_load_config(self.project))
        with self.assertRaisesRegex(WinappError, "Missing"):
            load_config(self.project)
        for content, pattern in (("[project\n", "Invalid"), ("[tool]\nwinapp = 1\n", "tool.winapp")):
            with self.subTest(content=content):
                source.write_text(content, encoding="utf-8")
                with self.assertRaisesRegex(WinappError, pattern):
                    try_load_config(self.project)
                with self.assertRaisesRegex(WinappError, pattern):
                    load_config(self.project)
        source.unlink()
        with self.assertRaisesRegex(WinappError, "Missing"):
            load_config(self.project)

    def test_init_adds_and_resets_configuration_preserving_format_and_other_settings(self):
        source = self.project / "pyproject.toml"
        before = b'[project]\r\nname = "Example-App"\r\n# keep this comment\r\n'
        source.write_bytes(before)
        config = add_config(self.project, DEFAULT_PACKAGE)
        self.assertEqual(config.package, "winapp_bindings")
        self.assertEqual(config.additional_winmds, ())
        self.assertEqual(config.additional_refs, ())
        self.assertTrue(source.read_bytes().startswith(before))
        self.assertIn(b"\r\n[tool.winapp.python-bindings]\r\n", source.read_bytes())
        with self.assertRaisesRegex(WinappError, "already exists"):
            add_config(self.project, "other_winrt")

        source.unlink()
        add_config(self.project, DEFAULT_PACKAGE)
        self.assertEqual(set(tomllib.loads(source.read_text())), {"tool"})

        self.write_config()
        source.write_text(source.read_text() + '\n[tool.other]\nkeep = "yes"\n', encoding="utf-8")
        reset = add_config(self.project, "myapp_winrt", reset=True)
        self.assertEqual(reset.additional_winmds, ())
        self.assertIn('keep = "yes"', source.read_text())
        self.assertEqual(reset.codegen_version, self.codegen_version)

    def test_package_name_and_setting_validation(self):
        for name in ("../outside", "while", "dynwinrt", "winappcli", "sys", "json", "MyApp", "_private", "a-b"):
            with self.subTest(name=name):
                self.write_config(package=name)
                with self.assertRaises(WinappError):
                    self.config()
        for setting in ('type = []', 'types = ["Windows.Foundation.Uri"]', 'scope = "default"', 'scope = "types"'):
            with self.subTest(setting=setting):
                self.write_config(extra=setting)
                with self.assertRaisesRegex(WinappError, "Unknown"):
                    self.config()

    def test_additional_metadata_paths_must_exist_inside_project(self):
        (self.project / "custom.winmd").write_bytes(b"custom metadata")
        self.write_config(selection='[{winmd-path = "custom.winmd"}]')
        self.assertEqual(self.config().additional_winmds[0].path, self.project / "custom.winmd")

        (self.root / "custom.winmd").write_bytes(b"custom metadata")
        self.write_config(selection='[{winmd-path = "..\\\\custom.winmd"}]')
        with self.assertRaises(WinappError):
            self.config()

        for selection, extra in (
            ('[{winmd-path = "missing.winmd"}]', ""),
            ("[]", 'additional-refs = ["missing.winmd"]\n'),
        ):
            with self.subTest(selection=selection, extra=extra):
                self.write_config(selection=selection, extra=extra)
                with self.assertRaisesRegex(WinappError, "missing"):
                    self.config()

    def test_rejects_incomplete_or_invalid_additional_selectors(self):
        for entry in (
            "{}",
            '{namespace = "Windows.Storage"}',
            '{classes = ["ApplicationData"]}',
            '{namespace = "Windows.Win32.Foundation", classes = ["Apis"]}',
            '{namespace = "Windows.Storage", classes = ["Windows.Storage.ApplicationData"]}',
            '{namespace = "Windows.Storage", classes = ["*"]}',
            '{namespace = "Windows.Storage", classes = [" ApplicationData"]}',
            '{namespace = "Windows.Storage", classes = [false]}',
            '{namespace = " Windows.Storage", classes = ["ApplicationData"]}',
            '{unexpected = "value"}',
        ):
            with self.subTest(entry=entry):
                self.write_config(selection=f"[{entry}]")
                with self.assertRaises(WinappError):
                    self.config()

    def test_codegen_version_is_exact_public_project_configuration(self):
        selected = Version("0.1.0rc23")
        source = self.project / "pyproject.toml"
        before = self.config()
        config = set_codegen_version(self.project, selected)
        self.assertEqual(config.codegen_version, selected)
        self.assertEqual(config.additional_winmds, before.additional_winmds)
        self.assertNotIn("dynwinrt", source.read_text())

        for value, pattern in (
            ('"latest"', "exact Python package version"),
            ('">=0.1.0"', "exact Python package version"),
            ('"0.1.*"', "exact Python package version"),
            ('23', "exact Python package version"),
            ('""', "exact Python package version"),
            ('" 0.1.0rc23"', "exact Python package version"),
            ('"0.1.0+a.zip"', "public Python package version"),
        ):
            with self.subTest(value=value):
                self.write_config()
                text = source.read_text().replace(
                    f'codegen-version = "{self.codegen_version}"', f"codegen-version = {value}",
                )
                source.write_text(text, encoding="utf-8")
                with self.assertRaisesRegex(WinappError, pattern):
                    self.config()


class InventoryTests(ProjectTest):
    def test_reads_schema_three_inventory(self):
        self.assertEqual(read_inventory(self.project), (self.winmd,))

    def test_hash_is_native_compatible(self):
        source = self.project / "winapp.yaml"
        source.write_text(
            "packages:\n  - name: 'B.Package'\n    version: '2.0.0'\n"
            '  - name: A.Package\n    version: "1.0.0" # a comment\n', encoding="utf-8",
        )
        expected = hashlib.sha256(b"a.package|1.0.0\nb.package|2.0.0").hexdigest()
        self.assertEqual(packages_hash(self.project), expected)

    def test_hash_accepts_unquoted_short_nuget_versions_and_section_case(self):
        (self.project / "winapp.yaml").write_text(
            "Packages:\n  - Name: Microsoft.WindowsAppSDK\n    Version: 2.0\n"
            "    includePrerelease: false\n", encoding="utf-8"
        )
        self.assertEqual(
            packages_hash(self.project),
            hashlib.sha256(b"microsoft.windowsappsdk|2.0").hexdigest(),
        )

    def test_duplicate_pins_fail_before_using_a_previous_inventory(self):
        (self.project / "winapp.yaml").write_text(
            "packages:\n  - name: Microsoft.Windows.SDK.Contracts\n    version: 10.0.26100.1742\n"
            "  - name: microsoft.windows.sdk.contracts\n    version: 10.0.26100.1742\n",
            encoding="utf-8",
        )
        with self.assertRaisesRegex(WinappError, "Duplicate package"):
            read_inventory(self.project)

    def test_empty_and_invalid_package_pins_fail(self):
        source = self.project / "winapp.yaml"
        for content in ("packages: []", "packages: [", "packages:\n  - name: MissingVersion",
                        "packages:\n  - name: Test\n    version: []"):
            with self.subTest(content=content):
                source.write_text(content, encoding="utf-8")
                with self.assertRaises(WinappError):
                    packages_hash(self.project)

    def test_invalid_stale_or_missing_inventory_requires_restore(self):
        yaml_file = self.project / "winapp.yaml"
        original_yaml = yaml_file.read_text(encoding="utf-8")
        yaml_file.write_text(original_yaml.replace("1742", "2454"), encoding="utf-8")
        with self.assertRaisesRegex(WinappError, "restore"):
            read_inventory(self.project)
        yaml_file.write_text(original_yaml, encoding="utf-8")

        self.inventory.pop("yaml_packages_hash")
        self.save_inventory()
        with self.assertRaisesRegex(WinappError, "hash"):
            read_inventory(self.project)

        self.inventory["yaml_packages_hash"] = packages_hash(self.project)
        self.inventory["schema"] = 2
        self.save_inventory()
        with self.assertRaisesRegex(WinappError, "schema"):
            read_inventory(self.project)

        self.inventory["schema"] = 3
        self.save_inventory()
        self.winmd.unlink()
        with self.assertRaisesRegex(WinappError, "missing"):
            read_inventory(self.project)

        lock = self.project / ".winapp" / "winmds.lock.json"
        lock.write_text("{invalid", encoding="utf-8")
        with self.assertRaisesRegex(WinappError, "Invalid"):
            read_inventory(self.project)
        lock.unlink()
        with self.assertRaisesRegex(WinappError, "restore"):
            read_inventory(self.project)

    def test_inventory_cache_and_windows_sdk_boundaries(self):
        outside = self.project / "outside.winmd"
        outside.write_bytes(b"metadata")
        self.inventory["packages"][0]["winmds"] = [str(outside)]
        self.save_inventory()
        with self.assertRaisesRegex(WinappError, "inside"):
            read_inventory(self.project)

        self.inventory["packages"][0]["winmds"] = [str(self.winmd)]
        self.inventory["nuget_cache_dir"] = self.cache.anchor
        self.save_inventory()
        with self.assertRaisesRegex(WinappError, "invalid NuGet cache"):
            read_inventory(self.project)

        self.inventory["nuget_cache_dir"] = str(self.cache)
        self.inventory["packages"][0]["name"] = "Custom.Component"
        self.save_inventory()
        with self.assertRaisesRegex(WinappError, "Explicit Windows metadata"):
            read_inventory(self.project)

    def test_default_selection_matches_js_packages_and_keeps_windows_sdk_as_refs(self):
        self.add_appsdk_inventory()
        self.write_config(selection="[]")
        roots, refs = select_metadata(self.config(), load_inventory(self.project))
        self.assertEqual([path.name for path in roots],
                         ["Microsoft.Windows.AppNotifications.winmd", "Microsoft.Windows.Widgets.winmd"])
        self.assertIn(self.winmd, refs)
        self.assertIn(self.cache / "Microsoft.UI.Xaml.winmd", refs)
        self.assertIn(self.cache / "Microsoft.UI.Windowing.winmd", refs)
        self.assertNotIn(self.cache / "Microsoft.Windows.Widgets.winmd", refs)
        self.assertNotIn(self.cache / "Microsoft.Web.WebView2.winmd", [*roots, *refs])

    def test_default_selection_without_emit_inputs_is_actionable(self):
        self.write_config(selection="[]")
        with self.assertRaisesRegex(WinappError, "No metadata matched"):
            select_metadata(self.config(), load_inventory(self.project))

    def test_extra_winmd_and_classes_do_not_replace_default_metadata(self):
        self.add_appsdk_inventory()
        custom = self.project / "custom.winmd"
        custom.write_bytes(b"custom metadata")
        self.write_config(selection=(
            '[{winmd-path = "custom.winmd"}, '
            '{namespace = "Windows.Foundation", classes = ["Uri"]}, '
            '{namespace = "Microsoft.UI.Xaml", classes = ["Window"]}]'
        ))
        roots, refs = select_metadata(self.config(), load_inventory(self.project))
        self.assertEqual(set(roots), {
            custom,
            self.cache / "Microsoft.Windows.AppNotifications.winmd",
            self.cache / "Microsoft.Windows.Widgets.winmd",
        })
        self.assertIn(self.winmd, refs)
        self.assertIn(self.cache / "Microsoft.UI.Xaml.winmd", refs)
        self.assertNotIn(custom, refs)

    def test_additional_selectors_and_reference_only_metadata_are_distinct(self):
        custom = self.project / "custom.winmd"
        custom.write_bytes(b"custom")
        refs = self.project / "dependency.winmd"
        refs.write_bytes(b"dependency")
        self.write_config(selection=(
            '[{namespace = "Windows.Storage", classes = ["ApplicationData"]}, '
            '{winmd-path = "custom.winmd", namespace = "Vendor.Custom", classes = ["Thing"]}]'
        ), extra='additional-refs = ["dependency.winmd"]\n')
        config = self.config()
        self.assertEqual(config.additional_winmds[0].classes, ("ApplicationData",))
        roots, references = select_metadata(config, load_inventory(self.project))
        self.assertEqual(roots, ())
        self.assertIn(custom, references)
        self.assertIn(refs, references)

    def test_malformed_inventory_entry_is_rejected(self):
        for value in (None, "not a list", [False], ["relative.winmd"]):
            with self.subTest(value=value):
                self.inventory["packages"][0]["winmds"] = value
                self.save_inventory()
                with self.assertRaises(WinappError):
                    read_inventory(self.project)

    def test_metadata_symlinks_are_rejected(self):
        link = self.cache / "linked.winmd"
        try:
            link.symlink_to(self.winmd)
        except OSError as error:
            self.skipTest(f"Symlink creation unavailable: {error}")
        self.inventory["packages"][0]["winmds"] = [str(link)]
        self.save_inventory()
        with self.assertRaisesRegex(WinappError, "Symlinks"):
            read_inventory(self.project)


class PathTests(ProjectTest):
    def test_rejects_network_and_escaping_paths(self):
        with self.assertRaisesRegex(WinappError, "network"):
            local_path(Path(r"\\server\share\metadata.winmd"))
        with self.assertRaisesRegex(WinappError, "inside"):
            local_path(self.project / ".." / "outside", boundary=self.project)

    def test_linked_parent_is_rejected_before_probing_a_descendant(self):
        parent = self.project / "references"
        leaf = parent / "metadata.winmd"
        original_lstat = Path.lstat
        checked = []

        def lstat(candidate):
            checked.append(candidate)
            if candidate == leaf:
                self.fail("A descendant was probed before rejecting its linked parent.")
            if candidate == parent:
                return SimpleNamespace(st_mode=stat.S_IFDIR, st_file_attributes=stat.FILE_ATTRIBUTE_REPARSE_POINT)
            return original_lstat(candidate)

        with patch.object(Path, "lstat", lstat):
            with self.assertRaisesRegex(WinappError, "Symlinks"):
                local_path(leaf, boundary=self.project)
        self.assertIn(parent, checked)
        self.assertNotIn(leaf, checked)

    def test_allows_cloud_reparse_tag_and_ancestor_junction_outside_boundary(self):
        leaf = self.project / "references" / "metadata.winmd"
        original_lstat = Path.lstat
        cloud_tag = 0x9000001A  # IO_REPARSE_TAG_CLOUD

        def cloud_lstat(candidate):
            if candidate == leaf.parent:
                return SimpleNamespace(
                    st_mode=stat.S_IFDIR,
                    st_file_attributes=stat.FILE_ATTRIBUTE_REPARSE_POINT,
                    st_reparse_tag=cloud_tag,
                )
            return original_lstat(candidate)

        with patch.object(Path, "lstat", cloud_lstat):
            self.assertEqual(local_path(leaf, boundary=self.project), leaf)

        checked = []

        def track_lstat(candidate):
            checked.append(candidate)
            return original_lstat(candidate)

        with patch.object(Path, "lstat", track_lstat):
            self.assertEqual(local_path(leaf, boundary=self.project), leaf)
        self.assertNotIn(self.project.parent, checked)

    def test_rejects_project_junction_or_symlink(self):
        link = self.root / "project-link"
        try:
            link.symlink_to(self.project, target_is_directory=True)
        except OSError as error:
            self.skipTest(f"Symlink creation unavailable: {error}")
        with self.assertRaisesRegex(WinappError, "Symlinks"):
            load_config(link)


if __name__ == "__main__":
    unittest.main()

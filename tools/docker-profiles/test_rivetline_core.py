"""Contract checks for the stock Core producer's Rivetline boundary."""

from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest import mock

import plan_core_pair
import rivetline_core as adapter


class StockReplayTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.platform = "linux/amd64"
        self.pin = {"source_sha": "d" * 40, "server_foundation": "server@sha256:" + "1" * 64,
                    "studio_foundation": "studio@sha256:" + "2" * 64}
        self.bases, self.images, self.locks = {}, {}, {}
        source = {"repository": "https://github.com/elsa-workflows/elsa-foundation", "revision": self.pin["source_sha"]}
        recipe = {"source": source, "targets": []}
        lock = {"targets": []}
        self.receipt = {"source": source, "builderVersion": "1.0.0+build", "targets": []}
        for role, key in adapter.PRODUCTS.items():
            package = {"id": role, "version": "1.0.0", "sha512": "package-" + role}
            self.locks[role] = {"packages": [{"id": role, "version": "1.0.0", "hash": "sha512:package-" + role}]}
            self.images[role] = {"manifest": "manifest-" + role, "config": "config-" + role, "archiveSha256": role}
            self.bases[role] = {self.platform: {"manifest": "base-" + role}}
            target = {"name": role, "platform": self.platform, "baseImage": self.pin[key]}
            recipe["targets"].append(target)
            lock["targets"].append({**target, "packages": [package]})
            self.receipt["targets"].append({**target, "packages": [package], "basePlatformDigest": "base-" + role,
                                            "imageManifestDigest": "manifest-" + role, "configDigest": "config-" + role,
                                            "archiveSha256": "sha256:" + role})
        self.receipt["recipeSha256"] = lock["recipeSha256"] = self.write("distribution.recipe.json", recipe)
        self.receipt["lockSha256"] = self.write("distribution.lock.json", lock)

    def write(self, name, data):
        file = self.root / name
        plan_core_pair.write_json(file, data)
        return "sha256:" + plan_core_pair.file_digest(file)

    def verify(self):
        self.write("build-receipt.json", self.receipt)
        adapter.check_receipt(self.root, self.images, self.locks, self.platform, self.pin, self.bases)

    def test_receipt_must_name_both_actual_images_and_native_inputs(self):
        self.verify()
        for key in ("basePlatformDigest", "imageManifestDigest", "configDigest", "archiveSha256",
                    "platform", "baseImage", "name"):
            with self.subTest(key=key):
                target = self.receipt["targets"][1]
                before = target[key]
                target[key] = "changed"
                with self.assertRaises(ValueError):
                    self.verify()
                target[key] = before
        self.receipt["targets"].pop()
        with self.assertRaises(ValueError):
            self.verify()

    def test_reject_changed_bytes_or_different_tool(self):
        for key in ("recipeSha256", "lockSha256", "builderVersion"):
            with self.subTest(key=key):
                before = self.receipt[key]
                self.receipt[key] = "changed"
                with self.assertRaises(ValueError):
                    self.verify()
                self.receipt[key] = before
        self.receipt["targets"][0]["packages"][0]["sha512"] = "different"
        with self.assertRaises(ValueError):
            self.verify()

    def test_refuse_a_different_host_stage_instead_of_guessing(self):
        for product in adapter.PRODUCTS:
            with self.assertRaises(ValueError):
                adapter.final_stage("FROM unrecognized", product)

    def run_assembly(self, fail_replay=False):
        write = plan_core_pair.write_json
        # The two invocations deliberately produce different bytes even for identical inputs.
        def invoke(command, cwd, check):
            self.assertTrue(check)
            self.assertEqual(cwd, adapter.TOOLS)
            output = Path(command[command.index("--output") + 1])
            lock = Path(command[command.index("--lock") + 1])
            locked = "--locked" in command
            self.assertEqual(locked, lock.exists())
            output.mkdir()
            if locked and fail_replay:
                raise subprocess.CalledProcessError(1, command)
            if not locked:
                write(lock, {})
            for role in adapter.PRODUCTS:
                (output / f"{role}.oci.tar").write_bytes(b"replay" if locked else b"first")
            write(output / "build-receipt.json", {"locked": locked})

        recipe = self.root / "recipe/distribution.recipe.json"
        recipe.parent.mkdir()
        write(recipe, {})
        write(self.root / "manifest.json", self.pin)
        for path in ("server-locks", "studio/profile"):
            (self.root / path).mkdir(parents=True)
            write(self.root / path / "nuplane.lock.json", {})
        with mock.patch.object(adapter, "project", return_value=recipe), \
                mock.patch.object(adapter.subprocess, "run", side_effect=invoke), \
                mock.patch.object(adapter, "refs", return_value=set()), \
                mock.patch.object(adapter.core_pair.oci_layout, "describe"), \
                mock.patch.object(adapter.core_pair, "foundation_children"), \
                mock.patch.object(adapter, "check_receipt"), \
                mock.patch.object(adapter, "capture_provenance"), \
                mock.patch.object(adapter, "check_provenance"):
            adapter.assemble(self.root, self.root, self.platform, plan_core_pair.file_digest(self.root / "manifest.json"))

    def test_only_locked_replay_reaches_intake(self):
        self.run_assembly()
        for role in adapter.PRODUCTS:
            self.assertEqual((self.root / f"{role}.oci.tar").read_bytes(), b"replay")
        self.assertTrue(adapter.read(self.root / "rivetline-evidence/build-receipt.json")["locked"])

    def test_failed_replay_never_falls_back_to_first_images(self):
        with self.assertRaises(subprocess.CalledProcessError):
            self.run_assembly(fail_replay=True)
        for role in adapter.PRODUCTS:
            self.assertFalse((self.root / f"{role}.oci.tar").exists())
        self.assertFalse((self.root / "rivetline-evidence").exists())

    def test_provenance_must_come_from_both_replay_builds(self):
        with mock.patch.object(adapter, "refs", return_value={"first"}), mock.patch.object(adapter, "history") as history:
            adapter.capture_provenance(self.root, {"first"}, self.images)
            history.assert_not_called()
        with self.assertRaisesRegex(ValueError, "Missing native replay"):
            adapter.check_provenance(self.root, self.images, self.pin)

    def test_version_is_scoped(self):
        manifest = adapter.read(adapter.TOOLS / ".config/dotnet-tools.json")
        self.assertTrue(manifest["isRoot"])
        self.assertEqual(manifest["tools"], {"valenceworks.rivetline.cli": {"version": "1.0.0", "commands": ["rivetline"]}})

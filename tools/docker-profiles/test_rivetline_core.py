"""Contract checks for the stock Core producer's Rivetline boundary."""

from pathlib import Path
import tempfile
import unittest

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

    def test_version_is_scoped(self):
        manifest = adapter.read(adapter.TOOLS / ".config/dotnet-tools.json")
        self.assertTrue(manifest["isRoot"])
        self.assertEqual(manifest["tools"], {"valenceworks.rivetline.cli": {"version": "1.0.0", "commands": ["rivetline"]}})

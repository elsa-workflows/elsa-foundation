"""Inventory and pair tests with synthetic native builds of the Core Server and Studio images."""

import json
from pathlib import Path
import tempfile
import unittest

import core_pair
import oci_layout
import plan_core_pair
from test_oci_layout import image_archive

PIN = {
    "source_sha": "b" * 40,
    "package_run_id": "321.1",
    "studio_version": "4.0.0-core.9",
    "server_foundation": "elsaworkflows/elsa-foundation-host@sha256:" + "1" * 64,
    "studio_foundation": "elsaworkflows/elsa-studio-foundation@sha256:" + "2" * 64,
    "server_builder_sdk": "mcr.microsoft.com/dotnet/sdk@sha256:" + "3" * 64,
    "server_versions_run_id": "654",
    "files": {},
}
SERVER_LOCK = {"packages": [{"id": "Elsa.Root", "version": "4.0.0-test.1"}, {"id": "Dep", "version": "1.0.0"}]}
STUDIO_LOCK = {"packages": [{"id": "Elsa.Studio.Workflows", "version": "4.0.0-core.9"}]}


def write(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    plan_core_pair.write_json(path, value)
    return path


class CorePairTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.directory = Path(temp.name)
        self.run = self.directory / "package-run"
        self.manifest_sha256 = plan_core_pair.file_digest(write(self.run / "manifest.json", PIN))
        write(self.run / "online-locks/packages.lock.json", {"version": 1})
        write(self.run / "online-locks/nuplane.lock.json", SERVER_LOCK)

    def assertFails(self, message, call, *args, **kwargs):
        with self.assertRaises(ValueError) as raised:
            call(*args, **kwargs)
        self.assertIn(message, str(raised.exception))

    def plan(self, platform, labels=None, image_platform=None, studio_lock=STUDIO_LOCK):
        """What plan_core_pair.py and `docker buildx bake` leave in a native plan directory."""
        plan = self.directory / f"plan-{platform.split('/')[1]}"
        write(plan / "provenance.json", {"platform": platform, "package_manifest_sha256": self.manifest_sha256})
        write(plan / "bake-metadata.json", {"server": {"buildx.build.provenance": {}}})
        write(plan / "server-locks/packages.lock.json", {"version": 1})
        write(plan / "server-locks/nuplane.lock.json", SERVER_LOCK)
        write(plan / "studio/profile/nuplane.lock.json", studio_lock)
        for product in core_pair.PRODUCTS:
            expected = core_pair.expected_labels(PIN, self.manifest_sha256, product)
            image_archive(plan / f"{product}.oci.tar", image_platform or platform,
                          payload=f"{product} {platform}".encode(), labels={**expected, **(labels or {})})
        return plan

    def builds(self, **changes):
        builds = []
        for platform in oci_layout.PLATFORMS:
            output = self.directory / f"build-{platform.split('/')[1]}"
            core_pair.inventory(self.plan(platform, **changes.get(platform, {})), self.run, platform, output)
            builds.append(output)
        return builds

    def test_inventory_records_each_native_image(self):
        output = self.directory / "build"
        images = core_pair.inventory(self.plan("linux/arm64"), self.run, "linux/arm64", output)
        inventory = json.loads((output / "inventory.json").read_bytes())
        self.assertEqual(inventory["platform"], "linux/arm64")
        self.assertEqual(inventory["package_manifest_sha256"], self.manifest_sha256)
        self.assertEqual(inventory["images"], images)
        self.assertEqual(images["server"]["labels"]["org.opencontainers.image.base.name"], PIN["server_foundation"])
        self.assertEqual(sorted(path.relative_to(output).as_posix() for path in output.rglob("*") if path.is_file()), [
            "bake-metadata.json", "inventory.json", "provenance.json", "server-locks/nuplane.lock.json",
            "server-locks/packages.lock.json", "server.oci.tar", "studio-nuplane.lock.json", "studio.oci.tar"])

    def test_inventory_refuses_foreign_or_mislabelled_images(self):
        cases = [
            ({"image_platform": "linux/amd64"}, "server image is linux/amd64, expected linux/arm64"),
            ({"labels": {"org.opencontainers.image.revision": "c" * 40}}, "label org.opencontainers.image.revision"),
            ({"labels": {"io.elsaworkflows.package-run": "999.1"}}, "label io.elsaworkflows.package-run"),
            ({"labels": {"org.opencontainers.image.base.name": "elsaworkflows/elsa-foundation-host:latest"}},
             "label org.opencontainers.image.base.name"),
        ]
        for change, message in cases:
            with self.subTest(message=message):
                output = self.directory / f"build-{len(message)}"
                self.assertFails(message, core_pair.inventory, self.plan("linux/arm64", **change), self.run,
                                 "linux/arm64", output)
                self.assertFalse(output.exists())
        self.assertFails("another platform or package run", core_pair.inventory, self.plan("linux/arm64"), self.run,
                         "linux/amd64", self.directory / "build-wrong")

    def test_pair_joins_children_and_records_the_pair(self):
        builds = self.builds()
        output = self.directory / "pair"
        receipt = core_pair.pair(self.run, builds, output, self.manifest_sha256)
        self.assertEqual(json.loads((output / "core-pair.json").read_bytes()), receipt)
        self.assertEqual((receipt["source_sha"], receipt["package_run_id"], receipt["studio_version"],
                          receipt["server_versions_run_id"], receipt["package_manifest_sha256"]),
                         (PIN["source_sha"], PIN["package_run_id"], PIN["studio_version"], "654",
                          self.manifest_sha256))
        self.assertEqual(receipt["inventories"], {"server": ["Elsa.Root 4.0.0-test.1", "Dep 1.0.0"],
                                                  "studio": ["Elsa.Studio.Workflows 4.0.0-core.9"]})
        for product in core_pair.PRODUCTS:
            with self.subTest(product=product):
                record = receipt["products"][product]
                self.assertEqual(record["foundation"], PIN[core_pair.PRODUCTS[product]])
                self.assertEqual(record["archiveSha256"], oci_layout.sha256_file(output / record["archive"]))
                layout = oci_layout.unpack(output / record["archive"], self.directory / f"unpacked-{product}")
                children = oci_layout.verify(layout, record["index"])
                for build in builds:
                    inventory = json.loads((build / "inventory.json").read_bytes())
                    image = inventory["images"][product]
                    self.assertEqual(record["children"][inventory["platform"]],
                                     {"manifest": image["manifest"], "config": image["config"]})
                    self.assertEqual(children[inventory["platform"]]["manifest"], image["manifest"])
                top = json.loads((layout / "index.json").read_bytes())["manifests"][0]
                self.assertEqual(top["annotations"]["org.opencontainers.image.ref.name"],
                                 f"core-{product}-{PIN['studio_version']}")
        self.assertFalse((output / "core-server").exists())
        self.assertEqual(sorted(path.name for path in output.iterdir()), [
            "core-pair.json", "core-server.oci.tar", "core-studio.oci.tar", "server-nuplane.lock.json",
            "server-packages.lock.json", "studio-nuplane.lock.json"])

    def test_pair_requires_identical_resolutions(self):
        builds = self.builds()
        write(self.run / "online-locks/nuplane.lock.json", {"packages": []})
        self.assertFails("Server nuplane.lock.json differs", core_pair.pair, self.run, builds, self.directory / "a")
        self.assertFalse((self.directory / "a").exists())
        write(self.run / "online-locks/nuplane.lock.json", SERVER_LOCK)
        write(builds[1] / "studio-nuplane.lock.json", {"packages": []})
        self.assertFails("Studio nuplane.lock.json differs", core_pair.pair, self.run, builds, self.directory / "b")

    def test_pair_requires_one_build_per_platform_from_this_run(self):
        builds = self.builds()
        self.assertFails("one build per platform", core_pair.pair, self.run, [builds[0], builds[0]],
                         self.directory / "a")
        self.assertFails("does not match the pinned SHA-256", core_pair.pair, self.run, builds, self.directory / "b",
                         "0" * 64)
        inventory = json.loads((builds[1] / "inventory.json").read_bytes())
        write(builds[1] / "inventory.json", {**inventory, "package_run_id": "999.1"})
        self.assertFails("linux/arm64 build belongs to another package run", core_pair.pair, self.run, builds,
                         self.directory / "c")

    def test_pair_refuses_an_archive_swapped_after_inventory(self):
        builds = self.builds()
        image_archive(builds[0] / "studio.oci.tar", "linux/amd64", payload=b"another image",
                      labels=core_pair.expected_labels(PIN, self.manifest_sha256, "studio"))
        self.assertFails("is not the inventoried image", core_pair.pair, self.run, builds, self.directory / "a")
        self.assertFalse((self.directory / "a").exists())
        self.assertEqual([path.name for path in self.directory.glob(".core-pair-*")], [])


if __name__ == "__main__":
    unittest.main()

import argparse
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest import mock
import xml.etree.ElementTree as ET

import oci_layout
import release_images
from test_oci_layout import image_archive

PROVENANCE, SBOM = "https://slsa.dev/provenance/v1", "https://spdx.dev/Document"


class ReleaseImagesTests(unittest.TestCase):
    def setUp(self):
        temporary = TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.directory = Path(temporary.name)

    def platform(self, architecture, version="4.0.0", locks="same", predicates=(PROVENANCE, SBOM), base=b"base",
                 preview_fix=False):
        output = self.directory / architecture
        output.mkdir(exist_ok=True)
        for name, below in release_images.IMAGES.items():
            image_archive(output / f"{name}.oci.tar", f"linux/{architecture}", payload=name.encode() if below else b"base",
                          base_payloads=(base,) if below else (), predicates=predicates)
        (output / release_images.RECORD).write_text(json.dumps({"version": version, "locks": locks, "preview_fix": preview_fix}))
        return output

    def join(self, *platforms):
        output = self.directory / "release-images"
        release_images.join(argparse.Namespace(platforms=platforms, output=output))
        return json.loads((output / "images.json").read_text())

    def test_join_lists_every_image_after_its_base(self):
        rows = self.join(self.platform("amd64"), self.platform("arm64"))
        self.assertEqual([row["repository"] for row in rows], [
            "elsaworkflows/elsa-foundation-host", "elsaworkflows/elsa-studio-foundation",
            "elsaworkflows/elsa-essentials-host", "elsaworkflows/elsa-studio"])
        self.assertEqual({tuple(row["tags"]) for row in rows}, {("4.0.0", "latest")})
        for row in rows:
            layout = oci_layout.unpack(self.directory / "release-images" / row["archive"], self.directory / row["archive"][:-8])
            top, = json.loads((layout / "index.json").read_bytes())["manifests"]
            self.assertEqual(top["digest"], row["digest"])

    def test_a_prerelease_is_not_latest(self):
        rows = self.join(self.platform("amd64", "4.1.0-rc.1"), self.platform("arm64", "4.1.0-rc.1"))
        self.assertEqual(rows[0]["tags"], ["4.1.0-rc.1"])

    def test_a_preview_fix_publishes_only_the_images_that_carry_their_packages(self):
        rows = self.join(*(self.platform(name, "4.0.0-preview.4001.1", preview_fix=True) for name in ("amd64", "arm64")))
        self.assertEqual([row["repository"] for row in rows], ["elsaworkflows/elsa-essentials-host", "elsaworkflows/elsa-studio"])

    def test_join_refuses_images_that_do_not_belong_together(self):
        for message, change in (("different versions", {"locks": "other"}), ("no https://spdx.dev", {"predicates": (PROVENANCE,)}),
                                ("not built on this", {"base": b"other"})):
            with self.subTest(message), self.assertRaisesRegex(ValueError, message):
                output = self.directory / next(iter(change))
                release_images.join(argparse.Namespace(
                    platforms=[self.platform("amd64"), self.platform("arm64", **change)], output=output))

    def candidate(self, studio_commit="a", mode="candidate", ref="refs/heads/release/4.0"):
        packages, studio, inputs = (self.directory / name for name in ("packages", "studio", "inputs"))
        for path in (packages / "nuget", packages / "sboms", studio / "nuget", inputs):
            path.mkdir(parents=True)
        (packages / "plan.json").write_text(json.dumps({"commit": "a", "mode": mode, "ref": ref}))
        (packages / "package-versions.props").write_text("<Project />")
        (packages / "nuget/Elsa.Tasks.4.0.0.nupkg").write_bytes(b"package")
        (packages / "sboms/subjects.json").write_text('[{"id": "Elsa.Tasks"}]')
        (studio / "nuget/studio-package-build.json").write_text(json.dumps({"commit": studio_commit, "version": "4.0.0"}))
        return packages, studio, inputs

    def test_the_server_restores_the_candidate_s_own_packages(self):
        packages, studio, inputs = self.candidate()
        with mock.patch.object(release_images.subprocess, "run"):
            self.assertEqual(release_images.prepare(packages, studio, inputs), ("4.0.0", "a", False))
        sources = {mapping.get("key"): [package.get("pattern").casefold() for package in mapping]
                   for mapping in ET.parse(inputs / "feed/NuGet.config").find("packageSourceMapping")}
        self.assertEqual([key for key, patterns in sources.items() if "elsa.tasks" in patterns], ["Selected Packages artifact"])
        self.assertTrue((inputs / "feed/Elsa.Tasks.4.0.0.nupkg").is_file())
        self.assertIn("--nuget-config /package-feed/NuGet.config", (inputs / "server/Dockerfile").read_text())

    def test_server_and_studio_come_from_one_commit(self):
        with self.assertRaisesRegex(ValueError, "Studio was built from b"):
            release_images.prepare(*self.candidate(studio_commit="b"))

    def test_another_branch_s_packages_are_refused(self):
        with self.assertRaisesRegex(ValueError, "mode branch on refs/heads/fix/4001.1"):
            release_images.prepare(*self.candidate(mode="branch", ref="refs/heads/fix/4001.1"))

    def test_a_candidate_from_a_preview_fix_branch_is_refused(self):
        with self.assertRaisesRegex(ValueError, "mode candidate on refs/heads/preview-fix/4001.1"):
            release_images.prepare(*self.candidate(ref="refs/heads/preview-fix/4001.1"))

    def test_a_preview_fix_is_recorded_as_one(self):
        with mock.patch.object(release_images.subprocess, "run"):
            *_, preview_fix = release_images.prepare(*self.candidate(mode="branch", ref="refs/heads/preview-fix/4001.1"))
        self.assertTrue(preview_fix)


if __name__ == "__main__":
    unittest.main()

import hashlib
import io
import json
from pathlib import Path
import tarfile
import tempfile
import unittest
import zipfile

import manifest
import promote

COMMIT = "a" * 40


def sha(data):
    return hashlib.sha256(data).hexdigest()


def nupkg(package_id, version, depends=(), content="original"):
    data = io.BytesIO()
    with zipfile.ZipFile(data, "w") as archive:
        items = "".join(f'<dependency id="{item}" version="4.0.1"/>' for item in depends)
        archive.writestr(f"{package_id}.nuspec", f"<package><metadata><id>{package_id}</id><version>{version}</version>"
                         f"<dependencies><group>{items}</group></dependencies></metadata></package>")
        archive.writestr(f"lib/{package_id}.dll", content)
    return data.getvalue()


def signed(package):
    data = io.BytesIO(package)
    with zipfile.ZipFile(data, "a") as archive:
        archive.writestr(".signature.p7s", "nuget.org")
    return data.getvalue()


class FakeFeed:
    def __init__(self, transform=lambda package: package, stop_after=None):
        self.packages, self.pushed, self.transform, self.stop_after = {}, [], transform, stop_after

    def get(self, row, wait=False):
        return self.packages.get(f"{row['id']}.{row['version']}.nupkg")

    def push(self, path):
        if len(self.pushed) == self.stop_after:
            raise ConnectionError("The feed stopped answering")
        self.packages[path.name] = self.transform(path.read_bytes())
        self.pushed.append(path.name)


class FakeNpm:
    def __init__(self):
        self.served, self.newer_latest = None, False

    def integrity(self, row):
        return self.served

    def check_latest(self, row):
        promote.check(not self.newer_latest, f"Cannot promote {row['id']} over latest")


class FakeRegistry:
    def __init__(self, digests):
        self.archives, self.tags, self.copied = digests, {}, []

    def digest(self, repository, tag):
        return self.tags.get((repository, tag))

    def copy(self, archive, repository, tag):
        self.tags[repository, tag] = self.archives[archive.name]
        self.copied.append(f"{repository}:{tag}")


class ReleaseTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.files = Path(temp.name)
        # Elsa.Api sorts first but depends on Elsa.Core.
        self.write_set("foundation/nuget", "foundation/sboms/subjects.json", [
            ("Elsa.Api", "4.0.2", "Elsa.Api.4.0.2.nupkg", nupkg("Elsa.Api", "4.0.2", ["Elsa.Core", "Newtonsoft.Json"])),
            ("Elsa.Core", "4.0.32", "Elsa.Core.4.0.32.nupkg", nupkg("Elsa.Core", "4.0.32"))])
        self.write_set("studio/nuget", "studio/nuget/nuget-subjects.json", [
            ("Elsa.Studio", "4.0.0", "Elsa.Studio.4.0.0.nupkg", nupkg("Elsa.Studio", "4.0.0", ["Elsa.Core"]))])
        self.write_set("studio/npm", "studio/npm/npm-subjects.json", [("@elsa/sdk", "4.0.0", "sdk.tgz", b"sdk")], integrity="sha512-sdk")
        self.write_json("foundation/plan.json", {"mode": "candidate", "commit": COMMIT, "state_commit": "b" * 40})
        self.write_json("studio/nuget/studio-package-build.json", {"commit": COMMIT, "version": "4.0.0"})
        self.digests = {name: "sha256:" + sha(name.encode()) for name in ("host.tar", "essentials.tar")}
        for name, digest in self.digests.items():
            self.write_archive(name, digest)
        self.write_json("images/images.json", [
            {"repository": "elsa/host", "tags": ["4.0.0", "latest"], "archive": "host.tar", "digest": self.digests["host.tar"]},
            {"repository": "elsa/essentials", "tags": ["4.0.0"], "archive": "essentials.tar", "digest": self.digests["essentials.tar"]}])
        self.nuget_org, self.feedz, self.npm, self.registry = FakeFeed(signed), FakeFeed(), FakeNpm(), FakeRegistry(self.digests)

    def write(self, path, data):
        (self.files / path).parent.mkdir(parents=True, exist_ok=True)
        (self.files / path).write_bytes(data)

    def write_json(self, path, value):
        self.write(path, json.dumps(value).encode())

    def write_set(self, folder, receipt, entries, **extra):
        for _, _, name, data in entries:
            self.write(f"{folder}/{name}", data)
        self.write_json(receipt, [{"id": package_id, "version": version, "name": name, "sha256": sha(data), **extra}
                                  for package_id, version, name, data in entries])

    def write_archive(self, name, digest):
        index = json.dumps({"manifests": [{"digest": digest}]}).encode()
        data = io.BytesIO()
        with tarfile.open(fileobj=data, mode="w") as archive:
            entry = tarfile.TarInfo("index.json")
            entry.size = len(index)
            archive.addfile(entry, io.BytesIO(index))
        self.write(f"images/{name}", data.getvalue())

    def build(self):
        return manifest.build(self.files, "4.0.0", {"packages": "1", "studio": "2", "images": "3"})

    def preflight(self):
        promote.preflight(self.build(), self.files, self.nuget_org, self.feedz, self.npm, self.registry)

    def test_manifest_names_every_file_and_is_repeatable(self):
        result = self.build()
        self.assertEqual(["Elsa.Api", "Elsa.Core", "Elsa.Studio"], [row["id"] for row in result["nuget"]])
        self.assertEqual("sha512-sdk", result["npm"][0]["integrity"])
        self.assertEqual(["elsa/host", "elsa/essentials"], [entry["repository"] for entry in result["images"]])
        self.assertEqual(result, self.build())

    def test_manifest_refuses_files_that_are_not_the_candidate(self):
        extra = "foundation/nuget/Elsa.Extra.4.0.0.nupkg"
        cases = {
            "does not hold exactly": lambda: self.write(extra, b"extra"),
            "differs from": lambda: self.write("studio/npm/sdk.tgz", b"tampered"),
            "is a prerelease": lambda: self.write_set("studio/npm", "studio/npm/npm-subjects.json", [("@elsa/sdk", "4.0.0-rc.1", "sdk.tgz", b"sdk")]),
            "not a release candidate": lambda: self.write_json("foundation/plan.json", {"mode": "publish"}),
            "Studio was built from": lambda: self.write_json("studio/nuget/studio-package-build.json", {"commit": "c" * 40, "version": "4.0.0"}),
            "host.tar is tagged 4.0.0-preview.1, not 4.0.0": lambda: self.write_json("images/images.json", [
                {"repository": "elsa/host", "tags": ["4.0.0-preview.1"], "archive": "host.tar", "digest": self.digests["host.tar"]}]),
            "host.tar does not hold": lambda: self.write_archive("host.tar", "sha256:other"),
        }
        for message, change in cases.items():
            with self.subTest(message):
                self.setUp()
                change()
                with self.assertRaisesRegex(ValueError, message):
                    self.build()

    def test_packages_go_out_in_dependency_order_and_both_feeds_serve_the_signed_archive(self):
        self.preflight()
        promote.promote_nuget(self.build(), self.files, self.nuget_org, self.feedz)
        self.assertEqual("Elsa.Core.4.0.32.nupkg", self.nuget_org.pushed[0])
        self.assertEqual("Elsa.Core.4.0.32.nupkg", self.feedz.pushed[0])
        self.assertEqual(3, len(self.feedz.packages))
        self.assertEqual(self.nuget_org.packages, self.feedz.packages)

    def test_a_stopped_promotion_resumes_without_pushing_twice(self):
        self.feedz.stop_after = 1
        with self.assertRaises(ConnectionError):
            promote.promote_nuget(self.build(), self.files, self.nuget_org, self.feedz)
        self.feedz.stop_after = None
        self.preflight()
        promote.promote_nuget(self.build(), self.files, self.nuget_org, self.feedz)
        for feed in (self.nuget_org, self.feedz):
            self.assertEqual(3, len(feed.pushed))
        self.assertEqual(self.nuget_org.packages, self.feedz.packages)

    def test_preflight_names_every_destination_with_other_content(self):
        other = nupkg("Elsa.Core", "4.0.32", content="other")
        self.nuget_org.packages["Elsa.Core.4.0.32.nupkg"] = signed(other)
        self.feedz.packages["Elsa.Api.4.0.2.nupkg"] = other
        self.registry.tags["elsa/host", "4.0.0"] = "sha256:other"
        self.npm.served = "sha512-other"
        with self.assertRaises(ValueError) as refused:
            self.preflight()
        for name in ("Elsa.Core 4.0.32 on NuGet.org", "Elsa.Api 4.0.2 on Feedz", "@elsa/sdk 4.0.0 on npm", "elsa/host:4.0.0"):
            self.assertIn(name, str(refused.exception))

    def test_preflight_refuses_to_move_npm_latest_backwards(self):
        self.npm.newer_latest = True
        with self.assertRaisesRegex(ValueError, "@elsa/sdk over latest"):
            self.preflight()

    def test_a_feed_that_changes_a_package_is_refused(self):
        self.nuget_org.transform = lambda _: nupkg("Elsa.Core", "4.0.32", content="other")
        with self.assertRaisesRegex(ValueError, "on NuGet.org has other content"):
            promote.promote_nuget(self.build(), self.files, self.nuget_org, self.feedz)
        self.assertEqual([], self.feedz.pushed)

    def test_images_keep_their_digest_and_latest_moves_last(self):
        self.registry.tags["elsa/host", "latest"] = "sha256:preview"
        for _ in range(2):
            promote.promote_images(self.build()["images"], self.files, self.registry)
        self.assertEqual(["elsa/host:4.0.0", "elsa/essentials:4.0.0", "elsa/host:latest"], self.registry.copied)
        self.assertEqual(self.digests["host.tar"], self.registry.tags["elsa/host", "latest"])

    def preview(self, tags):
        rows = [{"repository": f"elsa/{name}", "tags": tags, "archive": f"images/{name}.tar", "digest": self.digests[f"{name}.tar"]}
                for name in ("host", "essentials")]
        promote.promote_preview(rows, self.files, self.registry)

    def test_a_preview_publishes_every_image_or_none(self):
        self.registry.tags["elsa/essentials", "4.0.0-preview.1"] = "sha256:other"
        with self.assertRaisesRegex(ValueError, "other content: elsa/essentials:4.0.0-preview.1"):
            self.preview(["4.0.0-preview.1"])
        self.assertEqual([], self.registry.copied)
        self.preview(["4.0.0-preview.2"])
        self.assertEqual(["elsa/host:4.0.0-preview.2", "elsa/essentials:4.0.0-preview.2"], self.registry.copied)

    def test_a_preview_never_moves_latest(self):
        with self.assertRaisesRegex(ValueError, "only prerelease tags"):
            self.preview(["4.0.0-preview.1", "latest"])
        self.assertEqual([], self.registry.copied)


if __name__ == "__main__":
    unittest.main()

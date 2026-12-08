"""OCI layout tests with synthetic single-platform images, plus an optional Buildx check of the joined index."""

import gzip
import hashlib
import io
import json
import os
from pathlib import Path
import shutil
import subprocess
import tarfile
import tempfile
import unittest

import oci_layout

MANIFEST = "application/vnd.oci.image.manifest.v1+json"


def _tar(entries):
    buffer = io.BytesIO()
    with tarfile.open(fileobj=buffer, mode="w") as archive:
        for name, content in entries.items():
            entry = tarfile.TarInfo(name)
            entry.size = len(content)
            archive.addfile(entry, io.BytesIO(content))
    return buffer.getvalue()


def image_archive(path, platform, payload=b"payload", labels=None, extra=None, descriptor_platform=None):
    """Write a single-platform OCI archive the way Buildx's OCI exporter lays it out."""
    os_name, architecture = platform.split("/")
    blobs = {}

    def add(content, media_type):
        digest = hashlib.sha256(content).hexdigest()
        blobs[digest] = content
        return {"mediaType": media_type, "digest": f"sha256:{digest}", "size": len(content)}

    layer = gzip.compress(_tar({"app/file.txt": payload}), mtime=0)
    layer_descriptor = add(layer, "application/vnd.oci.image.layer.v1.tar+gzip")
    config = oci_layout.canonical({"architecture": architecture, "os": os_name,
                                   "config": {"Labels": labels or {}},
                                   "rootfs": {"type": "layers", "diff_ids": []}})
    config_descriptor = add(config, "application/vnd.oci.image.config.v1+json")
    manifest = oci_layout.canonical({"schemaVersion": 2, "mediaType": MANIFEST,
                                     "config": config_descriptor, "layers": [layer_descriptor]})
    descriptor = add(manifest, MANIFEST)
    descriptor["platform"] = descriptor_platform or {"architecture": architecture, "os": os_name}
    index = {"schemaVersion": 2, "mediaType": oci_layout.INDEX_TYPE, "manifests": [descriptor, *(extra or [])]}
    files = {"oci-layout": oci_layout.canonical(oci_layout.LAYOUT_VERSION),
             "index.json": oci_layout.canonical(index)}
    files.update({f"blobs/sha256/{digest}": content for digest, content in blobs.items()})
    path.write_bytes(_tar(files))
    return descriptor["digest"]


class OciLayoutTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.directory = Path(temp.name)
        self.amd64 = self.directory / "amd64.oci.tar"
        self.arm64 = self.directory / "arm64.oci.tar"
        self.amd64_manifest = image_archive(self.amd64, "linux/amd64", labels={"role": "test"})
        self.arm64_manifest = image_archive(self.arm64, "linux/arm64", labels={"role": "test"})

    def assertFails(self, message, call, *args, **kwargs):
        with self.assertRaises(ValueError) as raised:
            call(*args, **kwargs)
        self.assertIn(message, str(raised.exception))

    def test_describe_reads_platform_digests_and_labels(self):
        record = oci_layout.describe(self.arm64)
        self.assertEqual(record["platform"], "linux/arm64")
        self.assertEqual(record["manifest"], self.arm64_manifest)
        self.assertEqual(record["labels"], {"role": "test"})
        self.assertEqual(record["archiveSha256"], oci_layout.sha256_file(self.arm64))
        self.assertRegex(record["config"], r"\Asha256:[0-9a-f]{64}\Z")
        self.assertEqual(len(record["layers"]), 1)

    def test_merge_pins_both_children_in_one_index(self):
        output = self.directory / "joined"
        joined = oci_layout.merge([self.arm64, self.amd64], output, ref_name="core-test")
        self.assertEqual({platform: child["manifest"] for platform, child in joined["children"].items()},
                         {"linux/amd64": self.amd64_manifest, "linux/arm64": self.arm64_manifest})
        top = json.loads((output / "index.json").read_bytes())["manifests"]
        self.assertEqual(top, [{"mediaType": oci_layout.INDEX_TYPE, "digest": joined["index"],
                                "size": oci_layout.blob_path(output, joined["index"]).stat().st_size,
                                "annotations": {"org.opencontainers.image.ref.name": "core-test"}}])
        index = json.loads(oci_layout.blob_path(output, joined["index"]).read_bytes())
        self.assertEqual([entry["platform"]["architecture"] for entry in index["manifests"]], ["amd64", "arm64"])
        children = oci_layout.verify(output, joined["index"])
        self.assertEqual(children["linux/arm64"]["manifest"], self.arm64_manifest)

    def test_merge_refuses_wrong_or_duplicate_platforms(self):
        self.assertFails("Expected platforms", oci_layout.merge, [self.amd64], self.directory / "one")
        twin = self.directory / "twin.oci.tar"
        image_archive(twin, "linux/amd64", payload=b"other")
        self.assertFails("Two archives provide linux/amd64", oci_layout.merge, [self.amd64, twin],
                         self.directory / "twin")
        self.assertFalse((self.directory / "twin").exists())

    def test_merge_refuses_attestations_and_extra_images(self):
        attestation = {"mediaType": MANIFEST, "digest": "sha256:" + "0" * 64, "size": 1,
                       "platform": {"architecture": "unknown", "os": "unknown"}}
        image_archive(self.arm64, "linux/arm64", extra=[attestation])
        self.assertFails("exactly one image", oci_layout.merge, [self.amd64, self.arm64], self.directory / "x")

    def test_descriptor_platform_must_match_the_config(self):
        image_archive(self.arm64, "linux/arm64", descriptor_platform={"architecture": "amd64", "os": "linux"})
        self.assertFails("Descriptor platform differs", oci_layout.describe, self.arm64)

    def test_tampered_blob_and_unsafe_entries_are_refused(self):
        with tarfile.open(self.amd64) as source:
            entries = {entry.name: source.extractfile(entry).read() for entry in source if entry.isfile()}
        layer = next(name for name, content in entries.items() if content.startswith(b"\x1f\x8b"))
        tampered = dict(entries, **{layer: gzip.compress(b"changed", mtime=0)})
        self.amd64.write_bytes(_tar(tampered))
        self.assertFails("does not match its digest", oci_layout.describe, self.amd64)

        self.amd64.write_bytes(_tar(dict(entries, **{"../escape": b"x"})))
        self.assertFails("Unsafe archive path", oci_layout.describe, self.amd64)
        buffer = io.BytesIO()
        with tarfile.open(fileobj=buffer, mode="w") as archive:
            link = tarfile.TarInfo("blobs/link")
            link.type, link.linkname = tarfile.SYMTYPE, "/etc/passwd"
            archive.addfile(link)
        self.amd64.write_bytes(buffer.getvalue())
        self.assertFails("Unsupported archive entry", oci_layout.describe, self.amd64)

    def test_verify_requires_the_pinned_index_and_platforms(self):
        output = self.directory / "joined"
        joined = oci_layout.merge([self.amd64, self.arm64], output)
        self.assertFails("does not hold the pinned index", oci_layout.verify, output, "sha256:" + "f" * 64)
        self.assertFails("covers", oci_layout.verify, output, joined["index"], platforms=("linux/amd64",))
        self.assertFails("is not an OCI image index", oci_layout.verify, output,
                         joined["children"]["linux/amd64"]["manifest"])
        oci_layout.blob_path(output, joined["children"]["linux/amd64"]["config"]).write_bytes(b"{}")
        self.assertFails("does not match its digest", oci_layout.verify, output, joined["index"])

    def test_archive_is_deterministic_and_round_trips(self):
        joined = oci_layout.merge([self.amd64, self.arm64], self.directory / "joined")
        first = oci_layout.archive(self.directory / "joined", self.directory / "first.tar")
        os.utime(self.directory / "joined" / "index.json", (1, 1))
        second = oci_layout.archive(self.directory / "joined", self.directory / "second.tar")
        self.assertEqual(first, second)
        unpacked = oci_layout.unpack(self.directory / "first.tar", self.directory / "unpacked")
        self.assertEqual(sorted(oci_layout.verify(unpacked, joined["index"])), sorted(oci_layout.PLATFORMS))

    def test_buildx_reads_a_digest_pinned_base_from_the_joined_layout(self):
        """Set CORE_PAIR_TEST_BUILDER to a docker-container Buildx builder to run this check."""
        builder = os.environ.get("CORE_PAIR_TEST_BUILDER")
        if not builder or not shutil.which("docker"):
            self.skipTest("CORE_PAIR_TEST_BUILDER names no docker-container builder")
        base = self.directory / "base"
        base.mkdir()
        (base / "base.txt").write_text("base\n")
        (base / "Dockerfile").write_text("FROM scratch\nCOPY base.txt /\n")
        archives = []
        for platform in oci_layout.PLATFORMS:
            archives.append(self.directory / f"base-{platform.split('/')[1]}.oci.tar")
            subprocess.run(["docker", "buildx", "build", "--builder", builder, "--platform", platform,
                            "--provenance=false", "--sbom=false", "--output", f"type=oci,dest={archives[-1]}",
                            str(base)], check=True, capture_output=True)
        joined = oci_layout.merge(archives, self.directory / "layout")
        reference = f"elsaworkflows/elsa-foundation-host@{joined['index']}"
        child = self.directory / "child"
        child.mkdir()
        (child / "Dockerfile").write_text("ARG BASE=scratch\nFROM ${BASE}\nARG BASE\n"
                                          'LABEL org.opencontainers.image.base.name="${BASE}"\n')
        for platform in oci_layout.PLATFORMS:
            with self.subTest(platform=platform):
                output = self.directory / f"child-{platform.split('/')[1]}.oci.tar"
                subprocess.run(["docker", "buildx", "build", "--builder", builder, "--platform", platform,
                                "--provenance=false", "--sbom=false", "--network", "none",
                                "--build-arg", f"BASE={reference}", "--build-context",
                                f"{reference}=oci-layout://{self.directory / 'layout'}@{joined['index']}",
                                "--output", f"type=oci,dest={output}", str(child)], check=True, capture_output=True)
                record = oci_layout.describe(output)
                self.assertEqual(record["platform"], platform)
                self.assertEqual(record["labels"]["org.opencontainers.image.base.name"], reference)
                self.assertEqual(record["layers"], joined["children"][platform]["layers"])


if __name__ == "__main__":
    unittest.main()

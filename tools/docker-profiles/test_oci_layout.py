"""OCI layout tests with synthetic single-platform images."""

import gzip
import hashlib
import io
import json
import os
from pathlib import Path
import shutil
import tarfile
import tempfile
import unittest
from unittest import mock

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


def layer(payload):
    """A deterministic gzip layer, so the same payload in two images is the same blob."""
    return gzip.compress(_tar({"app/file.txt": payload}), mtime=0)


def image_archive(path, platform, payload=b"payload", extra=None, descriptor_platform=None,
                  base_payloads=(), variant=None, schema_version=2, predicates=(), describes=None):
    """Write a single-platform OCI archive the way Buildx's OCI exporter lays it out.

    BASE_PAYLOADS become the first layers, as a Foundation's layers start an image built FROM it.
    With PREDICATES, the image and an attestation manifest sit in a nested index, as Buildx writes attested images.
    """
    os_name, architecture = platform.split("/")
    blobs = {}

    def add(content, media_type):
        digest = hashlib.sha256(content).hexdigest()
        blobs[digest] = content
        return {"mediaType": media_type, "digest": f"sha256:{digest}", "size": len(content)}

    layers = [add(layer(content), "application/vnd.oci.image.layer.v1.tar+gzip")
              for content in (*base_payloads, payload)]
    config = {"architecture": architecture, "os": os_name, "config": {},
              "rootfs": {"type": "layers", "diff_ids": []}}
    platform_object = {"architecture": architecture, "os": os_name}
    if variant:
        config["variant"] = platform_object["variant"] = variant
    config_descriptor = add(oci_layout.canonical(config), "application/vnd.oci.image.config.v1+json")
    manifest = oci_layout.canonical({"schemaVersion": schema_version, "mediaType": MANIFEST,
                                     "config": config_descriptor, "layers": layers})
    descriptor = add(manifest, MANIFEST)
    descriptor["platform"] = descriptor_platform or platform_object
    index = {"schemaVersion": 2, "mediaType": oci_layout.INDEX_TYPE, "manifests": [descriptor, *(extra or [])]}
    if predicates:
        statements = [dict(add(name.encode(), "application/vnd.in-toto+json"),
                           annotations={"in-toto.io/predicate-type": name}) for name in predicates]
        attestation = add(oci_layout.canonical({"schemaVersion": 2, "mediaType": MANIFEST, "layers": statements,
                                                "config": add(b"{}", "application/vnd.oci.image.config.v1+json")}), MANIFEST)
        attestation["platform"] = {"architecture": "unknown", "os": "unknown"}
        attestation["annotations"] = {"vnd.docker.reference.type": "attestation-manifest",
                                      "vnd.docker.reference.digest": describes or descriptor["digest"]}
        index["manifests"].append(attestation)
        index = {"schemaVersion": 2, "manifests": [add(oci_layout.canonical(index), oci_layout.INDEX_TYPE)]}
    files = {"oci-layout": oci_layout.canonical(oci_layout.LAYOUT_VERSION),
             "index.json": oci_layout.canonical(index)}
    files.update({f"blobs/sha256/{digest}": content for digest, content in blobs.items()})
    path.write_bytes(_tar(files))
    return descriptor["digest"]


def partial_move(source, target):
    """What shutil.move across devices leaves when its copy fails after the first file."""
    first = sorted(path for path in Path(source).rglob("*") if path.is_file())[0]
    copied = Path(target) / first.relative_to(source)
    copied.parent.mkdir(parents=True)
    shutil.copyfile(first, copied)
    raise OSError("simulated failure copying across devices")


class OciLayoutTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.directory = Path(temp.name)
        self.amd64 = self.directory / "amd64.oci.tar"
        self.arm64 = self.directory / "arm64.oci.tar"
        self.amd64_manifest = image_archive(self.amd64, "linux/amd64")
        self.arm64_manifest = image_archive(self.arm64, "linux/arm64")

    def assertFails(self, message, call, *args, **kwargs):
        with self.assertRaises(ValueError) as raised:
            call(*args, **kwargs)
        self.assertIn(message, str(raised.exception))

    def entries(self, archive):
        with tarfile.open(archive) as source:
            return {entry.name: source.extractfile(entry).read() for entry in source if entry.isfile()}

    def read(self, archive):
        with tempfile.TemporaryDirectory(dir=self.directory) as temporary:
            return oci_layout.single_image(oci_layout.unpack(archive, Path(temporary)))

    def test_an_image_record_names_its_platform_and_digests(self):
        record = self.read(self.arm64)
        self.assertEqual(record["platform"], "linux/arm64")
        self.assertEqual(record["manifest"], self.arm64_manifest)
        self.assertRegex(record["config"], r"\Asha256:[0-9a-f]{64}\Z")
        self.assertEqual(len(record["layers"]), 1)

    def test_merge_pins_both_children_in_one_index(self):
        output = self.directory / "joined"
        joined = oci_layout.merge([self.arm64, self.amd64], output)
        self.assertEqual({platform: child["manifest"] for platform, child in joined["children"].items()},
                         {"linux/amd64": self.amd64_manifest, "linux/arm64": self.arm64_manifest})
        top = json.loads((output / "index.json").read_bytes())["manifests"]
        self.assertEqual(top, [{"mediaType": oci_layout.INDEX_TYPE, "digest": joined["index"],
                                "size": oci_layout.blob_path(output, joined["index"]).stat().st_size}])
        index = json.loads(oci_layout.blob_path(output, joined["index"]).read_bytes())
        self.assertEqual([entry["platform"]["architecture"] for entry in index["manifests"]], ["amd64", "arm64"])

    def test_merge_refuses_wrong_or_duplicate_platforms(self):
        self.assertFails("Expected platforms", oci_layout.merge, [self.amd64], self.directory / "one")
        twin = self.directory / "twin.oci.tar"
        image_archive(twin, "linux/amd64", payload=b"other")
        self.assertFails("Two archives provide linux/amd64", oci_layout.merge, [self.amd64, twin],
                         self.directory / "twin")
        self.assertFalse((self.directory / "twin").exists())

    def test_merge_refuses_extra_images(self):
        image = {"mediaType": MANIFEST, "digest": "sha256:" + "0" * 64, "size": 1,
                 "platform": {"architecture": "unknown", "os": "unknown"}}
        image_archive(self.arm64, "linux/arm64", extra=[image])
        self.assertFails("exactly one image", oci_layout.merge, [self.amd64, self.arm64], self.directory / "x")

    def test_merge_keeps_each_image_s_attestations(self):
        for path, platform in ((self.amd64, "linux/amd64"), (self.arm64, "linux/arm64")):
            image_archive(path, platform, predicates=("provenance", "sbom"))
        output = self.directory / "joined"
        joined = oci_layout.merge([self.amd64, self.arm64], output)
        index = json.loads(oci_layout.blob_path(output, joined["index"]).read_bytes())["manifests"]
        self.assertEqual([entry["platform"]["architecture"] for entry in index], ["amd64", "arm64", "unknown", "unknown"])
        self.assertEqual([entry["annotations"]["vnd.docker.reference.digest"] for entry in index[2:]],
                         [entry["digest"] for entry in index[:2]])
        self.assertEqual({tuple(child["predicates"]) for child in joined["children"].values()}, {("provenance", "sbom")})

    def test_attestations_must_describe_the_image(self):
        image_archive(self.amd64, "linux/amd64", predicates=("sbom",), describes="sha256:" + "0" * 64)
        self.assertFails("does not describe", self.read, self.amd64)

    def test_descriptor_platform_must_match_the_config(self):
        image_archive(self.arm64, "linux/arm64", descriptor_platform={"architecture": "amd64", "os": "linux"})
        self.assertFails("Descriptor platform differs", self.read, self.arm64)

    def test_merge_keeps_the_platform_variant(self):
        image_archive(self.arm64, "linux/arm64", variant="v8")
        joined = oci_layout.merge([self.amd64, self.arm64], self.directory / "joined")
        index = json.loads(oci_layout.blob_path(self.directory / "joined", joined["index"]).read_bytes())
        self.assertEqual([entry["platform"] for entry in index["manifests"]], [
            {"architecture": "amd64", "os": "linux"}, {"architecture": "arm64", "os": "linux", "variant": "v8"}])
        self.assertEqual(joined["children"]["linux/arm64"]["variant"], "v8")

    def test_unknown_manifest_schemas_are_refused(self):
        image_archive(self.arm64, "linux/arm64", schema_version=1)
        self.assertFails("Unexpected manifest schema", self.read, self.arm64)

    def test_descriptor_sizes_must_match_the_blobs(self):
        entries = self.entries(self.amd64)
        index = json.loads(entries["index.json"])
        index["manifests"][0]["size"] += 1
        self.amd64.write_bytes(_tar(dict(entries, **{"index.json": oci_layout.canonical(index)})))
        self.assertFails("Blob size differs from its descriptor", self.read, self.amd64)

        image_archive(self.arm64, "linux/arm64")
        entries = self.entries(self.arm64)
        manifest_name = "blobs/sha256/" + json.loads(entries["index.json"])["manifests"][0]["digest"][7:]
        manifest = json.loads(entries[manifest_name])
        manifest["layers"][0]["size"] -= 1
        content = oci_layout.canonical(manifest)
        digest = hashlib.sha256(content).hexdigest()
        index = json.loads(entries["index.json"])
        index["manifests"][0].update(digest=f"sha256:{digest}", size=len(content))
        del entries[manifest_name]
        entries.update({f"blobs/sha256/{digest}": content, "index.json": oci_layout.canonical(index)})
        self.arm64.write_bytes(_tar(entries))
        self.assertFails("Missing or truncated layer", self.read, self.arm64)

    def test_tampered_blob_and_unsafe_entries_are_refused(self):
        with tarfile.open(self.amd64) as source:
            entries = {entry.name: source.extractfile(entry).read() for entry in source if entry.isfile()}
        layer = next(name for name, content in entries.items() if content.startswith(b"\x1f\x8b"))
        tampered = dict(entries, **{layer: gzip.compress(b"changed", mtime=0)})
        self.amd64.write_bytes(_tar(tampered))
        self.assertFails("does not match its digest", self.read, self.amd64)

        for unsafe in ("../escape", "/tmp/escape", "blobs/../../escape"):
            with self.subTest(path=unsafe):
                self.amd64.write_bytes(_tar(dict(entries, **{unsafe: b"x"})))
                self.assertFails("Unsafe archive path", self.read, self.amd64)
        for kind, target in ((tarfile.SYMTYPE, "/etc/passwd"), (tarfile.LNKTYPE, "oci-layout"),
                             (tarfile.FIFOTYPE, ""), (tarfile.CHRTYPE, "")):
            with self.subTest(kind=kind):
                buffer = io.BytesIO()
                with tarfile.open(fileobj=buffer, mode="w") as archive:
                    special = tarfile.TarInfo("blobs/special")
                    special.type, special.linkname = kind, target
                    archive.addfile(special)
                self.amd64.write_bytes(buffer.getvalue())
                self.assertFails("Unsupported archive entry", self.read, self.amd64)

    def test_place_leaves_no_output_after_a_partial_move(self):
        stage = self.directory / "stage"
        (stage / "feed").mkdir(parents=True)
        for name in ("a", "b", "c"):
            (stage / "feed" / name).write_bytes(name.encode())
        output = self.directory / "out" / "server"
        with mock.patch.object(shutil, "move", partial_move), self.assertRaises(OSError):
            oci_layout.place(stage, output)
        self.assertFalse(output.exists())
        self.assertEqual(list(output.parent.iterdir()), [])
        oci_layout.place(stage, output)
        self.assertEqual(sorted(path.name for path in (output / "feed").iterdir()), ["a", "b", "c"])
        self.assertEqual(sorted(path.name for path in output.parent.iterdir()), ["server"])
        joined = self.directory / "merged" / "layout"
        with mock.patch.object(shutil, "move", partial_move), self.assertRaises(OSError):
            oci_layout.merge([self.amd64, self.arm64], joined)
        self.assertEqual(list(joined.parent.iterdir()), [])

    def test_archive_is_deterministic_and_round_trips(self):
        joined = oci_layout.merge([self.amd64, self.arm64], self.directory / "joined")
        oci_layout.archive(self.directory / "joined", self.directory / "first.tar")
        os.utime(self.directory / "joined" / "index.json", (1, 1))
        oci_layout.archive(self.directory / "joined", self.directory / "second.tar")
        self.assertEqual((self.directory / "first.tar").read_bytes(), (self.directory / "second.tar").read_bytes())
        unpacked = oci_layout.unpack(self.directory / "first.tar", self.directory / "unpacked")
        self.assertTrue(oci_layout.blob_path(unpacked, joined["index"]).is_file())

    def test_loadable_adds_the_docker_manifest_beside_the_same_layout(self):
        image_archive(self.arm64, "linux/arm64", base_payloads=[b"base"])
        before = self.arm64.read_bytes()
        output = self.directory / "load" / "arm64.tar"
        oci_layout.loadable(self.arm64, output, "elsa-studio:smoke")
        self.assertEqual(self.arm64.read_bytes(), before)
        record = self.read(self.arm64)
        source, loadable = self.entries(self.arm64), self.entries(output)
        self.assertEqual({name: content for name, content in loadable.items() if name != "manifest.json"}, source)
        self.assertEqual(json.loads(loadable["manifest.json"]), [{
            "Config": "blobs/sha256/" + record["config"].split(":")[1],
            "RepoTags": ["elsa-studio:smoke"],
            "Layers": ["blobs/sha256/" + digest.split(":")[1] for digest in record["layers"]],
        }])
        self.assertEqual(len(record["layers"]), 2)
        for name in json.loads(loadable["manifest.json"])[0]["Layers"]:
            self.assertIn(name, loadable)
        # Deterministic, and an existing output is never replaced.
        again = self.directory / "again.tar"
        oci_layout.loadable(self.arm64, again, "elsa-studio:smoke")
        self.assertEqual(again.read_bytes(), output.read_bytes())
        self.assertFails("Output already exists", oci_layout.loadable, self.arm64, output, "elsa-studio:smoke")

    def test_loadable_refuses_other_archives(self):
        attestation = {"mediaType": MANIFEST, "digest": "sha256:" + "0" * 64, "size": 1,
                       "platform": {"architecture": "unknown", "os": "unknown"}}
        image_archive(self.arm64, "linux/arm64", extra=[attestation])
        self.assertFails("exactly one image", oci_layout.loadable, self.arm64, self.directory / "a.tar", "x")
        # A joined multi-platform layout names an index, not one image.
        image_archive(self.arm64, "linux/arm64")
        oci_layout.merge([self.amd64, self.arm64], self.directory / "joined")
        oci_layout.archive(self.directory / "joined", self.directory / "joined.tar")
        self.assertFails("exactly one image", oci_layout.loadable, self.directory / "joined.tar",
                         self.directory / "b.tar", "x")
        entries = self.entries(self.amd64)
        layer = next(name for name, content in entries.items() if content.startswith(b"\x1f\x8b"))
        self.amd64.write_bytes(_tar(dict(entries, **{layer: gzip.compress(b"changed", mtime=0)})))
        self.assertFails("does not match its digest", oci_layout.loadable, self.amd64, self.directory / "c.tar", "x")
        self.amd64.write_bytes(_tar({name: content for name, content in entries.items() if name != layer}))
        self.assertFails("Missing or truncated layer", oci_layout.loadable, self.amd64, self.directory / "d.tar", "x")
        self.amd64.write_bytes(_tar(dict(entries, **{"manifest.json": b"[]"})))
        self.assertFails("already carries a manifest.json", oci_layout.loadable, self.amd64, self.directory / "e.tar", "x")
        self.assertEqual([name for name in ("a", "b", "c", "d", "e") if (self.directory / f"{name}.tar").exists()], [])
        self.assertEqual(list(self.directory.glob(".place-*")), [])


if __name__ == "__main__":
    unittest.main()

"""Inventory and pair tests with synthetic native builds of the Core Server and Studio images."""

import base64
import hashlib
import json
from pathlib import Path
import tempfile
import unittest

import core_pair
import oci_layout
import plan_core_pair
from test_oci_layout import image_archive

SOURCE_SHA = "b" * 40
RUN_ID = "321.1"
STUDIO_VERSION = "4.0.0-core.9.1"
REPOSITORIES = {"server": "elsaworkflows/elsa-foundation-host", "studio": "elsaworkflows/elsa-studio-foundation"}
SERVER_LOCK = {"packages": [{"id": "Elsa.Root", "version": "4.0.0-test.1"}, {"id": "Dep", "version": "1.0.0"}]}
RESTORE_LOCK = {"version": 1, "dependencies": {"net10.0": {"Elsa.Root": {"resolved": "4.0.0-test.1"}}}}
STUDIO_ARCHIVE = f"Elsa.Studio.Workflows.{STUDIO_VERSION}.nupkg"
STUDIO_BYTES = b"Elsa.Studio.Workflows package"
STUDIO_HASH = "sha512:" + base64.b64encode(hashlib.sha512(STUDIO_BYTES).digest()).decode("ascii")
STUDIO_LOCK = {"packages": [{"id": "Elsa.Studio.Workflows", "version": STUDIO_VERSION, "hash": STUDIO_HASH}]}


def write(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    plan_core_pair.write_json(path, value)
    return path


def foundation_payload(product, platform):
    return f"{product} Foundation {platform}".encode()


class CorePairTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.directory = Path(temp.name)
        self.run = self.directory / "package-run"
        self.foundations = {}
        for product, repository in REPOSITORIES.items():
            archives = []
            for platform in oci_layout.PLATFORMS:
                archives.append(self.directory / f"foundation-{product}-{platform.split('/')[1]}.oci.tar")
                image_archive(archives[-1], platform, payload=foundation_payload(product, platform))
            joined = oci_layout.merge(archives, self.run / "foundations" / product)
            self.foundations[product] = {"reference": f"{repository}@{joined['index']}",
                                         "children": joined["children"]}
        write(self.run / "online-locks/packages.lock.json", RESTORE_LOCK)
        write(self.run / "online-locks/nuplane.lock.json", SERVER_LOCK)
        (self.run / "studio").mkdir()
        (self.run / "studio" / STUDIO_ARCHIVE).write_bytes(STUDIO_BYTES)
        self.pin = {
            "source_sha": SOURCE_SHA,
            "package_run_id": RUN_ID,
            "studio_version": STUDIO_VERSION,
            "server_foundation": self.foundations["server"]["reference"],
            "studio_foundation": self.foundations["studio"]["reference"],
            "server_builder_sdk": "mcr.microsoft.com/dotnet/sdk@sha256:" + "3" * 64,
            "foundation_runtime_base": "mcr.microsoft.com/dotnet/aspnet@sha256:" + "4" * 64,
            "server_versions_run_id": "654",
            "online_locks": {lock: plan_core_pair.file_digest(self.run / "online-locks" / lock)
                             for lock in ("packages.lock.json", "nuplane.lock.json")},
            "files": {f"studio/{STUDIO_ARCHIVE}": plan_core_pair.file_digest(self.run / "studio" / STUDIO_ARCHIVE)},
        }
        self.manifest_sha256 = plan_core_pair.file_digest(write(self.run / "manifest.json", self.pin))

    def assertFails(self, message, call, *args, **kwargs):
        with self.assertRaises(ValueError) as raised:
            call(*args, **kwargs)
        self.assertIn(message, str(raised.exception))

    def labels(self, product):
        return {
            "org.opencontainers.image.revision": SOURCE_SHA,
            "io.elsaworkflows.package-run": RUN_ID,
            "io.elsaworkflows.package-manifest-sha256": self.manifest_sha256,
            "org.opencontainers.image.base.name": self.foundations[product]["reference"],
        }

    def plan(self, platform, labels=None, image_platform=None, studio_lock=STUDIO_LOCK, base=None, children=None):
        """What plan_core_pair.py and `docker buildx bake` leave in a native plan directory."""
        plan = self.directory / f"plan-{platform.split('/')[1]}"
        write(plan / "provenance.json", {
            "platform": platform, "package_manifest_sha256": self.manifest_sha256,
            "foundation_children": children or {product: foundation["children"][platform]["manifest"]
                                                for product, foundation in self.foundations.items()}})
        write(plan / "bake-metadata.json", {"server": {"buildx.build.provenance": {}}})
        write(plan / "server-locks/packages.lock.json", RESTORE_LOCK)
        write(plan / "server-locks/nuplane.lock.json", SERVER_LOCK)
        write(plan / "studio/profile/nuplane.lock.json", studio_lock)
        for product in REPOSITORIES:
            image_archive(plan / f"{product}.oci.tar", image_platform or platform,
                          payload=f"Core {product} {platform}".encode(),
                          labels={**self.labels(product), **(labels or {})},
                          base_payloads=[base or foundation_payload(product, platform)])
        return plan

    def builds(self):
        builds = []
        self.build_sets = getattr(self, "build_sets", 0) + 1
        for platform in oci_layout.PLATFORMS:
            output = self.directory / f"build-{self.build_sets}-{platform.split('/')[1]}"
            images = core_pair.inventory(self.plan(platform), self.run, platform, output)
            self.smoke(output, platform, images)
            builds.append(output)
        return builds

    def smoke(self, build, platform, images, server=None, studio=None):
        """What the Core job's two smokes record for the loaded images. Docker may report either digest as the ID.

        SERVER and STUDIO change the recorded fields; a None value drops the field."""
        results = {
            "server": {"imageId": images["server"]["config"], "network": "none",
                       "core": {"expressionTypes": ["JavaScript"]},
                       "identity": {"bootstrapPath": "/_elsa/identity/bootstrap", "provider": "aspnetcore-identity",
                                    "signedInSession": "authenticated"}, **(server or {})},
            "studio": {"imageId": images["studio"]["manifest"], "platform": platform, "profile": "core",
                       "network": "none", "demo": {"core": {"javaScriptEditor": "x"}}, **(studio or {})},
        }
        for product, result in results.items():
            write(build / f"smoke/{product}.json", {key: value for key, value in result.items() if value is not None})
        write(build / "smoke/paired-signin.json", {
            "profile": "core", "platform": platform, "source_sha": SOURCE_SHA,
            "package_run_id": RUN_ID, "package_manifest_sha256": self.manifest_sha256,
            "serverImageId": images["server"]["config"], "studioImageId": images["studio"]["manifest"],
            "network": "internal", "studioAuthentication": "enabled", "serverRestarted": True,
            "tokenStore": "disposable-volume",
            "fixture": {"environment": "Production", "serverUrl": "http://127.0.0.1:13000", "studioUrl": "http://127.0.0.1:14000",
                        "serverCorsAllowedOrigin": "http://127.0.0.1:14000",
                        "serverAllowedReturnUrlOrigin": "http://127.0.0.1:14000",
                        "studioBackendBaseUrl": "http://127.0.0.1:13000",
                        "seedIsDevelopmentOrDemo": False, "issuerIsDevelopmentOrDemo": False,
                        "issuer": "https://elsa-identity.local/",
                        "signingKey": "random-disposable-pkcs8-rsa2048",
                        "encryptionKey": "separate-random-disposable", "studioAuthBypass": False},
            "browser": {"result": "authenticated-workflow-definitions", "bootstrapStatus": 200,
                        "tokenStatus": 200, "sessionStatus": "authenticated", "definitionsListStatus": 200,
                        "definitionsListPath": "/design/workflows/definitions", "definitionsListItemCount": 0,
                        "loadedListState": "empty",
                        "loginFormSeen": True,
                        "studioOriginAfterLogin": True, "secureContext": True},
        })
        receipt = json.loads((build / "smoke/paired-signin.json").read_bytes())
        receipt["afterRestartBrowser"] = dict(receipt["browser"])
        write(build / "smoke/paired-signin.json", receipt)

    def test_inventory_records_each_native_image(self):
        output = self.directory / "build"
        images = core_pair.inventory(self.plan("linux/arm64"), self.run, "linux/arm64", output)
        inventory = json.loads((output / "inventory.json").read_bytes())
        self.assertEqual(inventory["platform"], "linux/arm64")
        self.assertEqual(inventory["package_manifest_sha256"], self.manifest_sha256)
        self.assertEqual(inventory["images"], images)
        for product in REPOSITORIES:
            self.assertEqual(images[product]["labels"], self.labels(product))
            self.assertEqual(images[product]["layers"][0],
                             self.foundations[product]["children"]["linux/arm64"]["layers"][0])
        self.assertEqual(sorted(path.relative_to(output).as_posix() for path in output.rglob("*") if path.is_file()), [
            "bake-metadata.json", "inventory.json", "provenance.json", "server-locks/nuplane.lock.json",
            "server-locks/packages.lock.json", "server.oci.tar", "studio-nuplane.lock.json", "studio.oci.tar"])

    def test_inventory_refuses_foreign_or_mislabelled_images(self):
        server, studio = (self.foundations[product]["reference"] for product in ("server", "studio"))
        cases = [
            ({"image_platform": "linux/amd64"}, "server image is linux/amd64, expected linux/arm64"),
            ({"labels": {"org.opencontainers.image.revision": "c" * 40}}, "label org.opencontainers.image.revision"),
            ({"labels": {"io.elsaworkflows.package-run": "999.1"}}, "label io.elsaworkflows.package-run"),
            ({"labels": {"io.elsaworkflows.package-manifest-sha256": "0" * 64}},
             "label io.elsaworkflows.package-manifest-sha256"),
            ({"labels": {"org.opencontainers.image.base.name": studio}}, "server image label org.opencontainers"),
            ({"labels": {"org.opencontainers.image.base.name": server}}, "studio image label org.opencontainers"),
            ({"base": b"another Foundation"}, "does not start with the layers of its pinned Foundation"),
            ({"children": {"server": "sha256:" + "0" * 64}}, "server plan did not read its Foundation"),
        ]
        for change, message in cases:
            with self.subTest(message=message):
                output = self.directory / "build"
                self.assertFails(message, core_pair.inventory, self.plan("linux/arm64", **change), self.run,
                                 "linux/arm64", output)
                self.assertFalse(output.exists())
                self.assertEqual(list(self.directory.glob(".core-build-*")), [])
        self.assertFails("another platform or package run", core_pair.inventory, self.plan("linux/arm64"), self.run,
                         "linux/amd64", self.directory / "build-wrong")

    def test_pair_joins_children_and_records_the_pair(self):
        builds = self.builds()
        output = self.directory / "pair"
        receipt = core_pair.pair(self.run, builds, output, self.manifest_sha256)
        self.assertEqual(json.loads((output / "core-pair.json").read_bytes()), receipt)
        self.assertEqual((receipt["source_sha"], receipt["package_run_id"], receipt["studio_version"],
                          receipt["server_versions_run_id"], receipt["package_manifest_sha256"],
                          receipt["server_builder_sdk"], receipt["foundation_runtime_base"]),
                         (SOURCE_SHA, RUN_ID, STUDIO_VERSION, "654", self.manifest_sha256,
                          self.pin["server_builder_sdk"], self.pin["foundation_runtime_base"]))
        self.assertEqual(receipt["inventories"], {"server": ["Elsa.Root 4.0.0-test.1", "Dep 1.0.0"],
                                                  "studio": [f"Elsa.Studio.Workflows {STUDIO_VERSION}"]})
        for product in REPOSITORIES:
            with self.subTest(product=product):
                record = receipt["products"][product]
                self.assertEqual(record["foundation"], self.foundations[product]["reference"])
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
                                 f"core-{product}-{STUDIO_VERSION}")
        self.assertFalse((output / "core-server").exists())
        self.assertEqual(sorted(path.name for path in output.iterdir()), [
            "core-pair.json", "core-server.oci.tar", "core-studio.oci.tar", "provenance", "server-nuplane.lock.json",
            "server-packages.lock.json", "studio-nuplane.lock.json"])
        for build in builds:
            arch = json.loads((build / "inventory.json").read_bytes())["platform"].split("/")[1]
            self.assertEqual(sorted(path.name for path in (output / "provenance" / arch).iterdir()),
                             ["paired-signin.json", "server-smoke.json", "studio-smoke.json"])
            for product in REPOSITORIES:
                self.assertEqual((output / "provenance" / arch / f"{product}-smoke.json").read_bytes(),
                                 (build / "smoke" / f"{product}.json").read_bytes())
            self.assertEqual((output / "provenance" / arch / "paired-signin.json").read_bytes(),
                             (build / "smoke/paired-signin.json").read_bytes())

    def test_pair_requires_core_smokes_of_the_inventoried_images(self):
        other = "sha256:" + "9" * 64
        cases = [
            ({"server": {"imageId": other}}, "linux/amd64 server smoke tested"),
            ({"studio": {"imageId": other}}, "linux/amd64 studio smoke tested"),
            ({"server": {"network": "internal"}}, "server smoke did not run with networking disabled"),
            ({"studio": {"network": "bridge"}}, "studio smoke did not run with networking disabled"),
            ({"server": {"core": None}}, "server smoke did not check the Core profile"),
            ({"server": {"identity": None}}, "server smoke did not check the sign-in the matching Studio needs"),
            ({"server": {"identity": {"bootstrapPath": "/_elsa/identity/bootstrap", "provider": "aspnetcore-identity",
                                      "signedInSession": "anonymous"}}},
             "server smoke did not check the sign-in the matching Studio needs"),
            ({"server": {"identity": {"bootstrapPath": "/elsewhere", "provider": "aspnetcore-identity",
                                      "signedInSession": "authenticated"}}},
             "server smoke did not check the sign-in the matching Studio needs"),
            ({"server": {"identity": {"bootstrapPath": "/_elsa/identity/bootstrap", "provider": "",
                                      "signedInSession": "authenticated"}}},
             "server smoke did not check the sign-in the matching Studio needs"),
            ({"studio": {"profile": "essentials"}}, "studio smoke did not check the Core profile"),
            ({"studio": {"platform": "linux/arm64"}}, "studio smoke did not check the Core profile"),
            ({"studio": {"demo": {}}}, "studio smoke did not check the Core profile"),
        ]
        for change, message in cases:
            with self.subTest(message=message):
                builds = self.builds()
                inventory = json.loads((builds[0] / "inventory.json").read_bytes())
                self.smoke(builds[0], inventory["platform"], inventory["images"], change.get("server"),
                           change.get("studio"))
                output = self.directory / "pair"
                self.assertFails(message, core_pair.pair, self.run, builds, output, self.manifest_sha256)
                self.assertFalse(output.exists())
        builds = self.builds()
        (builds[1] / "smoke/studio.json").unlink()
        with self.assertRaises(OSError):
            core_pair.pair(self.run, builds, self.directory / "pair", self.manifest_sha256)
        self.assertEqual(list(self.directory.glob(".core-pair-*")), [])

    def test_paired_signin_requires_both_inventoried_images_and_normal_auth(self):
        builds = self.builds()
        build = builds[0]
        entry = json.loads((build / "inventory.json").read_bytes())
        path = build / "smoke/paired-signin.json"
        original = json.loads(path.read_bytes())
        cases = [
            ("serverImageId", "sha256:" + "9" * 64, "wrong server image"),
            ("studioImageId", "sha256:" + "9" * 64, "wrong studio image"),
            ("platform", "linux/arm64", "wrong platform"),
            ("source_sha", "c" * 40, "wrong source_sha"),
            ("studioAuthentication", "disabled", "wrong studioAuthentication"),
            ("browser.sessionStatus", "anonymous", "paired browser sign-in did not pass"),
            ("afterRestartBrowser.tokenStatus", 500, "paired browser sign-in did not pass"),
            ("browser.loadedListState", "rows", "paired browser sign-in did not pass"),
            ("browser.definitionsListPath", "/design/workflows/definitions/unrelated",
             "paired browser sign-in did not pass"),
            ("fixture.serverAllowedReturnUrlOrigin", "http://elsewhere", "fixture changed the auth contract"),
            ("fixture.signingKey", "missing", "fixture changed the auth contract"),
            ("fixture.encryptionKey", "missing", "fixture changed the auth contract"),
            ("serverRestarted", False, "did not prove a Server restart"),
        ]
        for field, value, message in cases:
            with self.subTest(field=field):
                changed = json.loads(json.dumps(original))
                target = changed
                parts = field.split(".")
                for part in parts[:-1]:
                    target = target[part]
                target[parts[-1]] = value
                write(path, changed)
                self.assertFails(message, core_pair.check_paired_signin, build, entry)
        path.unlink()
        with self.assertRaises(OSError):
            core_pair.pair(self.run, builds, self.directory / "pair", self.manifest_sha256)
        self.assertFalse((self.directory / "pair").exists())

    def test_paired_signin_accepts_the_exact_paged_collection_route(self):
        build = self.builds()[0]
        entry = json.loads((build / "inventory.json").read_bytes())
        path = build / "smoke/paired-signin.json"
        receipt = json.loads(path.read_bytes())
        receipt["browser"]["definitionsListPath"] = "/design/workflows/definitions/page"
        write(path, receipt)
        self.assertEqual(core_pair.check_paired_signin(build, entry), receipt)

    def test_pair_requires_identical_resolutions(self):
        for lock, contents in (("nuplane.lock.json", SERVER_LOCK), ("packages.lock.json", RESTORE_LOCK)):
            with self.subTest(lock=lock):
                builds = self.builds()
                write(builds[1] / "server-locks" / lock, {"changed": True})
                self.assertFails(f"Server {lock} differs", core_pair.pair, self.run, builds, self.directory / "a", self.manifest_sha256)
                self.assertFalse((self.directory / "a").exists())
                # The online lock the manifest pins cannot be swapped to match changed builds.
                write(self.run / "online-locks" / lock, {"changed": True})
                write(builds[0] / "server-locks" / lock, {"changed": True})
                self.assertFails(f"online {lock} differs from the one the package-run manifest pins",
                                 core_pair.pair, self.run, builds, self.directory / "a", self.manifest_sha256)
                write(self.run / "online-locks" / lock, contents)
        builds = self.builds()
        write(builds[1] / "studio-nuplane.lock.json", {"packages": []})
        self.assertFails("Studio nuplane.lock.json differs", core_pair.pair, self.run, builds, self.directory / "b", self.manifest_sha256)

    def test_pair_holds_the_studio_lock_to_the_pinned_packages(self):
        """The Studio lock travels in the build artifacts, and the receipt's Studio inventory comes from it."""
        entry = STUDIO_LOCK["packages"][0]
        cases = [
            ([{**entry, "id": "Totally.Other"}], "Studio lock names Totally.Other"),
            ([{**entry, "version": "9.9.9"}], "Studio lock names Elsa.Studio.Workflows 9.9.9"),
            ([{**entry, "hash": "sha512:" + "A" * 86 + "=="}], "not the pinned package's SHA-512"),
            ([entry, entry], "does not pin once"),
            ([], "omits pinned Studio packages"),
        ]
        for packages, message in cases:
            with self.subTest(message=message):
                builds = self.builds()
                for build in builds:
                    write(build / "studio-nuplane.lock.json", {"packages": packages})
                output = self.directory / "pair"
                self.assertFails(message, core_pair.pair, self.run, builds, output, self.manifest_sha256)
                self.assertFalse(output.exists())
        # The package-run artifact cannot carry other Studio bytes than the manifest pins.
        (self.run / "studio" / STUDIO_ARCHIVE).write_bytes(b"other package")
        self.assertFails("differs from the package-run manifest", core_pair.pair, self.run, self.builds(),
                         self.directory / "pair", self.manifest_sha256)
        self.assertEqual(list(self.directory.glob(".core-pair-*")), [])

    def test_pair_requires_one_build_per_platform_from_this_run(self):
        builds = self.builds()
        self.assertFails("one build per platform", core_pair.pair, self.run, [builds[0], builds[0]],
                         self.directory / "a", self.manifest_sha256)
        for pin in ("0" * 64, "", None):
            self.assertFails("does not match the pinned SHA-256", core_pair.pair, self.run, builds,
                             self.directory / "b", pin)
        inventory = json.loads((builds[1] / "inventory.json").read_bytes())
        write(builds[1] / "inventory.json", {**inventory, "package_run_id": "999.1"})
        self.assertFails("linux/arm64 build belongs to another package run", core_pair.pair, self.run, builds,
                         self.directory / "c", self.manifest_sha256)

    def test_pair_refuses_an_archive_swapped_after_inventory(self):
        builds = self.builds()
        image_archive(builds[0] / "studio.oci.tar", "linux/amd64", payload=b"another image",
                      labels=self.labels("studio"), base_payloads=[foundation_payload("studio", "linux/amd64")])
        self.assertFails("is not the inventoried image", core_pair.pair, self.run, builds, self.directory / "a", self.manifest_sha256)
        self.assertFalse((self.directory / "a").exists())
        self.assertEqual(list(self.directory.glob(".core-pair-*")), [])

    def test_pair_refuses_an_inventory_config_the_archive_lacks(self):
        """A smoke may name the image by its config digest, so the inventory's config must be the archive's."""
        builds = self.builds()
        inventory = json.loads((builds[0] / "inventory.json").read_bytes())
        inventory["images"]["server"]["config"] = "sha256:" + "9" * 64
        write(builds[0] / "inventory.json", inventory)
        self.smoke(builds[0], inventory["platform"], inventory["images"])
        output = self.directory / "pair"
        self.assertFails("joined server child for linux/amd64 is not the inventoried image", core_pair.pair,
                         self.run, builds, output, self.manifest_sha256)
        self.assertFalse(output.exists())

    def test_pair_rechecks_an_archive_swapped_with_its_inventory(self):
        """inventory.json and the smoke results travel in the same artifact as the archive, so pair checks the joined
        child itself."""
        foundation = foundation_payload("studio", "linux/arm64")
        cases = [({"labels": None, "base_payloads": [foundation]}, "studio image label"),
                 ({"labels": self.labels("studio"), "base_payloads": [b"another base"]},
                  "studio image does not start with the layers of its pinned Foundation")]
        for number, (change, message) in enumerate(cases):
            with self.subTest(message=message):
                builds = self.builds()
                archive = builds[1] / "studio.oci.tar"
                image_archive(archive, "linux/arm64", payload=b"swapped", **change)
                inventory = json.loads((builds[1] / "inventory.json").read_bytes())
                inventory["images"]["studio"] = oci_layout.describe(archive)
                write(builds[1] / "inventory.json", inventory)
                self.smoke(builds[1], "linux/arm64", inventory["images"])
                output = self.directory / f"swapped-{number}"
                self.assertFails(message, core_pair.pair, self.run, builds, output, self.manifest_sha256)
                self.assertFalse(output.exists())


if __name__ == "__main__":
    unittest.main()

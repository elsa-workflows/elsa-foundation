"""Plan and provenance tests using synthetic packages, with optional Buildx parsing."""

import json
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import tempfile
import unittest
import zipfile

import oci_layout
from plan_core_pair import NO_ATTESTATIONS, PLATFORMS, ROOT, SERVER, STUDIO, VERSIONS, file_digest, write_json
from test_oci_layout import image_archive

PLANNER = Path(__file__).with_name("plan_core_pair.py").resolve()
VERSION = "4.0.0-test.1"


class CorePairPlanTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.directory = Path(temp.name)
        self.manifest = self.directory / "run.json"
        self.output = self.directory / "plan"
        self.revision = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()

        assembler = runpy.run_path(str(ROOT / SERVER / "prepare.py"))
        roots = assembler["expand_pack_references"](ROOT / SERVER / "core/packages.txt", ROOT / SERVER / "packs")
        entries = [assembler["ROOT_LINE"].fullmatch(line).groups() for line, _ in roots]
        self.server = {package: version or VERSION for package, version in entries}
        self.studio = (ROOT / STUDIO / "core/packages.txt").read_text().split()
        props = self.directory / VERSIONS
        props.parent.mkdir()
        props.write_text("<Project>" + "".join(
            f"""<PropertyGroup Condition="'$(MSBuildProjectName)' == '{package}'">
            <ElsaComputedPackageVersion>{VERSION}</ElsaComputedPackageVersion></PropertyGroup>"""
            for package, pin in entries if pin is None
        ) + "</Project>")
        files = {VERSIONS: file_digest(props)}
        for path, packages in (("server/feed", self.server), ("studio", dict.fromkeys(self.studio, VERSION))):
            (self.directory / path).mkdir()
            for package, version in packages.items():
                name = f"{path}/{package}.{version}.nupkg"
                archive_path = self.directory / name
                with zipfile.ZipFile(archive_path, "w") as archive:
                    archive.writestr(f"{package}.nuspec", f"<package><metadata><id>{package}</id>"
                                     f"<version>{version}</version></metadata></package>")
                files[name] = file_digest(archive_path)
        self.pin = {
            "source_sha": self.revision,
            "package_run_id": "fixture.42.1",
            "studio_version": VERSION,
            "server_foundation": "elsaworkflows/elsa-foundation-host@sha256:" + "1" * 64,
            "server_builder_sdk": "mcr.microsoft.com/dotnet/sdk@sha256:" + "3" * 64,
            "studio_foundation": "elsaworkflows/elsa-studio-foundation@sha256:" + "2" * 64,
            "files": files,
        }

    def invoke(self, platform="linux/amd64", error=None, digest=None, layouts=None):
        write_json(self.manifest, self.pin)
        result = subprocess.run(
            [sys.executable, PLANNER, "--manifest", self.manifest,
             "--manifest-sha256", digest or file_digest(self.manifest),
             "--platform", platform, "--output", self.output,
             *(["--foundation-layouts", layouts] if layouts else [])], capture_output=True, text=True,
        )
        if error is None:
            self.assertEqual(result.returncode, 0, result.stderr)
        else:
            self.assertNotEqual(result.returncode, 0)
            self.assertIn(error, result.stderr)
            self.assertFalse(self.output.exists())

    def test_plan_and_provenance_match_for_both_platforms(self):
        for platform in ("linux/amd64", "linux/arm64"):
            with self.subTest(platform=platform):
                self.output = self.directory / platform.split("/")[1]
                self.invoke(platform)
                bake = json.loads((self.output / "bake.json").read_bytes())
                provenance = json.loads((self.output / "provenance.json").read_bytes())
                self.assertEqual(bake["group"]["default"]["targets"], ["server-locks", "server", "studio"])
                self.assertEqual(provenance["source_sha"], self.revision)
                self.assertEqual(provenance["package_run_id"], self.pin["package_run_id"])
                self.assertEqual(provenance["platform"], platform)
                self.assertEqual(provenance["server_builder_sdk"], self.pin["server_builder_sdk"])
                builder = bake["target"]["server-builder"]["dockerfile"]
                self.assertIn(f'FROM {self.pin["server_builder_sdk"]}\n',
                              (self.output / "source" / builder).read_text())
                self.assertEqual(provenance["package_manifest_sha256"], file_digest(self.manifest))
                self.assertEqual({entry["id"]: entry["version"] for entry in provenance["server_package_roots"]},
                                 self.server)
                self.assertEqual([entry["id"] for entry in provenance["studio_package_lock"]], self.studio)
                self.assertEqual({entry["feed"] for entry in provenance["studio_package_lock"]},
                                 {"studio-core-packages"})
                for product in ("server", "studio"):
                    target = bake["target"][product]
                    self.assertEqual(target["platforms"], [platform])
                    self.assertEqual(target["network"], "none")
                    self.assertEqual(target["args"]["FOUNDATION_IMAGE"], self.pin[f"{product}_foundation"])
                    self.assertEqual(target["labels"]["org.opencontainers.image.revision"], self.revision)
                    self.assertEqual(target["labels"]["io.elsaworkflows.package-run"], self.pin["package_run_id"])
                    self.assertEqual(target["labels"]["io.elsaworkflows.package-manifest-sha256"],
                                     file_digest(self.manifest))
                    self.assertEqual(target["output"], [f"type=oci,dest={product}.oci.tar"])
                self.assertEqual(bake["target"]["server"]["contexts"]["profilelocks"], "target:server-locks")
                self.assertIn("elsa-profile assemble --nuget-config /package-feed/NuGet.config --locked",
                              (self.output / "server/Dockerfile").read_text())
                self.assertEqual((self.output / "studio/Dockerfile").read_bytes(),
                                 (ROOT / STUDIO / "core/Dockerfile").read_bytes())
                self.assertEqual(provenance["build_input_sha256"], {
                    path.relative_to(self.output).as_posix(): file_digest(path)
                    for path in self.output.rglob("*") if path.is_file() and path.name != "provenance.json"
                })

    def test_rejects_mismatched_manifest_and_package_bytes(self):
        self.invoke(error="manifest does not match", digest="0" * 64)
        selected = f"studio/{self.studio[0]}.{VERSION}.nupkg"
        with zipfile.ZipFile(self.directory / selected, "a") as archive:
            archive.writestr("run-receipt.txt", "a different package run")
        self.invoke(error=f"file does not match its pin: {selected}")

    def test_rejects_missing_server_root_and_unpinned_base(self):
        package, version = next(iter(self.server.items()))
        del self.pin["files"][f"server/feed/{package}.{version}.nupkg"]
        self.invoke(error="Missing pinned Server Core package")
        for key in ("studio_foundation", "server_builder_sdk"):
            with self.subTest(key=key):
                old = self.pin[key]
                self.pin[key] = old.split("@")[0] + ":latest"
                self.invoke(error=f"{key} must be pinned by digest")
                self.pin[key] = old

    def test_rejects_a_tree_as_source_revision(self):
        self.pin["source_sha"] = subprocess.check_output(
            ["git", "rev-parse", "HEAD^{tree}"], cwd=ROOT, text=True,
        ).strip()
        self.invoke(error="source SHA must identify a Git commit")

    def foundation_layouts(self):
        """Join synthetic Foundation images per product and pin both indexes in the package run."""
        layouts = self.directory / "layouts"
        children = {}
        for product in ("server", "studio"):
            archives = []
            for platform in PLATFORMS:
                archives.append(self.directory / f"{product}-{platform.split('/')[1]}.oci.tar")
                image_archive(archives[-1], platform, payload=f"{product} {platform}".encode())
            joined = oci_layout.merge(archives, layouts / product)
            key = f"{product}_foundation"
            self.pin[key] = f"{self.pin[key].split('@')[0]}@{joined['index']}"
            children[product] = joined["children"]
        return layouts, children

    def test_plan_reads_both_foundations_from_local_layouts(self):
        layouts, children = self.foundation_layouts()
        for platform in PLATFORMS:
            with self.subTest(platform=platform):
                self.output = self.directory / platform.split("/")[1]
                self.invoke(platform, layouts=layouts)
                bake = json.loads((self.output / "bake.json").read_bytes())
                provenance = json.loads((self.output / "provenance.json").read_bytes())
                self.assertEqual(provenance["foundation_children"], {
                    product: children[product][platform]["manifest"] for product in ("server", "studio")})
                for product, targets in (("server", ("server-builder", "server-locks", "server")),
                                         ("studio", ("studio",))):
                    reference = self.pin[f"{product}_foundation"]
                    layout = f"oci-layout://{(layouts / product).resolve()}@{reference.split('@')[1]}"
                    for name in targets:
                        self.assertEqual(bake["target"][name]["contexts"][reference], layout)
                self.assertEqual(bake["target"]["server"]["contexts"]["profilelocks"], "target:server-locks")
                for name, target in bake["target"].items():
                    self.assertEqual(target["attest"], NO_ATTESTATIONS, name)

    def test_plan_without_layouts_names_no_local_foundations(self):
        self.invoke()
        bake = json.loads((self.output / "bake.json").read_bytes())
        self.assertNotIn("foundation_children", json.loads((self.output / "provenance.json").read_bytes()))
        self.assertNotIn("contexts", bake["target"]["studio"])
        self.assertFalse(any(value.startswith("oci-layout://") for target in bake["target"].values()
                             for value in target.get("contexts", {}).values()))

    def test_plan_refuses_layouts_without_the_pinned_index(self):
        layouts, _ = self.foundation_layouts()
        self.pin["studio_foundation"] = "elsaworkflows/elsa-studio-foundation@sha256:" + "2" * 64
        self.invoke(error="does not hold the pinned index", layouts=layouts)
        self.invoke(error="Not an OCI image layout", layouts=self.directory / "missing")

    def test_print_buildx_plan_without_building(self):
        if not shutil.which("docker") or subprocess.run(
            ["docker", "buildx", "version"], capture_output=True,
        ).returncode:
            self.skipTest("Docker Buildx is unavailable")
        for platform in ("linux/amd64", "linux/arm64"):
            with self.subTest(platform=platform):
                self.output = self.directory / platform.split("/")[1]
                self.invoke(platform)
                result = subprocess.run(["docker", "buildx", "bake", "-f", "bake.json", "--print"],
                                        cwd=self.output, capture_output=True, text=True)
                self.assertEqual(result.returncode, 0, result.stderr)
                targets = json.loads(result.stdout)["target"]
                self.assertEqual(targets["server"]["contexts"]["profilelocks"], "target:server-locks")
                self.assertEqual(targets["server-locks"]["target"], "locks")
                self.assertEqual(targets["server-locks"]["output"], [{"type": "local", "dest": "server-locks"}])
                for product in ("server", "studio"):
                    self.assertEqual(targets[product]["platforms"], [platform])
                    self.assertEqual(targets[product]["network"], "none")
                    self.assertEqual(targets[product]["output"], [{"type": "oci", "dest": f"{product}.oci.tar"}])
                self.assertFalse(any(self.output.glob("*.oci.tar")))
        layouts, _ = self.foundation_layouts()
        self.output = self.directory / "with-layouts"
        self.invoke("linux/arm64", layouts=layouts)
        result = subprocess.run(["docker", "buildx", "bake", "-f", "bake.json", "--print"],
                                cwd=self.output, capture_output=True, text=True)
        self.assertEqual(result.returncode, 0, result.stderr)
        targets = json.loads(result.stdout)["target"]
        for product, names in (("server", ("server-builder", "server-locks", "server")), ("studio", ("studio",))):
            reference = self.pin[f"{product}_foundation"]
            for name in names:
                self.assertEqual(targets[name]["contexts"][reference],
                                 f"oci-layout://{(layouts / product).resolve()}@{reference.split('@')[1]}")


if __name__ == "__main__":
    unittest.main()

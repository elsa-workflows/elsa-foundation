"""Package-run tests. resolve-feed drives the real profile assembler with a simulated dotnet restore."""

import base64
import hashlib
import io
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
from unittest import mock
import xml.etree.ElementTree as ET
import zipfile

import core_package_run
import plan_core_pair
from test_oci_layout import partial_move

ROOT = plan_core_pair.ROOT
SOURCE_SHA = "a" * 40
STUDIO_VERSION = "4.0.0-core.7"
PINS = {
    "source_sha": SOURCE_SHA,
    "package_run_id": "123.1",
    "studio_version": STUDIO_VERSION,
    "server_foundation": "elsaworkflows/elsa-foundation-host@sha256:" + "1" * 64,
    "studio_foundation": "elsaworkflows/elsa-studio-foundation@sha256:" + "2" * 64,
    "server_builder_sdk": "mcr.microsoft.com/dotnet/sdk@sha256:" + "3" * 64,
    "foundation_runtime_base": "mcr.microsoft.com/dotnet/aspnet@sha256:" + "4" * 64,
    "server_versions_run_id": "456",
    "server_versions_artifact_id": "789",
    "server_versions_artifact_sha256": "5" * 64,
}

# A module that is the real assembler with its process runner, tool directory and Foundation files replaced.
# The simulated restore writes what `dotnet restore --packages DIR --lock-file-path LOCK` would.
ASSEMBLER = '''
import json as _json
from pathlib import Path as _Path
exec(compile(_Path({real!r}).read_text(encoding="utf-8"), {real!r}, "exec"))
TOOL_DIRECTORY = _Path({tool!r})
FOUNDATION_DIRECTORY = TOOL_DIRECTORY / "foundation"
RESTORE = _json.loads(_Path({restore!r}).read_text(encoding="utf-8"))
COMMANDS = []
CONFIGS = []


def foundation_hashes():
    return {{}}


def run(command, **kwargs):
    COMMANDS.append(command)
    CONFIGS.append(_Path(command[command.index("--configfile") + 1]).read_bytes())
    project = _Path(command[2])
    packages = _Path(command[command.index("--packages") + 1])
    lock = _Path(command[command.index("--lock-file-path") + 1])
    assert "--locked-mode" not in command
    libraries = {{}}
    for identity, content in RESTORE["archives"].items():
        package_id, version = identity.split("/")
        path = f"{{package_id.lower()}}/{{version.lower()}}"
        directory = packages / path
        directory.mkdir(parents=True)
        name = f"{{package_id.lower()}}.{{version.lower()}}.nupkg"
        (directory / name).write_bytes(bytes.fromhex(content))
        (directory / (name + ".sha512")).write_text(RESTORE["sha512"].get(identity) or base64.b64encode(
            hashlib.sha512(bytes.fromhex(content)).digest()).decode("ascii"), encoding="ascii")
        libraries[identity] = {{"type": "package", "path": path}}
    libraries.update(RESTORE.get("extra_libraries", {{}}))
    (project.parent / "obj").mkdir()
    (project.parent / "obj" / "project.assets.json").write_text(_json.dumps({{
        "targets": {{"net10.0": {{identity: {{}} for identity in RESTORE["archives"]}}}},
        "libraries": libraries,
    }}), encoding="utf-8")
    lock.write_text(_json.dumps({{"version": 1, "restored": sorted(RESTORE["archives"])}}), encoding="utf-8")
'''


def nupkg(package_id, version, commit=""):
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, "w") as archive:
        archive.writestr(f"{package_id}.nuspec", f"<package><metadata><id>{package_id}</id>"
                         f'<version>{version}</version><repository commit="{commit}"/></metadata></package>')
    return buffer.getvalue()


class CorePackageRunTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.directory = Path(temp.name)

    def assertFails(self, message, call, *args, **kwargs):
        with self.assertRaises(ValueError) as raised:
            call(*args, **kwargs)
        self.assertIn(message, str(raised.exception))

    # resolve-feed

    def assembler(self, archives, sha512=None, extra_libraries=None, name="case"):
        """A tool directory holding a Foundation that shares Host.Shared, and a Core-like profile."""
        root = self.directory / name
        tool = root / "tool"
        foundation = tool / "foundation"
        foundation.mkdir(parents=True)
        shutil.copyfile(ROOT / "NuGet.config", tool / "NuGet.config")
        (tool / "package-versions.props").write_text(
            "<Project><PropertyGroup Condition=\"'$(MSBuildProjectName)' == 'Elsa.Root'\">"
            "<ElsaComputedPackageVersion>4.0.0-test.1</ElsaComputedPackageVersion></PropertyGroup></Project>")
        (foundation / "Elsa.Foundation.Host.deps.json").write_text(json.dumps(
            {"libraries": {"Host.Shared/3.0.0": {"type": "package"}}}))
        (foundation / "appsettings.json").write_text(json.dumps(
            {"Nuplane": {"Setup": {}, "Loading": {}, "HostProvidedPackages": ["Host.Shared"]}}))
        (foundation / "appsettings.Production.json").write_text("{}")
        (tool / "packs").mkdir()
        profile = root / "profile"
        profile.mkdir()
        (profile / "packages.txt").write_text("# roots\nElsa.Root\nThird.Party [2.0.0]\n")
        restore = root / "restore.json"
        restore.write_text(json.dumps({"archives": {identity: content.hex() for identity, content in archives.items()},
                                       "sha512": sha512 or {}, "extra_libraries": extra_libraries or {}}))
        module = root / "elsa-profile"
        module.write_text(ASSEMBLER.format(real=str(ROOT / plan_core_pair.SERVER / "prepare.py"),
                                           tool=str(tool), restore=str(restore)))
        return module, profile

    def archives(self):
        return {identity: nupkg(*identity.split("/"))
                for identity in ("Elsa.Root/4.0.0-test.1", "Third.Party/2.0.0", "Dep.Transitive/1.2.3",
                                 "Host.Shared/3.0.0")}

    def packages_artifact(self, module, archives, *, affected=("Elsa.Root",), commit=SOURCE_SHA, props=None):
        output = module.parent / "packages.zip"
        with zipfile.ZipFile(output, "w") as archive:
            archive.writestr("computation.json", json.dumps({
                "commit": commit, "affected": list(affected),
                "packages": [{"package_id": name, "path": "src/Elsa.Root.csproj"} for name in affected],
            }))
            archive.writestr("package-versions.props", (module.parent / "tool/package-versions.props").read_bytes()
                             if props is None else props)
            for name, content in archives.items():
                archive.writestr(f"nuget/{name}.nupkg", content)
        return output

    def test_resolve_feed_uses_exact_artifact_mapping_and_rejects_replaced_bytes(self):
        archives = self.archives()
        identity = "Elsa.Root/4.0.0-test.1"
        exact = nupkg("Elsa.Root", "4.0.0-test.1", SOURCE_SHA)
        archives[identity] = exact
        module, profile = self.assembler(archives)
        config = module.parent / "tool/NuGet.config"
        tree = ET.parse(config)
        upstream = tree.find("packageSourceMapping/packageSource[@key='Elsa 4 Preview']")
        ET.SubElement(upstream, "package", pattern="ELSA.ROOT")
        tree.write(config)
        artifact = self.packages_artifact(module, {"Elsa.Root.4.0.0-test.1": exact})
        output = self.directory / "resolved"
        assembler = core_package_run.load_assembler(module)
        with mock.patch.object(core_package_run, "load_assembler", return_value=assembler):
            core_package_run.resolve_feed(module, profile, output, artifact,
                                          core_package_run.sha256(artifact), SOURCE_SHA)
        [contents] = assembler.CONFIGS
        mappings = ET.fromstring(contents).find("packageSourceMapping")
        local = mappings.find("packageSource[@key='Selected Packages artifact']")
        self.assertEqual([entry.get("pattern") for entry in local], ["elsa.root"])
        upstream = mappings.find("packageSource[@key='Elsa 4 Preview']")
        patterns = {entry.get("pattern") for entry in upstream}
        self.assertIn("Elsa.*", patterns)
        self.assertNotIn("ELSA.ROOT", patterns)
        self.assertIsNotNone(mappings.find("packageSource[@key='nuget.org']/package[@pattern='*']"))
        self.assertEqual((output / "feed/elsa.root.4.0.0-test.1.nupkg").read_bytes(), exact)

        archives[identity] = nupkg("Elsa.Root", "4.0.0-test.1")
        module, profile = self.assembler(archives, name="replaced")
        refused = self.directory / "refused"
        self.assertFails("differs from the selected Packages archive", core_package_run.resolve_feed, module,
                         profile, refused, artifact, core_package_run.sha256(artifact), SOURCE_SHA)
        self.assertFalse(refused.exists())

    def test_selected_package_validates_computed_alias_and_package_identity(self):
        module, _ = self.assembler(self.archives())
        assembler = core_package_run.load_assembler(module)
        name, version = "tool-alias", "4.0.0-test.1"
        exact = nupkg(name, version, SOURCE_SHA)
        archive_name = f"{name}.{version}"
        archive = self.packages_artifact(module, {archive_name: exact}, affected=(name,))
        self.assertFails("pinned SHA-256", core_package_run.stage_packages, assembler, archive, "0" * 64,
                         SOURCE_SHA, self.directory / "bad-digest")
        supplied = core_package_run.stage_packages(assembler, archive, core_package_run.sha256(archive),
                                                  SOURCE_SHA, self.directory / "alias")
        self.assertEqual(supplied, {name: (version, hashlib.sha256(exact).hexdigest())})
        cases = [
            ({archive_name: exact}, {"commit": "b" * 40}, "resolver source and version pins"),
            ({archive_name: exact}, {"props": b"different"}, "resolver source and version pins"),
            ({archive_name: nupkg(name, version)}, {}, "computed package identity and source"),
            ({archive_name: nupkg(name, "4.0.0", SOURCE_SHA)}, {}, "computed package identity and source"),
            ({archive_name: exact, archive_name.upper(): exact}, {}, "archive repeats"),
            ({}, {}, "differ from the affected set"),
        ]
        for index, (archives, options, message) in enumerate(cases):
            with self.subTest(message=message):
                archive = self.packages_artifact(module, archives, affected=(name,), **options)
                self.assertFails(message, core_package_run.stage_packages, assembler, archive,
                                 core_package_run.sha256(archive), SOURCE_SHA, self.directory / f"bad-{index}")

    def test_resolve_feed_keeps_every_restored_archive_and_the_online_locks(self):
        archives = self.archives()
        module, profile = self.assembler(archives)
        output = self.directory / "resolved"
        packages = core_package_run.resolve_feed(module, profile, output)
        self.assertEqual({f"{entry['id']}/{entry['version']}" for entry in packages}, set(archives))
        # The Foundation provides Host.Shared, so the runtime lock leaves it out. The offline restore still needs it.
        self.assertEqual(sorted(path.name for path in (output / "feed").iterdir()), sorted(
            f"{identity.split('/')[0].lower()}.{identity.split('/')[1].lower()}.nupkg" for identity in archives))
        runtime = json.loads((output / "locks/nuplane.lock.json").read_bytes())
        self.assertEqual({entry["id"] for entry in runtime["packages"]}, {"Elsa.Root", "Third.Party", "Dep.Transitive"})
        self.assertEqual(json.loads((output / "locks/packages.lock.json").read_bytes())["restored"], sorted(archives))
        self.assertEqual(json.loads((output / "feed.json").read_bytes()), {"packages": packages})
        for entry in packages:
            name = f"{entry['id'].lower()}.{entry['version'].lower()}.nupkg"
            self.assertEqual(entry["sha256"], plan_core_pair.file_digest(output / "feed" / name))

    def test_resolve_feed_leaves_no_output_when_its_copy_fails(self):
        module, profile = self.assembler(self.archives())
        output = self.directory / "mount" / "server"
        with mock.patch.object(shutil, "move", partial_move), self.assertRaises(OSError):
            core_package_run.resolve_feed(module, profile, output)
        self.assertEqual(list(output.parent.iterdir()), [])

    def test_resolve_feed_runs_one_online_restore_from_the_profile(self):
        module, profile = self.assembler(self.archives())
        loaded = []
        original = core_package_run.load_assembler

        def load(path):
            loaded.append(original(path))
            return loaded[-1]

        core_package_run.load_assembler = load
        self.addCleanup(setattr, core_package_run, "load_assembler", original)
        before = Path.cwd()
        core_package_run.resolve_feed(module, profile, self.directory / "resolved")
        self.assertEqual(Path.cwd(), before)
        [command] = loaded[0].COMMANDS
        self.assertEqual(command[:2], ["dotnet", "restore"])
        self.assertIn("-p:RestoreEnablePackagePruning=false", command)
        config = Path(command[command.index("--configfile") + 1])
        self.assertEqual(config.name, "NuGet.config")
        self.assertEqual(config.parent, Path(command[command.index("--packages") + 1]).parent)

    def test_resolve_feed_refuses_changed_archives_and_project_libraries(self):
        archives = self.archives()
        # The assembler checks the archives it stages. The feed check covers the ones the Foundation provides.
        module, profile = self.assembler(archives, sha512={"Dep.Transitive/1.2.3": "AAAA"}, name="staged")
        self.assertFails("differs from the restored archive hash", core_package_run.resolve_feed, module, profile,
                         self.directory / "first")
        self.assertFalse((self.directory / "first").exists())
        module, profile = self.assembler(archives, sha512={"Host.Shared/3.0.0": "AAAA"}, name="shared")
        self.assertFails("differs from the SHA-512", core_package_run.resolve_feed, module, profile,
                         self.directory / "second")
        self.assertFalse((self.directory / "second").exists())
        module, profile = self.assembler(archives, extra_libraries={"Local/1.0.0": {"type": "project", "path": "x"}},
                                         name="project")
        self.assertFails("Unexpected project library", core_package_run.resolve_feed, module, profile,
                         self.directory / "third")

    def test_resolve_feed_hook_matches_the_real_assembler(self):
        """resolve-feed keeps the directory the assembler restores into. Fail if the assembler stops using one."""
        source = (ROOT / plan_core_pair.SERVER / "prepare.py").read_text(encoding="utf-8")
        self.assertEqual(source.count("tempfile.TemporaryDirectory("), 1)
        self.assertIn('"--packages", str(directory / "packages")', source)
        self.assertIn('json_data(directory / "obj" / "project.assets.json")', source)
        self.assertIn('shutil.copyfile(lock, context / "packages.lock.json")', source)
        self.assertIn('shutil.copyfile(runtime_lock, context / "nuplane.lock.json")', source)

    def test_collect_feed_refuses_duplicates_and_empty_restores(self):
        packages = self.directory / "packages"
        content = nupkg("Same", "1.0.0")
        (packages / "same/1.0.0").mkdir(parents=True)
        (packages / "same/1.0.0/same.1.0.0.nupkg").write_bytes(content)
        (packages / "same/1.0.0/same.1.0.0.nupkg.sha512").write_text(
            base64.b64encode(hashlib.sha512(content).digest()).decode("ascii"))
        library = {"type": "package", "path": "same/1.0.0"}
        self.assertFails("Two restore libraries map to same.1.0.0.nupkg", core_package_run.collect_feed,
                         {"libraries": {"Same/1.0.0": library, "SAME/1.0.0": library}}, packages, self.directory / "a")
        self.assertFails("used no packages", core_package_run.collect_feed, {"libraries": {}}, packages,
                         self.directory / "b")

    # pack-studio

    def studio_profile(self, packages=("Elsa.Studio.Workflows", "Elsa.Studio.ExpressionEditors.JavaScript")):
        profile = self.directory / "studio-profile"
        profile.mkdir(exist_ok=True)
        (profile / "packages.txt").write_text("\n".join(packages) + "\n")
        return profile

    def test_pack_studio_packs_each_profile_package_at_the_run_version(self):
        profile = self.studio_profile()
        commands = []

        def run(command, check, cwd):
            commands.append(command)
            self.assertTrue(check)
            self.assertEqual(cwd, ROOT)
            version = next(part for part in command if part.startswith("-p:Version="))[len("-p:Version="):]
            folder = Path(next(part for part in command if part.startswith("-p:PackageOutputPath="))
                          [len("-p:PackageOutputPath="):])
            package_id = Path(command[2]).stem
            (folder / f"{package_id}.{version}.nupkg").write_bytes(nupkg(package_id, version))
            (folder / f"{package_id}.{version}.snupkg").write_bytes(b"symbols")

        output = self.directory / "studio"
        self.assertEqual(core_package_run.pack_studio(profile, STUDIO_VERSION, output, run=run),
                         ["Elsa.Studio.Workflows", "Elsa.Studio.ExpressionEditors.JavaScript"])
        projects = {entry["id"]: entry["project"]
                    for entry in json.loads(core_package_run.IDENTITIES.read_bytes())["packable_projects"]}
        self.assertEqual([command[2] for command in commands],
                         [str(ROOT / projects[package_id]) for package_id in
                          ("Elsa.Studio.Workflows", "Elsa.Studio.ExpressionEditors.JavaScript")])
        for command in commands:
            self.assertEqual(command[:2], ["dotnet", "pack"])
            self.assertIn(f"-p:RestoreConfigFile={ROOT / 'studio/NuGet.config'}", command)
            self.assertIn(f"-p:Version={STUDIO_VERSION}", command)
        self.assertEqual(sorted(path.name for path in output.iterdir()), [
            f"Elsa.Studio.ExpressionEditors.JavaScript.{STUDIO_VERSION}.nupkg",
            f"Elsa.Studio.Workflows.{STUDIO_VERSION}.nupkg"])

    def test_pack_studio_leaves_no_output_when_its_copy_fails(self):
        def run(command, check, cwd):
            version = next(part for part in command if part.startswith("-p:Version="))[len("-p:Version="):]
            folder = Path(next(part for part in command if part.startswith("-p:PackageOutputPath="))
                          [len("-p:PackageOutputPath="):])
            package_id = Path(command[2]).stem
            (folder / f"{package_id}.{version}.nupkg").write_bytes(nupkg(package_id, version))

        output = self.directory / "packed" / "studio"
        with mock.patch.object(shutil, "move", partial_move), self.assertRaises(OSError):
            core_package_run.pack_studio(self.studio_profile(), STUDIO_VERSION, output, run=run)
        self.assertEqual(list(output.parent.iterdir()), [])

    def test_pack_studio_refuses_unknown_packages_missing_archives_and_ranges(self):
        self.assertFails("No packable project for Not.A.Package", core_package_run.pack_studio,
                         self.studio_profile(("Not.A.Package",)), STUDIO_VERSION, self.directory / "a",
                         run=lambda *args, **kwargs: None)
        self.assertFails("Packing produced 0 archives", core_package_run.pack_studio,
                         self.studio_profile(("Elsa.Studio.Workflows",)), STUDIO_VERSION, self.directory / "b",
                         run=lambda *args, **kwargs: None)
        self.assertFalse((self.directory / "b").exists())
        self.assertFails("exact Studio package version", core_package_run.pack_studio, self.studio_profile(),
                         "[4.0.0,)", self.directory / "c", run=lambda *args, **kwargs: None)

    def test_the_real_studio_core_profile_packs_known_projects(self):
        projects = {entry["id"] for entry in json.loads(core_package_run.IDENTITIES.read_bytes())["packable_projects"]}
        packages = (core_package_run.STUDIO_PROFILE / "packages.txt").read_text().split()
        self.assertTrue(packages)
        self.assertLessEqual(set(packages), projects)

    # manifest

    def run_inputs(self):
        versions = self.directory / "package-versions.props"
        versions.write_text("<Project />")
        resolved = self.directory / "resolved"
        (resolved / "feed").mkdir(parents=True)
        (resolved / "locks").mkdir()
        for name in ("elsa.root.4.0.0-test.1.nupkg", "dep.transitive.1.2.3.nupkg"):
            (resolved / "feed" / name).write_bytes(nupkg(name, "x"))
        for lock in core_package_run.LOCKS:
            (resolved / "locks" / lock).write_text(f"{lock}\n")
        (resolved / "feed.json").write_text('{"packages": []}\n')
        studio = self.directory / "studio"
        studio.mkdir()
        for package_id in ("Elsa.Studio.Workflows", "Elsa.Studio.ExpressionEditors.JavaScript"):
            (studio / f"{package_id}.{STUDIO_VERSION}.nupkg").write_bytes(nupkg(package_id, STUDIO_VERSION))
        return versions, resolved, studio

    def test_manifest_pins_every_file_and_the_planner_accepts_it(self):
        versions, resolved, studio = self.run_inputs()
        output = self.directory / "run"
        digest = core_package_run.write_manifest(output, dict(PINS), versions, resolved, studio, self.studio_profile())
        manifest = json.loads((output / "manifest.json").read_bytes())
        self.assertEqual(digest, plan_core_pair.file_digest(output / "manifest.json"))
        self.assertEqual({key: value for key, value in manifest.items() if key not in ("files", "online_locks")}, PINS)
        self.assertEqual(manifest["online_locks"], {lock: plan_core_pair.file_digest(output / "online-locks" / lock)
                                                    for lock in core_package_run.LOCKS})
        self.assertEqual(sorted(manifest["files"]), [
            "server/feed/dep.transitive.1.2.3.nupkg", "server/feed/elsa.root.4.0.0-test.1.nupkg",
            plan_core_pair.VERSIONS, f"studio/Elsa.Studio.ExpressionEditors.JavaScript.{STUDIO_VERSION}.nupkg",
            f"studio/Elsa.Studio.Workflows.{STUDIO_VERSION}.nupkg"])
        for name, file_digest in manifest["files"].items():
            self.assertEqual(plan_core_pair.file_digest(output / name), file_digest)
        self.assertEqual(sorted(path.name for path in (output / "online-locks").iterdir()), sorted(core_package_run.LOCKS))
        self.assertTrue((output / "feed.json").is_file())
        pin = plan_core_pair.package_inputs(output / "manifest.json", digest, self.directory / "planner-inputs")
        self.assertEqual(pin["package_run_id"], PINS["package_run_id"])

    def test_manifest_refuses_unpinned_or_incomplete_runs(self):
        versions, resolved, studio = self.run_inputs()
        profile = self.studio_profile()
        output = self.directory / "run"
        cases = [
            ({"source_sha": "main"}, "full Git source SHA"),
            ({"package_run_id": "123 1"}, "Invalid package run ID"),
            ({"studio_version": "4.0.0-*"}, "exact Studio version"),
            ({"studio_foundation": "elsaworkflows/elsa-studio-foundation:latest"}, "studio_foundation must be pinned"),
            ({"server_builder_sdk": "mcr.microsoft.com/dotnet/sdk:10.0"}, "server_builder_sdk must be pinned"),
            ({"foundation_runtime_base": "mcr.microsoft.com/dotnet/aspnet:10.0"},
             "foundation_runtime_base must be pinned"),
            ({"server_versions_artifact_sha256": "unpinned"}, "artifact must be pinned"),
            ({"studio_version": "4.0.0-core.8"}, "Studio packages must be exactly"),
        ]
        for change, message in cases:
            with self.subTest(message=message):
                self.assertFails(message, core_package_run.write_manifest, output, {**PINS, **change}, versions,
                                 resolved, studio, profile)
                self.assertFalse(output.exists())
                self.assertEqual(list(self.directory.glob(".core-package-run-*")), [])
        (studio / "extra.1.0.0.nupkg").write_bytes(b"x")
        self.assertFails("Studio packages must be exactly", core_package_run.write_manifest, output, dict(PINS),
                         versions, resolved, studio, profile)
        (studio / "extra.1.0.0.nupkg").unlink()
        for archive in (resolved / "feed").iterdir():
            archive.unlink()
        self.assertFails("Server feed is empty", core_package_run.write_manifest, output, dict(PINS), versions,
                         resolved, studio, profile)

    # resolver-context

    def test_resolver_context_pins_the_builder_sdk(self):
        commit = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
        sdk = PINS["server_builder_sdk"]
        dockerfile = core_package_run.resolver_context(commit, sdk, self.directory / "context")
        self.assertEqual(dockerfile, self.directory / "context" / plan_core_pair.SERVER / "core-builder.Dockerfile")
        recipe = dockerfile.read_text()
        self.assertIn(f"\nFROM {sdk}\n", recipe)
        self.assertNotIn("FROM mcr.microsoft.com/dotnet/sdk:10.0", recipe)
        self.assertTrue((self.directory / "context" / plan_core_pair.SERVER / "prepare.py").is_file())
        self.assertFails("digest-pinned SDK", core_package_run.resolver_context, commit,
                         "mcr.microsoft.com/dotnet/sdk:10.0", self.directory / "other")
        self.assertFails("full source SHA", core_package_run.resolver_context, "HEAD", sdk, self.directory / "other")


if __name__ == "__main__":
    unittest.main()

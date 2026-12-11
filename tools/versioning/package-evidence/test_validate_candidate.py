import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
import zipfile

from collect import FINGERPRINT_ENTRY, read_nuspec, read_package, sha256
from validate_candidate import validate_staged


SOURCE = "a" * 40
APP_FINGERPRINT = "sha256:" + "f" * 64
SHARED_RANGE = '[4.0.12, 5.0.0)'
SHARED_REFERENCE = f'<dependency id="Elsa.Shared" version="{SHARED_RANGE}"/>'


class StagedCandidateTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.plan = self.root / "plan.json"
        self.staging = self.root / "staged"
        self.staging.mkdir()
        self.rows = [
            {"package_id": "Elsa.App", "project_path": "src/App.csproj", "version_line": "B",
             "version": "4.0.2", "fingerprint": APP_FINGERPRINT, "requires_build": True},
            {"package_id": "Elsa.New", "project_path": "src/New.csproj", "version_line": "B",
             "version": "4.0.0", "fingerprint": "sha256:" + "e" * 64, "requires_build": True},
            {"package_id": "Elsa.Shared", "project_path": "src/Shared.csproj", "version_line": "B",
             "version": "4.0.12", "fingerprint": "sha256:" + "d" * 64, "requires_build": False},
        ]
        self.document = {"schema_version": 1, "kind": "ga-candidate",
                         "pins": {"source_commit": SOURCE, "publish_state_revision": "b" * 40,
                                  "dependency_map_sha256": "c" * 64},
                         "approved_package_ids": [row["package_id"] for row in self.rows],
                         "packages": self.rows, "build_projects": ["src/App.csproj", "src/New.csproj"],
                         "pack_properties": "<Project/>",
                         "first_party_package_ids": ["Elsa.App", "Elsa.Excluded", "Elsa.New", "Elsa.Retired", "Elsa.Shared"]}
        self.write_plan()
        self.app = self.write_package("z-app.nupkg", self.rows[0],
            dependencies=(SHARED_REFERENCE + f'<group targetFramework="net10.0">{SHARED_REFERENCE}'
                          '<dependency id="Elsa.New" version="[4.0.0, 5.0.0)"/>'
                          '<dependency id="External.Library" version="[1.2.0, )"/></group>'))
        self.new = self.write_package("a-new.nupkg", self.rows[1])

    def write_plan(self):
        self.plan.write_text(json.dumps(self.document), encoding="utf-8")

    def write_package(self, filename, row, *, dependencies="", source=SOURCE, fingerprint=None,
                      manifest="Package.nuspec"):
        path = self.staging / filename
        if fingerprint is None:
            fingerprint = json.dumps({"schema_version": 1, "fingerprint": row["fingerprint"]})
        with zipfile.ZipFile(path, "w") as archive:
            archive.writestr(manifest, f'<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">'
                             f'<metadata><id>{row["package_id"]}</id><version>{row["version"]}</version>'
                             f'<repository commit="{source}"/><dependencies>{dependencies}</dependencies></metadata></package>')
            archive.writestr(FINGERPRINT_ENTRY, fingerprint)
            archive.writestr("lib/net10.0/Fixture.dll", "synthetic payload")
        return path

    def verify(self):
        return validate_staged(self.plan, self.staging)

    def test_exact_new_build_set_and_stable_floors_in_grouped_and_ungrouped_dependencies(self):
        receipt = self.verify()

        self.assertEqual(receipt, self.verify())
        self.assertEqual("ga-candidate-staged-packages", receipt["kind"])
        self.assertEqual(SOURCE, receipt["source_commit"])
        self.assertEqual(sha256(self.plan.read_bytes()), receipt["candidate_plan_sha256"])
        self.assertEqual([
            {"package_id": "Elsa.App", "version": "4.0.2", "name": self.app.name, "sha256": sha256(self.app.read_bytes())},
            {"package_id": "Elsa.New", "version": "4.0.0", "name": self.new.name, "sha256": sha256(self.new.read_bytes())},
        ], receipt["packages"])

    def test_existing_preview_inventory_reader_keeps_its_shape(self):
        preview = self.write_package("preview.nupkg", {**self.rows[0], "version": "4.0.2-preview"},
                                     dependencies=f'<group targetFramework=".NETStandard2.0">{SHARED_REFERENCE}</group>')
        inventory = read_package(preview)

        self.assertEqual(("Elsa.App", "4.0.2-preview", SOURCE, APP_FINGERPRINT),
                         (inventory["id"], inventory["version"], inventory["commit"], inventory["fingerprint"]))
        self.assertEqual({"netstandard2.0": [{"id": "Elsa.Shared", "version": SHARED_RANGE}]}, inventory["groups"])
        self.assertEqual(sha256(preview.read_bytes()), inventory["digest"])
        self.assertIn("lib/net10.0/Fixture.dll", {entry["path"] for entry in inventory["payload"]})

    def test_missing_package_is_refused(self):
        self.new.unlink()
        with self.assertRaisesRegex(ValueError, "Missing staged packages: Elsa.New"):
            self.verify()

    def test_a_reused_only_plan_has_an_empty_staged_set(self):
        self.document["packages"] = [self.rows[2]]
        self.document["build_projects"] = []
        self.write_plan()
        self.app.unlink()
        self.new.unlink()
        self.assertEqual([], self.verify()["packages"])

    def test_build_project_roots_must_match_only_the_new_build_rows(self):
        build_paths = list(self.document["build_projects"])
        for invalid in (None, {}, [7, build_paths[1]], [], [build_paths[0]],
                        [*build_paths, build_paths[0]], [*build_paths, self.rows[2]["project_path"]],
                        [build_paths[0], "src/Unknown.csproj"], ["src/app.csproj", build_paths[1]]):
            with self.subTest(build_projects=invalid):
                self.document["build_projects"] = invalid
                self.write_plan()
                with self.assertRaisesRegex(ValueError, "build_projects"):
                    self.verify()

        del self.document["build_projects"]
        self.write_plan()
        with self.assertRaisesRegex(ValueError, "build_projects"):
            self.verify()

        self.document["build_projects"] = list(reversed(build_paths))
        self.write_plan()
        self.assertEqual(2, len(self.verify()["packages"]))

    def test_build_projects_rejects_case_aliases_as_duplicate_roots(self):
        self.document["build_projects"].append("src/app.csproj")
        self.write_plan()
        with self.assertRaisesRegex(ValueError, "build_projects contains duplicate"):
            self.verify()

    def test_distinct_selected_ids_cannot_share_a_project_path(self):
        original_build_paths = self.document["build_projects"]
        for index in (1, 2):
            original_path = self.rows[index]["project_path"]
            for shared_build_paths in (["src/App.csproj"], ["src/App.csproj", "Src/APP.csproj"]):
                alias = shared_build_paths[-1]
                with self.subTest(package_id=self.rows[index]["package_id"], project_path=alias):
                    self.rows[index]["project_path"] = alias
                    self.document["build_projects"] = shared_build_paths if index == 1 else original_build_paths
                    self.write_plan()
                    with self.assertRaisesRegex(ValueError, "Duplicate selected project_path"):
                        self.verify()
            self.rows[index]["project_path"] = original_path

    def test_project_paths_must_be_repo_relative_even_when_both_fields_agree(self):
        original = self.rows[0]["project_path"]
        for path in ("", "/App.csproj", "C:/App.csproj", "C:App.csproj", "src\\App.csproj",
                     "src/../App.csproj", "./src/App.csproj", "src//App.csproj", "src/App.txt", "src/\0App.csproj"):
            with self.subTest(path=path):
                self.document["build_projects"][0] = path
                self.write_plan()
                with self.assertRaisesRegex(ValueError, "build_projects"):
                    self.verify()

                self.rows[0]["project_path"] = path
                self.write_plan()
                with self.assertRaisesRegex(ValueError, "project_path"):
                    self.verify()
                self.rows[0]["project_path"] = original

        del self.rows[0]["project_path"]
        self.document["build_projects"][0] = original
        self.write_plan()
        with self.assertRaisesRegex(ValueError, "project_path"):
            self.verify()

    def test_ordinary_or_ambiguous_plan_throws_before_staging_reads(self):
        self.document["kind"] = "publish"
        self.write_plan()
        with self.assertRaisesRegex(ValueError, "Expected a schema 1 ga-candidate plan"):
            self.verify()
        self.document["kind"] = "ga-candidate"
        self.document["packages"] = [*self.rows, {**self.rows[0], "package_id": "elsa.app"}]
        self.write_plan()
        with self.assertRaisesRegex(ValueError, "unapproved or duplicated"):
            self.verify()

    def test_reused_excluded_retired_and_unknown_packages_are_not_new_builds(self):
        for package_id in ("Elsa.Shared", "Elsa.Excluded", "Elsa.Retired", "Unknown.Package"):
            with self.subTest(package_id=package_id):
                candidate = self.write_package("extra.NUPKG", {**self.rows[0], "package_id": package_id})
                with self.assertRaisesRegex(ValueError, "unexpected or duplicate staged package ID"):
                    self.verify()
                candidate.unlink()

    def test_duplicate_package_ids_are_case_insensitive(self):
        self.write_package("duplicate.nupkg", {**self.rows[0], "package_id": "elsa.app"})
        with self.assertRaisesRegex(ValueError, "duplicate staged package ID"):
            self.verify()

    def test_tampered_version_source_and_fingerprint_are_refused(self):
        for row, options, expected in (
            ({**self.rows[0], "version": "4.0.2-preview"}, {}, "planned stable version"),
            (self.rows[0], {"source": "e" * 40}, "pinned source commit"),
            ({**self.rows[0], "fingerprint": "sha256:" + "1" * 64}, {}, "planned input fingerprint"),
            (self.rows[0], {"fingerprint": json.dumps({"schema_version": 2, "fingerprint": APP_FINGERPRINT})}, "planned input fingerprint"),
        ):
            with self.subTest(expected=expected):
                self.write_package(self.app.name, row, **options)
                with self.assertRaisesRegex(ValueError, expected):
                    self.verify()

    def test_each_declared_first_party_range_must_use_the_planned_stable_floor_and_ceiling(self):
        for bad_range in ("[4.0.11, 5.0.0)", "[4.0.12, 6.0.0)", "[4.0.12-preview, 5.0.0)", "[4.0.12, )", "4.0.12"):
            with self.subTest(bad_range=bad_range):
                self.write_package(self.app.name, self.rows[0], dependencies=SHARED_REFERENCE +
                                   f'<group targetFramework="net10.0"><dependency id="Elsa.Shared" version="{bad_range}"/></group>')
                with self.assertRaisesRegex(ValueError, r"must depend on Elsa.Shared at \[4\.0\.12, 5\.0\.0\)"):
                    self.verify()

    def test_dependencies_on_excluded_and_retired_first_party_ids_are_refused(self):
        for package_id in ("Elsa.Excluded", "Elsa.Retired"):
            with self.subTest(package_id=package_id):
                self.write_package(self.app.name, self.rows[0], dependencies=f'<dependency id="{package_id}" version="[4.0.0, 5.0.0)"/>')
                with self.assertRaisesRegex(ValueError, "unselected first-party package"):
                    self.verify()

    def test_duplicate_dependency_group_cannot_hide_a_bad_floor(self):
        self.write_package(self.app.name, self.rows[0], dependencies=(
            '<group targetFramework=".NETStandard2.0"><dependency id="Elsa.Shared" version="[1.0.0, )"/></group>'
            f'<group targetFramework="netstandard2.0">{SHARED_REFERENCE}</group>'))
        with self.assertRaisesRegex(ValueError, "must depend on Elsa.Shared"):
            self.verify()
        self.write_package(self.app.name, self.rows[0], dependencies=(
            f'<group targetFramework=".NETStandard2.0">{SHARED_REFERENCE}</group>'
            f'<group targetFramework="netstandard2.0">{SHARED_REFERENCE}</group>'))
        with self.assertRaisesRegex(ValueError, "duplicate dependency group"):
            self.verify()

    def test_digest_describes_the_captured_bytes_even_if_the_path_is_replaced(self):
        original_digest = sha256(self.app.read_bytes())

        def replace_path_after_capture(archive, name, *, case_insensitive):
            if name == self.app.name:
                self.app.write_bytes(b"not the captured package")
            return read_nuspec(archive, name, case_insensitive=case_insensitive)

        with patch("validate_candidate.read_nuspec", side_effect=replace_path_after_capture):
            receipt = self.verify()

        self.assertEqual(original_digest, receipt["packages"][0]["sha256"])
        self.assertNotEqual(original_digest, sha256(self.app.read_bytes()))

    def test_duplicate_zip_metadata_is_refused(self):
        with zipfile.ZipFile(self.app, "a") as archive, self.assertWarns(UserWarning):
            archive.writestr(FINGERPRINT_ENTRY, "duplicate")
        with self.assertRaisesRegex(ValueError, "Duplicate ZIP entries"):
            self.verify()

    def test_candidate_rejects_mixed_case_duplicate_root_nuspec_without_changing_collector(self):
        with zipfile.ZipFile(self.app, "a") as archive:
            archive.writestr("Other.NUSPEC", archive.read("Package.nuspec"))

        self.assertEqual("Elsa.App", read_package(self.app)["id"])
        with self.assertRaisesRegex(ValueError, "exactly one root nuspec"):
            self.verify()

    def test_candidate_reads_single_root_nuspec_case_insensitively(self):
        self.write_package(self.app.name, self.rows[0], manifest="Package.NuSpEc")
        with zipfile.ZipFile(self.app, "a") as archive:
            archive.writestr("content/fixture.nuspec", "not the package manifest")

        self.assertEqual("Elsa.App", self.verify()["packages"][0]["package_id"])

    def test_cli_writes_no_success_output_for_contradictory_build_roots(self):
        self.document["build_projects"].append(self.rows[2]["project_path"])
        self.write_plan()
        result = subprocess.run([sys.executable, str(Path(__file__).with_name("validate_candidate.py")),
                                 str(self.plan), str(self.staging)], capture_output=True, text=True, check=False)
        self.assertEqual(1, result.returncode)
        self.assertEqual("", result.stdout)
        self.assertIn("build_projects", result.stderr)

    def test_cli_writes_no_success_output_when_a_late_package_fails(self):
        self.app.write_bytes(b"not a ZIP archive")
        result = subprocess.run([sys.executable, str(Path(__file__).with_name("validate_candidate.py")),
                                 str(self.plan), str(self.staging)], capture_output=True, text=True, check=False)
        self.assertEqual(1, result.returncode)
        self.assertEqual("", result.stdout)
        self.assertIn("Staged candidate package validation failed", result.stderr)


if __name__ == "__main__":
    unittest.main()

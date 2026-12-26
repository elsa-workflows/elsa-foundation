"""Tests of the Studio package inventory and of the browser files each package carries."""

import json
from pathlib import Path
import runpy
from shutil import copyfile
import tempfile
import unittest

import verify_studio_nuget_packages as nuget


REPO_ROOT = Path(__file__).resolve().parents[2]


class StudioPackageTests(unittest.TestCase):
    def test_archive_verification_requires_every_studio_project_in_the_inventory(self) -> None:
        inventory = json.loads(nuget.IDENTITY_FILE.read_text())
        projects = {item["project"] for item in inventory["non_packable_projects"] + inventory["packable_projects"]}
        paths = projects | {"studio/Directory.Build.props", f'studio/{inventory["package_icon"]}'}
        paths |= {str(Path(*Path(path).parts[:3], "Directory.Build.props")) for path in projects if path.startswith("extensions/")}
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            for path in paths:
                (root / path).parent.mkdir(parents=True, exist_ok=True)
                copyfile(REPO_ROOT / path, root / path)
            package_dir = root / "packages"
            package_dir.mkdir()
            version = "4.0.0-preview.1"
            ids = sorted(item["id"] for item in inventory["packable_projects"])
            for package_id in ids:
                nuget._write_test_package(package_dir / f"{package_id}.nupkg", package_id, version, inventory["package_icon"])
            self.assertEqual(ids, nuget.verify_packages(root, package_dir, version, verify_payload=False))

            (root / "studio/src/Elsa.Studio.Unknown.csproj").write_text("<Project />")
            with self.assertRaisesRegex(ValueError, "inventory mismatch"):
                nuget.verify_packages(root, package_dir, version, verify_payload=False)

    def test_every_expected_asset_belongs_to_a_package(self) -> None:
        expected = runpy.run_path(str(REPO_ROOT / "tools/ci/verify-studio-assets.py"))["EXPECTED_ASSETS"]
        inventory = json.loads(nuget.IDENTITY_FILE.read_text())
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            for path in expected:
                asset = root / path
                asset.parent.mkdir(parents=True, exist_ok=True)
                asset.write_text('{"version":1,"styles":[]}' if path.endswith("/entry-styles.json") else "fixture")
            assets = nuget._asset_contract(root, inventory)
            self.assertIn("staticwebassets/studio/index.html", assets["Elsa.Studio.Hosting"])
            self.assertIn("staticwebassets/studio/modules/workflows/entry-styles.json", assets["Elsa.Studio.Workflows"])


if __name__ == "__main__":
    unittest.main()

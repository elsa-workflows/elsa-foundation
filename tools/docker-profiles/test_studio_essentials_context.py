"""The Studio build context that prepare.py writes, and what smoke.py expects of an image built from it.

Fixture archives contain no executable assemblies or Studio assets.
"""

import base64
import hashlib
import importlib.util
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
import zipfile

PROFILE = Path(__file__).resolve().parents[2] / "studio/docker/profiles/essentials"
VERSION = "1.0.0-test.1"
FEED = "studio-essentials-packages"

spec = importlib.util.spec_from_file_location("studio_profile_smoke", PROFILE / "smoke.py")
smoke = importlib.util.module_from_spec(spec)
spec.loader.exec_module(smoke)


def data(path):
    return json.loads(path.read_bytes())


class StudioEssentialsContextTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.archives = Path(temporary.name) / "archives"
        self.archives.mkdir()
        self.packages = (PROFILE / "packages.txt").read_text().split()
        for package in self.packages:
            with zipfile.ZipFile(self.archives / f"{package}.{VERSION}.nupkg", "w") as archive:
                archive.writestr(f"{package}.nuspec", f"<package><metadata><id>{package}</id>"
                                 f"<version>{VERSION}</version></metadata></package>")
        self.context = Path(temporary.name) / "context"
        subprocess.run([sys.executable, PROFILE / "prepare.py", self.archives, "--version", VERSION,
                        "--output", self.context], check=True)

    def test_every_listed_package_is_baked_and_pinned(self):
        locked = data(self.context / "profile/nuplane.lock.json")["packages"]
        self.assertEqual([entry["id"] for entry in locked], self.packages)
        self.assertEqual(data(self.context / "profile/desired.json")["packages"],
                         [{"id": package, "version": VERSION, "sourceHint": FEED} for package in self.packages])
        for entry in locked:
            filename = f"{entry['id']}.{VERSION}.nupkg"
            source = (self.archives / filename).read_bytes()
            self.assertEqual((self.context / "profile/packages" / filename.lower()).read_bytes(), source)
            self.assertEqual(entry["hash"], "sha512:" + base64.b64encode(hashlib.sha512(source).digest()).decode())
        feeds = data(self.context / "nuplane-management.json")["Nuplane"]["Setup"]["Feeds"]
        self.assertEqual([feed["Name"] for feed in feeds if feed.get("Directory", {}).get("Role") == "Cache"], [FEED])

    def test_the_smoke_expects_what_the_context_holds(self):
        expected = smoke.profile_expectations(self.context)
        self.assertEqual(expected["curated"], {package: (VERSION, FEED) for package in self.packages})
        self.assertEqual(expected["modules"], set(self.packages) | smoke.BUILT_INS)
        self.assertNotIn(smoke.ADD_ON_MODULE, expected["modules"])
        for path in expected["archives"].values():
            self.assertTrue(path.is_file(), path)

    def test_the_smoke_refuses_a_lock_that_pins_another_feed(self):
        lock = self.context / "profile/nuplane.lock.json"
        changed = data(lock)
        changed["packages"][0]["feed"] = "other"
        lock.write_text(json.dumps(changed))
        with self.assertRaisesRegex(RuntimeError, f"must pin every package to {FEED}"):
            smoke.profile_expectations(self.context)


if __name__ == "__main__":
    unittest.main()

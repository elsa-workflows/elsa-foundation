import argparse
import importlib.util
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest import mock

from server_recipe import ROOT, SERVER

spec = importlib.util.spec_from_file_location("pin", ROOT / SERVER / "foundation/pin.py")
pin = importlib.util.module_from_spec(spec)
spec.loader.exec_module(pin)


class FoundationPackagesTests(unittest.TestCase):
    def test_the_host_downloads_the_resolved_packages_it_does_not_supply(self):
        with TemporaryDirectory() as temporary:
            host = Path(temporary)
            (host / "packages.txt").write_text("Elsa.Tasks\n")
            (host / "package-versions.props").write_text(
                """<Project><PropertyGroup Condition="'$(MSBuildProjectName)' == 'Elsa.Tasks'">"""
                "<ElsaComputedPackageVersion>4.0.2</ElsaComputedPackageVersion></PropertyGroup></Project>")
            (host / "appsettings.json").write_text(json.dumps(
                {"Nuplane": {"Setup": {"Feeds": [{"Name": "nuget"}, {"Name": "elsa-4"}]}}}))
            (host / "appsettings.Production.json").write_text("{}")
            (host / pin.DEPS_FILE).write_text('{"libraries": {"CShells/1.0.0": {}, "Cronos/0.12.0": {}}}')
            resolved = [("Cronos", "0.13.0"), ("CShells", "1.0.0"), ("Elsa.Tasks", "4.0.2")]
            with mock.patch.object(pin, "restore", return_value=resolved):
                pin.pin(argparse.Namespace(packages=host / "packages.txt", packs=host, versions=host / "package-versions.props",
                                           host=host, nuget_config=host / "NuGet.config"))
            feeds = json.loads((host / "appsettings.json").read_text())["Nuplane"]["Setup"]["Feeds"]
            listed = json.loads((host / "package-versions.json").read_text())

        self.assertEqual(listed, {"Elsa.Tasks": "4.0.2"})
        self.assertEqual(feeds, [{"Name": "nuget", "IncludePatterns": ["Cronos [0.13.0]"]},
                                 {"Name": "elsa-4", "IncludePatterns": ["Elsa.Tasks [4.0.2]"]}])

    def test_a_host_that_shares_another_version_than_its_packages_require_is_refused(self):
        with TemporaryDirectory() as temporary:
            host = Path(temporary)
            (host / "appsettings.Production.json").write_text("{}")
            (host / pin.DEPS_FILE).write_text('{"libraries": {"CShells/1.0.0": {}}}')
            with self.assertRaisesRegex(ValueError, "shares CShells 1.0.0, but its packages require 1.1.0"):
                pin.host_packages(host, {"cshells": ("CShells", "1.1.0")}, {}, {"Nuplane": {"HostProvidedPackages": ["CShells"]}})


if __name__ == "__main__":
    unittest.main()

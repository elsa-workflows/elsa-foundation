import argparse
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest import mock

from server_recipe import ROOT, SERVER, load_assembler


class FoundationPackagesTests(unittest.TestCase):
    def test_the_host_downloads_the_resolved_packages_it_does_not_supply(self):
        assembler = load_assembler(ROOT / SERVER / "prepare.py")
        with TemporaryDirectory() as temporary:
            assembler.TOOL_DIRECTORY = host = Path(temporary)
            (host / "packages.txt").write_text("Elsa.Tasks\n")
            (host / "package-versions.props").write_text(
                """<Project><PropertyGroup Condition="'$(MSBuildProjectName)' == 'Elsa.Tasks'">"""
                "<ElsaComputedPackageVersion>4.0.2</ElsaComputedPackageVersion></PropertyGroup></Project>")
            (host / "appsettings.json").write_text(json.dumps(
                {"Nuplane": {"Setup": {"Feeds": [{"Name": "nuget"}, {"Name": "elsa-4"}]}}}))
            (host / "appsettings.Production.json").write_text("{}")
            (host / assembler.DEPS_FILE).write_text('{"libraries": {"CShells/1.0.0": {}, "Cronos/0.12.0": {}}}')
            graph = {"targets": {"net10.0": {"Elsa.Tasks/4.0.2": {}, "Cronos/0.13.0": {}, "CShells/1.0.0": {}}}}
            with mock.patch.object(assembler, "restore_graph", return_value=(graph, None)):
                assembler.pin(argparse.Namespace(packages=host / "packages.txt", host=host, nuget_config=host / "NuGet.config"))
            feeds = json.loads((host / "appsettings.json").read_text())["Nuplane"]["Setup"]["Feeds"]
            listed = json.loads((host / "package-versions.json").read_text())

        self.assertEqual(listed, {"Elsa.Tasks": "4.0.2"})
        self.assertEqual(feeds, [{"Name": "nuget", "IncludePatterns": ["Cronos [0.13.0]"]},
                                 {"Name": "elsa-4", "IncludePatterns": ["Elsa.Tasks [4.0.2]"]}])


if __name__ == "__main__":
    unittest.main()

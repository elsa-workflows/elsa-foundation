import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest import mock

import server_recipe
from server_recipe import ROOT


class ServerRecipeTests(unittest.TestCase):
    def settings(self, profile):
        with TemporaryDirectory() as temporary:
            output = Path(temporary) / "settings"
            server_recipe.write_settings(ROOT, profile, output)
            return tuple(json.loads((output / name).read_text()) for name in ("appsettings.json", "appsettings.Production.json"))

    def test_only_essentials_takes_add_ons_beside_its_locked_packages(self):
        for profile, feeds, mode, offline in (("essentials", ["local-packages", "profile-packages"], "Enforce", False),
                                              ("core", ["profile-packages"], "Strict", True)):
            with self.subTest(profile):
                nuplane = self.settings(profile)[0]["Nuplane"]
                self.assertEqual([feed["Name"] for feed in nuplane["Setup"]["Feeds"]], feeds)
                self.assertEqual(nuplane["LockFile"], {"Mode": mode, "Path": "/app/nuplane.lock.json", "FailOnHashMismatch": True})
                self.assertEqual(nuplane["FeedResolution"]["OfflineMode"], offline)
                self.assertTrue(nuplane["Loading"]["SharedAssemblies"], "the settings of the host are kept")

    def test_a_production_host_validates_its_migrations_and_the_packages_it_shares(self):
        production = self.settings("essentials")[1]
        self.assertEqual(production["Elsa"]["Persistence"]["EntityFramework"]["Migrate"]["Policy"], "Validate")
        self.assertIn("Elsa.Primitives", production["Nuplane"]["HostProvidedPackages"])

    def test_the_recipe_names_every_package_with_the_version_of_this_build(self):
        with TemporaryDirectory() as temporary:
            directory = Path(temporary)
            versions = directory / "package-versions.props"
            packages = [line.split()[0] for line, _ in server_recipe.expand_pack_references(
                ROOT / server_recipe.SERVER / "core/packages.txt", ROOT / server_recipe.SERVER / "packs")]
            versions.write_text("<Project>" + "".join(
                f"""<PropertyGroup Condition="'$(MSBuildProjectName)' == '{package}'">"""
                "<ElsaComputedPackageVersion>4.0.2-fix.4001.1</ElsaComputedPackageVersion></PropertyGroup>"
                for package in packages if package.startswith("Elsa.")) + "</Project>")
            (directory / "NuGet.config").write_text("<configuration />")

            def rivetline(command, **_):
                if "prepare" in command:
                    (command[-1] / "targets/server/app").mkdir(parents=True)

            with mock.patch.object(server_recipe.subprocess, "run", side_effect=rivetline):
                server_recipe.prepare_context(ROOT, "core", "registry/host@sha256:1", "linux/arm64", versions,
                                              directory / "NuGet.config", directory / "server")
            target, = json.loads((directory / "server-rivetline/recipe.json").read_text())["targets"]

        self.assertEqual((target["baseImage"], target["platform"]), ("registry/host@sha256:1", "linux/arm64"))
        self.assertEqual(set(target["packages"]), set(packages))
        self.assertEqual(target["packages"]["Elsa.Tasks"], "4.0.2-fix.4001.1")
        self.assertEqual(target["packages"]["Microsoft.EntityFrameworkCore.Sqlite"], "10.0.10")


if __name__ == "__main__":
    unittest.main()

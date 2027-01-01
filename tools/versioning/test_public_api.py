"""Exercise central API baselines in isolated projects without changing the repository's baselines."""
import json
import shutil
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import public_api as api

REPOSITORY = api.ROOT


class PublicApiTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        root = Path(temp.name).resolve()
        paths = patch.multiple(api, ROOT=root, BASELINES=root / "eng/public-api")
        paths.start()
        self.addCleanup(paths.stop)
        self.project = root / "src/Core/Elsa.Sample.Core.csproj"
        self.project.parent.mkdir(parents=True)
        self.folder = api.baseline(self.project)
        self.folder.mkdir(parents=True)
        for name in (api.SHIPPED, api.UNSHIPPED):
            api.write_entries(self.folder / name, set())

    def test_inventory_rejects_missing_orphaned_and_local_files(self):
        api.check_inventory([self.project])
        (self.folder / api.SHIPPED).unlink()
        (self.folder / api.UNSHIPPED).rename(self.project.parent / api.UNSHIPPED)
        (api.BASELINES / "Old").mkdir()
        (api.BASELINES / "Old" / api.SHIPPED).touch()
        with self.assertRaises(SystemExit) as error:
            api.check_inventory([self.project])
        for reason in ("Missing", "Orphaned", "Unexpected project-local"):
            self.assertIn(reason, str(error.exception))

    def test_projects_cannot_share_a_name_or_borrow_another_baseline(self):
        pair = ";".join(str(self.folder / name) for name in (api.SHIPPED, api.UNSHIPPED))
        item = {"Identity": str(self.project), "Baselines": pair}
        other = {"Identity": str(api.ROOT / "other" / self.project.name), "Baselines": pair}
        with patch.object(api.subprocess, "run") as run:
            def inventory(items):
                run.return_value.stdout = json.dumps({"TargetResults": {"ListApiProjects": {"Items": items}}})
                return api.tracking_projects()

            self.assertEqual([self.project], inventory([item]))
            with self.assertRaisesRegex(SystemExit, "shared"):
                inventory([item, other])
            with self.assertRaisesRegex(SystemExit, "must include"):
                inventory([dict(item, Baselines=pair.replace(self.project.stem, "Other"))])

    def test_update_includes_public_types_in_generated_code(self):
        for name in (".editorconfig", "Directory.Packages.props", "NuGet.config", "global.json"):
            shutil.copy(REPOSITORY / name, api.ROOT)
        self.project.write_text("""\
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.CodeAnalysis.PublicApiAnalyzers" PrivateAssets="all" />
    <AdditionalFiles Include="../../eng/public-api/$(MSBuildProjectName)/PublicAPI.*.txt" />
  </ItemGroup>
</Project>
""", encoding="utf-8")
        generated = self.project.parent / "Endpoints.g.cs"
        generated.write_text("namespace Sample;\n\npublic static class Endpoints { }\n", encoding="utf-8")

        api.build([self.project])
        api.update(self.project)

        self.assertEqual({"Sample.Endpoints"}, api.read_entries(self.folder / api.UNSHIPPED))

    def test_local_diagnostics_update_the_central_pair_and_ship_removals(self):
        shipped = self.folder / api.SHIPPED
        unshipped = self.folder / api.UNSHIPPED
        api.write_entries(shipped, {"Kept", "Gone"})
        api.write_entries(unshipped, {"Withdrawn"})

        def diagnostic(rule, name, path):
            return {"ruleId": rule, "properties": {"customProperties": {"APIName": name}},
                    "locations": [{"physicalLocation": {"artifactLocation": {"uri": path.as_uri()}}}]}

        results = [diagnostic("RS0017", "Gone", shipped), diagnostic("RS0017", "Withdrawn", unshipped),
                   diagnostic("RS0016", "Added", self.project)]
        log = self.project.parent / api.ERROR_LOG
        log.parent.mkdir()
        log.write_text(json.dumps({"runs": [{"results": results}]}), encoding="utf-8")
        api.update(self.project)
        self.assertEqual({"*REMOVED*Gone", "Added"}, api.read_entries(unshipped))
        api.ship(self.folder)
        self.assertEqual({"Kept", "Added"}, api.read_entries(shipped))
        self.assertEqual("#nullable enable\n", unshipped.read_text(encoding="utf-8"))
        api.check_inventory([self.project])


if __name__ == "__main__":
    unittest.main()

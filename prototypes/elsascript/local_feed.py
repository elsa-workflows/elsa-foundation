"""Build the offline development feed from the exact restored Studio dependency graph."""
import argparse
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parent


def pack(feed):
    feed.mkdir(parents=True, exist_ok=True)
    projects = set()
    for folder in ["Studio", "LocalStudio"]:
        assets = ROOT / folder / "obj/project.assets.json"
        graph = json.loads(assets.read_text())
        for name, item in graph["libraries"].items():
            if item["type"] == "project":
                if name.split("/")[0].lower() not in ("elsascript.invoicehost", "elsascript-cli"):
                    projects.add((assets.parents[1] / item["path"]).resolve())
                continue
            if item["type"] != "package":
                continue
            for cache in graph["packageFolders"]:
                directory = Path(cache) / item["path"]
                archive = directory / (directory.parent.name + "." + directory.name + ".nupkg")
                if archive.exists():
                    shutil.copyfile(archive, feed / archive.name)
                    break
            else:
                raise FileNotFoundError(name)
    projects.add(ROOT / "LocalStudio/ElsaScript.Studio.Local.csproj")
    with tempfile.TemporaryDirectory() as temp:
        recipe = Path(temp) / "Pack.proj"
        # Studio CI supplies its version separately. Apply only to Studio modules, including when
        # their versions are queried as dependencies by another pack target.
        versions = Path(temp) / "Versions.targets"
        versions.write_text("""<Project>
  <PropertyGroup Condition="$(MSBuildProjectName.StartsWith('Elsa.Studio.'))">
    <PackageVersion>1.0.0-innovation</PackageVersion>
  </PropertyGroup>
</Project>""")
        project = ET.Element("Project")
        group = ET.SubElement(project, "ItemGroup")
        for path in sorted(projects):
            ET.SubElement(group, "Library", Include=str(path))
        task = ET.SubElement(project, "Target", Name="Pack")
        ET.SubElement(task, "MSBuild", Projects="@(Library)", Targets="Pack",
                      Properties=f"Configuration=Release;NoBuild=true;CustomAfterMicrosoftCommonTargets={versions};PackageOutputPath={feed}")
        ET.ElementTree(project).write(recipe)
        subprocess.run(["dotnet", "msbuild", recipe, "-t:Pack", "-v:minimal"], cwd=ROOT, check=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("feed", type=Path)
    pack(parser.parse_args().feed.resolve())

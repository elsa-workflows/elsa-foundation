#!/usr/bin/env python3
"""Writes the PublicAPI files of every packed library, from what the libraries declare now.

  python3 tools/versioning/public_api.py                 records changes in PublicAPI.Unshipped.txt
  python3 tools/versioning/public_api.py --ship          records everything in PublicAPI.Shipped.txt: the baseline of a release
  python3 tools/versioning/public_api.py <project>...    only these projects, which may be new

It empties the files, builds the projects and writes back every member that PublicApiAnalyzers reports as undeclared
(RS0016), so the files can't disagree with the analyzer.
"""
import argparse
import json
import subprocess
import sys
import tempfile
from pathlib import Path
from xml.sax.saxutils import quoteattr

ROOT = Path(__file__).resolve().parents[2]
HEADER = "#nullable enable"
SHIPPED = "PublicAPI.Shipped.txt"
UNSHIPPED = "PublicAPI.Unshipped.txt"
# MSBuild resolves this against each project's own folder.
ERROR_LOG = "obj/public-api.sarif"


def tracking_projects() -> list[Path]:
    found = subprocess.run(
        ["git", "ls-files", "--cached", "--others", "--exclude-standard", f"*/{UNSHIPPED}"],
        cwd=ROOT, check=True, capture_output=True, text=True)
    return [next((ROOT / line).parent.glob("*.csproj")) for line in found.stdout.splitlines()]


def write_entries(path: Path, entries: set[str]) -> None:
    path.write_text("\n".join([HEADER, *sorted(entries)]) + "\n", encoding="utf-8", newline="\n")


def undeclared(sarif: Path) -> set[str]:
    log = json.loads(sarif.read_text(encoding="utf-8-sig"))
    return {
        result["properties"]["customProperties"]["APIName"]
        for run in log["runs"] for result in run["results"] if result["ruleId"] == "RS0016"
    }


def build(projects: list[Path]) -> None:
    """Builds the projects together, whichever solution they belong to."""
    items = "".join(f"<Project Include={quoteattr(str(project))} />" for project in projects)
    with tempfile.TemporaryDirectory() as folder:
        traversal = Path(folder) / "public-api.proj"
        traversal.write_text(
            f'<Project DefaultTargets="Build"><ItemGroup>{items}</ItemGroup>'
            '<Target Name="Restore"><MSBuild Projects="@(Project)" Targets="Restore" /></Target>'
            '<Target Name="Build"><MSBuild Projects="@(Project)" BuildInParallel="true" /></Target></Project>',
            encoding="utf-8")
        subprocess.run(
            ["dotnet", "build", str(traversal), "-c", "Release", "-v:quiet", "-clp:ErrorsOnly;NoSummary",
             # Every member is undeclared in this build, so that must not fail it.
             "-p:WarningsAsErrors=", "-p:TreatWarningsAsErrors=false", f"-p:ErrorLog={ERROR_LOG}%2cversion=2.1"],
            cwd=ROOT, check=True)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--ship", action="store_true", help="write the released baseline")
    parser.add_argument("projects", nargs="*", type=Path, help="project files; every project with PublicAPI files by default")
    arguments = parser.parse_args()

    projects = [project.resolve() for project in arguments.projects] or tracking_projects()
    target = SHIPPED if arguments.ship else UNSHIPPED
    for project in projects:
        shipped = project.parent / SHIPPED
        if arguments.ship or not shipped.exists():
            write_entries(shipped, set())
        write_entries(project.parent / UNSHIPPED, set())
        (project.parent / ERROR_LOG).unlink(missing_ok=True)

    build(projects)

    total = 0
    for project in projects:
        entries = undeclared(project.parent / ERROR_LOG)
        write_entries(project.parent / target, entries)
        total += len(entries)
    print(f"{total} public members of {len(projects)} projects written to {target}.")
    return 0


if __name__ == "__main__":
    sys.exit(main())

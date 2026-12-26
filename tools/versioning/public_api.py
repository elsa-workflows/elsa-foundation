#!/usr/bin/env python3
"""Writes the PublicAPI files of every packed library, from what PublicApiAnalyzers reports.

  python3 tools/versioning/public_api.py                 records what changed since the last release in PublicAPI.Unshipped.txt
  python3 tools/versioning/public_api.py --ship          then moves it to PublicAPI.Shipped.txt: the baseline of a release
  python3 tools/versioning/public_api.py <project>...    only these projects, which may be new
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
REMOVED = "*REMOVED*"
UNDECLARED_MEMBER = "RS0016"
MISSING_MEMBER = "RS0017"
# MSBuild resolves this against each project's own folder.
ERROR_LOG = "obj/public-api.sarif"


def tracking_projects() -> list[Path]:
    found = subprocess.run(
        ["git", "ls-files", "--cached", "--others", "--exclude-standard", f"*/{UNSHIPPED}"],
        cwd=ROOT, check=True, capture_output=True, text=True)
    return [project for line in found.stdout.splitlines() for project in (ROOT / line).parent.glob("*.csproj")]


def read_entries(path: Path) -> set[str]:
    return {line for line in path.read_text(encoding="utf-8").splitlines() if line and line != HEADER}


def write_entries(path: Path, entries: set[str]) -> None:
    path.write_text("\n".join([HEADER, *sorted(entries)]) + "\n", encoding="utf-8", newline="\n")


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
            ["dotnet", "build", str(traversal), "-c", "Release", "-v:quiet", "-clp:ErrorsOnly",
             # The differences this build looks for must not fail it.
             "-p:WarningsAsErrors=", "-p:TreatWarningsAsErrors=false", f"-p:ErrorLog={ERROR_LOG}%2cversion=2.1"],
            cwd=ROOT, check=True)


def update(folder: Path) -> None:
    """Applies the differences the build reported to the project's PublicAPI.Unshipped.txt."""
    log = json.loads((folder / ERROR_LOG).read_text(encoding="utf-8-sig"))
    entries = read_entries(folder / UNSHIPPED)
    for result in (result for run in log["runs"] for result in run["results"]):
        if result["ruleId"] not in (UNDECLARED_MEMBER, MISSING_MEMBER):
            continue
        entry = result["properties"]["customProperties"]["APIName"]
        if result["ruleId"] == UNDECLARED_MEMBER:
            entries.add(entry)
        elif result["locations"][0]["physicalLocation"]["artifactLocation"]["uri"].endswith(UNSHIPPED):
            entries.discard(entry)
        else:
            entries.add(REMOVED + entry)
    write_entries(folder / UNSHIPPED, entries)


def ship(folder: Path) -> None:
    unshipped = read_entries(folder / UNSHIPPED)
    removed = {entry for entry in unshipped if entry.startswith(REMOVED)}
    kept = read_entries(folder / SHIPPED) - {entry.removeprefix(REMOVED) for entry in removed}
    write_entries(folder / SHIPPED, kept | (unshipped - removed))
    write_entries(folder / UNSHIPPED, set())


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--ship", action="store_true", help="write the baseline of a release")
    parser.add_argument("projects", nargs="*", type=Path, help="project files; every project with PublicAPI files by default")
    arguments = parser.parse_args()

    projects = [project.resolve() for project in arguments.projects] or tracking_projects()
    for project in projects:
        for name in (SHIPPED, UNSHIPPED):
            if not (project.parent / name).exists():
                write_entries(project.parent / name, set())
        # The build reports every removed member again, so one that came back loses its mark. Writing the file also makes
        # the compiler run, and so report, when nothing else changed.
        unshipped = read_entries(project.parent / UNSHIPPED)
        write_entries(project.parent / UNSHIPPED, {entry for entry in unshipped if not entry.startswith(REMOVED)})

    build(projects)

    for project in projects:
        update(project.parent)
        if arguments.ship:
            ship(project.parent)
    print(f"Updated the PublicAPI files of {len(projects)} projects.")
    return 0


if __name__ == "__main__":
    sys.exit(main())

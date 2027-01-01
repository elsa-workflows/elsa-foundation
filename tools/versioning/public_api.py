#!/usr/bin/env python3
"""Writes the PublicAPI files of every packed library, from what PublicApiAnalyzers reports.

  python3 tools/versioning/public_api.py                 records what changed since the last release in PublicAPI.Unshipped.txt
  python3 tools/versioning/public_api.py --check         verifies the central baseline inventory without compiling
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
BASELINES = ROOT / "eng/public-api"
HEADER = "#nullable enable"
SHIPPED = "PublicAPI.Shipped.txt"
UNSHIPPED = "PublicAPI.Unshipped.txt"
REMOVED = "*REMOVED*"
UNDECLARED_MEMBER = "RS0016"
MISSING_MEMBER = "RS0017"
# MSBuild resolves this against each project's own folder.
ERROR_LOG = "obj/public-api.sarif"


def baseline(project: Path) -> Path:
    return BASELINES / project.stem


def tracking_projects() -> list[Path]:
    """Use the actual compiler inputs so missing files cannot remove a library from discovery."""
    result = subprocess.run(
        ["dotnet", "msbuild", "tools/versioning/PublicApi.proj", "-p:Configuration=Release",
         "-getTargetResult:ListApiProjects"], cwd=ROOT, check=True, stdout=subprocess.PIPE, text=True)
    owners = {}
    for item in json.loads(result.stdout)["TargetResults"]["ListApiProjects"]["Items"]:
        project = Path(item["Identity"])
        previous = owners.setdefault(project.stem.casefold(), project)
        if previous != project:
            sys.exit(f"Public API baseline shared by {previous} and {project}")
        expected = sorted(baseline(project) / name for name in (SHIPPED, UNSHIPPED))
        if sorted(map(Path, item["Baselines"].split(";"))) != expected:
            sys.exit(f"{project} must include the PublicAPI pair from {baseline(project)}")
    if not owners:
        sys.exit("No projects with PublicApiAnalyzers found")
    return sorted(owners.values())


def check_inventory(projects: list[Path]) -> None:
    expected = {baseline(project) / name for project in projects for name in (SHIPPED, UNSHIPPED)}
    actual = set(BASELINES.rglob("PublicAPI.*.txt"))
    errors = [f"Missing {path.relative_to(ROOT)}" for path in sorted(expected - actual)]
    errors += [f"Orphaned {path.relative_to(ROOT)}" for path in sorted(actual - expected)]
    for project in projects:
        for path in project.parent.glob("PublicAPI.*.txt"):
            errors.append(f"Unexpected project-local baseline {path.relative_to(ROOT)}")
    if errors:
        sys.exit("\n".join(errors))


def read_entries(path: Path) -> set[str]:
    return {line for line in path.read_text(encoding="utf-8").splitlines() if line and line != HEADER}


def write_entries(path: Path, entries: set[str]) -> None:
    path.write_bytes(("\n".join([HEADER, *sorted(entries)]) + "\n").encode("utf-8"))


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
             # Keep API differences as explicit warnings so .editorconfig's blanket suppression for generated
             # code cannot hide public members from this build. Normal CI builds still treat them as errors.
             "-p:WarningsAsErrors=", "-p:TreatWarningsAsErrors=false",
             f"-p:WarningsNotAsErrors={UNDECLARED_MEMBER}%3B{MISSING_MEMBER}", f"-p:ErrorLog={ERROR_LOG}%2cversion=2.1"],
            cwd=ROOT, check=True)


def update(project: Path) -> None:
    """Applies the differences the build reported to the project's PublicAPI.Unshipped.txt."""
    folder = baseline(project)
    log = json.loads((project.parent / ERROR_LOG).read_text(encoding="utf-8-sig"))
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
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--ship", action="store_true", help="write the baseline of a release")
    mode.add_argument("--check", action="store_true", help="verify the complete inventory without modifying files")
    parser.add_argument("projects", nargs="*", type=Path, help="project files; all tracked libraries by default")
    arguments = parser.parse_args()

    tracked = tracking_projects()
    if arguments.check:
        if arguments.projects:
            parser.error("--check always checks the complete inventory")
        check_inventory(tracked)
        print(f"Verified the PublicAPI files of {len(tracked)} projects.")
        return 0

    projects = [project.resolve() for project in arguments.projects] or tracked
    for project in projects:
        if project not in tracked:
            parser.error(f"{project} does not track public APIs")
        folder = baseline(project)
        if folder.exists() and not all((folder / name).is_file() for name in (SHIPPED, UNSHIPPED)):
            parser.error(f"Incomplete baseline in {folder}. Restore the missing file before updating.")
    if arguments.ship:
        check_inventory(tracked)
    for project in projects:
        folder = baseline(project)
        if not folder.exists():
            folder.mkdir(parents=True)
            for name in (SHIPPED, UNSHIPPED):
                write_entries(folder / name, set())
        # The build reports every removed member again, so one that came back loses its mark. Writing the file also makes
        # the compiler run, and so report, when nothing else changed.
        unshipped = read_entries(folder / UNSHIPPED)
        write_entries(folder / UNSHIPPED, {entry for entry in unshipped if not entry.startswith(REMOVED)})

    build(projects)

    for project in projects:
        update(project)
        if arguments.ship:
            ship(baseline(project))
    print(f"Updated the PublicAPI files of {len(projects)} projects.")
    return 0


if __name__ == "__main__":
    sys.exit(main())

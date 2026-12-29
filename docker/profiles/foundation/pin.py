#!/usr/bin/env python3
"""Name the exact packages that the Foundation host downloads by default, in the feeds of its appsettings.json."""

import argparse
import json
from pathlib import Path
import subprocess
import tempfile
import xml.etree.ElementTree as ET

from profile_inputs import read_roots, read_settings, read_versions


DEPS_FILE = "Elsa.Foundation.Host.deps.json"


def package_identities(dependency_graph):
    for identity in dependency_graph:
        package_id, version = identity.split("/", 1)
        yield package_id, version


def host_packages(host, roots, versions, configuration):
    """The packages the host supplies, and those among them that it shares with every package it loads."""
    libraries = json.loads((host / DEPS_FILE).read_text(encoding="utf-8"))["libraries"]
    production = read_settings(host / "appsettings.Production.json")
    names = production.get("Nuplane", {}).get("HostProvidedPackages", configuration["Nuplane"].get("HostProvidedPackages", []))
    shares = {package_id.lower() for package_id in names}
    supplied = {}
    for package_id, version in package_identities(libraries):
        key = package_id.lower()
        expected = roots.get(key) or versions.get(key)
        if key in shares and expected and version.lower() != expected[1].lower():
            raise ValueError(f"The host shares {package_id} {version}, but its packages require {expected[1]}")
        # The host doesn't share its other Elsa assemblies, and those may export features, as Elsa.Api.AspNetCore does.
        if key not in roots and (not key.startswith("elsa.") or key in shares):
            supplied[key] = (package_id, version)
    return supplied, {key: package for key, package in supplied.items() if key in shares}


def restore(pins, roots, nuget_config):
    """Resolve ROOTS with every version in PINS fixed, and return the packages of the resolved graph."""
    project = ET.Element("Project", Sdk="Microsoft.NET.Sdk")
    properties = ET.SubElement(project, "PropertyGroup")
    ET.SubElement(properties, "TargetFramework").text = "net10.0"
    references = ET.SubElement(project, "ItemGroup")
    for package_id, _ in sorted(roots.values()):
        ET.SubElement(references, "PackageReference", Include=package_id)
    central_versions = ET.Element("Project")
    central_options = ET.SubElement(central_versions, "PropertyGroup")
    ET.SubElement(central_options, "ManagePackageVersionsCentrally").text = "true"
    ET.SubElement(central_options, "CentralPackageTransitivePinningEnabled").text = "true"
    central = ET.SubElement(central_versions, "ItemGroup")
    for package_id, version in sorted(pins.values()):
        ET.SubElement(central, "PackageVersion", Include=package_id, Version=f"[{version}]")
    with tempfile.TemporaryDirectory() as temporary:
        directory = Path(temporary)
        ET.ElementTree(central_versions).write(directory / "Directory.Packages.props", encoding="utf-8", xml_declaration=True)
        ET.ElementTree(project).write(directory / "profile.csproj", encoding="utf-8", xml_declaration=True)
        subprocess.run([
            "dotnet", "restore", directory / "profile.csproj", "--configfile", nuget_config.resolve(), "--packages", directory / "packages",
            # Nuplane resolves nuspec dependencies even when the SDK would prune shared-framework packages.
            "-p:RestoreEnablePackagePruning=false", "-p:NuGetAudit=false",
            "-p:WarningsAsErrors=NU1603%3BNU1605%3BNU1608"], check=True)
        graph = json.loads((directory / "obj/project.assets.json").read_text(encoding="utf-8"))
    return sorted(package_identities(graph["targets"]["net10.0"]), key=lambda package: package[0].lower())


def pin(args):
    versions = read_versions(args.versions)
    roots = read_roots(args.packages, versions, args.packs)
    settings = args.host / "appsettings.json"
    configuration = read_settings(settings)
    supplied, shared = host_packages(args.host, roots, versions, configuration)
    feeds = {feed["Name"]: feed for feed in configuration["Nuplane"]["Setup"]["Feeds"]}
    for package_id, version in restore({**shared, **versions, **roots}, roots, args.nuget_config):
        if supplied.get(package_id.lower(), (None, ""))[1].lower() != version.lower():
            feed = feeds["elsa-4" if package_id.lower() in versions else "nuget"]
            feed.setdefault("IncludePatterns", []).append(f"{package_id} [{version}]")
    settings.write_text(json.dumps(configuration, indent=2) + "\n", encoding="utf-8")
    # Package numbers differ from the image's. Whoever builds an own image on this one reads here which packages fit it.
    # Elsa.Cli is the project of the migration tool, which the image carries itself.
    (args.host / "package-versions.json").write_text(json.dumps(
        {package: version for package, version in sorted(versions.values()) if package != "Elsa.Cli"}, indent=2) + "\n",
        encoding="utf-8")
    print(f"The host downloads {sum(len(feed['IncludePatterns']) for feed in feeds.values())} packages by default")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--packages", required=True, type=Path, help="the list of packages")
    parser.add_argument("--packs", required=True, type=Path, help="the folder of the packs that the list can name")
    parser.add_argument("--versions", required=True, type=Path, help="the pack properties of the version calculator")
    parser.add_argument("--host", required=True, type=Path, help="the published host, whose appsettings.json is changed")
    parser.add_argument("--nuget-config", required=True, type=Path, help="build-time NuGet sources")
    pin(parser.parse_args())

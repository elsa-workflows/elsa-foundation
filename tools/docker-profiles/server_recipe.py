"""What the scripts that build a server profile image share: its recipe, and the package feed it restores from."""

import importlib.util
from pathlib import Path
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[2]
SERVER = Path("docker/profiles")
LOCKS = ("packages.lock.json", "nuplane.lock.json")


def load_assembler(path):
    spec = importlib.util.spec_from_file_location("elsa_profile_assembler", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def package_source_config(assembler, config, feed, supplied):
    """Write a NuGet.config that takes the SUPPLIED package IDs from FEED and every other package from its usual source."""
    configuration = ET.parse(assembler.default_nuget_config(config))
    sources = configuration.find("packageSources")
    mappings = configuration.find("packageSourceMapping")
    # Exact mappings take precedence over upstream patterns. Remove any competing exact mappings.
    for upstream in mappings:
        for package in list(upstream):
            if package.get("pattern", "").casefold() in supplied:
                upstream.remove(package)
    key = "Selected Packages artifact"
    ET.SubElement(sources, "add", key=key, value=str(feed))
    local = ET.SubElement(mappings, "packageSource", key=key)
    for package_id in sorted(supplied):
        ET.SubElement(local, "package", pattern=package_id)
    configuration.write(config, encoding="utf-8", xml_declaration=True)


def use_package_feed(dockerfile):
    """Let a Server profile recipe assemble from the `packagefeed` build context, whose NuGet.config names the sources."""
    recipe = dockerfile.read_text(encoding="utf-8")
    assemble = "RUN elsa-profile assemble "
    if recipe.count(assemble) != 2:
        raise ValueError("The Server profile recipe changed how it assembles its packages")
    dockerfile.write_text(recipe.replace(
        assemble, "RUN --mount=type=bind,from=packagefeed,source=.,target=/package-feed "
                  "elsa-profile assemble --nuget-config /package-feed/NuGet.config "), encoding="utf-8")

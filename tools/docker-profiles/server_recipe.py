"""What the scripts that build a server profile image share.

A server profile is the Foundation image plus the packages that its packages.txt names. Rivetline, a build tool that
.config/dotnet-tools.json pins, resolves those packages against what the Foundation image supplies, and writes the lock that
the host checks them with.
"""

from contextlib import contextmanager
import json
from pathlib import Path
import shutil
import subprocess
import sys
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[2]
SERVER = Path("docker/profiles")
FOUNDATION = Path("hosts/src/Elsa.Foundation.Host")
sys.path.insert(0, str(ROOT / SERVER))
from profile_inputs import expand_pack_references, read_roots, read_settings, read_versions  # noqa: E402

LOCK = "app/nuplane.lock.json"
REGISTRY_IMAGE = "registry:3.1.5@sha256:b16f50434f3fc0f545c4b340b166b0d80f229c027859729bff1407396d006586"


def docker(*args):
    return subprocess.run(["docker", *args], check=True, stdout=subprocess.PIPE, text=True).stdout.strip()


def package_source_config(source, config, feed, supplied):
    """Write a NuGet.config that takes the SUPPLIED package IDs from FEED and every other package from its usual source."""
    configuration = ET.parse(source / "NuGet.config")
    sources = configuration.find("packageSources")
    mappings = configuration.find("packageSourceMapping")
    supplied = {package.casefold() for package in supplied}
    # Exact mappings take precedence over upstream patterns. Remove any competing exact mappings.
    for upstream in mappings:
        for package in list(upstream):
            if package.get("pattern", "").casefold() in supplied:
                upstream.remove(package)
    for name, patterns in (("Elsa 4 Preview", ("Elsa.*", "Elsa3.*")), ("nuget.org", ("*",))):
        for pattern in patterns:
            ET.SubElement(mappings.find(f"packageSource[@key='{name}']"), "package", pattern=pattern)
    key = "Selected Packages artifact"
    ET.SubElement(sources, "add", key=key, value=str(feed))
    local = ET.SubElement(mappings, "packageSource", key=key)
    for package_id in sorted(supplied):
        ET.SubElement(local, "package", pattern=package_id)
    configuration.write(config, encoding="utf-8", xml_declaration=True)


@contextmanager
def published(foundation):
    """Rivetline reads what the Foundation image supplies from a registry. Put the local image FOUNDATION in one that lives
    as long as the build, and yield its reference by digest there."""
    registry = docker("run", "--detach", "--rm", "--publish", "127.0.0.1::5000", REGISTRY_IMAGE)
    repository = f"{docker('port', registry, '5000/tcp')}/elsa-foundation-host"
    try:
        docker("tag", foundation, repository)
        docker("push", "--quiet", repository)
        digests = json.loads(docker("image", "inspect", "--format", "{{json .RepoDigests}}", repository))
        docker("image", "rm", repository)
        yield next(digest for digest in digests if digest.startswith(f"{repository}@"))
    finally:
        # What Rivetline pulled, by the digest of its platform.
        for name in docker("image", "ls", "--digests", "--format", "{{.Repository}}@{{.Digest}}", repository).split():
            docker("image", "rm", name)
        docker("rm", "--force", "--volumes", registry)


def merge(settings, overrides):
    for name, value in overrides.items():
        if isinstance(settings.get(name), dict) and isinstance(value, dict):
            merge(settings[name], value)
        else:
            settings[name] = value


def write_settings(source, profile, output):
    """Lay the settings of PROFILE over the host's. An image has one appsettings.json, because module management edits that file."""
    layers = {"appsettings.json": [source / FOUNDATION / "appsettings.json", source / SERVER / "baked-packages.json"],
              # The one a host has that is built with computed package versions (hosts/src/ComputedProductionSettings.targets).
              "appsettings.Production.json": [source / FOUNDATION / "ComputedVersions/appsettings.Production.json"]}
    output.mkdir(exist_ok=True)
    for name, files in layers.items():
        overlay = source / SERVER / profile / "settings" / name
        settings = {}
        for file in [*files, *([overlay] if overlay.is_file() else [])]:
            merge(settings, read_settings(file))
        (output / name).write_text(json.dumps(settings, indent=2) + "\n", encoding="utf-8")


def prepare_context(source, profile, foundation, platform, versions, nuget_config, output, env=None):
    """Write the Docker build context of PROFILE to OUTPUT: its own files, its settings, and its locked packages in `app`.

    FOUNDATION is the reference by digest of the Foundation image, in a registry.
    """
    shutil.copytree(source / SERVER / profile, output)
    write_settings(source, profile, output / "settings")
    packages = read_roots(output / "packages.txt", read_versions(versions), source / SERVER / "packs")
    work = output.with_name(f"{output.name}-rivetline")
    (work / "context").mkdir(parents=True)
    shutil.copy(nuget_config, work / "NuGet.config")
    recipe = work / "recipe.json"
    recipe.write_text(json.dumps({"schemaVersion": 1, "targets": [{
        "name": "server", "platform": platform, "baseImage": foundation, "context": "context",
        "allowPrerelease": True, "useHostPackages": True, "nuGetConfig": "NuGet.config",
        "packages": {package: version for package, version in sorted(packages.values())},
        "assembly": {"packagesTo": "/app/profile-packages", "nuplaneTo": "/app", "nuplaneFeed": "profile-packages"},
    }]}, indent=2) + "\n", encoding="utf-8")
    for command in (["restore"], ["run", "rivetline", "--", "prepare", "--recipe", recipe, "--output", work / "prepared"]):
        subprocess.run(["dotnet", "tool", *command], cwd=source, check=True, env=env)
    (work / "prepared/targets/server/app").rename(output / "app")

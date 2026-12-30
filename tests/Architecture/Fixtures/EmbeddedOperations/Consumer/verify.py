"""Publish the Decisions example and its two negative controls from a local feed."""

import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory
from xml.etree import ElementTree

HERE = Path(__file__).resolve().parent
REPO = next(path for path in HERE.parents if (path / "Elsa.Server.slnx").exists())
WEB = "Microsoft.AspNetCore.App"
RUNTIME = "Microsoft.NETCore.App"


# Exact inputs of this bounded example. The concrete container belongs to the consumer alone.
CORE = "Elsa.Decisions.Core"
CONTAINER = "Microsoft.Extensions.DependencyInjection"
CORE_PACKAGES = {CORE, "Elsa.Serialization.Core", "Elsa.Events.Core", "Elsa.Pipelines.Core", "Elsa.Primitives",
                 "Microsoft.Extensions.DependencyInjection.Abstractions"}


def core_closure(target, stage):
    """Trace real edges, including any introduced only by packaging."""
    nodes = {key.split("/")[0]: (key, entry) for key, entry in target.items()}
    require(len(nodes) == len(target), f"{stage} has ambiguous versions")
    reached = set()

    def visit(name, parents):
        path = " -> ".join([stage, "Consumer", *parents, name])
        require(name not in parents, f"Cyclic dependency {path}")
        require(name in nodes, f"Missing dependency {path}")
        require(name in CORE_PACKAGES, f"Unexpected dependency {path}")
        key, entry = nodes[name]
        reached.add(key)
        for kind in ("runtime", "runtimeTargets", "native"):
            for asset, options in entry.get(kind, {}).items():
                if Path(asset).name == "_._":
                    continue
                managed = kind != "native" and options.get("assetType", "runtime") == "runtime"
                require(managed and Path(asset).name == name + ".dll", f"Unexpected runtime asset {path} -> {asset}")
        for framework in entry.get("frameworkReferences", []):
            require(framework == RUNTIME, f"Unexpected framework {path} -> {framework}")
        for dependency in entry.get("dependencies", {}):
            visit(dependency, parents + [name])

    visit(CORE, [])
    extra = set(nodes) - CORE_PACKAGES - {"Consumer", CONTAINER}
    require(not extra, f"{stage} has unexpected consumer dependencies {sorted(extra)}")
    return reached


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def project_xml(references, executable=False):
    output = "<OutputType>Exe</OutputType>" if executable else ""
    return f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    {output}
  </PropertyGroup>
  <ItemGroup>{references}</ItemGroup>
</Project>"""


def verify(root, feed, host, version, mode):
    consumer = root / "Consumer"
    consumer.mkdir()
    packages = root / "packages"
    environment = dict(os.environ, NUGET_PACKAGES=str(packages), NUGET_HTTP_CACHE_PATH=str(root / "http"))
    shutil.copy(HERE / "Program.cs", consumer)
    # The current package ships contracts. Exercise its real default sources without the shell feature.
    for source in ("DecisionEngine.cs", "DecisionLanguage.cs", "DecisionXml.cs"):
        shutil.copy(REPO / "modules/Decisions/src/Elsa.Decisions" / source, consumer)

    item = ElementTree.parse(REPO / "Directory.Packages.props").find(f".//PackageVersion[@Include='{CONTAINER}']")
    references = (f'<PackageReference Include="Elsa.Decisions.Core" Version="[{version}]" />'
                  f'<PackageReference Include="{CONTAINER}" Version="[{item.attrib["Version"]}]" />')
    framework = f'<FrameworkReference Include="{WEB}" />'
    if mode == "direct":
        references += framework
    if mode == "helper":
        helper = root / "Helper"
        helper.mkdir()
        (helper / "Helper.csproj").write_text(project_xml(framework))
        references += '<ProjectReference Include="../Helper/Helper.csproj" />'

    (consumer / "Consumer.csproj").write_text(project_xml(references, executable=True))
    output = root / "output"
    subprocess.run(["dotnet", "publish", "Consumer.csproj", "-c", "Release", "--no-self-contained",
                    "--source", feed, "-o", output, "--nologo"], cwd=consumer, env=environment, check=True)

    assets = json.loads((consumer / "obj/project.assets.json").read_text())
    require([Path(folder).resolve() for folder in assets["packageFolders"]] == [packages.resolve()], "Shared package cache")
    published = json.loads((output / "Consumer.deps.json").read_text())
    installed = published["libraries"]
    require(f"Elsa.Decisions.Core/{version}" in installed, "Missing installed Core package")
    if mode == "clean":
        restored = core_closure(assets["targets"]["net10.0"], "Restore")
        installed_closure = core_closure(published["targets"][published["runtimeTarget"]["name"]], "Published")
        require(installed_closure == restored, f"Installed closure differs from restore {installed_closure ^ restored}")
    runtime = json.loads((output / "Consumer.runtimeconfig.json").read_text())["runtimeOptions"]
    frameworks = {entry["name"] for entry in runtime.get("frameworks", [runtime.get("framework")])}
    expected = {RUNTIME} if mode == "clean" else {RUNTIME, WEB}
    require(frameworks == expected, f"{mode} has unexpected frameworks {frameworks}")
    launch = subprocess.run([host, output / "Consumer.dll"], cwd=output, env=environment, capture_output=True, text=True)
    if mode == "clean":
        require(all(entry["type"] == "package" for entry in assets["libraries"].values()), "Unexpected project input")
        require(launch.returncode == 0 and launch.stdout.strip() == "Approved at the inclusive limit.",
                f"Pure evaluation failed. {launch.stderr}")
        print(f"Consumer -> Elsa.Decisions.Core/{version} on {RUNTIME}. {launch.stdout.strip()}")
        print("Source-compiled default and fixture DI passed. Package-provided registration remains unverified.")
        return

    if mode == "helper":
        helper = next(entry for key, entry in assets["targets"]["net10.0"].items() if key.startswith("Helper/"))
        require(WEB in helper["frameworkReferences"], "Missing transitive framework edge")
    else:
        require(WEB in assets["project"]["frameworks"]["net10.0"]["frameworkReferences"], "Missing direct framework edge")
    require(launch.returncode != 0 and WEB in launch.stderr, "Expected a missing ASP.NET Core runtime")
    print("Confirmed missing framework. Consumer -> " + ("Helper -> " if mode == "helper" else "") + WEB)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--feed", type=Path, required=True, help="Local feed with the freshly packed closure and DI packages.")
    parser.add_argument("--host", type=Path, required=True, help="Path to dotnet with only Microsoft.NETCore.App installed.")
    parser.add_argument("--version", default="4.0.0-dev")
    args = parser.parse_args()
    host = args.host.absolute()
    runtimes = subprocess.check_output([host, "--list-runtimes"], text=True).splitlines()
    require({line.split()[0] for line in runtimes} == {RUNTIME}, "Expected a .NET-only host")
    for mode in ("clean", "direct", "helper"):
        with TemporaryDirectory() as directory:
            verify(Path(directory), args.feed.resolve(strict=True), host, args.version, mode)


if __name__ == "__main__":
    main()

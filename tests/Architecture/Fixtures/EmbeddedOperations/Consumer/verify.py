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

    dependency = "Microsoft.Extensions.DependencyInjection"
    item = ElementTree.parse(REPO / "Directory.Packages.props").find(f".//PackageVersion[@Include='{dependency}']")
    references = (f'<PackageReference Include="Elsa.Decisions.Core" Version="[{version}]" />'
                  f'<PackageReference Include="{dependency}" Version="[{item.attrib["Version"]}]" />')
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
    installed = json.loads((output / "Consumer.deps.json").read_text())["libraries"]
    require(f"Elsa.Decisions.Core/{version}" in installed, "Missing installed Core package")
    runtime = json.loads((output / "Consumer.runtimeconfig.json").read_text())["runtimeOptions"]
    frameworks = {entry["name"] for entry in runtime.get("frameworks", [runtime.get("framework")])}
    expected = {RUNTIME} if mode == "clean" else {RUNTIME, WEB}
    require(frameworks == expected, f"{mode} has unexpected frameworks {frameworks}")
    launch = subprocess.run([host, output / "Consumer.dll"], cwd=output, env=environment, capture_output=True, text=True)
    if mode == "clean":
        require(all(entry["type"] == "package" for entry in assets["libraries"].values()), "Unexpected project input")
        forbidden = [name for name in installed if name.lower().startswith(("cshells", "microsoft.aspnetcore"))
                     or "entityframeworkcore" in name.lower()]
        require(not forbidden, f"Unexpected installed dependencies {forbidden}")
        require(launch.returncode == 0 and launch.stdout.strip() == "Approved at the inclusive limit.",
                f"Pure evaluation failed. {launch.stderr}")
        print(f"Consumer -> Elsa.Decisions.Core/{version} on {RUNTIME}. {launch.stdout.strip()}")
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

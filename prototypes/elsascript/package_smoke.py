"""Prove the two NuGet packages can be consumed outside the repository, using an empty NuGet cache."""
from pathlib import Path
import subprocess
import sys
import tempfile

feed = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else Path(__file__).resolve().parent / "packages"
with tempfile.TemporaryDirectory() as work:
    folder = Path(work)
    (folder / "Consumer.csproj").write_text("""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
    <PackageReference Include="Example.Shipping" Version="1.2.0-innovation" />
    <PackageReference Include="Example.Resilience" Version="1.0.0-innovation" />
  </ItemGroup>
</Project>""")
    (folder / "Program.cs").write_text('''
using Elsa.Activities;
using ElsaScript;
using Example.Shipping;
using Example.Resilience;
using Microsoft.Extensions.DependencyInjection;

using var host = new ServiceCollection().AddShipping().BuildServiceProvider(validateScopes:true);
using var scope = host.CreateScope();
var registry = scope.ServiceProvider.GetRequiredService<IActivityRegistry>();
var shipping = registry.Find("Shipping.CalculateShippingCost", "1.0.0");
if (shipping?.Create(scope.ServiceProvider) is not CalculateShippingCost activity ||
    activity.GetType().Assembly.GetReferencedAssemblies().Any(a => a.Name.StartsWith("ElsaScript")) ||
    registry.All.Count != 2) throw new Exception("Shipping registration failed.");
var catalog = new Catalog();
catalog.Calls.Add("delay", new(new("Unit"), new Shape("Duration")));
new Resilience().Register(catalog);
var script = Script.Compile("""
    import { retry, upperCase } from "Resilience"
    workflow Sample() {
        retry({ attempts: 2, delay: 1s }) { upperCase("sample") } exhausted {}
    }
    """, catalog);
if (script.Expansions.Count != 1 || script.Bindings.Count != 2) throw new Exception("Extension expansion failed.");
Console.WriteLine("PASS  independent package consumer, resolved shipping services, utility and retry expansion");
''')
    subprocess.run(["dotnet", "restore", "--source", feed, "--packages", folder / "cache"], cwd=folder, check=True)
    subprocess.run(["dotnet", "run", "--no-restore", "-c", "Release"], cwd=folder, check=True)

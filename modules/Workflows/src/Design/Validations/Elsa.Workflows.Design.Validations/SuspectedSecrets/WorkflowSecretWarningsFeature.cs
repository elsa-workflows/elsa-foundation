using CShells.Features;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Design.Validations.SuspectedSecrets;

/// <summary>
/// Adds a warning to draft validation for each value that appears to hold a secret in plain text. It is optional: a host
/// that leaves it out has the other checks unchanged. A host with its own rules leaves it out and registers its own
/// <see cref="IDraftValidator"/>.
/// </summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Workflows")]
[ManifestFeatureCategory("Design")]
[ManifestFeatureCategory("Validation")]
[ShellFeature(
    name: "WorkflowSecretWarnings",
    DisplayName = "Workflow Secret Warnings",
    Description = "Warns when a workflow appears to hold a secret in plain text. It never blocks publication.",
    DependsOn = new object[] { "WorkflowDesignValidations" }
)]
public class WorkflowSecretWarningsFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services) => services.AddScoped<IDraftValidator, SuspectedSecretWarnings>();
}

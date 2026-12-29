using CShells.Configuration;
using Elsa.Modularity.Api;
using Elsa.Persistence.EntityFrameworkCore.Tooling;
using Microsoft.Extensions.Configuration;

[assembly: EfToolingShellDefaults(typeof(Elsa.Workbench.WorkbenchEfToolingShellDefaults))]
[assembly: EfCandidateEnvironmentInputs(1, "workbench-json-explicit-environment-v1")]

namespace Elsa.Workbench;

/// <summary>Workbench defaults shared by its live CShells host and EF tooling.</summary>
public sealed class WorkbenchEfToolingShellDefaults : IEfToolingShellDefaults
{
    public void Configure(ShellBuilder builder, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configuration);

        builder.WithFeature<ModularityApiFeature>();
    }
}

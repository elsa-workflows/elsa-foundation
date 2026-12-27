using CShells.Configuration;
using Elsa.Persistence.EntityFrameworkCore.Tooling;
using Microsoft.Extensions.Configuration;

[assembly: EfToolingShellDefaults(typeof(FoundationEfToolingShellDefaults))]

/// <summary>Declares to EF tooling and to the running host that Foundation adds no features in code: its shells come from configuration alone.</summary>
public sealed class FoundationEfToolingShellDefaults : IEfToolingShellDefaults
{
    public void Configure(ShellBuilder builder, IConfiguration configuration)
    {
    }
}

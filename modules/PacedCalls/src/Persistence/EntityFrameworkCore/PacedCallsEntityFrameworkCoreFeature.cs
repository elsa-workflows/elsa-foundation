using CShells.Features;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.PacedCalls.Persistence.EntityFrameworkCore;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Paced calls")]
[ManifestFeatureCategory("Persistence")]
[UsesEfModule(PacedCallsEfModule.Name)]
[ShellFeature(name: "PacedCallsEntityFrameworkCore", DisplayName = "Paced Calls Entity Framework Core",
    Description = "Keeps the calls that wait for an external endpoint in the database, and holds all hosts to the endpoint's limits.",
    DependsOn = ["PacedCalls"])]
public class PacedCallsEntityFrameworkCoreFeature : IShellFeature
{
    [ManifestSetting(DisplayName = "Provider", Description = "Sqlite, SqlServer, PostgreSql or MySql; the host supplies the selected provider package.", Category = "Persistence")]
    public string Provider { get; set; } = "Sqlite";

    [ManifestSetting(DisplayName = "Connection string", Description = "Optional explicit database connection string.", Category = "Persistence", Secret = true)]
    public string? ConnectionString { get; set; }

    [ManifestSetting(DisplayName = "Connection name", Description = "Named database connection when the explicit string is omitted.", Category = "Persistence")]
    public string? ConnectionName { get; set; }

    [ManifestSetting(DisplayName = "Schema", Description = "Optional module schema. Ignored on Sqlite and refused on MySql, where the database is named in the connection string.", Category = "Persistence")]
    public string? Schema { get; set; }

    public virtual void ConfigureServices(IServiceCollection services) =>
        services.AddPacedCallsEntityFrameworkCore(Provider, ConnectionString, ConnectionName, Schema);
}

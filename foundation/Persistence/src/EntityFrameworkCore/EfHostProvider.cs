using Microsoft.Extensions.Configuration;

namespace Elsa.Persistence.EntityFrameworkCore;

/// <summary>
/// The relational provider of every EF module and store that names none itself, so a host states its database once: this key
/// for the provider, <c>ConnectionStrings:Elsa</c> for the connection (<see cref="EfConnectionDefaults"/>) and
/// <see cref="EfSchema.ConfigurationKey"/> for the schema. A module's own <c>Provider</c> wins, and without either a module
/// uses SQLite.
/// </summary>
/// <remarks>
/// A module picks its provider while its feature registers services, before any configuration can be resolved from them. So
/// the host fills the setting in before it constructs the features (<see cref="ResourceResolution.EfPersistencePreparation"/>).
/// </remarks>
public static class EfHostProvider
{
    /// <summary>
    /// <c>Elsa:Persistence:EntityFramework:Provider</c>, or the environment variable
    /// <c>Elsa__Persistence__EntityFramework__Provider</c>: Sqlite, SqlServer, PostgreSql or MySql.
    /// </summary>
    public const string ConfigurationKey = "Elsa:Persistence:EntityFramework:Provider";

    /// <summary>The provider <paramref name="configuration"/> names for the host, or <see langword="null"/> when it names none.</summary>
    public static string? Read(IConfiguration? configuration) => NonBlank(configuration?[ConfigurationKey]);

    internal static string? NonBlank(string? provider) => string.IsNullOrWhiteSpace(provider) ? null : provider;
}

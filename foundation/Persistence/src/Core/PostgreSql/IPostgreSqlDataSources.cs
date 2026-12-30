using System.Data.Common;

namespace Elsa.Persistence.Core.PostgreSql;

/// <summary>
/// Supplies the PostgreSQL connections whose password is not in their connection string, such as a short-lived token of a cloud
/// identity. A host registers at most one, as an instance on its own container, so that every shell shares its connection pools.
/// Without one, Elsa connects with the connection string alone.
/// </summary>
/// <remarks>
/// When a password can't be had for the moment, throw an <see cref="IOException"/> from the data source's password provider. Npgsql then
/// calls the failure transient, and Elsa tries again instead of treating it as a defect.
/// </remarks>
public interface IPostgreSqlDataSources
{
    /// <summary>
    /// The data source that connects with <paramref name="connectionString"/>, the same one for the same string, or
    /// <see langword="null"/> when the string holds all that signing in needs. The caller doesn't dispose it.
    /// </summary>
    DbDataSource? Find(string connectionString);
}

namespace Elsa.Persistence.EntityFramework;

/// <summary>
/// A context that can recognize a store on which its migrations cannot run.
/// <see cref="EfDatabaseMigrator"/> checks before migrating or recommending migration.
/// </summary>
public interface IEfMigrationPrecondition
{
    /// <summary>
    /// Returns null if the migrations may run, or an actionable reason to refuse this store.
    /// Only read the store. Another host may be migrating it concurrently.
    /// Let cancellation and database failures propagate.
    /// </summary>
    Task<string?> GetMigrationRefusalAsync(CancellationToken cancellationToken = default);
}

namespace Elsa.Persistence.EntityFramework;

/// <summary>A provider context whose migrations must refuse some databases.</summary>
public interface IEfMigrationPrecondition
{
    /// <summary>
    /// The SQL that fails on a database the generated migration script must not touch, or null when the script needs no check. It
    /// runs first in every transaction of the script, so it must also accept a database that has only some of the migrations. It
    /// changes nothing itself, and is made without a database. Only PostgreSQL scripts use it: there a statement that fails also
    /// undoes the schema changes of its transaction.
    /// </summary>
    string? GetScriptSql() => null;

    /// <summary>
    /// Why this build's migrations must not run on the database, with what to do about it, or null when they may.
    /// <see cref="EfDatabaseMigrator"/> asks before it migrates and before it validates, also when nothing is pending. Only read:
    /// another host may be migrating the database at the same time. Let cancellation and database failures through.
    /// </summary>
    Task<string?> GetRefusalAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);
}

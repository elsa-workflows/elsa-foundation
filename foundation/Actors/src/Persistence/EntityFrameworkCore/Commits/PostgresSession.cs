using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>Makes the PostgreSQL connections that the runtime keeps open beside its transactions.</summary>
internal static class PostgresSession
{
    /// <summary>
    /// A closed connection outside the pool, to the database of the store. It is a clone of the store's own connection, because the
    /// connection string alone may not hold what signing in needs.
    /// </summary>
    internal static async Task<NpgsqlConnection> CreateAsync(Func<ActorDb> create, Action<NpgsqlConnectionStringBuilder>? configure, CancellationToken token)
    {
        await using var db = create();
        var source = (NpgsqlConnection)db.Database.GetDbConnection();
        var settings = new NpgsqlConnectionStringBuilder(source.ConnectionString) { Pooling = false, Multiplexing = false };
        configure?.Invoke(settings);
        return await source.CloneWithAsync(settings.ConnectionString, token);
    }
}

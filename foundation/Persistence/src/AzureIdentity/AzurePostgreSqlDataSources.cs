using System.Collections.Concurrent;
using System.Data.Common;
using Azure.Core;
using Elsa.Persistence.Core.PostgreSql;
using Npgsql;

namespace Elsa.Persistence.AzureIdentity;

/// <summary>
/// Uses an access token as the password of each new PostgreSQL connection. The database checks it at sign-in only, so an open or
/// pooled connection outlives its token. The credential keeps the token and renews it before it expires.
/// </summary>
internal sealed class AzurePostgreSqlDataSources(TokenCredential credential) : IPostgreSqlDataSources
{
    private static readonly TokenRequestContext Scope = new(["https://ossrdbms-aad.database.windows.net/.default"]);

    // Lazy, because each data source owns a connection pool and a lost race would leave a second one.
    private readonly ConcurrentDictionary<string, Lazy<NpgsqlDataSource?>> _dataSources = new();

    public DbDataSource? Find(string connectionString) =>
        _dataSources.GetOrAdd(connectionString, key => new(() => Create(key))).Value;

    private NpgsqlDataSource? Create(string connectionString)
    {
        var builder = new NpgsqlDataSourceBuilder(connectionString);
        if (builder.ConnectionStringBuilder is not { Password: null, Passfile: null }) return null;
        builder.UsePasswordProvider(
            _ => credential.GetToken(Scope, CancellationToken.None).Token,
            async (_, cancellationToken) => (await credential.GetTokenAsync(Scope, cancellationToken)).Token);
        return builder.Build();
    }
}

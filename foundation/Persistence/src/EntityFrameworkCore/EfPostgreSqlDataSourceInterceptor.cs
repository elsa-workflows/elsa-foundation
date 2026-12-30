using System.Data.Common;
using Elsa.Persistence.Core.PostgreSql;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Elsa.Persistence.EntityFrameworkCore;

/// <summary>
/// Lets a context take its connection from the host's <see cref="IPostgreSqlDataSources"/> and still be configured with a connection
/// string. Contexts compare that string to share a transaction, which a context bound to a data source doesn't have. EF also asks here
/// for the connection to the maintenance database with which it creates a missing one.
/// </summary>
internal sealed class EfPostgreSqlDataSourceInterceptor(IPostgreSqlDataSources dataSources) : DbConnectionInterceptor
{
    public override InterceptionResult<DbConnection> ConnectionCreating(ConnectionCreatingEventData eventData, InterceptionResult<DbConnection> result) =>
        eventData.ConnectionString is { } connectionString && dataSources.Find(connectionString) is { } dataSource
            ? InterceptionResult<DbConnection>.SuppressWithResult(dataSource.CreateConnection())
            : result;
}

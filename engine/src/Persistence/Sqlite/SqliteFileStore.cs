using Elsa.Primitives.Exceptions;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Microsoft.Data.Sqlite;

namespace Elsa.Workflows.Engine.Persistence.Sqlite;

public static partial class SqliteEmbeddedHosting
{
    /// <summary>Deliveries to one SQLite file from code that takes no turn behind its writers. Each transaction holds the file only while it runs.</summary>
    internal sealed class SqliteFileStore(string databasePath, string workflowType, SqliteDirectRequests? requests, bool holdReplyEdge)
        : IDeliveryStore
    {
        public async Task<T> RunAsync<T>(Func<IDeliveryTransaction, CancellationToken, Task<T>> work, CancellationToken token, bool readOnly = false,
            CancellationToken? caller = null)
        {
            try
            {
                using var file = AcquireResolvedFile(ResolveFilePath(databasePath), forRuntime: false, requests, token, out _, holdReplyEdge)!;
                requests?.RequireBinding(file.Path, workflowType);
                IDeliveryStore store = new DeliveryStore(() => new EngineDb(file.Options));
                return await store.RunAsync(work, token, readOnly, caller);
            }
            catch (SqliteException error) when (error.SqliteErrorCode is 5 or 6)
            {
                token.ThrowIfCancellationRequested();
                throw new TimeoutException("The SQLite file stayed locked.", error);
            }
        }

        public bool IsTemporary(Exception error) => DatabaseFailures.IsTemporary(error);
    }
}

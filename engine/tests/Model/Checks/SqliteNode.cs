using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Elsa.Workflows.Engine.Nodes;
using Microsoft.Extensions.Logging;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class SqliteNode
{
    /// <summary>The shipped SQLite node over a file that is known up front.</summary>
    internal static SqliteEmbeddedHostedService Over(string databasePath, string node, Contract.IActorType actor, Action<string> endProcess,
        LoopOptions? options = null, bool fenceInBatch = true, ILogger<SqliteEmbeddedHostedService>? logger = null,
        SqliteEmbeddedHosting.SqliteDirectRequests? requests = null) =>
        SqliteEmbeddedHostedService.ForShipped(node, actor, endProcess, options, fenceInBatch, logger, () => (databasePath, requests));
}

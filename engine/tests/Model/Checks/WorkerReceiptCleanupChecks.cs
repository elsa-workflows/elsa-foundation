using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.Server;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using static Elsa.Actors.Persistence.EntityFrameworkCore.Testing.ReceiptCleanup;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class WorkerReceiptCleanupChecks
{
    internal static async Task<int> RunAsync(bool server)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = budget.Token;
        var directory = server ? null : Directory.CreateTempSubdirectory("worker-receipt-cleanup-");
        try
        {
            var path = directory is null ? null : Path.Combine(directory.FullName, "receipts.db");
            var check = new ReceiptCleanup(server, server && ServerDatabase.IsMySql);
            var options = new DbContextOptionsBuilder<EngineDb>().AddInterceptors(check.Interceptors);
            if (server)
                options.UseServer(ServerDatabase.Connection);
            else
                options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = path!, Pooling = false }.ToString());
            var eventHost = new RootPublicEventHost(Kind);
            EngineDb Open() => new EngineDb(options.Options, eventHost);

            await using (var db = Open())
            {
                if (server && !await ServerDatabase.IsEmptyAsync(db, token)) throw new InvalidOperationException("The database must start empty.");
                await ProductStore.PrepareAsync(db, token);
            }

            var scope = Elsa.Actors.Testing.ContractScopes.Bind(Tenant);
            var starts = server
                ? ServerHosting.CreateRequests(Open, "receipt-owner", Kind, protectRootStart: Protect)
                    .BindProtectedRootStarts(scope)
                : SqliteEmbeddedHosting.CreateRequests(path!, "receipt-owner", Kind, protectRootStart: Protect)
                    .BindProtectedRootStarts(scope);
            return await check.RunAsync(Open, starts.StartAsync, token);
        }
        finally { directory?.Delete(recursive: true); }
    }

    private static ValueTask<bool> Protect(PendingRootStart pending, CancellationToken _) =>
        ValueTask.FromResult(pending.Type == Kind && PendingRootStart.OwnsIssuance(pending.Issuance));

}

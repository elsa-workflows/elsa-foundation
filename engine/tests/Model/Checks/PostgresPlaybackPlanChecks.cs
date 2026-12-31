using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Server;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using static Elsa.Workflows.Engine.Model.Checks.PlaybackChecks;
using Contract = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>
/// A commit that adds playback rows looks up the rows of its own workflows only. PostgreSQL takes a list of rows for a hundred rows, whatever it holds,
/// and once it knows a few hundred stored rows, reading them all looks cheaper than a hundred lookups. It then keeps that plan while the tables grow.
/// </summary>
internal static class PostgresPlaybackPlanChecks
{
    private const int Stored = 2_000;
    private const int Added = 400;

    internal static async Task<int> RunAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = deadline.Token;
        var actor = new PlaybackObservationProbe();
        var options = new DbContextOptionsBuilder<EngineDb>().UseServer(ServerDatabase.Connection).Options;
        EngineDb Open() => ServerHosting.CreateContext(options, actor.Type);
        await using var db = Open();
        Require(await ServerDatabase.IsEmptyAsync(db, token), "the playback plan fixture is an empty database");
        await ProductStore.PrepareAsync(Open, token, Defaults.ServerPartitions);

        const string node = "playback-plan";
        var requests = ServerHosting.CreateRequests(Open, node, actor.Type);
        IHostedService owner = new ServerHostedService(Open, node, actor, message => throw new InvalidOperationException(message), requests: requests);
        await using var lifetime = (IAsyncDisposable)owner;
        var ingress = await ServerHosting.OpenFoundationAsync(Open, actor.Type, requests, cancellationToken: token);
        await owner.StartAsync(token);

        await StartAsync(0, Stored);
        await db.Database.ExecuteSqlRawAsync("""ANALYZE "elsa_engine_journal", "elsa_engine_playback_activity", "elsa_engine_playback_scope" """, token);
        var before = await RowsReadAsync();
        await StartAsync(Stored, Added);
        var read = await RowsReadAsync() - before;
        await owner.StopAsync(token);
        Require(read <= 10 * Added, $"adding {Added} playback rows beside {Stored} others reads a few rows for each ({read})");
        return 0;

        async Task StartAsync(int first, int count)
        {
            // Starts that wait together share a commit, so that a commit has a list of rows.
            foreach (var starts in Enumerable.Range(first, count).Chunk(100))
            {
                var admitted = await Task.WhenAll(starts.Select(number => ingress.SendAsync(EmbeddedActorTenant.Bind("default"),
                    new Target.Start(new Contract.StartSpec(actor.Type, $"run-{number}")), $"start-{number}", Contract.Kinds.Start, cancellationToken: token).AsTask()));
                if (admitted.Any(start => start.Outcome != AdmissionOutcome.Accepted)) throw new InvalidOperationException("A start was not accepted.");
            }
            while (await db.Database.SqlQueryRaw<int>("""SELECT COUNT(*)::integer AS "Value" FROM "elsa_engine_actor" WHERE "Status" IS NOT NULL """).SingleAsync(token) < first + count)
                await Task.Delay(25, token);
        }

        // PostgreSQL adds what a session did to these counts once the session has been idle for a second.
        async Task<long> RowsReadAsync()
        {
            await Task.Delay(TimeSpan.FromSeconds(2), token);
            return await db.Database.SqlQueryRaw<long>("""
                SELECT SUM(seq_tup_read + COALESCE(idx_tup_fetch, 0))::bigint AS "Value" FROM pg_stat_user_tables
                WHERE relname IN ('elsa_engine_journal', 'elsa_engine_playback_activity', 'elsa_engine_playback_scope')
                """).SingleAsync(token);
        }
    }
}

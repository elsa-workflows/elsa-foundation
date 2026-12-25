using Elsa.Endurance.Cluster;
using Npgsql;

namespace Elsa.Endurance.Checks;

/// <summary>Reads the tables of the engine directly, so the checks don't depend on what Elsa says about itself.</summary>
internal sealed class EngineDatabase(PostgresServer postgres, Findings findings)
{
    // The numbers are ActorStatus as it is stored.
    private const string UnhealthyRuns = """
        SELECT "Reference",
               CASE "Status" WHEN 2 THEN 'faulted run' ELSE 'lost run' END,
               coalesce("ParkFault", "Labels"::text)
        FROM elsa_engine_actor_list
        WHERE "Type" = '"workflow"' AND ("Status" = 2 OR "Status" = 0 AND "SortAt" < @startedBefore)
        LIMIT 100
        """;

    // A timer still starts a run now and then, so what is less than a minute old doesn't count.
    private const string Leftovers = """
        SELECT 'runs that did not end', count(*) FROM elsa_engine_actor_list WHERE "Type" = '"workflow"' AND "Status" = 0 AND "SortAt" < @before
        UNION ALL SELECT 'overdue messages', count(*) FROM elsa_engine_message WHERE NOT "Done" AND "Due" < @before
        UNION ALL SELECT 'jobs of ended runs', count(*) FROM elsa_engine_worker_assignment job
            WHERE "ReceiptUntil" IS NULL AND NOT EXISTS (SELECT 1 FROM elsa_engine_actor run WHERE run."Id" = job."Actor" AND run."Status" = 0)
        UNION ALL SELECT 'waits', count(*) FROM elsa_engine_subscription
        """;

    /// <summary>Waits until the run listens to an event, which is the moment from which it may not miss one.</summary>
    public async Task WaitForSubscriptionAsync(string runId, CancellationToken cancellationToken)
    {
        while (await ReadAsync("""
                   SELECT 1 FROM elsa_engine_subscription s JOIN elsa_engine_root r ON r."Actor" = s."Actor" WHERE r."Reference" = @run
                   """, _ => true, cancellationToken, ("run", runId)) is not { Count: > 0 })
            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
    }

    /// <summary>Looks for runs that failed, and for runs that are older than any run should get.</summary>
    public async Task FindUnhealthyRunsAsync(TimeSpan longestRun, CancellationToken cancellationToken)
    {
        var startedBefore = (DateTimeOffset.UtcNow - longestRun).ToUnixTimeMilliseconds();
        var unhealthy = await ReadAsync(UnhealthyRuns, row => (Run: row.GetString(0), Kind: row.GetString(1), Text: row.GetString(2)), cancellationToken, ("startedBefore", startedBefore));
        foreach (var (run, kind, text) in unhealthy ?? []) findings.Add(kind, run, text);
    }

    /// <summary>Counts the work that is still there after every order has ended. All of it should be gone.</summary>
    public async Task FindLeftoversAsync(CancellationToken cancellationToken)
    {
        var leftovers = await ReadAsync(Leftovers, row => (Kind: row.GetString(0), Count: row.GetInt64(1)), cancellationToken, ("before", DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeMilliseconds()));
        foreach (var (kind, count) in leftovers!.Where(leftover => leftover.Count > 0)) findings.Add("leftover", kind, $"{count} left after every order ended.");
    }

    /// <returns>The rows, or null when PostgreSQL is down because of a fault.</returns>
    public async Task<List<T>?> ReadAsync<T>(string sql, Func<NpgsqlDataReader, T> map, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        try
        {
            await using var command = postgres.Engine.CreateCommand(sql);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var rows = new List<T>();
            while (await reader.ReadAsync(cancellationToken)) rows.Add(map(reader));
            return rows;
        }
        catch (NpgsqlException) { return null; }
    }
}

using Elsa.Endurance.Cluster;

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

    // One host can have several owners. Their names differ only in the number at the end.
    private const string WorkingHosts = """
        SELECT count(DISTINCT regexp_replace(node."Id", '-local-\d+$', ''))
        FROM elsa_engine_node node JOIN elsa_engine_partition part ON part."Owner" = node."Id"
        WHERE node."LeaseUntil" > @now
        """;

    /// <summary>Waits until the run listens to an event, which is the moment from which it may not miss one.</summary>
    public async Task WaitForSubscriptionAsync(string runId, CancellationToken cancellationToken)
    {
        while (await postgres.Engine.ReadAsync("""
                   SELECT 1 FROM elsa_engine_subscription s JOIN elsa_engine_root r ON r."Actor" = s."Actor" WHERE r."Reference" = @run
                   """, _ => true, cancellationToken, ("run", runId)) is not { Count: > 0 })
            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
    }

    /// <summary>Looks for runs that failed, and for runs that are older than any run should get.</summary>
    public async Task FindUnhealthyRunsAsync(TimeSpan longestRun, CancellationToken cancellationToken)
    {
        var startedBefore = (DateTimeOffset.UtcNow - longestRun).ToUnixTimeMilliseconds();
        var unhealthy = await postgres.Engine.ReadAsync(UnhealthyRuns, row => (Run: row.GetString(0), Kind: row.GetString(1), Text: row.GetString(2)), cancellationToken, ("startedBefore", startedBefore));
        foreach (var (run, kind, text) in unhealthy ?? []) findings.Add(kind, run, text);
    }

    /// <summary>Counts the work that is still there after every order has ended. All of it should be gone.</summary>
    public async Task FindLeftoversAsync(CancellationToken cancellationToken)
    {
        var leftovers = await postgres.Engine.ReadAsync(Leftovers, row => (Kind: row.GetString(0), Count: row.GetInt64(1)), cancellationToken, ("before", DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeMilliseconds()));
        if (leftovers is null) findings.Add(Findings.TestFailed, "leftovers", "PostgreSQL gave no answer.");
        foreach (var (kind, count) in (leftovers ?? []).Where(leftover => leftover.Count > 0)) findings.Add("leftover", kind, $"{count} left after every order ended.");
    }

    /// <summary>Counts the hosts that own a share of the work at this moment.</summary>
    public async Task<long> CountWorkingHostsAsync(CancellationToken cancellationToken) =>
        await postgres.Engine.ReadAsync(WorkingHosts, row => row.GetInt64(0), cancellationToken, ("now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())) is [var count] ? count : 0;
}

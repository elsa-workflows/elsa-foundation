using System.Data.Common;
using System.Diagnostics;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Conformance;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.Conformance;

/// <summary>
/// A take, a retake and a heartbeat on MySQL that wait for a row. Connector/NET neither ends an asynchronous read at its timeout nor observes a
/// cancelled token, so the store has to end the session. Otherwise it holds the node's record and the partitions that it reached.
/// </summary>
internal static class StalledTakeChecks
{
    private static readonly TimeSpan Steady = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan Slack = TimeSpan.FromSeconds(3);

    internal static async Task Run(Func<EngineDb> create, EfStore store)
    {
        await using (var admin = create())
            await admin.Database.ExecuteSqlRawAsync("SET GLOBAL innodb_lock_wait_timeout = 50");
        var held = await store.TakeAsync(0, "stalled", Steady) ?? throw new InvalidOperationException("The first take failed.");
        foreach (var lease in new[] { TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(500) })
        {
            // Two partitions: the take locks partition 0 and waits for partition 1.
            await StallsAsync($"take, {lease.TotalMilliseconds:F0} ms", "elsa_engine_partition", 1, Failure.Transient, lease, token => store.TakeAsync([0, 1], "stalled", lease, token).AsTask());
            await StallsAsync($"retake, {lease.TotalMilliseconds:F0} ms", "elsa_engine_partition", 0, Failure.Transient, lease, token => store.RetakeAsync(0, "stalled", held.Epoch, lease, token).AsTask());
            await StallsAsync($"heartbeat, {lease.TotalMilliseconds:F0} ms", "elsa_engine_node", "stalled", Failure.Unknown, lease / 3, token => store.NodeHeartbeatAsync("stalled", lease, lease, token).AsTask());
        }

        async Task StallsAsync(string what, string table, object key, Failure expected, TimeSpan bound, Func<CancellationToken, Task> call)
        {
            await using var blocker = create();
            await using var hold = await blocker.Database.BeginTransactionAsync();
            await blocker.Database.ExecuteSqlRawAsync($"SELECT 1 FROM {table} WHERE Id = {{0}} FOR UPDATE", key);
            try { await call(CancellationToken.None).WaitAsync(bound + Slack); throw new InvalidOperationException($"{what} answered over a held row."); }
            catch (StoreException error) when (error.Failure == expected) { Console.WriteLine($"ok {what}: {expected}"); }
            using var close = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            if (bound >= TimeSpan.FromSeconds(1))
                try { await call(close.Token).WaitAsync(Slack / 3); throw new InvalidOperationException($"{what} answered over a held row."); }
                catch (OperationCanceledException error) when (error.CancellationToken == close.Token) { Console.WriteLine($"ok {what}: cancelled"); }
            await using var left = create();
            for (var waited = Stopwatch.StartNew(); ; await Task.Delay(25))
            {
                var open = await left.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM information_schema.INNODB_TRX JOIN information_schema.PROCESSLIST ON ID = trx_mysql_thread_id WHERE DB = DATABASE() AND trx_mysql_thread_id NOT IN (CONNECTION_ID(), (SELECT PROCESSLIST_ID FROM performance_schema.threads WHERE PROCESSLIST_ID = {0}))",
                    ((MySql.Data.MySqlClient.MySqlConnection)blocker.Database.GetDbConnection()).ServerThread).SingleAsync();
                if (open == 0) break;
                if (waited.Elapsed > Slack) throw new InvalidOperationException($"{what} left a transaction open.");
            }
            Console.WriteLine($"ok {what}: no transaction left with the row still held");
        }
    }
}

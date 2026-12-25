using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed partial class KernelPublishedExecuteTests
{
    [SkippableFact]
    public async Task PostgreSql_node_deletes_the_rows_whose_window_has_passed_and_no_others()
    {
        const int expired = 2_500;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = deadline.Token;
        await using var host = await OneNodeHost.StartAsync("expired_rows", atomicAdmission: true, [ExecutableOf("expired", "expired", Sequence("sequence"))],
            token, prepareStore: async store =>
            {
                await store.Database.ExecuteSqlAsync($"""
                    INSERT INTO "elsa_engine_root" ("Reference", "Tenant", "Actor", "Partition", "Creation", "Creator", "Fingerprint")
                    VALUES ('run', {Scope.Value}, 'run', 0, 1, 'creator', '')
                    """, token);
                await store.Database.ExecuteSqlAsync($"""
                    WITH rows AS (
                        SELECT 'expired-' || n AS id, 1000::bigint AS until FROM generate_series(1, {expired}) n
                        UNION ALL SELECT 'current', (extract(epoch from now() + interval '1 day') * 1000)::bigint),
                    messages AS (
                        INSERT INTO "elsa_engine_message" ("InboxScope", "Id", "Partition", "Target", "Kind", "Due", "Seen", "Attempts", "Trial", "KeepUntil", "Done", "KeptBy")
                        SELECT -4, id, 0, 'run', 'event', 0, 0, 0, 0, until, true, NULL FROM rows
                        UNION ALL SELECT -4, 'kept', 0, 'run', 'event', 0, 0, 0, 0, 1000, true, 0),
                    events AS (INSERT INTO "Events" ("Key", "Id", "KeepUntil") SELECT 'key', id, until FROM rows),
                    starts AS (INSERT INTO "elsa_engine_start_receipt" ("Tenant", "Operation", "Reference", "Until") SELECT {Scope.Value}, id, 'run', until FROM rows),
                    sends AS (INSERT INTO "elsa_engine_direct_receipt" ("Reference", "Operation", "Until") SELECT 'run', id, until FROM rows)
                    INSERT INTO "elsa_engine_operator_receipt" ("Tenant", "Operation", "Reference", "Until") SELECT {Scope.Value}, id, 'run', until FROM rows
                    """, token);
            });

        var left = "";
        while (left != "current,kept events:current starts:current sends:current commands:current")
        {
            Assert.False(token.IsCancellationRequested, "Rows left after the deadline: " + left[..Math.Min(left.Length, 500)]);
            await Task.Delay(50, CancellationToken.None);
            left = await host.ReadAsync($"""
                SELECT (SELECT string_agg("Id", ',' ORDER BY "Id") FROM "elsa_engine_message")
                    || ' events:' || (SELECT string_agg("Id", ',' ORDER BY "Id") FROM "Events")
                    || ' starts:' || (SELECT string_agg("Operation", ',' ORDER BY "Operation") FROM "elsa_engine_start_receipt")
                    || ' sends:' || (SELECT string_agg("Operation", ',' ORDER BY "Operation") FROM "elsa_engine_direct_receipt")
                    || ' commands:' || (SELECT string_agg("Operation", ',' ORDER BY "Operation") FROM "elsa_engine_operator_receipt") AS "Value"
                """, CancellationToken.None);
        }
    }

    // A store publishes about 80 events a second at 16 callers.
    [SkippableFact]
    public async Task PostgreSql_node_deletes_expired_event_publications_faster_than_a_store_publishes_them()
    {
        const int expired = 1_000;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        await using var host = await OneNodeHost.StartAsync("expired_events", atomicAdmission: true, [ExecutableOf("expired", "expired", Sequence("sequence"))],
            token, prepareStore: store => store.Database.ExecuteSqlAsync($"""
                INSERT INTO "elsa_engine_event_publication" ("Tenant", "Key", "Operation", "Incarnation", "Occurrence", "EventId", "PayloadEscaped", "ReceiptUntil", "CleanupAt")
                SELECT {Scope.Value}, 'event', 'operation-' || n, 'incarnation', 'occurrence-' || n, 'event-' || n, false, 1000, 1000 FROM generate_series(1, {expired}) n
                """, token));

        var started = Stopwatch.GetTimestamp();
        var left = await ReadLeftAsync();
        Assert.NotEqual("0", left);
        while (left != "0")
        {
            Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(12.5), $"{left} of {expired} publications left after 12.5 seconds.");
            await Task.Delay(50, token);
            left = await ReadLeftAsync();
        }

        Task<string> ReadLeftAsync() => host.ReadAsync($"""SELECT count(*)::text AS "Value" FROM "elsa_engine_event_publication" """, token);
    }
}

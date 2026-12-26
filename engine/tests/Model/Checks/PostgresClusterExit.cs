using System.Diagnostics;
using System.Globalization;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Model.Checks;

// Test-only observer on the dedicated preview database. The row written by the trigger commits with the ownership change.
internal static class PostgresClusterExit
{
    private sealed record LeaseSample(string? Owner, long Epoch, long LeaseUntil, long Observed);
    private sealed record Change(string? PreviousOwner, long PreviousEpoch, string? NextOwner, long NextEpoch,
        bool Died, long LeaseUntil, long StatementAt, long TriggerAt);

    internal static async Task ObserveAsync(Func<EngineDb> open, int partition, string peer, long epoch, string survivor,
        Process child, CancellationToken stop)
    {
        var run = Guid.NewGuid().ToString("N");
        var changesTable = "preview_exit_changes_" + run;
        var observer = "preview_record_exit_" + run;
        try
        {
            await using var db = open();
            await using (var install = await db.Database.BeginTransactionAsync(stop))
            {
                await db.Database.ExecuteSqlRawAsync($"""
                    CREATE TABLE {changesTable} ("PreviousOwner" text, "PreviousEpoch" bigint, "NextOwner" text,
                        "NextEpoch" bigint, "Died" boolean, "LeaseUntil" bigint, "StatementAt" bigint, "TriggerAt" bigint);
                    CREATE FUNCTION {observer}() RETURNS trigger LANGUAGE plpgsql AS $$
                    BEGIN
                        INSERT INTO {changesTable} VALUES (OLD."Owner", OLD."Epoch", NEW."Owner", NEW."Epoch", NEW."Died",
                            (SELECT "LeaseUntil" FROM "elsa_engine_node" WHERE "Id" = OLD."Owner"),
                            floor(extract(epoch from statement_timestamp()) * 1000)::bigint,
                            floor(extract(epoch from clock_timestamp()) * 1000)::bigint);
                        RETURN NEW;
                    END $$;
                    CREATE TRIGGER {observer} AFTER UPDATE OF "Owner" ON "elsa_engine_partition"
                        FOR EACH ROW WHEN (OLD."Id" = {partition.ToString(CultureInfo.InvariantCulture)} AND OLD."Owner" IS DISTINCT FROM NEW."Owner")
                        EXECUTE FUNCTION {observer}();
                    """, stop);
                await install.CommitAsync(stop);
            }
            child.Kill();
            await child.WaitForExitAsync(stop);
            if (child.ExitCode == 0) throw new InvalidOperationException("Expected the fixture peer to exit abruptly.");
            var left = await db.Database.SqlQuery<LeaseSample>($"""
                SELECT p."Owner", p."Epoch", n."LeaseUntil",
                    floor(extract(epoch from statement_timestamp()) * 1000)::bigint AS "Observed"
                FROM "elsa_engine_partition" p JOIN "elsa_engine_node" n ON n."Id" = p."Owner" WHERE p."Id" = {partition}
                """).SingleOrDefaultAsync(stop);
            if (left is null || left.Owner != peer || left.Epoch != epoch || left.LeaseUntil <= left.Observed)
                throw new InvalidOperationException("The exited peer must still own its partition under a live lease.");

            // The time bound includes the remaining live interval, one lease and two membership windows.
            var window = TimeSpan.FromMilliseconds(left.LeaseUntil - left.Observed) + Defaults.Lease + TimeSpan.FromSeconds(4);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
            deadline.CancelAfter(window);
            List<Change> changes;
            do
            {
                changes = await db.Database.SqlQueryRaw<Change>($"SELECT * FROM {changesTable}").ToListAsync(deadline.Token);
                if (changes.Count == 0) await Task.Delay(60, deadline.Token);
            } while (changes.Count == 0);
            if (changes is not [var change] || change.PreviousOwner != peer || change.PreviousEpoch != epoch ||
                change.NextOwner != survivor || change.NextEpoch != epoch + 1 || !change.Died ||
                change.LeaseUntil < left.LeaseUntil || change.StatementAt <= change.LeaseUntil)
                throw new InvalidOperationException("Expected one direct takeover from the exited peer after its database lease expired.");
            Console.WriteLine($"ok peer exit {child.Id}, partition {partition}, live lease after exit {left.LeaseUntil - left.Observed} ms, owner update started {change.StatementAt - change.LeaseUntil} ms after expiry, row trigger ran {change.TriggerAt - change.LeaseUntil} ms after expiry, epochs {epoch}->{change.NextEpoch}");
        }
        finally
        {
            // Setup may commit before its acknowledgement reaches this process.
            await using var cleanup = open();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await cleanup.Database.ExecuteSqlRawAsync($"""
                DROP TRIGGER IF EXISTS {observer} ON "elsa_engine_partition";
                DROP FUNCTION IF EXISTS {observer}();
                DROP TABLE IF EXISTS {changesTable};
                """, deadline.Token);
        }
    }
}

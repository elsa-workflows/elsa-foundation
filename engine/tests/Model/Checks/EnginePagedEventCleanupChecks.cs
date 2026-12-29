using Elsa.Workflows.Engine.Testing;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Actors.Core;
using EventDispatchEntity = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.EventDispatchEntity;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static partial class EngineAuthoredEventChecks
{
    internal static async Task<int> RunPagedEventCleanupAsync(string provider)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var scope = ContractScopes.Bind("paged-event-cleanup");
        var key = scope.Tenant + "_topic";
        var model = new PagedEventActor();
        var directory = Directory.CreateTempSubdirectory("paged-event-cleanup");
        try
        {
            var (open, _, _, owner, _, _) = await OpenAsync(model, provider,
                Path.Combine(directory.FullName, "store.db"), token);
            await owner.DisposeAsync();

            var now = HostClock.Now;
            const string eventId = "expired-publication";
            var occurrence = FoundationRootCreator.OperationDigest(eventId);
            var until = now - 10_000;
            var receiptUntil = now + 600_000;
            var body = new string('x', 3 * 1024 * 1024);
            await using (var db = open())
            {
                await using var transaction = await db.Database.BeginTransactionAsync(token);
                await LockAsync(db);
                await using var engine = EngineDialect.For(db).Open(db);
                RootPublicEventPublications.Add(engine, scope.Tenant, key, eventId, occurrence, Guid.NewGuid(), occurrence, body, now - 20_000, receiptUntil, until);
                engine.Add(new EventDispatchEntity
                {
                    Occurrence = occurrence, Ticket = "cleanup-ticket", Target = "0/publisher", Status = (int)Contract.PublicationStatus.DeadLettered
                });
                await engine.SaveChangesAsync(token);
                await AddReceiptsAsync(db, occurrence, 1_341);
                await transaction.CommitAsync(token);
            }

            IDeliveryStore store = new DeliveryStore(open);
            var kept = new KeptEvents(store);
            Check(!await kept.CleanUpAsync(token) && await CountsAsync() == (1_341, 1),
                "a dead letter keeps its body and delivery identities through the longer deduplication window");
            await using (var db = open())
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "elsa_engine_event_publication" SET "ReceiptUntil" = {until} WHERE "Occurrence" = {occurrence}
                    """, token);
            foreach (var expected in new[] { (341, 1), (0, 0) })
                Check(await kept.CleanUpAsync(token) && await CountsAsync() == expected,
                    $"one sweep leaves {expected.Item1} receipts and {expected.Item2} publication");
            Check(!await kept.CleanUpAsync(token), "the final sweep releases the occurrence");

            const int small = KeptEvents.CleanupPage + 20;
            await using (var db = open())
            {
                await using var transaction = await db.Database.BeginTransactionAsync(token);
                await using var engine = EngineDialect.For(db).Open(db);
                for (var index = 0; index < small; index++)
                {
                    var id = $"small-{index:D3}";
                    RootPublicEventPublications.Add(engine, $"{scope.Tenant}-{index % 3}", $"{key}-{index % 7}", id, id, Guid.NewGuid(),
                        id, "small", now - 20_000, receiptUntil: null, until + index);
                }
                // The oldest still waits for its match step, the second keeps its receipt, and two others together have more deliveries than a page.
                engine.Add(new EventDispatchEntity { Occurrence = "small-000", Ticket = "small-ticket", Target = "0/publisher" });
                await engine.SaveChangesAsync(token);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "elsa_engine_event_publication" SET "ReceiptUntil" = {receiptUntil} WHERE "Occurrence" = 'small-001'
                    """, token);
                await AddReceiptsAsync(db, "small-002", 600);
                await AddReceiptsAsync(db, "small-003", 500);
                await transaction.CommitAsync(token);
            }

            Check(await kept.CleanUpAsync(token) && await SmallAsync() == (small, 0) && await ReceiptsAsync("small-002") == 0 && await ReceiptsAsync("small-003") == 100,
                "one sweep deletes a page of receipts, and leaves the publications as long as there are more");
            Check(await kept.CleanUpAsync(token) && await SmallAsync() == (small - KeptEvents.CleanupPage + 1, 1),
                "the next sweep deletes the page of expired publications, closes the one with a kept receipt and leaves the pending one");
            Check(await kept.CleanUpAsync(token) && await SmallAsync() == (2, 1) && !await kept.CleanUpAsync(token), "the next sweep deletes the rest");
            Check(await HorizonsAsync() == string.Join(',', Enumerable.Range(0, 3).Select(tenant => until + small - 3 + (tenant - small % 3 + 3) % 3)),
                "each tenant's horizon stands at its latest expired publication");

            await using (var db = open())
            {
                await using var transaction = await db.Database.BeginTransactionAsync(token);
                await using var engine = EngineDialect.For(db).Open(db);
                RootPublicEventPublications.Add(engine, scope.Tenant, key, "awaited", "awaited", Guid.NewGuid(), "awaited", "kept", now - 20_000,
                    receiptUntil: null, until);
                await engine.SaveChangesAsync(token);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "elsa_engine_subscription" ("Key", "Actor", "Wait", "Partition", "Tenant", "Registration", "RetainFrom", "CatchAfter", "CatchThrough")
                    SELECT "Key", '0/waiter', 'wait', 0, "Tenant", 'registration', "KeepUntil", "Ordinal" - 1, "Ordinal"
                    FROM "elsa_engine_event_publication" WHERE "Occurrence" = 'awaited'
                    """, token);
                await transaction.CommitAsync(token);
            }
            Check(!await kept.CleanUpAsync(token), "an expired event stays for a wait that was there before the deadline and has not looked at it yet");
            var original = await store.RunAsync((tx, ct) => tx.FindWaitBehindAsync(ct), token, readOnly: true)
                ?? throw new InvalidOperationException("The unread wait was not found.");
            await using (var db = open())
                await db.Database.ExecuteSqlRawAsync("""
                    UPDATE "elsa_engine_subscription" SET "Registration" = 'replacement' WHERE "Actor" = '0/waiter'
                    """, token);
            var replacement = await store.RunAsync(async (tx, ct) =>
            {
                await tx.LockEventKeysAsync([key], ct);
                Check(await tx.HoldWaitBehindAsync(original, ct) is null, "an old registration cannot claim a replacement wait");
                await tx.ForgetUnseenEventsAsync(original, ct);
                return await tx.FindWaitBehindAsync(ct);
            }, token);
            Check(replacement == (original with { Registration = "replacement" }) && !await kept.CleanUpAsync(token),
                "forgetting an old registration leaves the replacement and its unread event intact");
            await using (var db = open())
                await db.Database.ExecuteSqlRawAsync("""
                    UPDATE "elsa_engine_subscription" SET "CatchAfter" = "CatchThrough", "CatchThrough" = NULL WHERE "Actor" = '0/waiter'
                    """, token);
            Check(await kept.CleanUpAsync(token), "the event is deleted after that");
            await using (var db = open())
            {
                await using var transaction = await db.Database.BeginTransactionAsync(token);
                await using var engine = EngineDialect.For(db).Open(db);
                Check(await RootPublicEventPublications.RetentionThresholdAsync(db, engine, scope.Tenant, until - 5_000, token) == until + 1,
                    "a wait that starts after the clock moved back does not count on events that are already deleted");
            }
            return 0;

            async Task AddReceiptsAsync(EngineDb db, string publication, int count)
            {
                // SQL Server inserts at most 1,000 rows at once.
                foreach (var page in Enumerable.Range(1, count).Chunk(1_000))
                    await db.Database.ExecuteSqlRawAsync("""INSERT INTO "elsa_engine_event_live_receipt" ("Occurrence", "Delivery") VALUES """ +
                        string.Join(", ", page.Select(number => $"({{0}}, 'delivery-{number}')")), [publication], token);
            }

            async Task<(int Receipts, int Publications)> CountsAsync()
            {
                await using var db = open();
                return (
                    await ReceiptsAsync(occurrence),
                    await db.Database.SqlQuery<int>($"""
                        SELECT CAST(count(*) AS integer) AS "Value" FROM "elsa_engine_event_publication" WHERE "Occurrence" = {occurrence}
                        """).SingleAsync(token));
            }

            async Task<int> ReceiptsAsync(string publication)
            {
                await using var db = open();
                return await db.Database.SqlQuery<int>($"""
                    SELECT CAST(count(*) AS integer) AS "Value" FROM "elsa_engine_event_live_receipt" WHERE "Occurrence" = {publication}
                    """).SingleAsync(token);
            }

            async Task<(int Kept, int Closed)> SmallAsync()
            {
                await using var db = open();
                return (
                    await db.Database.SqlQuery<int>($"""
                        SELECT CAST(count(*) AS integer) AS "Value" FROM "elsa_engine_event_publication" WHERE "Occurrence" LIKE 'small-%'
                        """).SingleAsync(token),
                    await db.Database.SqlQuery<int>($"""
                        SELECT CAST(count(*) AS integer) AS "Value" FROM "elsa_engine_event_publication"
                        WHERE "Occurrence" LIKE 'small-%' AND "KeepUntil" IS NULL AND "Payload" IS NULL
                        """).SingleAsync(token));
            }

            async Task<string> HorizonsAsync()
            {
                await using var db = open();
                return string.Join(',', await db.Database.SqlQuery<long>($"""
                    SELECT "Through" AS "Value" FROM "elsa_engine_event_horizon" WHERE "Tenant" LIKE {scope.Tenant + "-%"} ORDER BY "Tenant"
                    """).ToListAsync(token));
            }

            async Task LockAsync(EngineDb db)
            {
                if (!db.Database.IsNpgsql()) return;
                await EngineDialect.For(db).HoldFormatAsync(db, token);
                await EngineDialect.For(db).LockKeysAsync(db, [key], token);
            }
        }
        finally { directory.Delete(recursive: true); }
    }
}

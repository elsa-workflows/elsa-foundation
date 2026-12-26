using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Elsa.Workflows.Engine.TestSupport;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.PostgreSql;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Contract = Elsa.Workflows.Engine.Contracts;
using PublicActor = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>
/// Atomic admission against a fixture protector: the protector owns the transaction, writes its own row and asks the
/// admission to write the receipt, the birth and the creator message on the same transaction.
/// </summary>
internal static class PostgresAtomicAdmissionChecks
{
    internal static async Task<int> RunAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var stop = limit.Token;
        var connection = Environment.GetEnvironmentVariable("ENGINE_PREVIEW_POSTGRES")
            ?? throw new InvalidOperationException("Supply a fresh PostgreSQL preview database.");
        var options = new DbContextOptionsBuilder<EngineDb>().UseServer(connection).Options;
        EngineDb Open() => PostgresPreviewHosting.CreateShippedContext(options, PublicActor.ActorType);
        await using var db = Open();
        Require(await ServerDatabase.IsEmptyAsync(db, stop), "Use an empty atomic admission database.");
        await ProductStore.PrepareAsync(db, stop, Defaults.ServerPartitions);
        await db.Database.ExecuteSqlRawAsync($"""CREATE TABLE "elsa_engine_pin_fixture" ("Actor" {ServerDatabase.KeyType} PRIMARY KEY)""", stop);

        var admission = new RootAdmission(Open, TimeSpan.FromHours(1));
        var spec = PublicActor.Start(NativeExecutionModel.Start("atomic-admission", Modes.Balanced));
        var scope = ContractScopes.Bind("atomic");
        var offers = new ConcurrentDictionary<string, PendingRootStart>();
        var starts = new BoundProtectedRootStarts(PublicActor.ActorType, (operation, start, token, caller) =>
            admission.AdmitAtomicRootStartAsync(scope.Tenant, operation, start,
                (offer, write, ct, commit) => ProtectAsync(offer, write, operation == "rollback", ct, commit), token, caller),
            (reference, token) => admission.ReadRootBirthFingerprintAsync(scope.Tenant, reference, token));

        var aborted = await starts.StartAsync("rollback", spec, stop);
        Require(aborted.Outcome == Contract.AdmissionOutcome.Refused, "A rolled back start cannot report acceptance.");
        Require(await RowsAsync() is { Pins: 0, Births: 0, Creators: 0, Matching: 0 }, "The abort must roll back the pin, the birth and the creator message.");
        var abortedOffer = offers.Values.Single();
        Require(await PostgresPreviewHosting.ConfirmPreparedStartAsync(Open, scope, abortedOffer.Actor, abortedOffer.Issuance, stop) ==
            RootStartProof.PreparationDisarmed, "The aborted signed birth must be provably absent.");

        var receipts = await Task.WhenAll(starts.StartAsync("retry", spec, stop).AsTask(), starts.StartAsync("retry", spec, stop).AsTask());
        Require(receipts.Count(r => r.Outcome == Contract.AdmissionOutcome.Accepted) == 1 &&
                receipts.Count(r => r.Outcome == Contract.AdmissionOutcome.Duplicate) == 1 &&
                receipts[0].Actor == receipts[1].Actor, "Concurrent retries must keep the original actor.");
        Require(await RowsAsync() is { Pins: 1, Births: 1, Creators: 1, Matching: 1 },
            "Only the winner can commit a pin, in the same transaction as its birth and its creator message.");
        var acceptedOffer = offers[receipts[0].Actor!.Value.Id];
        Require(await PostgresPreviewHosting.Proofs(Open, scope).HasStartedAsync(acceptedOffer.Actor, acceptedOffer.Issuance, stop) &&
            await PostgresPreviewHosting.ConfirmPreparedStartAsync(Open, scope, acceptedOffer.Actor, acceptedOffer.Issuance, stop) ==
                RootStartProof.Unresolved, "The existing proof must see the birth and keep its pin until retirement.");

        var later = await starts.StartAsync("retry", spec, stop);
        Require(later.Outcome == Contract.AdmissionOutcome.Duplicate && later.Actor == receipts[0].Actor &&
            await RowsAsync() is { Pins: 1, Births: 1, Creators: 1, Matching: 1 },
            "A later retry of the operation returns the original actor and writes nothing.");
        Console.WriteLine("A failure after both writes rolled both back. Concurrent and later retries returned one admission and duplicates, with a single pin, birth and creator message.");
        return 0;

        async ValueTask<bool> ProtectAsync(PendingRootStart offer, Func<SharedStoreTransaction, CancellationToken, ValueTask<bool>> write,
            bool abort, CancellationToken token, CancellationToken commit)
        {
            offers.TryAdd(offer.Actor.Id, offer);
            await using var pins = Open();
            await using var transaction = await pins.Database.BeginTransactionAsync(token);
            await pins.Database.ExecuteSqlInterpolatedAsync($"""INSERT INTO "elsa_engine_pin_fixture" VALUES ({offer.Actor.Id})""", token);
            if (!await write(new(transaction.GetDbTransaction()), token) || abort) return false;
            await transaction.CommitAsync(commit);
            return true;
        }

        // xmin is the inserting transaction. No savepoint is used here, so equal values mean one transaction.
        Task<AtomicRows> RowsAsync() => db.Database.SqlQueryRaw<AtomicRows>("""
            SELECT (SELECT count(*) FROM "elsa_engine_pin_fixture") AS "Pins", (SELECT count(*) FROM "elsa_engine_root") AS "Births",
                (SELECT count(*) FROM "elsa_engine_message") AS "Creators",
                (SELECT count(*) FROM "elsa_engine_pin_fixture" p JOIN "elsa_engine_root" b ON b."Reference" = p."Actor" AND b.xmin = p.xmin
                    JOIN "elsa_engine_message" m ON m."Id" = b."Creator" AND m.xmin = p.xmin) AS "Matching"
            """).SingleAsync(stop);

        static void Require(bool condition, string failure)
        {
            if (!condition) throw new InvalidOperationException(failure);
        }
    }

    private sealed record AtomicRows(long Pins, long Births, long Creators, long Matching);
}

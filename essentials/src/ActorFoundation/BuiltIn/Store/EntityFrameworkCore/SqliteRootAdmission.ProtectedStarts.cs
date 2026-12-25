using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

internal sealed partial class SqliteRootAdmission
{
    internal Task<T> InStartTransactionAsync<T>(Func<IProtectedStartTransaction, CancellationToken, Task<T>> work, bool writing,
        CancellationToken token) =>
        InAdmissionTransactionAsync((db, ct) => work(new StartTransaction(db), ct), token, readOnly: !writing);

    private sealed class StartTransaction(KernelDb db) : EfProtectedStartTransaction(db, new RootStartTransaction(db));

    private sealed class RootStartStore(SqliteRootAdmission admission) : IRootStartStore
    {
        public Task<T> RunAsync<T>(Func<IRootStartTransaction, CancellationToken, Task<T>> work, bool readOnly, CancellationToken token) =>
            admission.InAdmissionTransactionAsync((db, ct) => work(new RootStartTransaction(db), ct), token, readOnly: readOnly);
    }

    // SQLite has one writer. It holds the store from its first read, so nothing here locks and no insert meets a contender.
    private sealed class RootStartTransaction(KernelDb db) : IRootStartTransaction
    {
        public async Task<RootIssuer> ReadIssuerAsync(CancellationToken token)
        {
            var issuer = await SqliteRootAdmission.ReadIssuerAsync(db, token);
            return new(issuer.Key, issuer.PartitionCount);
        }

        public Task<long> ReadClockAsync(CancellationToken token) => SqliteRootAdmission.ReadClockAsync(db, token);

        public async Task<string?> FindStartedAsync(string tenant, string operationDigest, CancellationToken token)
        {
            var now = await ReadClockAsync(token);
            return await db.Database.SqlQuery<string>($"""
                SELECT "Reference" AS "Value" FROM "elsa_engine_start_receipt"
                WHERE "Tenant" = {tenant} AND "Operation" = {operationDigest} AND "Until" >= {now}
                """).SingleOrDefaultAsync(token);
        }

        public Task<string?> TryCreateRootAsync(string tenant, string operationDigest, RootCreation root, TimeSpan keepFor, CancellationToken token) =>
            ExclusiveStarts.CreateAsync(db, tenant, root.Creator.Start!, root.Reference, ct => FindStartedAsync(tenant, operationDigest, ct),
                ct => WriteRootAsync(tenant, operationDigest, root, keepFor, ct), token);

        private async Task<string?> WriteRootAsync(string tenant, string operationDigest, RootCreation root, TimeSpan keepFor, CancellationToken token)
        {
            if (await FindStartedAsync(tenant, operationDigest, token) is { } winner) return winner;
            var until = checked(await ReadClockAsync(token) + (long)keepFor.TotalMilliseconds);
            await WriteStartAsync(db, tenant, operationDigest, root, until, token);
            return null;
        }
    }

    private static async Task WriteStartAsync(KernelDb db, string tenant, string digest, RootCreation root, long until, CancellationToken token)
    {
        var creator = root.Creator;
        var actor = creator.Target;
        var (header, payload) = root.Encode();
        RequireOne(await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_root" ("Tenant", "Reference", "Actor", "Partition", "Creation", "Creator", "Fingerprint", "Executable")
            VALUES ({tenant}, {root.Reference}, {actor.Id}, {actor.Partition}, 1, {creator.InboxKey.Id}, {root.Fingerprint}, {StartLabels.Executable(creator.Start!)})
            """, token));
        RequireOne(await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_start_receipt" ("Tenant", "Operation", "Reference", "Until")
            VALUES ({tenant}, {digest}, {root.Reference}, {until})
            ON CONFLICT ("Tenant", "Operation") DO UPDATE SET "Reference" = excluded."Reference", "Until" = excluded."Until"
            """, token));
        await EnqueueAsync(db, actor.Id, actor.Partition, creator.InboxKey.Id, 0, creator.Kind, header, payload, creator.Due,
            keepUntil: null, replyTo: creator.ReplyTo, token: token);
    }
}
